//! BrowserContext: a session with its own cookie and storage jar.

use std::sync::Arc;

use tokio::sync::Mutex;
use vs_protocol::Request;

use crate::browser::Browser;
use crate::error::{Error, Result};
use crate::page::Page;

/// How to open a context.
#[derive(Debug, Clone)]
pub struct ContextOptions {
    /// Its own in-memory cookie and storage jar, discarded on close
    /// (default). `false` shares the engine's persistent jar.
    pub isolated: bool,
    /// Every request goes through vibesurfer's proxy, which routes,
    /// network events and HAR need (default; isolated contexts only).
    pub intercept: bool,
    /// Accept invalid TLS certificates.
    pub ignore_https_errors: bool,
}

impl Default for ContextOptions {
    fn default() -> Self {
        Self { isolated: true, intercept: true, ignore_https_errors: false }
    }
}

pub(crate) struct ContextInner {
    pub browser: Browser,
    pub session_id: String,
    /// Opened for this context, so closing it closes the session.
    own: bool,
    pages: Mutex<Vec<Page>>,
}

/// A set of pages sharing cookies and storage. Cheap to clone.
#[derive(Clone)]
pub struct BrowserContext {
    pub(crate) inner: Arc<ContextInner>,
}

impl BrowserContext {
    pub(crate) async fn open(browser: Browser, options: ContextOptions) -> Result<Self> {
        let mut req = Request::new("vs_session_open");
        let intercept = options.intercept && options.isolated;
        if options.isolated {
            req = req.flag("isolated");
        }
        if intercept {
            // Popups then open as their own pages, reported on the event stream.
            req = req.flag("intercept").flag("popups");
            if options.ignore_https_errors {
                req = req.flag("ignore-https-errors");
            }
        }
        let resp = browser.inner.wire.call(&req).await?;
        let session_id = resp.body.first().cloned().ok_or_else(|| Error::connection("vs_session_open returned no session id"))?;
        Ok(Self { inner: Arc::new(ContextInner { browser, session_id, own: true, pages: Mutex::new(Vec::new()) }) })
    }

    /// The browser's own session as a context.
    pub(crate) fn shared(browser: Browser) -> Self {
        let session_id = browser.inner.session_id.clone();
        Self { inner: Arc::new(ContextInner { browser, session_id, own: false, pages: Mutex::new(Vec::new()) }) }
    }

    pub(crate) fn same(&self, other: &Self) -> bool {
        Arc::ptr_eq(&self.inner, &other.inner)
    }

    /// The browser this context belongs to.
    #[must_use]
    pub fn browser(&self) -> Browser {
        self.inner.browser.clone()
    }

    /// A new page; `goto` loads a URL.
    pub async fn new_page(&self) -> Result<Page> {
        let page = Page::new(self.clone());
        self.inner.pages.lock().await.push(page.clone());
        Ok(page)
    }

    /// The pages open in this context.
    pub async fn pages(&self) -> Vec<Page> {
        let mut pages = self.inner.pages.lock().await;
        let mut open = Vec::with_capacity(pages.len());
        for p in pages.iter() {
            if !p.is_closed() {
                open.push(p.clone());
            }
        }
        pages.retain(|p| !p.is_closed());
        open
    }

    /// Close every page, and the context's session with its cookies and storage.
    pub async fn close(&self) -> Result<()> {
        let pages: Vec<Page> = std::mem::take(&mut *self.inner.pages.lock().await);
        for p in pages {
            let _ = p.close().await;
        }
        if self.inner.own {
            let _ = self.inner.browser.inner.wire.call(&Request::new("vs_session_close").arg(self.inner.session_id.clone())).await;
            self.inner.browser.forget(self).await;
        }
        Ok(())
    }
}
