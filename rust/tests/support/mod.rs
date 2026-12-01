//! Shared setup for the lab cases: the fixture server, and a fresh
//! context and page per test, as Playwright's test runner gives each.

#![allow(dead_code)]

pub mod server;

use testsurfer::{Browser, BrowserContext, ContextOptions, LaunchOptions, Page};

/// One test's browser, context and page.
pub struct Lab {
    pub browser: Browser,
    pub context: BrowserContext,
    pub page: Page,
}

impl Lab {
    /// Close the context and the browser's session.
    pub async fn close(self) {
        let _ = self.context.close().await;
        let _ = self.browser.close().await;
    }
}

/// A browser with the fixture server as base URL, an isolated context, and a page in it.
pub async fn lab() -> Lab {
    lab_with(ContextOptions::default()).await
}

/// `lab()` with context options, as Playwright's `test.use`.
pub async fn lab_with(options: ContextOptions) -> Lab {
    let browser = Browser::launch(LaunchOptions { base_url: Some(server::origin().to_string()), ..LaunchOptions::default() })
        .await
        .expect("launch: is the vibesurfer daemon reachable (TESTSURFER_VS)?");
    let context = browser.new_context(options).await.expect("new context");
    let page = context.new_page().await.expect("new page");
    Lab { browser, context, page }
}

/// A file in a fresh temporary directory.
pub fn temp_file(name: &str, contents: &[u8]) -> std::path::PathBuf {
    let dir = std::env::temp_dir().join(format!("lab-{}-{}", std::process::id(), name.replace('.', "-")));
    std::fs::create_dir_all(&dir).expect("temp dir");
    let path = dir.join(name);
    std::fs::write(&path, contents).expect("temp file");
    path
}
