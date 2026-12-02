# testsurfer for Rust

End-to-end tests for the web with Playwright's locators, actions and web-first assertions, on the web view your OS already ships: WKWebView on macOS, WebKitGTK on Linux, WebView2 on Windows. There is no browser download.

```toml
[dev-dependencies]
testsurfer = "0.4"
tokio = { version = "1", features = ["macros", "rt-multi-thread"] }
```

```rust
use testsurfer::{expect, Browser, ByRole};

#[tokio::test]
async fn sign_in() -> testsurfer::Result<()> {
    let browser = Browser::launch(Default::default()).await?;
    let page = browser.new_page().await?;
    page.goto("https://example.com/login").await?;
    page.get_by_label("Email").fill("ada@example.com").await?;
    page.get_by_role("button", ByRole::default().name("Sign in")).click().await?;
    expect(&page.get_by_role("heading", ByRole::default().name("Dashboard"))).to_be_visible().await?;
    browser.close().await
}
```

Tests drive a [vibesurfer](https://github.com/frane/vibesurfer) daemon: the `vs` binary that `TESTSURFER_VS` names, else `vs` on the PATH, else the release the crate pins, fetched on first use with its checksum verified.

Locators resolve, wait and assert in that daemon, the same code testsurfer for Node uses, so a test behaves here as it does there and as in Playwright. Contexts, routes, HAR, WebSockets, workers, dialogs, downloads, popups, the clock, emulation, API requests, aria snapshots, screenshot assertions (`to_have_screenshot`, `match_snapshot`; baselines in `tests/snapshots/`), traces and videos are covered; the API reference is on [docs.rs](https://docs.rs/testsurfer).

The crate is tested against a lab of 123 small pages, each with a Playwright test, which runs on Playwright's WebKit and on this crate: [lab/](../lab). Run it with `cargo test --test lab`.

Apache-2.0.
