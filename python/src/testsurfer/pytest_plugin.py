"""The pytest plugin: `browser`, `context`, `page`, `new_context` and
`base_url` fixtures, as pytest-playwright gives them.

    def test_sign_in(page):
        page.goto("/login")
        page.get_by_label("Email").fill("ada@example.com")
        expect(page.get_by_role("heading", name="Dashboard")).to_be_visible()

Each test gets a fresh context (its own cookies and storage) and a page
in it; the browser lasts the session. Override `browser_type_launch_args`
or `browser_context_args` to change what they are made with, and
`base_url` (or pass `--base-url`) to set the origin relative URLs
resolve against.
"""

from __future__ import annotations

from typing import Any, Callable, Dict, Generator, List, Optional

import pytest

from ._browser import Browser
from ._context import BrowserContext
from ._page import Page


def pytest_addoption(parser: Any) -> None:
    group = parser.getgroup("testsurfer", "testsurfer")
    try:
        group.addoption("--base-url", action="store", default=None, help="the origin relative URLs resolve against")
    except ValueError:
        # pytest-base-url (or pytest-playwright) already adds it.
        pass


@pytest.fixture(scope="session")
def base_url(pytestconfig: Any) -> Optional[str]:
    """The origin relative `goto` URLs resolve against (`--base-url`)."""
    return pytestconfig.getoption("--base-url", default=None)


@pytest.fixture(scope="session")
def browser_type_launch_args() -> Dict[str, Any]:
    """Options for `Browser.launch`."""
    return {}


@pytest.fixture(scope="session")
def browser_context_args(base_url: Optional[str]) -> Dict[str, Any]:
    """Options for `browser.new_context`; `base_url` is among them."""
    return {"base_url": base_url} if base_url else {}


@pytest.fixture(scope="session")
def browser(browser_type_launch_args: Dict[str, Any]) -> Generator[Browser, None, None]:
    """One browser (a vibesurfer session) for the whole test session."""
    b = Browser.launch(**browser_type_launch_args)
    yield b
    b.close()


@pytest.fixture
def context(browser: Browser, browser_context_args: Dict[str, Any]) -> Generator[BrowserContext, None, None]:
    """A fresh context per test, closed after it."""
    ctx = browser.new_context(**browser_context_args)
    yield ctx
    ctx.close()


@pytest.fixture
def page(context: BrowserContext) -> Page:
    """A page in the test's context."""
    return context.new_page()


@pytest.fixture
def new_context(browser: Browser, browser_context_args: Dict[str, Any]) -> Generator[Callable[..., BrowserContext], None, None]:
    """Make more contexts in a test: `new_context(locale="de-DE")`; the
    options add to `browser_context_args`. Each closes after the test."""
    made: List[BrowserContext] = []

    def make(**options: Any) -> BrowserContext:
        ctx = browser.new_context(**{**browser_context_args, **options})
        made.append(ctx)
        return ctx

    yield make
    for ctx in made:
        ctx.close()
