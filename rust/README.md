# testsurfer for Rust

**Playwright-style end-to-end tests in Rust, with no browser to download.**

Your tests drive the web view the OS already ships (Safari's engine on macOS, WebKitGTK on Linux, WebView2 on Windows) with real native input.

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

Locators wait and assertions retry, as in Playwright. A test behaves the same here as in testsurfer for Node.

[How it works and what it covers](https://github.com/frane/testsurfer/blob/main/docs/rust.md) · [API on docs.rs](https://docs.rs/testsurfer) · Apache-2.0
