# Switching a Playwright project

A suite written for `@playwright/test` runs on testsurfer without edits. This page is the whole move, then what changes and how to keep Playwright alongside.

## Requirements

- Node 22.18 or newer (it runs `.ts` test files directly).
- macOS or Windows: nothing else. The OS web view is already there.
- Linux: WebKitGTK 6 and Xvfb, `sudo apt-get install libwebkitgtk-6.0-4 libgtk-4-1 xvfb` on Debian and Ubuntu. vibesurfer starts its own display, so no `DISPLAY` setup.

## Three steps

1. Install it next to, or instead of, Playwright:

   ```sh
   npm install -D testsurfer
   ```

2. Run the suite:

   ```sh
   npx testsurfer test
   ```

   It reads `playwright.config.*` (`testDir`, `baseURL`, `webServer`, `globalSetup`, projects, timeouts) and resolves `@playwright/test` imports to testsurfer. The first run downloads the vibesurfer daemon (4 to 6 MB) and verifies its checksum.

3. In CI, replace `npx playwright install` with the action:

   ```yaml
   - uses: frane/testsurfer@v0
   - run: npx testsurfer test
   ```

   On Linux it installs WebKitGTK and Xvfb; on macOS and Windows it only starts the daemon. See [Running tests](running.md#ci).

The flags you use with Playwright carry over: paths, `--grep`, `--project`, `--workers`, `--update-snapshots`. `--reporter` takes a node:test reporter (`spec`, `tap`, `dot`, `junit`, `lcov`) rather than Playwright's.

## What changes

- **One engine.** Every project runs in the OS web view: WKWebView on macOS, WebKitGTK on Linux, WebView2 on Windows. A project set to `chromium` or `firefox` runs on that engine too. Keep Playwright for real Chromium or Firefox coverage.
- **Chromium-only APIs throw**, as on Playwright's WebKit: `page.pdf`, `page.coverage`, CDP sessions.
- **Screenshot baselines are new.** `toHaveScreenshot` keeps its own baselines, as Playwright keeps one per browser. Run `npx testsurfer test --update-snapshots` once and commit them.
- **The runner is node:test.** Test files run in parallel processes, reports use node:test reporters, and Playwright's HTML report is not produced. Traces still open in Playwright's trace viewer.

Everything else (locators, auto-waiting, web-first assertions, fixtures, routes, HAR, the clock, frames, popups, downloads, storage state) behaves as in Playwright. [Compatibility](compatibility.md) lists what runs and the evidence.

## Keeping both

testsurfer does not touch Playwright. With both installed, `npx playwright test` still runs Playwright's browsers and `npx testsurfer test` runs the OS web view, from the same files and config. A common split: testsurfer on every push, Playwright's Chromium and Firefox nightly.

## When a test fails here but not on Playwright

- Run it on Playwright's WebKit. If it fails there too, it is a WebKit difference, not testsurfer.
- The daemon logs to `~/.vibesurfer/daemon.log`.
- `TESTSURFER_VS` points testsurfer at a specific `vs` binary, for example a newer vibesurfer release.
- Open an issue with the test and the log: https://github.com/frane/testsurfer/issues
