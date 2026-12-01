//! `WebSockets`, workers and file choosers, from what the page shims
//! report on the session stream (vibesurfer's `engine/shims`):
//! `ws*` rows for sockets (and routed sockets the client answers),
//! `worker` / `workerClose`, and `filechooser`. Calls back into the
//! page go through `window.__ts`.

use std::collections::HashMap;
use std::future::Future;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use base64::Engine as _;
use serde::de::DeserializeOwned;
use serde::Serialize;
use serde_json::{json, Value};

use crate::error::{Error, Result};
use crate::events::{BoxFuture, Event, EventState};
use crate::locator::InputFile;
use crate::net::UrlMatcher;
use crate::page::Page;
use crate::query::TextMatch;

/// A WebSocket message.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum WsPayload {
    Text(String),
    Binary(Vec<u8>),
}

impl WsPayload {
    fn from_wire(d: Option<&Value>) -> Self {
        let Some(d) = d else { return Self::Text(String::new()) };
        if let Some(b) = d.get("b").and_then(Value::as_str) {
            return Self::Binary(base64::engine::general_purpose::STANDARD.decode(b).unwrap_or_default());
        }
        Self::Text(d.get("s").and_then(Value::as_str).unwrap_or_default().to_string())
    }

    fn wire(&self) -> Value {
        match self {
            Self::Text(s) => json!({ "s": s }),
            Self::Binary(b) => json!({ "b": base64::engine::general_purpose::STANDARD.encode(b) }),
        }
    }

    /// The text of a text message (a binary one as lossy UTF-8).
    #[must_use]
    pub fn text(&self) -> String {
        match self {
            Self::Text(s) => s.clone(),
            Self::Binary(b) => String::from_utf8_lossy(b).into_owned(),
        }
    }
}

impl From<&str> for WsPayload {
    fn from(s: &str) -> Self {
        Self::Text(s.to_string())
    }
}

impl From<String> for WsPayload {
    fn from(s: String) -> Self {
        Self::Text(s)
    }
}

/// What happened on a WebSocket.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum WsEvent {
    FrameSent(WsPayload),
    FrameReceived(WsPayload),
    Close,
    Error,
}

struct WsInner {
    url: String,
    history: Mutex<Vec<WsEvent>>,
    changed: tokio::sync::Notify,
    closed: AtomicBool,
}

/// A WebSocket the page opened (Playwright's `page.on('websocket')`).
#[derive(Clone)]
pub struct WebSocket {
    inner: Arc<WsInner>,
}

impl std::fmt::Debug for WebSocket {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "WebSocket({})", self.inner.url)
    }
}

impl WebSocket {
    fn new(url: &str) -> Self {
        Self {
            inner: Arc::new(WsInner { url: url.to_string(), history: Mutex::new(Vec::new()), changed: tokio::sync::Notify::new(), closed: AtomicBool::new(false) }),
        }
    }

    fn push(&self, e: WsEvent) {
        if matches!(e, WsEvent::Close) && self.inner.closed.swap(true, Ordering::SeqCst) {
            return;
        }
        if let Ok(mut h) = self.inner.history.lock() {
            h.push(e);
        }
        self.inner.changed.notify_waiters();
    }

    #[must_use]
    pub fn url(&self) -> &str {
        &self.inner.url
    }

    #[must_use]
    pub fn is_closed(&self) -> bool {
        self.inner.closed.load(Ordering::SeqCst)
    }

    /// The first event `test` accepts, from the socket's start (events
    /// nobody waited for are kept, so none is missed). Fails after `timeout`.
    pub async fn wait_for_event(&self, test: impl Fn(&WsEvent) -> bool, timeout: Duration) -> Result<WsEvent> {
        let deadline = tokio::time::Instant::now() + timeout;
        loop {
            let notified = self.inner.changed.notified();
            if let Some(e) = self.inner.history.lock().ok().and_then(|h| h.iter().find(|e| test(e)).cloned()) {
                return Ok(e);
            }
            if tokio::time::timeout_at(deadline, notified).await.is_err() {
                return Err(Error::timeout(format!("webSocket.waitForEvent: Timeout {}ms exceeded", timeout.as_millis())));
            }
        }
    }

    /// The first frame the page sent.
    pub async fn wait_for_frame_sent(&self) -> Result<WsPayload> {
        match self.wait_for_event(|e| matches!(e, WsEvent::FrameSent(_)), Duration::from_secs(30)).await? {
            WsEvent::FrameSent(p) => Ok(p),
            _ => Err(Error::usage("unexpected event")),
        }
    }

    /// The first frame the page received.
    pub async fn wait_for_frame_received(&self) -> Result<WsPayload> {
        match self.wait_for_event(|e| matches!(e, WsEvent::FrameReceived(_)), Duration::from_secs(30)).await? {
            WsEvent::FrameReceived(p) => Ok(p),
            _ => Err(Error::usage("unexpected event")),
        }
    }
}

type MessageHandler = Arc<dyn Fn(WsPayload) -> BoxFuture<Result<()>> + Send + Sync>;
type CloseHandler = Arc<dyn Fn(Option<u16>, Option<String>) -> BoxFuture<Result<()>> + Send + Sync>;
type WsRouteHandler = Arc<dyn Fn(WebSocketRoute) -> BoxFuture<Result<()>> + Send + Sync>;

struct WsRouteInner {
    page: Page,
    id: u64,
    url: String,
    server_side: bool,
    on_message: Mutex<Option<MessageHandler>>,
    on_close: Mutex<Option<CloseHandler>>,
    server: Mutex<Option<WebSocketRoute>>,
}

/// A socket the page opened that a `route_web_socket` handler answers.
/// The page side talks to the page; `connect_to_server` gives the side
/// that talks to the real server.
#[derive(Clone)]
pub struct WebSocketRoute {
    inner: Arc<WsRouteInner>,
}

impl WebSocketRoute {
    fn new(page: Page, id: u64, url: &str, server_side: bool) -> Self {
        Self {
            inner: Arc::new(WsRouteInner {
                page,
                id,
                url: url.to_string(),
                server_side,
                on_message: Mutex::new(None),
                on_close: Mutex::new(None),
                server: Mutex::new(None),
            }),
        }
    }

    #[must_use]
    pub fn url(&self) -> &str {
        &self.inner.url
    }

    /// Send to the page (page side) or to the server (server side).
    pub async fn send(&self, message: impl Into<WsPayload>) -> Result<()> {
        let m = message.into();
        if !self.inner.server_side {
            if let Some(ws) = self.inner.page.socket(self.inner.id) {
                ws.push(WsEvent::FrameReceived(m.clone()));
            }
        }
        let f = if self.inner.server_side { "wsServerSend" } else { "wsDeliver" };
        self.inner.page.ws_call(f, json!([self.inner.id, m.wire()])).await
    }

    /// Close the page's socket (page side) or the server's (server side).
    pub async fn close(&self, code: Option<u16>, reason: Option<&str>) -> Result<()> {
        let f = if self.inner.server_side { "wsServerClose" } else { "wsCloseFake" };
        self.inner.page.ws_call(f, json!([self.inner.id, code.unwrap_or(1000), reason.unwrap_or("")])).await
    }

    /// Handle each message instead of passing it on.
    pub fn on_message<F, Fut>(&self, handler: F)
    where
        F: Fn(WsPayload) -> Fut + Send + Sync + 'static,
        Fut: Future<Output = Result<()>> + Send + 'static,
    {
        if let Ok(mut h) = self.inner.on_message.lock() {
            *h = Some(Arc::new(move |m| Box::pin(handler(m))));
        }
    }

    /// Handle the close instead of passing it on.
    pub fn on_close<F, Fut>(&self, handler: F)
    where
        F: Fn(Option<u16>, Option<String>) -> Fut + Send + Sync + 'static,
        Fut: Future<Output = Result<()>> + Send + 'static,
    {
        if let Ok(mut h) = self.inner.on_close.lock() {
            *h = Some(Arc::new(move |c, r| Box::pin(handler(c, r))));
        }
    }

    /// Connect to the real server; messages flow through unless a handler takes them.
    pub fn connect_to_server(&self) -> Result<WebSocketRoute> {
        if self.inner.server_side {
            return Err(Error::usage("connectToServer must be called on the page side"));
        }
        let mut slot = self.inner.server.lock().map_err(|_| Error::usage("poisoned"))?;
        if let Some(s) = slot.as_ref() {
            return Ok(s.clone());
        }
        let s = WebSocketRoute::new(self.inner.page.clone(), self.inner.id, &self.inner.url, true);
        *slot = Some(s.clone());
        let page = self.inner.page.clone();
        let id = self.inner.id;
        tokio::spawn(async move { page.ws_call("wsConnect", json!([id])).await });
        Ok(s)
    }

    fn server(&self) -> Option<WebSocketRoute> {
        self.inner.server.lock().ok()?.clone()
    }

    fn message_handler(&self) -> Option<MessageHandler> {
        self.inner.on_message.lock().ok()?.clone()
    }

    fn close_handler(&self) -> Option<CloseHandler> {
        self.inner.on_close.lock().ok()?.clone()
    }

    async fn on_page_message(&self, m: WsPayload) -> Result<()> {
        if let Some(h) = self.message_handler() {
            h(m).await
        } else if let Some(s) = self.server() {
            s.send(m).await
        } else {
            Ok(())
        }
    }

    async fn on_server_message(&self, m: WsPayload) -> Result<()> {
        match self.server().and_then(|s| s.message_handler()) {
            Some(h) => h(m).await,
            None => self.send(m).await,
        }
    }

    async fn page_closed(&self, code: Option<u16>, reason: Option<String>) -> Result<()> {
        if let Some(h) = self.close_handler() {
            h(code, reason.clone()).await?;
        } else if let Some(s) = self.server() {
            s.close(code, reason.as_deref()).await?;
        }
        self.inner.page.ws_call("wsCloseFake", json!([self.inner.id, code.unwrap_or(1000), reason.unwrap_or_default()])).await
    }

    async fn server_closed(&self, code: Option<u16>, reason: Option<String>) -> Result<()> {
        match self.server().and_then(|s| s.close_handler()) {
            Some(h) => h(code, reason).await,
            None => self.close(code, reason.as_deref()).await,
        }
    }
}

/// A dedicated worker the page started.
#[derive(Clone)]
pub struct Worker {
    page: Page,
    id: u64,
    url: String,
}

impl std::fmt::Debug for Worker {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "Worker({})", self.url)
    }
}

impl PartialEq for Worker {
    fn eq(&self, other: &Self) -> bool {
        self.id == other.id && self.page.same(&other.page)
    }
}

impl Worker {
    #[must_use]
    pub fn url(&self) -> &str {
        &self.url
    }

    /// Run `function` (or an expression) in the worker and return its result.
    pub async fn evaluate<T: DeserializeOwned>(&self, function: &str, arg: impl Serialize) -> Result<T> {
        let src = if is_function(function) { function.to_string() } else { format!("() => ({function})") };
        let arg = serde_json::to_value(arg).map_err(|e| Error::usage(format!("worker.evaluate: {e}")))?;
        self.page.evaluate("([id, fn, arg]) => window.__ts.workerEval(id, fn, arg)", json!([self.id, src, arg])).await
    }
}

/// Whether `src` is a function (`function ...`, `(a) => ...`, `a => ...`,
/// any of them `async`), not an expression.
fn is_function(src: &str) -> bool {
    let s = src.trim_start();
    let s = s.strip_prefix("async").map_or(s, str::trim_start);
    if s.starts_with('(') || s.starts_with("function") {
        return true;
    }
    let ident_end = s.find(|c: char| !(c.is_alphanumeric() || c == '_' || c == '$')).unwrap_or(s.len());
    ident_end > 0 && s[ident_end..].trim_start().starts_with("=>")
}

/// A file input the page tried to open (Playwright's `filechooser`).
#[derive(Clone)]
pub struct FileChooser {
    page: Page,
    id: u64,
    multiple: bool,
}

impl std::fmt::Debug for FileChooser {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "FileChooser(multiple={})", self.multiple)
    }
}

impl FileChooser {
    #[must_use]
    pub fn page(&self) -> Page {
        self.page.clone()
    }

    #[must_use]
    pub fn is_multiple(&self) -> bool {
        self.multiple
    }

    /// Put `files` in the input, as a user picking them would.
    pub async fn set_files(&self, files: &[InputFile]) -> Result<()> {
        let mut list = Vec::new();
        for f in files {
            let (name, mime, bytes) = match f {
                InputFile::Path(p) => {
                    let bytes = tokio::fs::read(p).await.map_err(|e| Error::usage(format!("fileChooser.setFiles: {}: {e}", p.display())))?;
                    (p.file_name().map(|n| n.to_string_lossy().into_owned()).unwrap_or_default(), String::new(), bytes)
                }
                InputFile::Buffer { name, mime_type, buffer } => (name.clone(), mime_type.clone(), buffer.clone()),
            };
            list.push(json!({ "name": name, "type": mime, "b64": base64::engine::general_purpose::STANDARD.encode(bytes) }));
        }
        let _: Value = self
            .page
            .evaluate(
                "([id, files]) => {
                  const input = window.__ts.fcEls[id];
                  const dt = new DataTransfer();
                  for (const f of files) {
                    const bin = atob(f.b64), u = new Uint8Array(bin.length);
                    for (let i = 0; i < bin.length; i++) u[i] = bin.charCodeAt(i);
                    dt.items.add(new File([u], f.name, { type: f.type }));
                  }
                  input.files = dt.files;
                  input.dispatchEvent(new Event('input', { bubbles: true, composed: true }));
                  input.dispatchEvent(new Event('change', { bubbles: true }));
                  return null;
                }",
                json!([self.id, list]),
            )
            .await?;
        Ok(())
    }
}

/// A page's sockets, socket routes and workers.
#[derive(Default)]
pub(crate) struct HookState {
    sockets: HashMap<u64, WebSocket>,
    routed: HashMap<u64, WebSocketRoute>,
    routes: Vec<(UrlMatcher, WsRouteHandler)>,
    workers: HashMap<u64, Worker>,
}

impl Page {
    fn socket(&self, id: u64) -> Option<WebSocket> {
        self.inner.hooks.lock().ok()?.sockets.get(&id).cloned()
    }

    fn routed(&self, id: u64) -> Option<WebSocketRoute> {
        self.inner.hooks.lock().ok()?.routed.get(&id).cloned()
    }

    async fn ws_call(&self, f: &str, args: Value) -> Result<()> {
        let script = format!("(a) => {{ if (window.__ts && window.__ts.{f}) window.__ts.{f}(...a); return null; }}");
        self.evaluate::<Value>(&script, args).await.map(|_| ())
    }

    /// The page's running workers.
    #[must_use]
    pub fn workers(&self) -> Vec<Worker> {
        self.inner.hooks.lock().map(|h| h.workers.values().cloned().collect()).unwrap_or_default()
    }

    pub(crate) fn worker(&self, id: u64) -> Option<Worker> {
        self.inner.hooks.lock().ok()?.workers.get(&id).cloned()
    }

    /// Answer the page's `WebSockets` whose URL matches with `handler`
    /// instead of the server (later routes go first).
    pub async fn route_web_socket<F, Fut>(&self, url: impl Into<TextMatch>, handler: F) -> Result<()>
    where
        F: Fn(WebSocketRoute) -> Fut + Send + Sync + 'static,
        Fut: Future<Output = Result<()>> + Send + 'static,
    {
        let matcher = UrlMatcher::new(&url.into(), |s| self.resolve_url(s).replacen("http", "ws", 1))?;
        if let Ok(mut h) = self.inner.hooks.lock() {
            h.routes.insert(0, (matcher, Arc::new(move |r| Box::pin(handler(r)))));
        }
        let on = "window.__ts && (window.__ts.wsRouting = true);";
        self.add_init_script(on).await?;
        if self.inner.page_id().await.is_some() {
            let _: Value = self.evaluate(&format!("() => {{ {on} return null; }}"), Value::Null).await?;
        }
        Ok(())
    }

    /// The next WebSocket the page opens. Call before the action that opens it.
    pub fn wait_for_web_socket(&self) -> impl Future<Output = Result<WebSocket>> + Send + 'static {
        let wait = self.wait_for_event(|e| matches!(e, Event::WebSocket(_)), None);
        async move {
            match wait.await? {
                Event::WebSocket(w) => Ok(w),
                _ => Err(Error::usage("unexpected event")),
            }
        }
    }

    /// The next worker the page starts. Call before the action that starts it.
    pub fn wait_for_worker(&self) -> impl Future<Output = Result<Worker>> + Send + 'static {
        let wait = self.wait_for_event(|e| matches!(e, Event::Worker(_)), None);
        async move {
            match wait.await? {
                Event::Worker(w) => Ok(w),
                _ => Err(Error::usage("unexpected event")),
            }
        }
    }

    /// The next file chooser. Call before the action that opens it.
    pub fn wait_for_file_chooser(&self) -> impl Future<Output = Result<FileChooser>> + Send + 'static {
        let wait = self.wait_for_event(|e| matches!(e, Event::FileChooser(_)), None);
        async move {
            match wait.await? {
                Event::FileChooser(f) => Ok(f),
                _ => Err(Error::usage("unexpected event")),
            }
        }
    }
}

/// A shim row for sockets, workers or file choosers. Returns false for other rows.
pub(crate) fn hook_event(page: &Page, e: &Value) -> bool {
    let t = e.get("t").and_then(Value::as_str).unwrap_or_default();
    let id = e.get("id").and_then(Value::as_u64).unwrap_or(0);
    if t.starts_with("ws") {
        return socket_event(page, t, id, e);
    }
    let state = &page.inner.events;
    match t {
        "worker" => {
            let w = Worker { page: page.clone(), id, url: e.get("url").and_then(Value::as_str).unwrap_or_default().to_string() };
            if let Ok(mut h) = page.inner.hooks.lock() {
                h.workers.insert(id, w.clone());
            }
            EventState::deliver(state, &Event::Worker(w));
        }
        "workerClose" => {
            if let Ok(mut h) = page.inner.hooks.lock() {
                h.workers.remove(&id);
            }
        }
        "filechooser" => {
            let fc = FileChooser { page: page.clone(), id, multiple: e.get("multiple").and_then(Value::as_bool).unwrap_or(false) };
            EventState::deliver(state, &Event::FileChooser(fc));
        }
        _ => return false,
    }
    true
}

/// A WebSocket shim row (type `t`, socket `id`). Returns false for an unknown type.
fn socket_event(page: &Page, t: &str, id: u64, e: &Value) -> bool {
    let d = || WsPayload::from_wire(e.get("d"));
    let code = e.get("code").and_then(Value::as_u64).and_then(|c| u16::try_from(c).ok());
    let reason = e.get("reason").and_then(Value::as_str).map(str::to_string);
    let state = &page.inner.events;
    match t {
        "ws" => {
            let ws = WebSocket::new(e.get("url").and_then(Value::as_str).unwrap_or_default());
            if let Ok(mut h) = page.inner.hooks.lock() {
                h.sockets.insert(id, ws.clone());
            }
            EventState::deliver(state, &Event::WebSocket(ws));
        }
        "wsSent" => {
            if let Some(ws) = page.socket(id) {
                ws.push(WsEvent::FrameSent(d()));
            }
        }
        "wsRecv" => {
            if let Some(ws) = page.socket(id) {
                ws.push(WsEvent::FrameReceived(d()));
            }
        }
        "wsClose" | "wsError" => {
            if let Some(ws) = page.socket(id) {
                if t == "wsError" {
                    ws.push(WsEvent::Error);
                }
                ws.push(WsEvent::Close);
            }
        }
        "wsRouted" => routed_socket(page, id, e.get("url").and_then(Value::as_str).unwrap_or_default()),
        "wsPageSend" => {
            if let Some(ws) = page.socket(id) {
                ws.push(WsEvent::FrameSent(d()));
            }
            if let Some(r) = page.routed(id) {
                let m = d();
                tokio::spawn(async move { r.on_page_message(m).await });
            }
        }
        "wsPageClose" => {
            if let Some(r) = page.routed(id) {
                tokio::spawn(async move { r.page_closed(code, reason).await });
            }
            if let Some(ws) = page.socket(id) {
                ws.push(WsEvent::Close);
            }
        }
        "wsServerMsg" => {
            if let Some(r) = page.routed(id) {
                let m = d();
                tokio::spawn(async move { r.on_server_message(m).await });
            }
        }
        "wsServerClose" => {
            if let Some(r) = page.routed(id) {
                tokio::spawn(async move { r.server_closed(code, reason).await });
            }
        }
        "wsServerOpen" | "wsServerError" => {}
        _ => return false,
    }
    true
}

/// A socket the page opened while routing is on: kept, delivered, then
/// handed to the first route matching `url`, or connected to the server.
fn routed_socket(page: &Page, id: u64, url: &str) {
    let route = WebSocketRoute::new(page.clone(), id, url, false);
    let ws = WebSocket::new(url);
    let handler = page.inner.hooks.lock().ok().and_then(|mut h| {
        h.sockets.insert(id, ws.clone());
        h.routed.insert(id, route.clone());
        h.routes.iter().find(|(m, _)| m.matches(url)).map(|(_, f)| f.clone())
    });
    EventState::deliver(&page.inner.events, &Event::WebSocket(ws));
    let page = page.clone();
    tokio::spawn(async move {
        let _ = page.ws_call("wsOpen", json!([id])).await;
        match handler {
            Some(h) => {
                let _ = h(route).await;
            }
            None => {
                let _ = route.connect_to_server();
            }
        }
    });
}
