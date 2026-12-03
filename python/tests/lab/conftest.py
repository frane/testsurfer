"""Shared setup for the lab cases: the fixture server as the base URL.
The plugin's fixtures give each test a fresh context and page, as
Playwright's test runner does. Run with a vibesurfer that has the
`locate` capability: `TESTSURFER_VS=/path/to/vs uv run pytest tests/lab`."""

from __future__ import annotations

import pytest

from lab_server import origin


@pytest.fixture(scope="session")
def base_url() -> str:
    return origin()
