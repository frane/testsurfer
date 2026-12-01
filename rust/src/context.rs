//! `BrowserContext`: a session with its own cookie and storage jar.

use std::future::Future;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Arc;

use serde_json::Value;
use tokio::sync::Mutex;
use vs_protocol::Request;

use crate::browser::Browser;
use crate::emulation::{Geolocation, HttpCredentials, Media};
use crate::har::RecordHar;
use crate::recording::RecordVideo;
use crate::storage::StorageState;
use crate::error::{Error, Result};
use crate::events::{self, BoxFuture, Event, Hub};
use crate::net::{Route, UrlMatcher};
use crate::page::Page;
use crate::query::TextMatch;

/// How to open a context.
// Each bool mirrors a Playwright `browser.newContext` option of the same name.
#[allow(clippy::struct_excessive_bools)]
#[derive(Debug, Clone)]
pub struct ContextOptions {
    /// Its own in-memory cookie and storage jar, discarded on close
    /// (default). `false` shares the engine's persistent jar.
    pub isolated: bool,
    /// Every request goes through vibesurfer's proxy, which routes,
    /// network and page events need (default; isolated contexts only).
    pub intercept: bool,
    /// Accept invalid TLS certificates.
    pub ignore_https_errors: bool,
    /// `navigator.userAgent` and the User-Agent header.
    pub user_agent: Option<String>,
    /// `navigator.language`, Intl defaults and Accept-Language, e.g. `de-DE`.
    pub locale: Option<String>,
    /// Local time, an IANA zone such as `Asia/Tokyo`.
    pub timezone_id: Option<String>,
    /// Touch events and the coarse pointer media features.
    pub has_touch: bool,
    /// Lay pages out as a phone does (implies `has_touch`).
    pub is_mobile: bool,
    /// `false` runs no page script.
    pub java_script_enabled: bool,
    /// Drop the pages' Content-Security-Policy.
    pub bypass_csp: bool,
    pub geolocation: Option<Geolocation>,
    /// Granted permissions, such as `geolocation`.
    pub permissions: Vec<String>,
    pub offline: bool,
    /// Headers every request carries.
    pub extra_http_headers: Vec<(String, String)>,
    pub http_credentials: Option<HttpCredentials>,
    /// Media features every page starts with.
    pub media: Media,
    /// Cookies and localStorage to start with (`storage_state`).
    pub storage_state: Option<StorageState>,
    /// Record every page to a `WebM` in a directory.
    pub record_video: Option<RecordVideo>,
    /// Write the context's exchanges to a HAR when it closes.
    pub record_har: Option<RecordHar>,
}

impl Default for ContextOptions {
    fn default() -> Self {
        Self {
            isolated: true,
            intercept: true,
            ignore_https_errors: false,
            user_agent: None,
            locale: None,
            timezone_id: None,
            has_touch: false,
            is_mobile: false,
            java_script_enabled: true,
            bypass_csp: false,
            geolocation: None,
            permissions: Vec::new(),
            offline: false,
            extra_http_headers: Vec::new(),
            http_credentials: None,
            media: Media::default(),
            storage_state: None,
            record_video: None,
            record_har: None,
        }
    }
}

pub(crate) struct ContextInner {
    pub browser: Browser,
    pub session_id: String,
    /// Opened for this context, so closing it closes the session.
    own: bool,
    /// Events and routes work (an intercepting session with page events).
    pub(crate) events: bool,
    pages: Mutex<Vec<Page>>,
    pub(crate) hub: Hub,
    pub(crate) closed: AtomicBool,
    /// Document-start scripts every page of the context gets.
    pub(crate) init_scripts: std::sync::Mutex<Vec<String>>,
    /// Permissions granted so far (`grant_permissions` adds to them).
    pub(crate) granted: std::sync::Mutex<Vec<String>>,
    pub(crate) record_video: Option<RecordVideo>,
    /// A HAR is recording; `close` writes it.
    pub(crate) recording_har: AtomicBool,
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
            // Popups open as their own pages, and page events reach the
            // same stream as the network's.
            req = req.flag("intercept").flag("popups").flag("events");
            if options.ignore_https_errors {
                req = req.flag("ignore-https-errors");
            }
        }
        let resp = browser.inner.wire.call(&req).await?;
        let session_id = resp.body.first().cloned().ok_or_else(|| Error::connection("vs_session_open returned no session id"))?;
        let ctx = Self::make(browser, session_id, true, intercept, options.record_video.clone());
        if let Ok(mut g) = ctx.inner.granted.lock() {
            g.clone_from(&options.permissions);
        }
        if intercept {
            events::start(&ctx);
        }
        ctx.emulate(crate::emulation::initial(&options)).await?;
        if let Some(state) = &options.storage_state {
            ctx.apply_storage_state(state).await?;
        }
        if let Some(rec) = &options.record_har {
            ctx.start_har(rec).await?;
            ctx.inner.recording_har.store(true, Ordering::SeqCst);
        }
        Ok(ctx)
    }

    fn make(browser: Browser, session_id: String, own: bool, events: bool, record_video: Option<RecordVideo>) -> Self {
        Self {
            inner: Arc::new(ContextInner {
                browser,
                session_id,
                own,
                events,
                pages: Mutex::new(Vec::new()),
                hub: Hub::default(),
                closed: AtomicBool::new(false),
                init_scripts: std::sync::Mutex::new(Vec::new()),
                granted: std::sync::Mutex::new(Vec::new()),
                record_video,
                recording_har: AtomicBool::new(false),
            }),
        }
    }

    /// The browser's own session as a context.
    pub(crate) fn shared(browser: Browser) -> Self {
        let session_id = browser.inner.session_id.clone();
        Self::make(browser, session_id, false, false, None)
    }

    pub(crate) fn same(&self, other: &Self) -> bool {
        Arc::ptr_eq(&self.inner, &other.inner)
    }

    fn need_events(&self, what: &str) -> Result<()> {
        if self.inner.events {
            Ok(())
        } else {
            Err(Error::usage(format!("{what} needs an intercepting context (ContextOptions::default())")))
        }
    }

    /// Keep a page the context did not open itself (a popup).
    pub(crate) fn remember(&self, page: &Page) {
        if let Ok(mut pages) = self.inner.pages.try_lock() {
            pages.push(page.clone());
        } else {
            let ctx = self.clone();
            let page = page.clone();
            tokio::spawn(async move { ctx.inner.pages.lock().await.push(page) });
        }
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

    /// The pages open in this context, popups included.
    pub async fn pages(&self) -> Vec<Page> {
        let mut pages = self.inner.pages.lock().await;
        pages.retain(|p| !p.is_closed());
        pages.clone()
    }

    /// A script every page of the context runs at the start of each document, before the page's own.
    pub async fn add_init_script(&self, source: &str) -> Result<()> {
        if let Ok(mut s) = self.inner.init_scripts.lock() {
            s.push(source.to_string());
        }
        for p in self.pages().await {
            p.install_init_script(source).await?;
        }
        Ok(())
    }

    /// Make `name(...args)` in every page call `f` here, as Playwright's `exposeFunction`.
    pub async fn expose_function<F, Fut>(&self, name: &str, f: F) -> Result<()>
    where
        F: Fn(Vec<Value>) -> Fut + Send + Sync + 'static,
        Fut: Future<Output = Result<Value>> + Send + 'static,
    {
        self.need_events("context.exposeFunction")?;
        events::add_binding(&self.inner.hub.state, name, Arc::new(move |args| Box::pin(f(args)) as BoxFuture<Result<Value>>))?;
        let script = events::binding_script(name);
        self.add_init_script(&script).await?;
        for p in self.pages().await {
            let _: Value = p.evaluate(&format!("({script}, 0)"), Value::Null).await.unwrap_or(Value::Null);
        }
        Ok(())
    }

    /// Answer every request of the context's pages whose URL matches with `handler`.
    pub async fn route<F, Fut>(&self, url: impl Into<TextMatch>, handler: F) -> Result<()>
    where
        F: Fn(Route) -> Fut + Send + Sync + 'static,
        Fut: Future<Output = Result<()>> + Send + 'static,
    {
        self.need_events("context.route")?;
        let base = self.inner.browser.inner.options.base_url.clone();
        let matcher = UrlMatcher::new(&url.into(), |s| crate::page::resolve_against(base.as_deref(), s))?;
        events::add_route(&self.inner.hub.state, matcher, Arc::new(move |r| Box::pin(handler(r))), None);
        self.inner.hub.sync_routing(&self.inner.browser.inner.wire, &self.inner.session_id).await
    }

    /// Remove every route of the context.
    pub async fn unroute_all(&self) -> Result<()> {
        events::clear_routes(&self.inner.hub.state);
        self.inner.hub.sync_routing(&self.inner.browser.inner.wire, &self.inner.session_id).await
    }

    /// Run `f` for every event of the context's pages. Returns an id for `remove_listener`.
    pub fn on(&self, f: impl Fn(&Event) + Send + Sync + 'static) -> u64 {
        events::add_listener(&self.inner.hub.state, Arc::new(f))
    }

    pub fn remove_listener(&self, id: u64) {
        events::remove_listener(&self.inner.hub.state, id);
    }

    /// The next page opened in the context. Call before the action that opens it.
    pub fn wait_for_page(&self) -> impl Future<Output = Result<Page>> + Send + 'static {
        let rx = events::waiter(&self.inner.hub.state, |e| matches!(e, Event::Page(_)));
        let timeout = self.inner.browser.inner.options.timeouts.action;
        async move {
            match events::wait(rx, timeout, "browserContext.waitForEvent").await? {
                Event::Page(p) => Ok(p),
                _ => Err(Error::usage("unexpected event")),
            }
        }
    }

    /// Close every page, and the context's session with its cookies and storage.
    pub async fn close(&self) -> Result<()> {
        self.inner.closed.store(true, Ordering::SeqCst);
        let pages: Vec<Page> = std::mem::take(&mut *self.inner.pages.lock().await);
        for p in pages {
            let _ = p.close().await;
        }
        if self.inner.recording_har.load(Ordering::SeqCst) {
            self.stop_har().await?;
        }
        if self.inner.own {
            let _ = self.inner.browser.inner.wire.call(&Request::new("vs_session_close").arg(self.inner.session_id.clone())).await;
            self.inner.browser.forget(self).await;
        }
        Ok(())
    }
}

