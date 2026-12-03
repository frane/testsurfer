"""Videos and screencasts: `vs_record` writes WebM in the daemon;
screencast frames are screenshots; chapters and overlays are page
elements in a top layer."""

from __future__ import annotations

import html as _html
import itertools
import os
import shutil
import threading
import time
from typing import TYPE_CHECKING, Any, Callable, Dict, Optional

from . import _errors as errors
from ._wire import Request

if TYPE_CHECKING:
    from ._page import Page

RECORD_FPS = "25"
_seq = itertools.count(1)


class Video:
    """A page's recorded video; its file is there once the page closes."""

    def __init__(self) -> None:
        self._file: Optional[str] = None
        self._done = threading.Event()

    def _set(self, path: Optional[str]) -> None:
        self._file = path
        self._done.set()

    def path(self) -> str:
        """The video's path, once the page has closed and the file is written."""
        self._done.wait()
        if self._file is None:
            raise errors.usage("video: the recording ended without a file")
        return self._file

    def save_as(self, path: "os.PathLike[str] | str") -> None:
        """Copy the video to `path`."""
        src = self.path()
        to = os.fspath(path)
        try:
            os.makedirs(os.path.dirname(os.path.abspath(to)), exist_ok=True)
            shutil.copyfile(src, to)
        except OSError as e:
            raise errors.usage(f"video.saveAs: {e}") from None

    def delete(self) -> None:
        if self._file is not None:
            try:
                os.remove(self._file)
            except OSError:
                pass


def _record_start(page: "Page", page_id: str, width: Optional[int]) -> None:
    req = (
        Request("vs_record")
        .arg("start")
        .arg(page_id)
        .flag("session", page._session_id)
        .flag("fps", RECORD_FPS)
        .flag("format", "webm")
    )
    if width is not None:
        req.flag("width", width)
    page._wire.call(req)


def _record_stop(page: "Page", page_id: str) -> Optional[str]:
    """Stop recording; the file the daemon wrote."""
    try:
        r = page._wire.call(Request("vs_record").arg("stop").arg(page_id).flag("session", page._session_id))
    except errors.Error:
        return None
    return next((ln[len("path\t"):] for ln in r.body if ln.startswith("path\t")), None)


def begin_video(page: "Page", page_id: str, rv: Dict[str, Any]) -> None:
    """Start recording a page that just opened into the context's video directory."""
    if page._video is not None:
        return
    page._video = Video()
    page._video_dir = rv["dir"]
    _record_start(page, page_id, rv.get("width"))


def finish_video(page: "Page", page_id: str) -> None:
    """Finish the video before the page's web view goes."""
    if page._video is None or page._video_dir is None:
        return
    recorded = _record_stop(page, page_id)
    if recorded is None:
        page._video._set(None)
        return
    d = page._video_dir
    os.makedirs(d, exist_ok=True)
    ext = os.path.splitext(recorded)[1].lstrip(".") or "webm"
    to = os.path.join(d, f"{os.getpid()}-{next(_seq)}.{ext}")
    try:
        os.replace(recorded, to)
    except OSError:
        try:
            shutil.copyfile(recorded, to)
        except OSError:
            to = recorded
    page._video._set(to)


class Disposable:
    """Ends what started it when disposed."""

    def __init__(self, end: Callable[[], None]) -> None:
        self._end = end

    def dispose(self) -> None:
        self._end()

    def __enter__(self) -> "Disposable":
        return self

    def __exit__(self, *exc: Any) -> None:
        self.dispose()


LAYER = """(() => {
  let l = document.getElementById('__ts_overlays');
  if (!l) {
    l = document.createElement('div');
    l.id = '__ts_overlays';
    l.style.cssText = 'position:fixed;inset:0;pointer-events:none;z-index:2147483647;';
    (document.body || document.documentElement).appendChild(l);
  }
  return l;
})()"""


class Screencast:
    """A page's screencast (Playwright's `page.screencast`): frames to
    `on_frame` (about every 100 ms) and a video to `path`."""

    def __init__(self, page: "Page") -> None:
        self._page = page
        # The page's one screencast state, shared by every handle to it.
        st = page._hooks.setdefault("screencast", {"running": False, "path": None})
        self._st = st

    def start(self, on_frame: Optional[Callable[[Dict[str, Any]], None]] = None, path: Optional[str] = None, width: Optional[int] = None) -> Disposable:
        """Start sending frames (`{"data": png bytes, "timestamp": ms}`) and/or recording a video."""
        page = self._page
        st = self._st
        st["running"] = True
        if path is not None:
            st["path"] = os.fspath(path)
            _record_start(page, page._ensure_open(), width)
        if on_frame is not None:

            def frame() -> None:
                try:
                    data = page.screenshot()
                except errors.Error:
                    return
                on_frame({"data": data, "timestamp": int(time.time() * 1000)})

            # The first frame before start returns: on a busy machine a
            # short screencast could otherwise end before the loop's first capture.
            frame()

            def loop() -> None:
                while st["running"] and not page.is_closed():
                    try:
                        frame()
                    except Exception:  # noqa: BLE001 - the handler's error ends nothing
                        pass
                    time.sleep(0.1)

            threading.Thread(target=loop, daemon=True).start()
        return Disposable(self.stop)

    def stop(self) -> None:
        """Stop frames and the recording, copying the video to its path."""
        st = self._st
        st["running"] = False
        to, st["path"] = st["path"], None
        if to is None:
            return
        recorded = _record_stop(self._page, self._page._ensure_open())
        if recorded is not None:
            try:
                os.makedirs(os.path.dirname(os.path.abspath(to)), exist_ok=True)
                shutil.copyfile(recorded, to)
            except OSError as e:
                raise errors.usage(f"screencast: {e}") from None

    def _overlay(self, html: str, duration: float, place: str) -> str:
        oid = f"__ts_overlay_{next(_seq)}"
        script = f"""([id, html, duration, where]) => {{
              const l = {LAYER};
              const d = document.createElement('div');
              d.id = id;
              d.style.cssText = 'position:absolute;' + where;
              d.innerHTML = html;
              l.appendChild(d);
              if (duration > 0) setTimeout(() => d.remove(), duration);
              return null;
            }}"""
        self._page.evaluate(script, [oid, html, int(duration), place])
        return oid

    def show_chapter(self, title: str, description: Optional[str] = None, duration: Optional[float] = None) -> None:
        """A full-page title card for `duration` ms (2000 by default)."""
        desc = f'<div style="font:400 18px system-ui;margin-top:8px">{_escape(description)}</div>' if description else ""
        html = (
            '<div style="position:absolute;inset:0;display:flex;flex-direction:column;align-items:center;'
            'justify-content:center;background:rgba(0,0,0,.6);color:#fff;font:600 32px system-ui">'
            f"{_escape(title)}{desc}</div>"
        )
        ms = 2000.0 if duration is None else duration
        self._overlay(html, ms, "inset:0;")
        time.sleep(ms / 1000.0)

    def show_overlay(self, html: str, duration: Optional[float] = None) -> Disposable:
        """Show `html` over the page until disposed (or for `duration` ms)."""
        oid = self._overlay(html, duration or 0, "top:0;left:0;")
        page = self._page
        return Disposable(lambda: page.evaluate("(id) => { const n = document.getElementById(id); if (n) n.remove(); return null; }", oid))


def _escape(s: str) -> str:
    return _html.escape(s, quote=True).replace("&#x27;", "'")
