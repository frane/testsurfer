# testsurfer for Rust

## How it runs

Tests drive a [vibesurfer](https://github.com/frane/vibesurfer) daemon. The crate uses the `vs` binary that `TESTSURFER_VS` names, else `vs` on the PATH, else the release it pins, which it fetches on first use and checksum-verifies. Locators resolve, wait and assert inside the daemon, in the same code testsurfer for Node uses. That is why the two behave alike.

## What it covers

Contexts, routes, HAR, WebSockets, workers, dialogs, downloads, popups, the clock, emulation, API requests, aria snapshots, `$eval`, traces and videos.

## Screenshot assertions

`expect(&locator).to_have_screenshot("name.png", opts)` and `expect_page(&page).to_have_screenshot(...)` compare against a baseline. `match_snapshot(bytes, name, opts)` does the same for bytes. Images compare pixel by pixel (`threshold`, `max_diff_pixels`, `max_diff_pixel_ratio`); anything else compares byte for byte.

Baselines live in `tests/snapshots/<name>-<platform>.png`; set `TESTSURFER_SNAPSHOT_DIR` to keep them elsewhere. A missing baseline is written and the test fails, so you check it in. `TESTSURFER_UPDATE_SNAPSHOTS=1` rewrites every baseline. A failing comparison leaves `-actual.png` and `-diff.png` in `target/testsurfer-results`, or in `TESTSURFER_OUTPUT_DIR` if set.

## Evidence

The crate runs the same [lab](../lab) as the Node package: 123 small pages, each with a Playwright test, run on Playwright's WebKit and on testsurfer. To run it yourself:

```sh
cd rust && cargo test --test lab
```
