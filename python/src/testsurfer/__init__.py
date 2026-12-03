"""End-to-end tests for the web, with Playwright's locators, actions and
web-first assertions, on the web view the OS already ships: WKWebView on
macOS, WebKitGTK on Linux, WebView2 on Windows. No browser download.

testsurfer drives a local vibesurfer daemon, fetched and started on
first use. Locators resolve and wait in the daemon, so a test here
behaves as the same test in testsurfer for Node and Rust, and all of
them behave as Playwright's.

    from testsurfer import expect, sync_testsurfer

    with sync_testsurfer() as p:
        browser = p.webkit.launch()
        page = browser.new_page()
        page.goto("https://example.com/login")
        page.get_by_label("Email").fill("ada@example.com")
        page.get_by_role("button", name="Sign in").click()
        expect(page.get_by_role("heading", name="Dashboard")).to_be_visible()
        browser.close()

With pytest, the plugin this package installs gives `page`, `context`,
`browser` and `base_url` fixtures, as pytest-playwright does.
"""

from . import js
from ._api import APIRequest, APIRequestContext, APIResponse, request
from ._browser import Browser, BrowserType, sync_testsurfer, webkit
from ._clock import Clock
from ._context import BrowserContext
from ._daemon import PINNED_VIBESURFER
from ._download import Download
from ._errors import (
    ASSERTION,
    CONNECTION,
    CONTEXT_DESTROYED,
    DAEMON,
    PAGE,
    STRICT_MODE,
    TIMEOUT,
    USAGE,
    Error,
    ExpectError,
    TimeoutError,
)
from ._events import ConsoleMessage, Dialog, PageError
from ._expect import APIResponseAssertions, LocatorAssertions, PageAssertions, expect, expect_poll
from ._frame import Frame
from ._handle import JSHandle
from ._hooks import FileChooser, WebSocket, WebSocketRoute, Worker
from ._input import Keyboard, Mouse
from ._locator import FrameLocator, Locator
from ._net import Request, Response, Route
from ._page import Page
from ._recording import Disposable, Screencast, Video
from ._snapshot import match_snapshot, snapshot_path
from ._storage import PersistentContext, WebStorage
from ._tracing import Tracing

sync_playwright = sync_testsurfer
"""An alias, so `from testsurfer import sync_playwright` reads as Playwright does."""

__version__ = "0.4.3"

__all__ = [
    "ASSERTION",
    "CONNECTION",
    "CONTEXT_DESTROYED",
    "DAEMON",
    "PAGE",
    "PINNED_VIBESURFER",
    "STRICT_MODE",
    "TIMEOUT",
    "USAGE",
    "APIRequest",
    "APIRequestContext",
    "APIResponse",
    "APIResponseAssertions",
    "Browser",
    "BrowserContext",
    "BrowserType",
    "Clock",
    "ConsoleMessage",
    "Dialog",
    "Disposable",
    "Download",
    "Error",
    "ExpectError",
    "FileChooser",
    "Frame",
    "FrameLocator",
    "JSHandle",
    "Keyboard",
    "Locator",
    "LocatorAssertions",
    "Mouse",
    "Page",
    "PageAssertions",
    "PageError",
    "PersistentContext",
    "Request",
    "Response",
    "Route",
    "Screencast",
    "TimeoutError",
    "Tracing",
    "Video",
    "WebSocket",
    "WebSocketRoute",
    "WebStorage",
    "Worker",
    "expect",
    "expect_poll",
    "js",
    "match_snapshot",
    "request",
    "snapshot_path",
    "sync_playwright",
    "sync_testsurfer",
    "webkit",
]
