"""Playwright traces, recorded by the daemon (`vs_trace`): the context's
actions, screenshots after them, and its network."""

from __future__ import annotations

import os
from typing import TYPE_CHECKING, Any, Optional, Union

from ._wire import Request

if TYPE_CHECKING:
    from ._context import BrowserContext


class Tracing:
    """A context's tracing (Playwright's `context.tracing`)."""

    def __init__(self, ctx: "BrowserContext") -> None:
        self._ctx = ctx

    def _call(self, req: Request) -> None:
        c = self._ctx
        c._browser._wire.call(req.flag("session", c._session_id))

    def start(
        self,
        name: Optional[str] = None,
        title: Optional[str] = None,
        snapshots: Optional[bool] = None,
        screenshots: Optional[bool] = None,
        sources: Optional[bool] = None,
    ) -> None:
        """Start tracing: `screenshots` after each action, `snapshots` of the DOM around it."""
        req = Request("vs_trace").arg("start")
        if screenshots:
            req.flag("screenshots")
        if snapshots:
            req.flag("snapshots")
        if title is not None:
            req.flag("title", title)
        self._call(req)

    def start_chunk(self, name: Optional[str] = None, title: Optional[str] = None) -> None:
        """Chunks follow one another; `stop_chunk` starts the next."""

    def stop(self, path: Optional[Union[str, "os.PathLike[str]"]] = None) -> None:
        """Write the trace zip (open it with `npx playwright show-trace`) and stop."""
        req = Request("vs_trace").arg("stop")
        if path is not None:
            req.arg(os.path.abspath(os.fspath(path)))
        self._call(req)

    def stop_chunk(self, path: Optional[Union[str, "os.PathLike[str]"]] = None) -> None:
        """Write the trace so far to `path` and go on with a new chunk."""
        req = Request("vs_trace").arg("chunk")
        if path is not None:
            req.arg(os.path.abspath(os.fspath(path)))
        self._call(req)

    def group(self, name: str, location: Any = None) -> None:
        """Nest the calls until `group_end` under `name`."""
        self._call(Request("vs_trace").arg("group").arg(name))

    def group_end(self) -> None:
        self._call(Request("vs_trace").arg("group-end"))
