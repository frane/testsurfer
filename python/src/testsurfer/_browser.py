"""Browser: a vibesurfer session and the options its pages get."""

from __future__ import annotations

import os
import threading
from typing import Any, Dict, List, Optional, Tuple, Union

from . import _daemon as daemon
from . import _errors as errors
from ._context import BrowserContext
from ._wire import Request, Wire

DEFAULT_TIMEOUTS = {"action": 10000.0, "expect": 5000.0, "navigation": 30000.0}


def _daemon_line(body: List[str]) -> Tuple[str, List[str]]:
    """The version and capability flags from `vs_status`'s `daemon` line."""
    version, flags = "", []
    for line in body:
        if line.startswith("daemon"):
            for field in line.split("\t")[1:]:
                k, sep, v = field.partition("=")
                if not sep:
                    continue
                if k == "version":
                    version = v
                elif k == "flags":
                    flags = [f.strip() for f in v.split(",")]
            break
    return version, flags


class Browser:
    """A connection to the vibesurfer daemon with a session of its own."""

    def __init__(self, wire: Wire, session_id: str, version: str, options: Dict[str, Any]) -> None:
        self._wire = wire
        self._session_id = session_id
        self._version = version
        self._options = options
        self._contexts: List[BrowserContext] = []
        self._default_context: Optional[BrowserContext] = None
        self._lock = threading.Lock()
        self._closed = False

    def __repr__(self) -> str:
        return f"<Browser vibesurfer {self._version}>"

    def __enter__(self) -> "Browser":
        return self

    def __exit__(self, *exc: Any) -> None:
        self.close()

    @staticmethod
    def _options_of(
        base_url: Optional[str] = None,
        action_timeout: Optional[float] = None,
        expect_timeout: Optional[float] = None,
        navigation_timeout: Optional[float] = None,
        input_mode: str = "robotic",
        test_id_attribute: Optional[str] = None,
        viewport: Union[Dict[str, int], None, str] = "default",
        device_scale_factor: float = 1.0,
        **_: Any,
    ) -> Dict[str, Any]:
        timeouts = dict(DEFAULT_TIMEOUTS)
        if action_timeout is not None:
            timeouts["action"] = float(action_timeout)
        if expect_timeout is not None:
            timeouts["expect"] = float(expect_timeout)
        if navigation_timeout is not None:
            timeouts["navigation"] = float(navigation_timeout)
        if input_mode not in ("robotic", "careful", "human"):
            raise errors.usage(f"input_mode must be robotic, careful or human, not {input_mode!r}")
        if viewport == "default":
            vp: Optional[Tuple[int, int]] = (1280, 720)
        elif viewport is None:
            vp = None
        else:
            vp = (int(viewport["width"]), int(viewport["height"]))  # type: ignore[index]
        return {
            "timeouts": timeouts,
            "input_mode": input_mode,
            "base_url": base_url,
            "test_id_attribute": test_id_attribute,
            "viewport": vp,
            "device_scale_factor": float(device_scale_factor),
        }

    @classmethod
    def launch(cls, **options: Any) -> "Browser":
        """Connect to the daemon (fetching and starting it if needed) and open a session.

        Options: `base_url` (relative `goto` URLs resolve against it),
        `action_timeout`, `expect_timeout` and `navigation_timeout` in ms
        (10000, 5000, 30000), `input_mode` (`robotic`, `careful` or
        `human`), `test_id_attribute` (default `data-testid`), `viewport`
        (`{"width", "height"}`, default 1280x720; None keeps the engine's)
        and `device_scale_factor` (default 1). Playwright's launch options
        such as `headless` are accepted and have no effect: the web view
        is always headless."""
        return cls.connect(daemon.address(), **options)

    @classmethod
    def connect(cls, address: str, **options: Any) -> "Browser":
        """Connect to a daemon at `address` (its socket path, or pipe on Windows)."""
        opts = cls._options_of(**options)
        wire = Wire(address)
        status = wire.call(Request("vs_status"))
        version, flags = _daemon_line(status.body)
        if "locate" not in flags:
            raise errors.connection(
                f"vibesurfer {version} is too old for testsurfer: it needs {daemon.PINNED_VIBESURFER} or newer (the `locate` capability)"
            )
        opened = wire.call(Request("vs_session_open"))
        if not opened.body:
            raise errors.connection("vs_session_open returned no session id")
        return cls(wire, opened.body[0], version, opts)

    @property
    def version(self) -> str:
        """The vibesurfer daemon's version."""
        return self._version

    @property
    def browser_type(self) -> "BrowserType":
        return webkit

    def is_connected(self) -> bool:
        """Whether the browser is open (`close` not called yet)."""
        return not self._closed

    def new_context(self, **options: Any) -> BrowserContext:
        """A new context: its own session, with its own cookie and storage
        jar, discarded on close, as a Playwright context is.

        Options as Playwright's `new_context`: `base_url`, `viewport`,
        `device_scale_factor`, `ignore_https_errors`, `user_agent`,
        `locale`, `timezone_id`, `has_touch`, `is_mobile`,
        `java_script_enabled`, `bypass_csp`, `geolocation`, `permissions`,
        `offline`, `extra_http_headers`, `http_credentials`,
        `color_scheme`, `reduced_motion`, `forced_colors`, `contrast`,
        `storage_state` (a dict or a path), `record_video_dir`,
        `record_video_size`, `record_har_path`, `record_har_url_filter`,
        `record_har_content`. Two more: `isolated=False` shares the
        engine's persistent jar, and `intercept=False` skips vibesurfer's
        proxy (no routes or events then)."""
        ctx = BrowserContext._open(self, options)
        with self._lock:
            self._contexts.append(ctx)
        return ctx

    def default_context(self) -> BrowserContext:
        """The browser's own session as a context: no interception, so no
        routes or events, and the engine's shared cookie jar."""
        with self._lock:
            if self._default_context is None:
                self._default_context = BrowserContext._shared(self)
            return self._default_context

    @property
    def contexts(self) -> List[BrowserContext]:
        """The contexts this browser opened, the default one first."""
        with self._lock:
            out = [self._default_context] if self._default_context is not None else []
            return out + list(self._contexts)

    def new_page(self, **options: Any) -> Any:
        """A new page in a new context of its own, as Playwright's
        `browser.new_page`; the context closes with the page's browser."""
        return self.new_context(**options).new_page()

    def close(self, reason: Optional[str] = None) -> None:
        """Close every context and the session."""
        if self._closed:
            return
        self._closed = True
        with self._lock:
            contexts, self._contexts = self._contexts, []
            default, self._default_context = self._default_context, None
        for c in contexts:
            try:
                c.close()
            except errors.Error:
                pass
        if default is not None:
            try:
                default.close()
            except errors.Error:
                pass
        try:
            self._wire.call(Request("vs_session_close").arg(self._session_id))
        except errors.Error:
            pass
        self._wire.close()

    def _forget(self, ctx: BrowserContext) -> None:
        with self._lock:
            self._contexts = [c for c in self._contexts if c is not ctx]

    @classmethod
    def launch_persistent_context(cls, user_data_dir: Union[str, "os.PathLike[str]"], **options: Any) -> Any:
        """Launch with a context kept in `user_data_dir`: its cookies and
        localStorage load on launch and are written back on `close`.
        Takes the launch options and the context options together."""
        from ._storage import PersistentContext, load

        d = os.fspath(user_data_dir)
        try:
            os.makedirs(d, exist_ok=True)
        except OSError as e:
            raise errors.usage(f"launchPersistentContext {d}: {e}") from None
        file = os.path.join(d, "testsurfer-state.json")
        if os.path.exists(file):
            options["storage_state"] = load(file)
        launch_keys = {"action_timeout", "expect_timeout", "navigation_timeout", "input_mode", "test_id_attribute", "headless", "slow_mo", "args", "channel"}
        browser = cls.launch(**{k: v for k, v in options.items() if k in launch_keys or k in ("base_url", "viewport", "device_scale_factor")})
        context = browser.new_context(**{k: v for k, v in options.items() if k not in launch_keys})
        return PersistentContext(browser, context, file)


class BrowserType:
    """Playwright's `p.webkit`: the OS web view, through vibesurfer."""

    name = "webkit"

    def launch(self, **options: Any) -> Browser:
        """See `Browser.launch`."""
        return Browser.launch(**options)

    def connect(self, address: str, **options: Any) -> Browser:
        return Browser.connect(address, **options)

    def launch_persistent_context(self, user_data_dir: Union[str, "os.PathLike[str]"], **options: Any) -> Any:
        return Browser.launch_persistent_context(user_data_dir, **options)


webkit = BrowserType()


class Testsurfer:
    """What `sync_testsurfer()` gives: `webkit` to launch, `request` for API contexts."""

    def __init__(self) -> None:
        from ._api import request

        self.webkit = webkit
        self.request = request

    def stop(self) -> None:
        """Nothing runs in the background between tests; the daemon stays up for the next run."""


class sync_testsurfer:  # noqa: N801 - Playwright's spelling
    """`with sync_testsurfer() as p: browser = p.webkit.launch()`, as
    Playwright's `sync_playwright()`."""

    def __enter__(self) -> Testsurfer:
        self._t = Testsurfer()
        return self._t

    def __exit__(self, *exc: Any) -> None:
        self._t.stop()

    def start(self) -> Testsurfer:
        return self.__enter__()
