# testsurfer for Python

## How it runs

Tests drive a [vibesurfer](https://github.com/frane/vibesurfer) daemon. The package uses the `vs` binary that `TESTSURFER_VS` names, else `vs` on the PATH, else the release it pins (`testsurfer.PINNED_VIBESURFER`), which it fetches on first use into `~/.vibesurfer/bin/<version>` and checks against the release's checksums. `vs status` starts the daemon when none runs. Locators resolve, wait and assert inside the daemon, in the same code testsurfer for Node and Rust use. That is why they behave alike.

The package needs Python 3.9 or newer and nothing outside the standard library. Its pytest plugin needs pytest.

## With pytest

Installing the package registers a pytest plugin with the fixtures pytest-playwright has:

| Fixture | Scope | What it is |
| --- | --- | --- |
| `browser` | session | one vibesurfer session for the run |
| `context` | test | a fresh context: its own cookies and storage |
| `page` | test | a page in that context |
| `new_context` | test | a factory for more contexts, each closed after the test |
| `base_url` | session | the origin relative URLs resolve against (`--base-url`) |
| `browser_type_launch_args`, `browser_context_args` | session | the options the above are made with |

```python
import re
from testsurfer import expect

def test_search(page):
    page.goto("/search")
    page.get_by_label("Query").fill("lab")
    page.get_by_label("Query").press("Enter")
    expect(page.get_by_role("listitem")).to_have_text(["result for lab"])
    expect(page).to_have_url(re.compile(r"q=lab"))

def test_german(new_context):
    page = new_context(locale="de-DE").new_page()
    page.goto("/")
    assert page.evaluate("(1234.5).toLocaleString()") == "1.234,5"
```

Override `base_url` in a `conftest.py` to point the tests at a server the run starts.

## Without pytest

```python
from testsurfer import expect, sync_testsurfer

with sync_testsurfer() as p:
    browser = p.webkit.launch(base_url="http://localhost:3000")
    page = browser.new_page()
    page.goto("/login")
    page.get_by_role("button", name="Sign in").click()
    expect(page.get_by_role("heading", name="Dashboard")).to_be_visible()
    browser.close()
```

`Browser.launch()` does the same without the `with` block. `sync_playwright` is an alias of `sync_testsurfer`.

## The shape of the API

Names and arguments follow Playwright for Python's sync API: `page.get_by_role("button", name="Go", exact=True)`, `locator.click(button="right", modifiers=["Shift"])`, `locator.filter(has_text="Banana")`, `locator.first`, `page.url`, `request.headers`. Every call blocks. Timeouts are milliseconds. A text argument takes a string or a compiled `re` pattern; patterns run in the page as JavaScript regular expressions, with their `i`, `m` and `s` flags.

Assertions are `expect(locator)`, `expect(page)` and `expect(api_response)`. Each `to_*` matcher has a `not_to_*` twin and takes `timeout=`; `expect(x, "message")` prints the message above a failure, and `expect.set_options(timeout=...)` changes the default. A failure raises `testsurfer.ExpectError`, which is an `AssertionError`, with Playwright's message. `expect_poll(fn).to_equal(value)` polls any read.

Other failures raise `testsurfer.Error` (`TimeoutError` for timeouts). Its `kind` tells them apart: `testsurfer.TIMEOUT`, `STRICT_MODE`, `ASSERTION`, `PAGE`, `CONTEXT_DESTROYED`, `DAEMON`, `CONNECTION`, `USAGE`.

`evaluate` returns plain JSON values: a Date as its ISO string, a BigInt as its digits. Arguments may hold a `datetime`, a compiled pattern, NaN and the infinities, and a `JSHandle`; `testsurfer.js` has `date`, `bigint`, `regex`, `number` and `undefined` for the rest.

Waiting for an event is a `with` block, so the wait is in place before the action that causes it:

```python
with page.expect_popup() as info:
    page.get_by_role("button", name="Open").click()
popup = info.value
```

`expect_event`, `expect_download`, `expect_request`, `expect_response`, `expect_console_message`, `expect_websocket`, `expect_worker`, `expect_file_chooser` and `context.expect_page` work the same way. `page.on(event, handler)` takes the event names Playwright uses. Route, dialog, binding and socket handlers run on threads of their own, so they may call back into the page.

## Options

`launch()` takes `base_url`, `action_timeout` (10000), `expect_timeout` (5000), `navigation_timeout` (30000), `input_mode` (`robotic`, `careful` or `human`), `test_id_attribute`, `viewport` (1280x720) and `device_scale_factor`. Playwright's `headless` and similar launch options are accepted and change nothing: the web view is always headless.

`new_context()` takes Playwright's context options: `base_url`, `viewport`, `ignore_https_errors`, `user_agent`, `locale`, `timezone_id`, `has_touch`, `is_mobile`, `java_script_enabled`, `bypass_csp`, `geolocation`, `permissions`, `offline`, `extra_http_headers`, `http_credentials`, `color_scheme`, `reduced_motion`, `forced_colors`, `contrast`, `storage_state`, `record_video_dir`, `record_har_path` and its filters. `isolated=False` shares the engine's persistent cookie jar; `intercept=False` skips vibesurfer's proxy, which routes and events need.

## What it covers

Contexts and their options, routes (`fulfill`, `continue_`, `abort`, `fallback`, `fetch`), HAR record and replay, WebSockets and socket routes, workers, dialogs, downloads, file choosers, popups, the clock, emulation, cookies and storage state, persistent contexts, API requests, aria snapshots, `$eval`, traces, videos and screencasts. The public API covers the Rust crate's call for call.

## Screenshot assertions

`expect(locator).to_have_screenshot("name.png")` and `expect(page).to_have_screenshot("name.png", full_page=True)` compare against a baseline. `match_snapshot(data, name)` does the same for bytes. Images compare pixel by pixel (`threshold`, `max_diff_pixels`, `max_diff_pixel_ratio`); anything else compares byte for byte.

Baselines live in `tests/snapshots/<name>-<platform>.png` under the directory pytest runs in; set `TESTSURFER_SNAPSHOT_DIR` to keep them elsewhere. A missing baseline is written and the test fails, so you check it in. `TESTSURFER_UPDATE_SNAPSHOTS=1` rewrites every baseline. A failing comparison leaves `-actual.png` and `-diff.png` in `testsurfer-results`, or in `TESTSURFER_OUTPUT_DIR` if set.

## Evidence

The package runs the same [lab](../lab) as the Node package and the Rust crate: 123 small pages, each with a Playwright test, run on Playwright's WebKit and on testsurfer. The Python port serves the fixtures from its own server in the test run. To run it yourself:

```sh
cd python && uv run pytest tests/lab
```

`uv run pytest tests/unit` runs the unit tests, which need no daemon.
