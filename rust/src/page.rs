//! Page: one web view in a context.

use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex as StdMutex};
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
use crate::query::{ByRole, Chain, Query, Step, TextMatch};
use crate::serialize::{encode, js_string};
use crate::wire::Wire;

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
}

/// One page (a web view). Cheap to clone; every clone is the same page.
#[derive(Clone)]
pub struct Page {
    pub(crate) inner: Arc<PageInner>,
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

    /// Open a web view at `url`, sized to the page's viewport.
    async fn open_view(&self, url: &str) -> Result<String> {
        let resp = self.wire.call(&Request::new("vs_open").arg(url).flag_value("session", self.session_id.clone())).await?;
        let id = resp.body.first().cloned().ok_or_else(|| Error::new(ErrorKind::Daemon, format!("vs_open returned no page id for {url}")))?;
        self.set_token(&resp.token);
        self.apply_viewport(&id).await?;
        self.note_location(url);
        Ok(id)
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
        let browser = context.inner.browser.inner.clone();
        let o = &browser.options;
        Self {
            inner: Arc::new(PageInner {
                wire: browser.wire.clone(),
                session_id: context.inner.session_id.clone(),
                timeouts: StdMutex::new(o.timeouts),
                input_mode: o.input_mode,
                base_url: o.base_url.clone(),
                test_id_attribute: StdMutex::new(o.test_id_attribute.clone().unwrap_or_else(|| "data-testid".into())),
                viewport: StdMutex::new(o.viewport),
                dpr: o.device_scale_factor,
                context,
                page_id: Mutex::new(None),
                token: StdMutex::new(String::new()),
                last_href: StdMutex::new("about:blank".into()),
                closed: AtomicBool::new(false),
                pointer: StdMutex::new(crate::input::PointerState::default()),
            }),
        }
    }

    /// The context this page belongs to.
    #[must_use]
    pub fn context(&self) -> BrowserContext {
        self.inner.context.clone()
    }

    /// `url` against the base URL, when there is one and it is relative.
    pub(crate) fn resolve_url(&self, url: &str) -> String {
        match &self.inner.base_url {
            Some(base) if !url.contains("://") && !url.starts_with("data:") && !url.starts_with("about:") => join_url(base, url),
            _ => url.to_string(),
        }
    }

    /// Navigate to `url` (relative to the base URL when one is set) and
    /// wait for it to load.
    pub async fn goto(&self, url: &str) -> Result<()> {
        let url = self.resolve_url(url);
        let mut slot = self.inner.page_id.lock().await;
        if self.inner.closed.load(Ordering::SeqCst) {
            return Err(Error::usage("page.goto: Target page, context or browser has been closed"));
        }
        match slot.as_ref() {
            Some(id) => {
                let req = Request::new("vs_goto").arg(id.clone()).arg(url.clone()).flag_value("session", self.inner.session_id.clone());
                let resp = self.inner.wire.call(&req).await.map_err(|e| navigation_error(&url, e))?;
                self.inner.set_token(&resp.token);
                self.inner.note_location(&url);
            }
            None => {
                let id = self.inner.open_view(&url).await.map_err(|e| navigation_error(&url, e))?;
                *slot = Some(id);
            }
        }
        drop(slot);
        // The engine reports the URL as loaded, which a redirect changes.
        if let Ok(Value::String(href)) = self.inner.engine_call("location.href", None).await {
            self.inner.note_location(&href);
        }
        Ok(())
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
        self.goto(&format!("data:text/html;charset=utf-8,{}", percent_encode(html))).await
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

    /// A PNG of the viewport (or the whole page with `full_page`).
    pub async fn screenshot(&self, full_page: bool) -> Result<Vec<u8>> {
        let id = self.inner.ensure_open().await?;
        let mut req = Request::new("vs_capture").arg(id).flag_value("session", self.inner.session_id.clone());
        if full_page {
            req = req.flag("full-page");
        }
        let resp = self.inner.wire.call(&req).await?;
        read_capture(&resp.body).await
    }

    /// Close the page's web view.
    pub async fn close(&self) -> Result<()> {
        self.inner.closed.store(true, Ordering::SeqCst);
        if let Some(id) = self.inner.page_id.lock().await.take() {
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
