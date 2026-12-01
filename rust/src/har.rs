//! HAR files: recorded and replayed by the daemon's proxy (`vs_net_har`).

use std::path::{Path, PathBuf};

use vs_protocol::Request;

use crate::context::BrowserContext;
use crate::error::Result;
use crate::page::Page;

/// `record_har`: write the context's exchanges to a HAR when it closes.
#[derive(Debug, Clone)]
pub struct RecordHar {
    /// A `.har` file, or a `.zip` that keeps the bodies beside it.
    pub path: PathBuf,
    /// Only URLs matching this glob.
    pub url_filter: Option<String>,
    /// `embed`, `attach` or `omit` the bodies.
    pub content: Option<String>,
}

/// What `route_from_har` does with a request the HAR has no entry for.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub enum HarNotFound {
    #[default]
    Abort,
    Fallback,
}

impl BrowserContext {
    async fn har(&self, req: Request) -> Result<()> {
        self.inner.browser.inner.wire.call(&req.flag_value("session", self.inner.session_id.clone())).await.map(|_| ())
    }

    pub(crate) async fn start_har(&self, rec: &RecordHar) -> Result<()> {
        let mut req = Request::new("vs_net_har").arg("record").arg(rec.path.to_string_lossy().into_owned());
        if let Some(f) = &rec.url_filter {
            req = req.flag_value("url-filter", f.clone());
        }
        if let Some(c) = &rec.content {
            req = req.flag_value("content", c.clone());
        }
        self.har(req).await
    }

    /// Write the HAR the context is recording (closing it does too).
    pub(crate) async fn stop_har(&self) -> Result<()> {
        self.har(Request::new("vs_net_har").arg("stop")).await
    }

    /// Answer the context's requests from a HAR file, before any route.
    pub async fn route_from_har(&self, path: impl AsRef<Path>, url: Option<&str>, not_found: HarNotFound) -> Result<()> {
        let mut req = Request::new("vs_net_har").arg("replay").arg(path.as_ref().to_string_lossy().into_owned());
        if let Some(u) = url {
            req = req.flag_value("url", u);
        }
        if not_found == HarNotFound::Fallback {
            req = req.flag_value("not-found", "fallback");
        }
        self.har(req).await
    }
}

impl Page {
    /// Answer requests from a HAR file, before any route. The daemon
    /// replays per session, so the page's context answers from it too.
    pub async fn route_from_har(&self, path: impl AsRef<Path>, url: Option<&str>, not_found: HarNotFound) -> Result<()> {
        self.inner.context.route_from_har(path, url, not_found).await
    }
}
