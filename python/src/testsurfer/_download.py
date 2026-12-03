"""Downloads: files a page saved. A headless web view has nowhere to put
them, so the daemon captures each one and reports it on the stream;
`path` fetches the bytes to disk on first use."""

from __future__ import annotations

import os
import shutil
import tempfile
import threading
from typing import TYPE_CHECKING, Optional

from . import _errors as errors
from ._wire import Request

if TYPE_CHECKING:
    from ._page import Page


class Download:
    """A file the page saved (Playwright's `Download`)."""

    def __init__(self, page: "Page", id: int, filename: str, size: int, mime: str, url: str, error: Optional[str]) -> None:
        self._page = page
        self._id = id
        self._filename = filename
        self._size = size
        self._mime = mime
        self._url = url
        self._error = error
        self._saved: Optional[str] = None
        self._lock = threading.Lock()

    def __repr__(self) -> str:
        return f"<Download {self._filename!r}>"

    @property
    def page(self) -> "Page":
        return self._page

    @property
    def url(self) -> str:
        return self._url

    @property
    def suggested_filename(self) -> str:
        """The name the page gave it (`download` attribute or `Content-Disposition`)."""
        return self._filename

    @property
    def mime_type(self) -> str:
        return self._mime

    @property
    def size(self) -> int:
        return self._size

    def failure(self) -> Optional[str]:
        """Why the capture failed, or None."""
        return self._error

    def path(self) -> str:
        """Where the file is on disk, fetching it on first call."""
        with self._lock:
            if self._saved is not None:
                return self._saved
            if self._error is not None:
                raise errors.usage(f"download.path: {self._error}")
            d = tempfile.mkdtemp(prefix=f"testsurfer-dl-{self._id}-")
            name = self._filename or f"download-{self._id}"
            dest = os.path.join(d, name)
            p = self._page
            pid = p._ensure_open()
            req = Request("vs_download").arg(pid).flag("session", p._session_id).flag("id", self._id).flag("dest", dest)
            resp = p._wire.call(req)
            got = next((ln[len("path\t"):] for ln in resp.body if ln.startswith("path\t")), dest)
            self._saved = got
            return got

    def save_as(self, path: "os.PathLike[str] | str") -> None:
        """Copy the file to `path`."""
        src = self.path()
        to = os.fspath(path)
        try:
            os.makedirs(os.path.dirname(os.path.abspath(to)), exist_ok=True)
            shutil.copyfile(src, to)
        except OSError as e:
            raise errors.usage(f"download.saveAs: {e}") from None

    def delete(self) -> None:
        """Remove the fetched file."""
        if self._saved is not None:
            try:
                os.remove(self._saved)
            except OSError:
                pass

    def cancel(self) -> None:
        """The daemon has the whole file already; there is nothing to cancel."""
