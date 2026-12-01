//! Events: what a context's pages report, read from one stream.
//!
//! vibesurfer puts everything on the session's `vs_net_poll` stream:
//! network traffic, popups, closes and dialogs, and the page events its
//! shims record (console, page errors, the document lifecycle, binding
//! calls). A context reads it in one background task and hands each
//! event to its page's listeners, waiters, logs, routes and bindings.

use std::collections::HashMap;
use std::future::Future;
use std::pin::Pin;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex, Weak};
use std::time::Duration;

use serde_json::{json, Value};
use tokio::sync::oneshot;
use vs_protocol::Request as WireRequest;

use crate::context::BrowserContext;
use crate::download::{Download, DownloadInner};
use crate::hooks::{FileChooser, WebSocket, Worker};
use crate::error::{Error, Result};
use crate::net::{parse_stream, Headers, Overrides, Request, RequestInner, Response, ResponseInner, Route, Settled, StreamEvent, UrlMatcher};
use crate::page::{Page, PageInner};
use crate::wire::Wire;

/// A boxed, sendable future: what async handlers return.
pub type BoxFuture<T> = Pin<Box<dyn Future<Output = T> + Send + 'static>>;

pub(crate) type RouteHandler = Arc<dyn Fn(Route) -> BoxFuture<Result<()>> + Send + Sync>;
pub(crate) type BindingFn = Arc<dyn Fn(Vec<Value>) -> BoxFuture<Result<Value>> + Send + Sync>;
pub(crate) type DialogHandler = Arc<dyn Fn(Dialog) -> BoxFuture<Result<()>> + Send + Sync>;
type Listener = Arc<dyn Fn(&Event) + Send + Sync>;

/// How long a stream read blocks in the daemon when nothing happens.
const POLL_WAIT_MS: u64 = 1000;
/// Kept per page, as Playwright keeps them.
const CONSOLE_CAP: usize = 200;
const REQUEST_CAP: usize = 100;

/// A console message from the page.
#[derive(Debug, Clone, PartialEq)]
pub struct ConsoleMessage {
    kind: String,
    text: String,
    args: Vec<Value>,
    worker: Option<Worker>,
}

impl ConsoleMessage {
    /// The worker that logged it, when a worker did.
    #[must_use]
    pub fn worker(&self) -> Option<&Worker> {
        self.worker.as_ref()
    }

    /// `log`, `info`, `warning`, `error` or `debug`.
    #[must_use]
    pub fn kind(&self) -> &str {
        &self.kind
    }

    #[must_use]
    pub fn text(&self) -> &str {
        &self.text
    }

    /// The arguments as JSON (`null` for what JSON cannot hold).
    #[must_use]
    pub fn args(&self) -> &[Value] {
        &self.args
    }
}

/// An uncaught error in the page.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct PageError {
    pub name: String,
    pub message: String,
    pub stack: String,
}

/// An `alert`, `confirm` or `prompt` the page opened. Answer it, or it is dismissed.
#[derive(Clone)]
pub struct Dialog {
    id: u64,
    kind: String,
    message: String,
    default_value: String,
    wire: Wire,
    session_id: String,
    answered: Arc<AtomicBool>,
}

impl std::fmt::Debug for Dialog {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "Dialog({} {:?})", self.kind, self.message)
    }
}

impl Dialog {
    /// `alert`, `confirm`, `prompt` or `beforeunload`.
    #[must_use]
    pub fn kind(&self) -> &str {
        &self.kind
    }

    #[must_use]
    pub fn message(&self) -> &str {
        &self.message
    }

    /// A prompt's default text.
    #[must_use]
    pub fn default_value(&self) -> &str {
        &self.default_value
    }

    async fn answer(&self, accept: bool, text: Option<&str>) -> Result<()> {
        if self.answered.swap(true, Ordering::SeqCst) {
            return Err(Error::usage("Cannot accept dialog which is already handled!"));
        }
        let mut req = WireRequest::new("vs_net_dialog")
            .arg(self.id.to_string())
            .arg(if accept { "accept" } else { "dismiss" })
            .flag_value("session", self.session_id.clone());
        if let Some(t) = text {
            req = req.flag_value("text", t);
        }
        self.wire.call(&req).await.map(|_| ())
    }

    /// Accept (OK); a prompt gets `text`, or its default.
    pub async fn accept(&self, text: Option<&str>) -> Result<()> {
        self.answer(true, text).await
    }

    /// Dismiss (Cancel).
    pub async fn dismiss(&self) -> Result<()> {
        self.answer(false, None).await
    }
}

/// Something a page reported.
#[derive(Clone, Debug)]
#[non_exhaustive]
pub enum Event {
    Console(ConsoleMessage),
    PageError(PageError),
    Request(Request),
    Response(Response),
    RequestFinished(Request),
    RequestFailed(Request),
    /// A popup this page opened.
    Popup(Page),
    /// A page opened in the context (context events).
    Page(Page),
    Dialog(Dialog),
    /// The main document navigated (its URL).
    FrameNavigated(String),
    DomContentLoaded,
    Load,
    Close,
    Crash,
    Download(Download),
    WebSocket(WebSocket),
    Worker(Worker),
    FileChooser(FileChooser),
    /// A WebSocket, worker or file chooser event, as the shims report it.
    Other(Value),
}

impl Event {
    /// The event's Playwright name: `console`, `request`, `popup`, ...
    #[must_use]
    pub fn name(&self) -> &'static str {
        match self {
            Self::Console(_) => "console",
            Self::PageError(_) => "pageerror",
            Self::Request(_) => "request",
            Self::Response(_) => "response",
            Self::RequestFinished(_) => "requestfinished",
            Self::RequestFailed(_) => "requestfailed",
            Self::Popup(_) => "popup",
            Self::Page(_) => "page",
            Self::Dialog(_) => "dialog",
            Self::FrameNavigated(_) => "framenavigated",
            Self::DomContentLoaded => "domcontentloaded",
            Self::Load => "load",
            Self::Close => "close",
            Self::Crash => "crash",
            Self::Download(_) => "download",
            Self::WebSocket(_) => "websocket",
            Self::Worker(_) => "worker",
            Self::FileChooser(_) => "filechooser",
            Self::Other(_) => "other",
        }
    }
}

struct Waiter {
    test: Box<dyn Fn(&Event) -> bool + Send>,
    tx: oneshot::Sender<Event>,
}

struct RouteEntry {
    matcher: UrlMatcher,
    handler: RouteHandler,
    /// Runs left; `None` for unlimited.
    times: Option<u32>,
    id: u64,
}

/// One page's (or the context's) listeners, waiters, logs and handlers.
#[derive(Default)]
pub(crate) struct EventState {
    listeners: Vec<(u64, Listener)>,
    waiters: Vec<Waiter>,
    dialogs: Vec<(DialogHandler, bool)>,
    bindings: HashMap<String, BindingFn>,
    routes: Vec<RouteEntry>,
    pub(crate) console: Vec<ConsoleMessage>,
    pub(crate) errors: Vec<PageError>,
    pub(crate) requests: Vec<Request>,
    /// `set_extra_http_headers`, lowercase names.
    pub(crate) extra_headers: Headers,
}

static NEXT_ID: AtomicU64 = AtomicU64::new(1);

fn next_id() -> u64 {
    NEXT_ID.fetch_add(1, Ordering::Relaxed)
}

impl EventState {
    /// Hand `e` to waiters (once) and listeners.
    pub(crate) fn deliver(state: &Mutex<EventState>, e: &Event) {
        let listeners: Vec<Listener> = {
            let Ok(mut s) = state.lock() else { return };
            let mut keep = Vec::with_capacity(s.waiters.len());
            for w in s.waiters.drain(..) {
                if w.tx.is_closed() {
                    continue;
                }
                if (w.test)(e) {
                    let _ = w.tx.send(e.clone());
                } else {
                    keep.push(w);
                }
            }
            s.waiters = keep;
            s.listeners.iter().map(|(_, l)| l.clone()).collect()
        };
        for l in listeners {
            l(e);
        }
    }

    fn waiter(state: &Mutex<EventState>, test: impl Fn(&Event) -> bool + Send + 'static) -> oneshot::Receiver<Event> {
        let (tx, rx) = oneshot::channel();
        if let Ok(mut s) = state.lock() {
            s.waiters.push(Waiter { test: Box::new(test), tx });
        }
        rx
    }
}

/// Await a waiter, failing after `timeout` (zero: no limit).
pub(crate) async fn wait(rx: oneshot::Receiver<Event>, timeout: Duration, what: &str) -> Result<Event> {
    let got = if timeout.is_zero() { Ok(rx.await) } else { tokio::time::timeout(timeout, rx).await };
    match got {
        Ok(Ok(e)) => Ok(e),
        Ok(Err(_)) => Err(Error::usage(format!("{what}: Target page, context or browser has been closed"))),
        Err(_) => Err(Error::timeout(format!("{what}: Timeout {}ms exceeded while waiting for event", timeout.as_millis()))),
    }
}

/// The context side: its pages by id, the requests in flight, routing.
#[derive(Default)]
pub(crate) struct Hub {
    pages: Mutex<HashMap<String, Weak<PageInner>>>,
    /// Popups, which get their own navigation request only.
    popups: Mutex<Vec<String>>,
    /// The popup whose navigation request comes next.
    pending_popup: Mutex<Option<String>>,
    requests: Mutex<HashMap<u64, (Request, Vec<String>)>>,
    routing: AtomicBool,
    pub(crate) state: Mutex<EventState>,
    /// Where a redirect leads, to the request that redirected.
    redirects: Mutex<HashMap<String, Request>>,
    /// Each page's last main-document response (what `goto` returns).
    pub(crate) last_nav: Mutex<HashMap<String, Response>>,
}

impl Hub {
    pub(crate) fn register(&self, page_id: &str, page: &Arc<PageInner>) {
        if let Ok(mut p) = self.pages.lock() {
            p.insert(page_id.to_string(), Arc::downgrade(page));
        }
    }

    fn page(&self, id: &str) -> Option<Page> {
        self.pages.lock().ok()?.get(id)?.upgrade().map(|inner| Page { inner })
    }

    /// Pages that get session-wide network events: every non-popup page.
    fn net_pages(&self) -> Vec<(String, Page)> {
        let popups = self.popups.lock().map(|p| p.clone()).unwrap_or_default();
        let pages = self.pages.lock().map(|p| p.iter().map(|(k, v)| (k.clone(), v.clone())).collect::<Vec<_>>()).unwrap_or_default();
        pages.into_iter().filter(|(k, _)| !popups.contains(k)).filter_map(|(k, w)| w.upgrade().map(|inner| (k, Page { inner }))).collect()
    }

    fn any_routes(&self) -> bool {
        let page_routes = self
            .pages
            .lock()
            .is_ok_and(|p| p.values().filter_map(Weak::upgrade).any(|pg| pg.events.lock().is_ok_and(|s| !s.routes.is_empty())));
        page_routes || self.state.lock().is_ok_and(|s| !s.routes.is_empty())
    }

    /// The context's extra headers, then the pages'.
    fn extra_headers<'a>(&self, pages: impl Iterator<Item = &'a Page>) -> Headers {
        let mut out = self.state.lock().map(|s| s.extra_headers.clone()).unwrap_or_default();
        for p in pages {
            if let Ok(s) = p.inner.events.lock() {
                out.extend(s.extra_headers.clone());
            }
        }
        out
    }

    fn any_extra_headers(&self) -> bool {
        let pages = self.pages.lock().map(|p| p.values().filter_map(Weak::upgrade).collect::<Vec<_>>()).unwrap_or_default();
        pages.iter().any(|pg| pg.events.lock().is_ok_and(|s| !s.extra_headers.is_empty()))
            || self.state.lock().is_ok_and(|s| !s.extra_headers.is_empty())
    }
}

/// Start reading the context's stream.
pub(crate) fn start(ctx: &BrowserContext) {
    let weak = Arc::downgrade(&ctx.inner);
    tokio::spawn(async move {
        loop {
            let Some(inner) = weak.upgrade() else { break };
            if inner.closed.load(Ordering::SeqCst) {
                break;
            }
            let wire = inner.browser.inner.wire.clone();
            let session = inner.session_id.clone();
            drop(inner);
            let req = WireRequest::new("vs_net_poll").flag_value("session", session).flag_value("wait-ms", POLL_WAIT_MS.to_string());
            let Ok(resp) = wire.call(&req).await else {
                tokio::time::sleep(Duration::from_millis(100)).await;
                continue;
            };
            let lines = resp.body;
            let Some(inner) = weak.upgrade() else { break };
            let ctx = BrowserContext { inner };
            for ev in parse_stream(&lines) {
                dispatch(&ctx, ev);
            }
        }
    });
}

fn dispatch(ctx: &BrowserContext, ev: StreamEvent) {
    let hub = &ctx.inner.hub;
    match ev {
        StreamEvent::Ev { page, events } => {
            if let Some(p) = hub.page(&page) {
                for e in events {
                    page_event(&p, &e);
                }
            }
        }
        StreamEvent::Req { id, method, url, kind, nav, main_frame, mut headers, body } => {
            let browser = &ctx.inner.browser.inner;
            // A popup's own navigation goes to the popup; the rest to every other page.
            let popup = if nav && main_frame { hub.pending_popup.lock().ok().and_then(|mut p| p.take()) } else { None };
            let owners: Vec<(String, Page)> = match popup.and_then(|id| hub.page(&id).map(|p| (id, p))) {
                Some(p) => vec![p],
                None => hub.net_pages(),
            };
            // Extra headers are part of the request, as handlers and listeners see it.
            let extra = hub.extra_headers(owners.iter().map(|(_, p)| p));
            let extended = !extra.is_empty();
            headers.extend(extra);
            // A hop of a redirect already reported: linked, and let through without routes.
            let from = hub.redirects.lock().ok().and_then(|mut r| r.remove(&url));
            let request = Request {
                inner: Arc::new(RequestInner {
                    id,
                    url,
                    method,
                    headers,
                    post_data: body,
                    resource_type: kind,
                    navigation: nav,
                    main_frame,
                    response: Mutex::new(None),
                    failure: Mutex::new(None),
                    redirected_from: Mutex::new(from.clone()),
                    redirected_to: Mutex::new(None),
                    wire: browser.wire.clone(),
                    session_id: ctx.inner.session_id.clone(),
                }),
            };
            on_request(ctx, request, from.as_ref(), owners, extended);
        }
        StreamEvent::Res { id, status, url, reason, headers } => on_response(hub, id, status, url, reason, headers),
        StreamEvent::Fin { id } => {
            if let Some((request, owners)) = hub.requests.lock().ok().and_then(|mut r| r.remove(&id)) {
                deliver_to(hub, &owners, &Event::RequestFinished(request));
            }
        }
        StreamEvent::Fail { id, error } => {
            if let Some((request, owners)) = hub.requests.lock().ok().and_then(|mut r| r.remove(&id)) {
                if let Ok(mut f) = request.inner.failure.lock() {
                    f.get_or_insert(error);
                }
                deliver_to(hub, &owners, &Event::RequestFailed(request));
            }
        }
        StreamEvent::Page { opener, page, url } => on_popup(ctx, &opener, &page, &url),
        StreamEvent::Close { page } => {
            if let Some(p) = hub.page(&page) {
                p.mark_closed();
                EventState::deliver(&p.inner.events, &Event::Close);
            }
        }
        StreamEvent::Crash { page } => {
            if let Some(p) = hub.page(&page) {
                EventState::deliver(&p.inner.events, &Event::Crash);
            }
        }
        StreamEvent::Dialog { page, id, kind, message, default } => {
            let dialog = Dialog {
                id,
                kind,
                message,
                default_value: default,
                wire: ctx.inner.browser.inner.wire.clone(),
                session_id: ctx.inner.session_id.clone(),
                answered: Arc::new(AtomicBool::new(false)),
            };
            if let Some(p) = hub.page(&page) {
                on_dialog(&p, dialog);
            }
        }
        StreamEvent::Download { page, id, filename, size, mime, url, error } => {
            let Some(p) = hub.page(&page) else { return };
            let d = Download {
                inner: Arc::new(DownloadInner { page: p.clone(), id, filename, size, mime, url, error, saved: tokio::sync::OnceCell::new() }),
            };
            EventState::deliver(&p.inner.events, &Event::Download(d));
        }
        StreamEvent::Sw { info } => service_worker_response(ctx, &info),
    }
}

/// A new request: linked to the redirect it continues, kept, delivered
/// to its pages and the context, then routed when routing is on.
fn on_request(ctx: &BrowserContext, request: Request, from: Option<&Request>, owners: Vec<(String, Page)>, extended: bool) {
    let hub = &ctx.inner.hub;
    if let Some(f) = from {
        if let Ok(mut to) = f.inner.redirected_to.lock() {
            *to = Some(request.clone());
        }
    }
    if let Ok(mut r) = hub.requests.lock() {
        r.insert(request.inner.id, (request.clone(), owners.iter().map(|(k, _)| k.clone()).collect()));
    }
    for (_, p) in &owners {
        if let Ok(mut s) = p.inner.events.lock() {
            s.requests.push(request.clone());
            if s.requests.len() > REQUEST_CAP {
                s.requests.remove(0);
            }
        }
        EventState::deliver(&p.inner.events, &Event::Request(request.clone()));
    }
    EventState::deliver(&hub.state, &Event::Request(request.clone()));
    if hub.routing.load(Ordering::SeqCst) {
        let pages: Vec<Page> = if from.is_some() { Vec::new() } else { owners.into_iter().map(|(_, p)| p).collect() };
        let ctx = ctx.clone();
        let skip_routes = from.is_some();
        tokio::spawn(async move { route(&ctx, request, pages, skip_routes, extended).await });
    }
}

/// A response to a known request: attached to it, noted as a redirect
/// or a page's last navigation, and delivered.
fn on_response(hub: &Hub, id: u64, status: u16, url: String, reason: String, headers: Headers) {
    let Some((request, owners)) = hub.requests.lock().ok().and_then(|r| r.get(&id).cloned()) else { return };
    let response = Response {
        inner: Arc::new(ResponseInner {
            id,
            url,
            status,
            status_text: reason,
            headers,
            from_service_worker: false,
            request: request.clone(),
            body: None,
        }),
    };
    if let Ok(mut r) = request.inner.response.lock() {
        *r = Some(response.clone());
    }
    let redirect = (300..400).contains(&status);
    if redirect {
        if let Some(loc) = response.header("location") {
            let next = crate::page::resolve_against(Some(response.url()), loc);
            if let Ok(mut r) = hub.redirects.lock() {
                r.insert(next, request.clone());
            }
        }
    } else if request.is_navigation_request() && request.inner.main_frame {
        for owner in &owners {
            if let Ok(mut n) = hub.last_nav.lock() {
                n.insert(owner.clone(), response.clone());
            }
        }
    }
    deliver_to(hub, &owners, &Event::Response(response));
}

/// A page the daemon opened as a popup: adopted, linked to its opener,
/// and delivered to the opener and the context.
fn on_popup(ctx: &BrowserContext, opener: &str, page: &str, url: &str) {
    let hub = &ctx.inner.hub;
    let popup = Page::adopt(ctx.clone(), page, url);
    if let Ok(mut p) = hub.popups.lock() {
        p.push(page.to_string());
    }
    if let Ok(mut p) = hub.pending_popup.lock() {
        *p = Some(page.to_string());
    }
    ctx.remember(&popup);
    if let Some(o) = hub.page(opener) {
        if let Ok(mut slot) = popup.inner.opener.lock() {
            *slot = Some(Arc::downgrade(&o.inner));
        }
        EventState::deliver(&o.inner.events, &Event::Popup(popup.clone()));
    }
    EventState::deliver(&hub.state, &Event::Page(popup));
}

/// A dialog on `p`: delivered, then answered by the page's first dialog
/// handler, or dismissed when it has none.
fn on_dialog(p: &Page, dialog: Dialog) {
    let handler = p.inner.events.lock().ok().and_then(|mut s| {
        let i = s.dialogs.iter().position(|_| true)?;
        let (h, once) = s.dialogs[i].clone();
        if once {
            s.dialogs.remove(i);
        }
        Some(h)
    });
    EventState::deliver(&p.inner.events, &Event::Dialog(dialog.clone()));
    tokio::spawn(async move {
        match handler {
            Some(h) => {
                let _ = h(dialog.clone()).await;
            }
            // No handler: dismissed, as Playwright does.
            None => {
                let _ = dialog.dismiss().await;
            }
        }
    });
}

/// A response a service worker built: a request and its response,
/// body included, for every non-popup page (the page never asked the
/// network for it).
fn service_worker_response(ctx: &BrowserContext, info: &Value) {
    use base64::Engine as _;
    let text = |k: &str| info.get(k).and_then(Value::as_str).unwrap_or_default().to_string();
    let headers = |k: &str| -> crate::net::Headers {
        info.get(k)
            .and_then(Value::as_array)
            .map(|a| a.iter().filter_map(|p| Some((p.get(0)?.as_str()?.to_ascii_lowercase(), p.get(1)?.as_str()?.to_string()))).collect())
            .unwrap_or_default()
    };
    let hub = &ctx.inner.hub;
    let id = SW_SEQ.fetch_add(1, Ordering::Relaxed);
    let request = Request {
        inner: Arc::new(RequestInner {
            id,
            url: text("url"),
            method: text("method"),
            headers: headers("headers"),
            post_data: None,
            resource_type: "fetch".into(),
            navigation: false,
            main_frame: true,
            response: Mutex::new(None),
            failure: Mutex::new(None),
            redirected_from: Mutex::new(None),
            redirected_to: Mutex::new(None),
            wire: ctx.inner.browser.inner.wire.clone(),
            session_id: ctx.inner.session_id.clone(),
        }),
    };
    let response = Response {
        inner: Arc::new(ResponseInner {
            id,
            url: text("url"),
            status: info.get("status").and_then(Value::as_u64).and_then(|s| u16::try_from(s).ok()).unwrap_or(200),
            status_text: text("statusText"),
            headers: headers("responseHeaders"),
            from_service_worker: true,
            request: request.clone(),
            body: Some(base64::engine::general_purpose::STANDARD.decode(text("body")).unwrap_or_default()),
        }),
    };
    if let Ok(mut r) = request.inner.response.lock() {
        *r = Some(response.clone());
    }
    let owners: Vec<String> = hub.net_pages().into_iter().map(|(k, _)| k).collect();
    deliver_to(hub, &owners, &Event::Request(request.clone()));
    deliver_to(hub, &owners, &Event::Response(response));
    deliver_to(hub, &owners, &Event::RequestFinished(request));
}

/// Ids for service worker requests, apart from the proxy's.
static SW_SEQ: AtomicU64 = AtomicU64::new(1 << 62);

fn deliver_to(hub: &Hub, owners: &[String], e: &Event) {
    for id in owners {
        if let Some(p) = hub.page(id) {
            EventState::deliver(&p.inner.events, e);
        }
    }
    EventState::deliver(&hub.state, e);
}

/// A page event the shims recorded.
fn page_event(page: &Page, e: &Value) {
    if crate::hooks::hook_event(page, e) {
        return;
    }
    let state = &page.inner.events;
    match e.get("t").and_then(Value::as_str).unwrap_or_default() {
        "console" => {
            let m = ConsoleMessage {
                kind: e.get("type").and_then(Value::as_str).unwrap_or("log").to_string(),
                text: e.get("text").and_then(Value::as_str).unwrap_or_default().to_string(),
                args: e.get("args").and_then(Value::as_array).map(|a| a.iter().map(|x| x.get("v").cloned().unwrap_or(Value::Null)).collect()).unwrap_or_default(),
                worker: e.get("worker").and_then(Value::as_u64).and_then(|id| page.worker(id)),
            };
            if let Ok(mut s) = state.lock() {
                s.console.push(m.clone());
                if s.console.len() > CONSOLE_CAP {
                    s.console.remove(0);
                }
            }
            EventState::deliver(state, &Event::Console(m));
        }
        "pageerror" => {
            let err = PageError {
                name: e.get("name").and_then(Value::as_str).unwrap_or("Error").to_string(),
                message: e.get("message").and_then(Value::as_str).unwrap_or_default().to_string(),
                stack: e.get("stack").and_then(Value::as_str).unwrap_or_default().to_string(),
            };
            if let Ok(mut s) = state.lock() {
                s.errors.push(err.clone());
                if s.errors.len() > CONSOLE_CAP {
                    s.errors.remove(0);
                }
            }
            EventState::deliver(state, &Event::PageError(err));
        }
        "nav" => {
            let url = e.get("url").and_then(Value::as_str).unwrap_or_default().to_string();
            page.inner.note_location(&url);
            EventState::deliver(state, &Event::FrameNavigated(url));
        }
        "domcontentloaded" => EventState::deliver(state, &Event::DomContentLoaded),
        "load" => EventState::deliver(state, &Event::Load),
        "call" => {
            let name = e.get("name").and_then(Value::as_str).unwrap_or_default().to_string();
            let id = e.get("id").cloned().unwrap_or(Value::Null);
            let args: Vec<Value> = e.get("args").and_then(Value::as_array).cloned().unwrap_or_default();
            let binding = state.lock().ok().and_then(|s| s.bindings.get(&name).cloned()).or_else(|| {
                page.inner.context.inner.hub.state.lock().ok().and_then(|s| s.bindings.get(&name).cloned())
            });
            let page = page.clone();
            tokio::spawn(async move {
                let d = match binding {
                    Some(f) => match f(args).await {
                        Ok(Value::Null) => json!({ "ok": true }),
                        Ok(v) => json!({ "ok": true, "v": v }),
                        Err(err) => json!({ "ok": false, "e": err.message }),
                    },
                    None => json!({ "ok": true }),
                };
                let script = format!("window.__ts ? window.__ts.settle({id}, {d}) : 'gone'");
                let _ = page.inner.engine_call(&script, None).await;
            });
        }
        // In proxy mode the stream reports every request; the shims' copies would double them.
        "request" | "response" | "requestfailed" => {}
        _ => EventState::deliver(state, &Event::Other(e.clone())),
    }
}

/// Run the routes for a held request: the owning pages' first, then
/// the context's; with none deciding, it continues. A redirect hop
/// skips them. Extra headers go on whichever way it continues.
async fn route(ctx: &BrowserContext, request: Request, pages: Vec<Page>, skip_routes: bool, extended: bool) {
    let mut fallthrough = Overrides { headers: extended.then(|| request.inner.headers.clone()), ..Overrides::default() };
    let states: Vec<&Mutex<EventState>> = if skip_routes {
        Vec::new()
    } else {
        pages.iter().map(|p| &p.inner.events).chain(std::iter::once(&ctx.inner.hub.state)).collect()
    };
    for state in states {
        // Later routes take precedence, as in Playwright.
        let entries: Vec<(u64, RouteHandler)> = {
            let Ok(mut s) = state.lock() else { continue };
            let mut picked = Vec::new();
            for r in s.routes.iter_mut().rev() {
                if r.matcher.matches(&request.inner.url) && r.times != Some(0) {
                    if let Some(t) = r.times.as_mut() {
                        *t -= 1;
                    }
                    picked.push((r.id, r.handler.clone()));
                }
            }
            s.routes.retain(|r| r.times != Some(0));
            picked
        };
        for (_, handler) in entries {
            let route = Route::new(request.clone(), fallthrough.clone());
            let outcome = handler(route.clone()).await;
            match route.settled() {
                Settled::FellBack => {
                    fallthrough = route.inner.fallthrough.lock().map(|f| f.clone()).unwrap_or_default();
                }
                Settled::Decided => return,
                // Returned without deciding: the request waits, as in
                // Playwright, unless the handler failed.
                Settled::Pending => {
                    if outcome.is_err() {
                        let _ = route.abort(None).await;
                    }
                    return;
                }
            }
        }
    }
    let _ = Route::new(request, fallthrough.clone()).continue_(Overrides::default()).await;
}

impl Hub {
    /// Hold requests while any route or extra header exists.
    pub(crate) async fn sync_routing(&self, wire: &Wire, session_id: &str) -> Result<()> {
        let want = self.any_routes() || self.any_extra_headers();
        if self.routing.swap(want, Ordering::SeqCst) != want {
            let req = WireRequest::new("vs_net_route").arg(if want { "on" } else { "off" }).flag_value("session", session_id);
            wire.call(&req).await?;
        }
        Ok(())
    }
}

/// Register a route on `state`.
pub(crate) fn add_route(state: &Mutex<EventState>, matcher: UrlMatcher, handler: RouteHandler, times: Option<u32>) {
    if let Ok(mut s) = state.lock() {
        s.routes.push(RouteEntry { matcher, handler, times, id: next_id() });
    }
}

pub(crate) fn clear_routes(state: &Mutex<EventState>) {
    if let Ok(mut s) = state.lock() {
        s.routes.clear();
    }
}

pub(crate) fn add_binding(state: &Mutex<EventState>, name: &str, f: BindingFn) -> Result<()> {
    let mut s = state.lock().map_err(|_| Error::usage("poisoned"))?;
    if s.bindings.contains_key(name) {
        return Err(Error::usage(format!("Function \"{name}\" has been already registered")));
    }
    s.bindings.insert(name.to_string(), f);
    Ok(())
}

/// The page script that defines binding `name` (calls go through the shims' queue).
pub(crate) fn binding_script(name: &str) -> String {
    let n = serde_json::to_string(name).unwrap_or_default();
    format!(
        "(function(){{if(window.top!==window)return;var ts=window.__ts;if(!ts)return;\
window[{n}]=function(){{var args=[].slice.call(arguments);return new Promise(function(res,rej){{\
var id='b'+(++ts.seq);ts.wait[id]=function(d){{if(d.ok)res(d.v);else rej(new Error(d.e));}};\
var enc;try{{enc=JSON.parse(JSON.stringify(args));}}catch(e){{enc=[];}}\
ts.ev.push({{t:'call',id:id,name:{n},args:enc}});}});}};}})();"
    )
}

pub(crate) fn add_dialog_handler(state: &Mutex<EventState>, h: DialogHandler, once: bool) {
    if let Ok(mut s) = state.lock() {
        s.dialogs.push((h, once));
    }
}

pub(crate) fn add_listener(state: &Mutex<EventState>, l: Listener) -> u64 {
    let id = next_id();
    if let Ok(mut s) = state.lock() {
        s.listeners.push((id, l));
    }
    id
}

pub(crate) fn remove_listener(state: &Mutex<EventState>, id: u64) {
    if let Ok(mut s) = state.lock() {
        s.listeners.retain(|(i, _)| *i != id);
    }
}

pub(crate) fn waiter(state: &Mutex<EventState>, test: impl Fn(&Event) -> bool + Send + 'static) -> oneshot::Receiver<Event> {
    EventState::waiter(state, test)
}

