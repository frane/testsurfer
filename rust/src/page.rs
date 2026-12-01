//! Page: one web view in a context.

use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex as StdMutex, Weak};
use std::time::Duration;

use serde::de::DeserializeOwned;
use serde::Serialize;
use serde_json::Value;
use tokio::sync::Mutex;
use vs_protocol::Request;

use crate::browser::Timeouts;
use crate::context::BrowserContext;
use crate::error::{Error, ErrorKind, Result};
use crate::locator::Locator;
use crate::net::Response;
use crate::query::{ByRole, Chain, Query, Step, TextMatch};
use crate::serialize::{encode, js_string};
use crate::wire::Wire;

/// How long `goto` waits for the stream reader to hand over the document's response.
const NAV_RESPONSE_GRACE: std::time::Duration = std::time::Duration::from_secs(1);

/// Cursor and keyboard cadence for trusted input.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum InputMode {
    /// Instant: right for tests.
    #[default]
    Robotic,
    /// A single move, no path.
    Careful,
    /// A humanized path and timing, for flows that score input behavior.
    Human,
}

impl InputMode {
    pub(crate) fn as_str(self) -> &'static str {
        match self {
            Self::Robotic => "robotic",
            Self::Careful => "careful",
            Self::Human => "human",
        }
    }
}

pub(crate) struct PageInner {
    pub wire: Wire,
    pub session_id: String,
    pub context: BrowserContext,
    pub timeouts: StdMutex<Timeouts>,
    pub input_mode: InputMode,
    pub base_url: Option<String>,
    pub test_id_attribute: StdMutex<String>,
    viewport: StdMutex<Option<(u32, u32)>>,
    dpr: f64,
    /// The web view, once opened (`goto`, or first use).
    page_id: Mutex<Option<String>>,
    /// The last state token the daemon handed out for this page.
    pub token: StdMutex<String>,
    /// location.href as of the last call into the page.
    last_href: StdMutex<String>,
    closed: AtomicBool,
    /// The mouse's position and pressed button (`page.mouse()`).
    pub(crate) pointer: StdMutex<crate::input::PointerState>,
    /// This page, for registering it with the context's event hub.
    me: Weak<PageInner>,
    /// Listeners, waiters, logs, routes and bindings (see `events`).
    pub(crate) events: StdMutex<crate::events::EventState>,
    /// The page that opened this one (a popup).
    pub(crate) opener: StdMutex<Option<Weak<PageInner>>>,
    /// Document-start scripts of this page (the context's come first).
    pub(crate) init_scripts: StdMutex<Vec<String>>,
    /// Sockets, socket routes and workers (see `hooks`).
    pub(crate) hooks: StdMutex<crate::hooks::HookState>,
    /// Its video, when the context records them.
    pub(crate) recorder: StdMutex<crate::recording::Recorder>,
}

/// One page (a web view). Cheap to clone; every clone is the same page.
#[derive(Clone)]
pub struct Page {
    pub(crate) inner: Arc<PageInner>,
}

impl std::fmt::Debug for Page {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "Page({})", self.url())
    }
}

impl PageInner {
    pub(crate) fn note_location(&self, href: &str) {
        if let Ok(mut h) = self.last_href.lock() {
            *h = href.to_string();
        }
    }

    pub(crate) fn timeouts(&self) -> Timeouts {
        self.timeouts.lock().map(|t| *t).unwrap_or_default()
    }

    /// The page id, opening a blank web view if the page has none yet.
    pub(crate) async fn ensure_open(&self) -> Result<String> {
        let mut slot = self.page_id.lock().await;
        if let Some(id) = slot.as_ref() {
            return Ok(id.clone());
        }
        if self.closed.load(Ordering::SeqCst) {
            return Err(Error::usage("Target page, context or browser has been closed"));
        }
        let id = self.open_view("about:blank").await?;
        *slot = Some(id.clone());
        Ok(id)
    }

    /// The context's init scripts, then this page's.
    fn all_init_scripts(&self) -> Vec<String> {
        let mut out = self.context.inner.init_scripts.lock().map(|s| s.clone()).unwrap_or_default();
        out.extend(self.init_scripts.lock().map(|s| s.clone()).unwrap_or_default());
        out
    }

    /// Open a web view at `url`, sized to the page's viewport. Init
    /// scripts must be in place before the first document, so a page
    /// with any opens blank, installs them, then loads.
    async fn open_view(&self, url: &str) -> Result<String> {
        let scripts = self.all_init_scripts();
        let first = if scripts.is_empty() { url } else { "about:blank" };
        let resp = self.wire.call(&Request::new("vs_open").arg(first).flag_value("session", self.session_id.clone())).await?;
        let id = resp.body.first().cloned().ok_or_else(|| Error::new(ErrorKind::Daemon, format!("vs_open returned no page id for {url}")))?;
        self.set_token(&resp.token);
        self.register(&id);
        self.apply_viewport(&id).await?;
        if let Some(rv) = self.context.inner.record_video.clone() {
            self.begin_video(&id, &rv).await?;
        }
        for s in &scripts {
            self.wire.call(&Request::new("vs_init_script").arg(id.clone()).arg(s.clone()).flag_value("session", self.session_id.clone())).await?;
        }
        if first != url {
            let nav = self.wire.call(&Request::new("vs_goto").arg(id.clone()).arg(url).flag_value("session", self.session_id.clone())).await?;
            self.set_token(&nav.token);
        }
        self.note_location(url);
        Ok(id)
    }

    /// Let the context's event hub route this page's events here.
    fn register(&self, page_id: &str) {
        if let Some(me) = self.me.upgrade() {
            self.context.inner.hub.register(page_id, &me);
        }
    }

    async fn apply_viewport(&self, page_id: &str) -> Result<()> {
        let size = self.viewport.lock().ok().and_then(|v| *v);
        if let Some((w, h)) = size {
            let req = Request::new("vs_viewport")
                .arg(page_id)
                .arg(format!("{w}x{h}"))
                .flag_value("session", self.session_id.clone())
                .flag_value("dpr", self.dpr.to_string());
            self.wire.call(&req).await?;
        }
        Ok(())
    }

    pub(crate) fn set_token(&self, token: &str) {
        if let Ok(mut t) = self.token.lock() {
            *t = token.to_string();
        }
    }

    pub(crate) async fn page_id(&self) -> Option<String> {
        self.page_id.lock().await.clone()
    }
}

impl Page {
    pub(crate) fn new(context: BrowserContext) -> Self {
        Self::make(context, None, "about:blank")
    }

    /// A page the daemon opened on its own (a popup), already at `url`.
    pub(crate) fn adopt(context: BrowserContext, page_id: &str, url: &str) -> Self {
        let page = Self::make(context, Some(page_id.to_string()), url);
        page.inner.register(page_id);
        page
    }

    fn make(context: BrowserContext, page_id: Option<String>, url: &str) -> Self {
        let browser = context.inner.browser.inner.clone();
        let o = &browser.options;
        Self {
            inner: Arc::new_cyclic(|me| PageInner {
                wire: browser.wire.clone(),
                session_id: context.inner.session_id.clone(),
                timeouts: StdMutex::new(o.timeouts),
                input_mode: o.input_mode,
                base_url: o.base_url.clone(),
                test_id_attribute: StdMutex::new(o.test_id_attribute.clone().unwrap_or_else(|| "data-testid".into())),
                viewport: StdMutex::new(o.viewport),
                dpr: o.device_scale_factor,
                context,
                page_id: Mutex::new(page_id),
                token: StdMutex::new(String::new()),
                last_href: StdMutex::new(url.to_string()),
                closed: AtomicBool::new(false),
                pointer: StdMutex::new(crate::input::PointerState::default()),
                me: me.clone(),
                events: StdMutex::new(crate::events::EventState::default()),
                opener: StdMutex::new(None),
                init_scripts: StdMutex::new(Vec::new()),
                hooks: StdMutex::new(crate::hooks::HookState::default()),
                recorder: StdMutex::new(crate::recording::Recorder::default()),
            }),
        }
    }

    /// The page closed itself (`window.close()`).
    pub(crate) fn mark_closed(&self) {
        self.inner.closed.store(true, Ordering::SeqCst);
    }

    /// Whether `e` came from a popup closing itself under the call: the
    /// daemon no longer knows the page, and its close event arrives
    /// within a second.
    pub(crate) async fn closed_by_itself(&self, e: &Error) -> bool {
        if e.daemon_code() != Some("NOT_FOUND") || !e.message.contains("page=") || self.opener().is_none() {
            return false;
        }
        let deadline = tokio::time::Instant::now() + std::time::Duration::from_secs(1);
        while !self.is_closed() && tokio::time::Instant::now() < deadline {
            tokio::time::sleep(std::time::Duration::from_millis(20)).await;
        }
        self.is_closed()
    }

    /// Install `source` as a document-start script, if the page has a web view.
    pub(crate) async fn install_init_script(&self, source: &str) -> Result<()> {
        if let Some(id) = self.inner.page_id().await {
            let req = Request::new("vs_init_script").arg(id).arg(source).flag_value("session", self.inner.session_id.clone());
            self.inner.wire.call(&req).await?;
        }
        Ok(())
    }

    /// A script the page runs at the start of each later document, before its own scripts.
    pub async fn add_init_script(&self, source: &str) -> Result<()> {
        if let Ok(mut s) = self.inner.init_scripts.lock() {
            s.push(source.to_string());
        }
        self.install_init_script(source).await
    }

    /// The page that opened this one, for a popup.
    #[must_use]
    pub fn opener(&self) -> Option<Page> {
        self.inner.opener.lock().ok()?.as_ref()?.upgrade().map(|inner| Page { inner })
    }

    /// Whether two handles are the same page.
    #[must_use]
    pub fn same(&self, other: &Page) -> bool {
        Arc::ptr_eq(&self.inner, &other.inner)
    }

    /// The context this page belongs to.
    #[must_use]
    pub fn context(&self) -> BrowserContext {
        self.inner.context.clone()
    }

    /// `url` against the base URL, when there is one and it is relative.
    pub(crate) fn resolve_url(&self, url: &str) -> String {
        resolve_against(self.inner.base_url.as_deref(), url)
    }

    /// Navigate to `url` (relative to the base URL when one is set) and
    /// wait for it to load. Returns the main document's response, after
    /// redirects, in a context with events; `None` otherwise.
    pub async fn goto(&self, url: &str) -> Result<Option<Response>> {
        let url = self.resolve_url(url);
        let events = self.inner.context.inner.events;
        let mut slot = self.inner.page_id.lock().await;
        if self.inner.closed.load(Ordering::SeqCst) {
            return Err(Error::usage("page.goto: Target page, context or browser has been closed"));
        }
        // With events, the page joins the hub before its document's
        // request, so open blank first.
        let hub = &self.inner.context.inner.hub;
        if slot.is_none() && events {
            *slot = Some(self.inner.open_view("about:blank").await?);
            // Routes and extra headers set before the page existed hold requests now.
            hub.sync_routing(&self.inner.wire, &self.inner.session_id).await?;
        }
        let id = match slot.as_ref() {
            Some(id) => {
                if let Ok(mut n) = hub.last_nav.lock() {
                    n.remove(id);
                }
                let req = Request::new("vs_goto").arg(id.clone()).arg(url.clone()).flag_value("session", self.inner.session_id.clone());
                let resp = self.inner.wire.call(&req).await.map_err(|e| navigation_error(&url, e))?;
                self.inner.set_token(&resp.token);
                self.inner.note_location(&url);
                id.clone()
            }
            None => {
                let id = self.inner.open_view(&url).await.map_err(|e| navigation_error(&url, e))?;
                *slot = Some(id.clone());
                id
            }
        };
        drop(slot);
        // The engine reports the URL as loaded, which a redirect changes.
        if let Ok(Value::String(href)) = self.inner.engine_call("location.href", None).await {
            self.inner.note_location(&href);
        }
        if !events || url.starts_with("about:") || url.starts_with("data:") {
            return Ok(None);
        }
        // The response line is on the stream before the load ends; the
        // reader may not have handed it over yet.
        let deadline = tokio::time::Instant::now() + NAV_RESPONSE_GRACE;
        loop {
            if let Some(r) = hub.last_nav.lock().ok().and_then(|n| n.get(&id).cloned()) {
                return Ok(Some(r));
            }
            if tokio::time::Instant::now() >= deadline {
                return Ok(None);
            }
            tokio::time::sleep(std::time::Duration::from_millis(5)).await;
        }
    }

    /// Headers every later request of the page carries.
    pub async fn set_extra_http_headers(&self, headers: &[(&str, &str)]) -> Result<()> {
        if let Ok(mut s) = self.inner.events.lock() {
            s.extra_headers = headers.iter().map(|(k, v)| (k.to_ascii_lowercase(), (*v).to_string())).collect();
        }
        let ctx = &self.inner.context.inner;
        ctx.hub.sync_routing(&ctx.browser.inner.wire, &ctx.session_id).await
    }

    /// The page's URL as of the last call into it (actions, reads and
    /// navigations all refresh it), as Playwright's `page.url()`.
    #[must_use]
    pub fn url(&self) -> String {
        let href = self.inner.last_href.lock().map(|h| h.clone()).unwrap_or_default();
        // WebKit percent-encodes data: URLs; show them as written.
        if href.starts_with("data:") {
            return percent_decode(&href);
        }
        href
    }

    /// The document's title.
    pub async fn title(&self) -> Result<String> {
        self.evaluate("document.title", Value::Null).await
    }

    /// The document's HTML, doctype included.
    pub async fn content(&self) -> Result<String> {
        self.evaluate(
            "(() => { const d = document.doctype; return (d ? '<!DOCTYPE ' + d.name + '>' : '') + document.documentElement.outerHTML; })()",
            Value::Null,
        )
        .await
    }

    /// Replace the document with `html`; its scripts run. On an http(s)
    /// page the document is rewritten in place, keeping its origin;
    /// otherwise the page loads the HTML as a data: URL.
    pub async fn set_content(&self, html: &str) -> Result<()> {
        let here = if self.inner.page_id().await.is_some() { self.url() } else { String::new() };
        if here.starts_with("http:") || here.starts_with("https:") {
            let script = format!("(document.open(), document.write({}), document.close(), 'ok')", js_string(html));
            let _: Value = self.evaluate(&script, Value::Null).await?;
            self.wait_for_function("document.readyState === 'complete'", self.inner.timeouts().navigation).await?;
            return Ok(());
        }
        self.goto(&format!("data:text/html;charset=utf-8,{}", percent_encode(html))).await.map(|_| ())
    }

    /// Run `expression` in the page: an expression, or a function source
    /// called with `arg`. Promises are awaited. The result comes back as
    /// `T` (see `serialize` for what JSON cannot hold).
    pub async fn evaluate<T: DeserializeOwned>(&self, expression: &str, arg: impl Serialize) -> Result<T> {
        let arg = serde_json::to_value(arg).map_err(|e| Error::usage(format!("page.evaluate: argument is not serializable: {e}")))?;
        let body = format!(
            "(function(){{var v=({expression});return typeof v==='function'?v(E.des({})):v;}})()",
            encode(&arg)
        );
        let v = self.inner.engine_call(&body, None).await?;
        serde_json::from_value(v).map_err(|e| Error::usage(format!("page.evaluate: the result does not fit the type asked for: {e}")))
    }

    /// Poll `expression` until it is truthy.
    pub async fn wait_for_function(&self, expression: &str, timeout: Duration) -> Result<()> {
        let deadline = tokio::time::Instant::now() + timeout;
        loop {
            let v: Value = self.evaluate(expression, Value::Null).await?;
            if truthy(&v) {
                return Ok(());
            }
            if tokio::time::Instant::now() >= deadline {
                return Err(Error::timeout(format!("page.waitForFunction: Timeout {}ms exceeded.", timeout.as_millis())));
            }
            tokio::time::sleep(Duration::from_millis(16)).await;
        }
    }

    /// Wait for `duration`. Prefer a web-first assertion: it waits only as long as it must.
    pub async fn wait_for_timeout(&self, duration: Duration) {
        tokio::time::sleep(duration).await;
    }

    /// Resize the page.
    pub async fn set_viewport_size(&self, width: u32, height: u32) -> Result<()> {
        if let Ok(mut v) = self.inner.viewport.lock() {
            *v = Some((width, height));
        }
        if let Some(id) = self.inner.page_id().await {
            self.inner.apply_viewport(&id).await?;
        }
        Ok(())
    }

    /// The page size in CSS pixels, when one is set.
    #[must_use]
    pub fn viewport_size(&self) -> Option<(u32, u32)> {
        self.inner.viewport.lock().ok().and_then(|v| *v)
    }

    /// Change the default timeouts for this page.
    pub fn set_default_timeout(&self, action: Duration) {
        if let Ok(mut t) = self.inner.timeouts.lock() {
            t.action = action;
        }
    }

    pub fn set_default_navigation_timeout(&self, navigation: Duration) {
        if let Ok(mut t) = self.inner.timeouts.lock() {
            t.navigation = navigation;
        }
    }

    /// A PNG of the viewport (or the whole page with `full_page`), at the
    /// page's device scale factor.
    pub async fn screenshot(&self, full_page: bool) -> Result<Vec<u8>> {
        self.capture(full_page, None).await
    }

    /// A PNG of the viewport cropped to `clip` (CSS px).
    pub async fn screenshot_clip(&self, clip: crate::locator::BoundingBox) -> Result<Vec<u8>> {
        self.capture(false, Some(clip)).await
    }

    async fn capture(&self, full_page: bool, clip: Option<crate::locator::BoundingBox>) -> Result<Vec<u8>> {
        let id = self.inner.ensure_open().await?;
        let mut req = Request::new("vs_capture")
            .arg(id)
            .flag_value("session", self.inner.session_id.clone())
            // At the page's own devicePixelRatio, which the screen may fix.
            .flag_value("scale", "device");
        if full_page {
            req = req.flag("full-page");
        }
        if let Some(c) = clip {
            req = req.flag_value("clip", format!("{},{},{},{}", c.x, c.y, c.width, c.height));
        }
        let resp = self.inner.wire.call(&req).await?;
        read_capture(&resp.body).await
    }

    /// Close the page's web view.
    pub async fn close(&self) -> Result<()> {
        self.inner.closed.store(true, Ordering::SeqCst);
        if let Some(id) = self.inner.page_id.lock().await.take() {
            self.finish_video(&id).await;
            let _ = self.inner.wire.call(&Request::new("vs_close").arg(id).flag_value("session", self.inner.session_id.clone())).await;
        }
        Ok(())
    }

    #[must_use]
    pub fn is_closed(&self) -> bool {
        self.inner.closed.load(Ordering::SeqCst)
    }

    // --- locators -----------------------------------------------------

    fn root(&self, query: Query) -> Locator {
        Locator::new(self.clone(), Chain(vec![Step::of(query)]))
    }

    /// Elements matching a Playwright selector (CSS, `text=`, `role=`, `>>` chains, ...).
    #[must_use]
    pub fn locator(&self, selector: &str) -> Locator {
        Locator::new(self.clone(), crate::selector::steps(selector))
    }

    /// Elements by ARIA role and options, as `getByRole`.
    #[must_use]
    pub fn get_by_role(&self, role: &str, options: ByRole) -> Locator {
        self.root(Query::Role { role: role.to_string(), options })
    }

    /// Elements containing `text` (case-insensitive substring; a pattern as given).
    #[must_use]
    pub fn get_by_text(&self, text: impl Into<TextMatch>) -> Locator {
        self.root(Query::Text { text: text.into(), exact: false, light: false, legacy: false })
    }

    /// Elements whose whole text is `text`, case-sensitively.
    #[must_use]
    pub fn get_by_text_exact(&self, text: &str) -> Locator {
        self.root(Query::Text { text: text.into(), exact: true, light: false, legacy: false })
    }

    /// Form controls by their label (or aria-label, aria-labelledby).
    #[must_use]
    pub fn get_by_label(&self, text: impl Into<TextMatch>) -> Locator {
        self.root(Query::Label { text: text.into(), exact: false })
    }

    #[must_use]
    pub fn get_by_label_exact(&self, text: &str) -> Locator {
        self.root(Query::Label { text: text.into(), exact: true })
    }

    #[must_use]
    pub fn get_by_placeholder(&self, text: impl Into<TextMatch>) -> Locator {
        self.root(Query::Attr { method: "getByPlaceholder", attr: "placeholder".into(), value: text.into(), exact: false })
    }

    #[must_use]
    pub fn get_by_alt_text(&self, text: impl Into<TextMatch>) -> Locator {
        self.root(Query::Attr { method: "getByAltText", attr: "alt".into(), value: text.into(), exact: false })
    }

    #[must_use]
    pub fn get_by_title(&self, text: impl Into<TextMatch>) -> Locator {
        self.root(Query::Attr { method: "getByTitle", attr: "title".into(), value: text.into(), exact: false })
    }

    /// Elements by test id (`data-testid`, or the launch option's attribute).
    #[must_use]
    pub fn get_by_test_id(&self, id: impl Into<TextMatch>) -> Locator {
        let attr = self.inner.test_id_attribute.lock().map(|a| a.clone()).unwrap_or_else(|_| "data-testid".into());
        self.root(Query::Attr { method: "getByTestId", attr, value: id.into(), exact: true })
    }
}

fn truthy(v: &Value) -> bool {
    match v {
        Value::Null => false,
        Value::Bool(b) => *b,
        Value::Number(n) => n.as_f64().is_some_and(|f| f != 0.0 && !f.is_nan()),
        Value::String(s) => !s.is_empty(),
        _ => true,
    }
}

/// A navigation failure as Playwright reports one.
fn navigation_error(url: &str, e: Error) -> Error {
    match e.kind {
        ErrorKind::Daemon if e.daemon_code() == Some("TIMEOUT") => Error::timeout(format!("page.goto: Timeout exceeded navigating to \"{url}\"")),
        _ => Error { message: format!("page.goto: {} navigating to \"{url}\"", e.message), ..e },
    }
}

/// The PNG a `vs_capture` wrote: its body's first line is the file.
pub(crate) async fn read_capture(body: &[String]) -> Result<Vec<u8>> {
    let path = body.first().map(|l| l.trim()).filter(|l| !l.is_empty()).ok_or_else(|| Error::new(ErrorKind::Daemon, "vs_capture returned no path"))?;
    Ok(tokio::fs::read(path).await?)
}

/// `url` against the base URL, when there is one and `url` is relative.
pub(crate) fn resolve_against(base: Option<&str>, url: &str) -> String {
    match base {
        Some(base) if !url.contains("://") && !url.starts_with("data:") && !url.starts_with("about:") => join_url(base, url),
        _ => url.to_string(),
    }
}

/// `path` against `base`, as a browser resolves a link.
fn join_url(base: &str, path: &str) -> String {
    let (scheme_host, base_path) = match base.find("://").map(|i| i + 3) {
        Some(start) => match base[start..].find('/') {
            Some(slash) => (&base[..start + slash], &base[start + slash..]),
            None => (base, "/"),
        },
        None => return path.to_string(),
    };
    if path.starts_with('/') {
        return format!("{scheme_host}{path}");
    }
    if path.starts_with('?') || path.starts_with('#') {
        let cut = base_path.find(path.chars().next().unwrap_or('?')).unwrap_or(base_path.len());
        return format!("{scheme_host}{}{path}", &base_path[..cut]);
    }
    let dir = &base_path[..=base_path.rfind('/').unwrap_or(0)];
    format!("{scheme_host}{dir}{path}")
}

fn percent_encode(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    for b in s.bytes() {
        if b.is_ascii_alphanumeric() || b"-_.!~*'()".contains(&b) {
            out.push(b as char);
        } else {
            out.push_str(&format!("%{b:02X}"));
        }
    }
    out
}

fn percent_decode(s: &str) -> String {
    let bytes = s.as_bytes();
    let mut out = Vec::with_capacity(bytes.len());
    let mut i = 0;
    while i < bytes.len() {
        if bytes[i] == b'%' && i + 2 < bytes.len() {
            if let Ok(b) = u8::from_str_radix(&s[i + 1..i + 3], 16) {
                out.push(b);
                i += 3;
                continue;
            }
        }
        out.push(bytes[i]);
        i += 1;
    }
    String::from_utf8(out).unwrap_or_else(|_| s.to_string())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn relative_urls_resolve_against_the_base() {
        assert_eq!(join_url("http://h:1", "/a"), "http://h:1/a");
        assert_eq!(join_url("http://h:1/app/x.html", "y.html"), "http://h:1/app/y.html");
        assert_eq!(join_url("http://h:1/app/", "?q=1"), "http://h:1/app/?q=1");
    }

    #[test]
    fn data_urls_round_trip() {
        let html = "<p>a & b</p>";
        assert_eq!(percent_decode(&percent_encode(html)), html);
    }
}
