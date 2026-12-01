//! Browser: a vibesurfer session and the options its pages get.

use std::sync::Arc;
use std::time::Duration;

use tokio::sync::Mutex;
use vs_protocol::Request;

use crate::context::{BrowserContext, ContextOptions};
use crate::error::{Error, Result};
use crate::page::{InputMode, Page};
use crate::wire::Wire;

/// Default waits, as Playwright's test runner sets them.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Timeouts {
    /// Actions (click, fill, ...) wait this long for their element.
    pub action: Duration,
    /// Web-first assertions poll this long.
    pub expect: Duration,
    /// Navigations wait this long.
    pub navigation: Duration,
}

impl Default for Timeouts {
    fn default() -> Self {
        Self { action: Duration::from_secs(10), expect: Duration::from_secs(5), navigation: Duration::from_secs(30) }
    }
}

/// How to launch: the options every page of the browser starts with.
#[derive(Debug, Clone)]
pub struct LaunchOptions {
    pub timeouts: Timeouts,
    /// Cursor and keyboard cadence. Robotic (instant) suits tests;
    /// human makes a humanized path for flows behind bot detection.
    pub input_mode: InputMode,
    /// Relative `goto` URLs resolve against this, e.g. `http://localhost:3000`.
    pub base_url: Option<String>,
    /// The attribute `get_by_test_id` matches. Default `data-testid`.
    pub test_id_attribute: Option<String>,
    /// Page size in CSS pixels; `None` keeps the engine's own. Default 1280x720.
    pub viewport: Option<(u32, u32)>,
    /// Device pixel ratio for screenshots. Default 1.
    pub device_scale_factor: f64,
}

impl Default for LaunchOptions {
    fn default() -> Self {
        Self {
            timeouts: Timeouts::default(),
            input_mode: InputMode::Robotic,
            base_url: None,
            test_id_attribute: None,
            viewport: Some((1280, 720)),
            device_scale_factor: 1.0,
        }
    }
}

pub(crate) struct BrowserInner {
    pub wire: Wire,
    pub session_id: String,
    pub options: LaunchOptions,
    pub version: String,
    contexts: Mutex<Vec<BrowserContext>>,
    default_context: Mutex<Option<BrowserContext>>,
    closed: std::sync::atomic::AtomicBool,
}

/// A connection to the vibesurfer daemon with a session of its own.
/// Cheap to clone; every clone is the same browser.
#[derive(Clone)]
pub struct Browser {
    pub(crate) inner: Arc<BrowserInner>,
}

impl Browser {
    /// Connect to the daemon (fetching and starting it if needed) and open a session.
    pub async fn launch(options: LaunchOptions) -> Result<Self> {
        let address = crate::daemon::address().await?;
        Self::connect(&address, options).await
    }

    /// Connect to a daemon at `address` (its socket path, or pipe on Windows).
    pub async fn connect(address: &str, options: LaunchOptions) -> Result<Self> {
        let wire = Wire::new(address.to_string());
        let status = wire.call(&Request::new("vs_status")).await?;
        let (version, flags) = daemon_line(&status.body);
        if !flags.iter().any(|f| f == "locate") {
            return Err(Error::connection(format!(
                "vibesurfer {version} is too old for testsurfer: it needs {} or newer (the `locate` capability)",
                crate::daemon::PINNED_VIBESURFER
            )));
        }
        let open = wire.call(&Request::new("vs_session_open")).await?;
        let session_id = open.body.first().cloned().ok_or_else(|| Error::connection("vs_session_open returned no session id"))?;
        Ok(Self {
            inner: Arc::new(BrowserInner {
                wire,
                session_id,
                options,
                version,
                contexts: Mutex::new(Vec::new()),
                default_context: Mutex::new(None),
                closed: std::sync::atomic::AtomicBool::new(false),
            }),
        })
    }

    /// The vibesurfer daemon's version.
    #[must_use]
    pub fn version(&self) -> &str {
        &self.inner.version
    }

    /// A new context: its own session, with its own cookie and storage
    /// jar, discarded on close, as a Playwright context is.
    pub async fn new_context(&self, options: ContextOptions) -> Result<BrowserContext> {
        let ctx = BrowserContext::open(self.clone(), options).await?;
        self.inner.contexts.lock().await.push(ctx.clone());
        Ok(ctx)
    }

    /// The context `new_page` opens pages in: the browser's own session.
    pub async fn default_context(&self) -> BrowserContext {
        let mut slot = self.inner.default_context.lock().await;
        slot.get_or_insert_with(|| BrowserContext::shared(self.clone())).clone()
    }

    /// A new page in a new context of its own, as Playwright's
    /// `browser.newPage`. `goto` loads a URL.
    pub async fn new_page(&self) -> Result<Page> {
        self.new_context(ContextOptions::default()).await?.new_page().await
    }

    /// Whether the browser is open (`close` not called yet).
    #[must_use]
    pub fn is_connected(&self) -> bool {
        !self.inner.closed.load(std::sync::atomic::Ordering::SeqCst)
    }

    /// The contexts this browser opened, the default one first.
    pub async fn contexts(&self) -> Vec<BrowserContext> {
        let mut out: Vec<BrowserContext> = self.inner.default_context.lock().await.iter().cloned().collect();
        out.extend(self.inner.contexts.lock().await.iter().cloned());
        out
    }

    /// Close every context and the session.
    pub async fn close(&self) -> Result<()> {
        self.inner.closed.store(true, std::sync::atomic::Ordering::SeqCst);
        let contexts: Vec<BrowserContext> = std::mem::take(&mut *self.inner.contexts.lock().await);
        for ctx in contexts {
            let _ = ctx.close().await;
        }
        if let Some(ctx) = self.inner.default_context.lock().await.take() {
            let _ = ctx.close().await;
        }
        let _ = self.inner.wire.call(&Request::new("vs_session_close").arg(self.inner.session_id.clone())).await;
        Ok(())
    }

    pub(crate) async fn forget(&self, ctx: &BrowserContext) {
        self.inner.contexts.lock().await.retain(|c| !c.same(ctx));
    }
}

/// The version and capability flags from `vs_status`'s `daemon` line.
fn daemon_line(body: &[String]) -> (String, Vec<String>) {
    let mut version = String::new();
    let mut flags = Vec::new();
    if let Some(line) = body.iter().find(|l| l.starts_with("daemon")) {
        for field in line.split('\t').skip(1) {
            match field.split_once('=') {
                Some(("version", v)) => version = v.to_string(),
                Some(("flags", v)) => flags = v.split(',').map(|f| f.trim().to_string()).collect(),
                _ => {}
            }
        }
    }
    (version, flags)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_daemon_line_names_version_and_flags() {
        let body = vec!["daemon\tversion=0.3.0\tproto=1\tflags=actDeltas,locate".to_string()];
        assert_eq!(daemon_line(&body), ("0.3.0".into(), vec!["actDeltas".into(), "locate".into()]));
    }
}
