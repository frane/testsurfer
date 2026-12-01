//! Network: the requests and responses a context's pages make, and
//! routes that answer them. Every request passes vibesurfer's proxy
//! (an intercepting session); while a route is set, the proxy holds
//! each request until a handler (or, with none matching, testsurfer)
//! decides.

use std::collections::BTreeMap;
use std::sync::{Arc, Mutex};

use base64::Engine as _;
use vs_protocol::Request as WireRequest;

use crate::error::{Error, ErrorKind, Result};
use crate::query::TextMatch;
use crate::wire::Wire;

fn b64(bytes: &[u8]) -> String {
    base64::engine::general_purpose::STANDARD.encode(bytes)
}

fn unb64(s: &str) -> Vec<u8> {
    base64::engine::general_purpose::STANDARD.decode(s.trim()).unwrap_or_default()
}

/// Headers, lowercase names, in the order received (repeated names joined by `, `).
pub type Headers = BTreeMap<String, String>;

pub(crate) struct RequestInner {
    pub id: u64,
    pub url: String,
    pub method: String,
    pub headers: Headers,
    pub post_data: Option<Vec<u8>>,
    pub resource_type: String,
    pub navigation: bool,
    pub main_frame: bool,
    pub response: Mutex<Option<Response>>,
    pub failure: Mutex<Option<String>>,
    /// The hop before this one, when a redirect led here.
    pub redirected_from: Mutex<Option<Request>>,
    pub redirected_to: Mutex<Option<Request>>,
    pub(crate) wire: Wire,
    pub(crate) session_id: String,
}

/// A request a page made (any kind: documents, scripts, images, fetch, XHR).
#[derive(Clone)]
pub struct Request {
    pub(crate) inner: Arc<RequestInner>,
}

impl std::fmt::Debug for Request {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "Request({} {})", self.inner.method, self.inner.url)
    }
}

impl Request {
    #[must_use]
    pub fn url(&self) -> &str {
        &self.inner.url
    }

    #[must_use]
    pub fn method(&self) -> &str {
        &self.inner.method
    }

    #[must_use]
    pub fn headers(&self) -> &Headers {
        &self.inner.headers
    }

    #[must_use]
    pub fn header(&self, name: &str) -> Option<&str> {
        self.inner.headers.get(&name.to_ascii_lowercase()).map(String::as_str)
    }

    /// The request body, as text.
    #[must_use]
    pub fn post_data(&self) -> Option<String> {
        self.inner.post_data.as_ref().map(|b| String::from_utf8_lossy(b).into_owned())
    }

    #[must_use]
    pub fn post_data_buffer(&self) -> Option<&[u8]> {
        self.inner.post_data.as_deref()
    }

    /// `document`, `script`, `stylesheet`, `image`, `font`, `media`, `fetch`, `websocket`, `manifest` or `other`.
    #[must_use]
    pub fn resource_type(&self) -> &str {
        &self.inner.resource_type
    }

    #[must_use]
    pub fn is_navigation_request(&self) -> bool {
        self.inner.navigation
    }

    /// The response, once it arrived.
    #[must_use]
    pub fn response(&self) -> Option<Response> {
        self.inner.response.lock().ok().and_then(|r| r.clone())
    }

    /// Why the request failed (`net::ERR_...` or the route's abort reason).
    #[must_use]
    pub fn failure(&self) -> Option<String> {
        self.inner.failure.lock().ok().and_then(|f| f.clone())
    }

    /// The request whose redirect led to this one.
    #[must_use]
    pub fn redirected_from(&self) -> Option<Request> {
        self.inner.redirected_from.lock().ok().and_then(|r| r.clone())
    }

    /// The request this one redirected to.
    #[must_use]
    pub fn redirected_to(&self) -> Option<Request> {
        self.inner.redirected_to.lock().ok().and_then(|r| r.clone())
    }
}

pub(crate) struct ResponseInner {
    pub id: u64,
    pub url: String,
    pub status: u16,
    pub status_text: String,
    pub headers: Headers,
    pub from_service_worker: bool,
    pub request: Request,
    /// Set for a response that is already in hand (`route.fetch`).
    pub body: Option<Vec<u8>>,
}

/// A response to a request.
#[derive(Clone)]
pub struct Response {
    pub(crate) inner: Arc<ResponseInner>,
}

impl std::fmt::Debug for Response {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "Response({} {})", self.inner.status, self.inner.url)
    }
}

impl Response {
    #[must_use]
    pub fn url(&self) -> &str {
        &self.inner.url
    }

    #[must_use]
    pub fn status(&self) -> u16 {
        self.inner.status
    }

    #[must_use]
    pub fn status_text(&self) -> &str {
        &self.inner.status_text
    }

    /// Status in the 2xx range.
    #[must_use]
    pub fn ok(&self) -> bool {
        (200..300).contains(&self.inner.status)
    }

    #[must_use]
    pub fn headers(&self) -> &Headers {
        &self.inner.headers
    }

    #[must_use]
    pub fn header(&self, name: &str) -> Option<&str> {
        self.inner.headers.get(&name.to_ascii_lowercase()).map(String::as_str)
    }

    /// A service worker built or took the response.
    #[must_use]
    pub fn from_service_worker(&self) -> bool {
        self.inner.from_service_worker
    }

    #[must_use]
    pub fn request(&self) -> &Request {
        &self.inner.request
    }

    /// The body, as the proxy delivered it.
    pub async fn body(&self) -> Result<Vec<u8>> {
        if let Some(b) = &self.inner.body {
            return Ok(b.clone());
        }
        let r = &self.inner.request.inner;
        let resp = r
            .wire
            .call(&WireRequest::new("vs_net_body").arg(self.inner.id.to_string()).flag_value("session", r.session_id.clone()))
            .await?;
        let line = resp.body.iter().find_map(|l| l.strip_prefix("body ")).unwrap_or_default();
        Ok(unb64(line))
    }

    pub async fn text(&self) -> Result<String> {
        Ok(String::from_utf8_lossy(&self.body().await?).into_owned())
    }

    pub async fn json<T: serde::de::DeserializeOwned>(&self) -> Result<T> {
        serde_json::from_slice(&self.body().await?).map_err(|e| Error::new(ErrorKind::Usage, format!("response.json: {e}")))
    }
}

/// Changes `continue_` or `fallback` make to a request.
#[derive(Debug, Clone, Default)]
pub struct Overrides {
    pub url: Option<String>,
    pub method: Option<String>,
    pub headers: Option<Headers>,
    pub post_data: Option<Vec<u8>>,
}

/// A response a route answers with.
#[derive(Debug, Clone, Default)]
pub struct Fulfill {
    /// Default 200.
    pub status: Option<u16>,
    pub headers: Headers,
    pub content_type: Option<String>,
    pub body: Vec<u8>,
}

impl Fulfill {
    /// A 200 with this body.
    #[must_use]
    pub fn body(body: impl Into<Vec<u8>>) -> Self {
        Self { body: body.into(), ..Self::default() }
    }

    /// A 200 with `value` as JSON.
    #[must_use]
    pub fn json(value: &serde_json::Value) -> Self {
        Self { body: value.to_string().into_bytes(), content_type: Some("application/json".into()), ..Self::default() }
    }

    /// `response` as it came (from `Route::fetch`), to pass on or change.
    #[must_use]
    pub fn from_response(response: &Response) -> Self {
        let mut headers = response.headers().clone();
        // The body may change; the daemon sets its length.
        for h in ["content-length", "content-encoding", "transfer-encoding"] {
            headers.remove(h);
        }
        Self {
            status: Some(response.status()),
            headers,
            content_type: None,
            body: response.inner.body.clone().unwrap_or_default(),
        }
    }

    /// Replace the body with `value` as JSON.
    #[must_use]
    pub fn with_json(mut self, value: &serde_json::Value) -> Self {
        self.body = value.to_string().into_bytes();
        self.content_type = Some("application/json".into());
        self
    }

    /// Replace the body.
    #[must_use]
    pub fn with_body(mut self, body: impl Into<Vec<u8>>) -> Self {
        self.body = body.into();
        self
    }

    #[must_use]
    pub fn status(mut self, status: u16) -> Self {
        self.status = Some(status);
        self
    }

    #[must_use]
    pub fn content_type(mut self, ct: &str) -> Self {
        self.content_type = Some(ct.to_string());
        self
    }

    #[must_use]
    pub fn header(mut self, name: &str, value: &str) -> Self {
        self.headers.insert(name.to_ascii_lowercase(), value.to_string());
        self
    }
}

fn header_lines(h: &Headers) -> String {
    h.iter().map(|(k, v)| format!("{k}: {v}")).collect::<Vec<_>>().join("\n")
}

/// How a held request was settled.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Settled {
    Pending,
    Decided,
    /// The handler fell back: the next handler, or the network, decides.
    FellBack,
}

pub(crate) struct RouteInner {
    pub request: Request,
    pub state: Mutex<Settled>,
    /// What `fallback` added for later handlers.
    pub fallthrough: Mutex<Overrides>,
}

/// A held request a route handler decides: fulfill, continue, abort, or fall back.
#[derive(Clone)]
pub struct Route {
    pub(crate) inner: Arc<RouteInner>,
}

impl Route {
    pub(crate) fn new(request: Request, fallthrough: Overrides) -> Self {
        Self { inner: Arc::new(RouteInner { request, state: Mutex::new(Settled::Pending), fallthrough: Mutex::new(fallthrough) }) }
    }

    #[must_use]
    pub fn request(&self) -> &Request {
        &self.inner.request
    }

    fn take(&self) -> Result<()> {
        let mut s = self.inner.state.lock().map_err(|_| Error::usage("route: poisoned"))?;
        if *s != Settled::Pending {
            return Err(Error::usage("Route is already handled!"));
        }
        *s = Settled::Decided;
        Ok(())
    }

    pub(crate) fn settled(&self) -> Settled {
        self.inner.state.lock().map(|s| *s).unwrap_or(Settled::Decided)
    }

    fn call(&self, primitive: &str) -> WireRequest {
        let r = &self.inner.request.inner;
        WireRequest::new(primitive).arg(r.id.to_string()).flag_value("session", r.session_id.clone())
    }

    fn with_overrides(mut req: WireRequest, o: &Overrides) -> WireRequest {
        if let Some(u) = &o.url {
            req = req.flag_value("url", u.clone());
        }
        if let Some(m) = &o.method {
            req = req.flag_value("method", m.clone());
        }
        if let Some(h) = &o.headers {
            req = req.flag_value("headers", header_lines(h));
        }
        if let Some(b) = &o.post_data {
            req = req.flag_value("body-b64", b64(b));
        }
        req
    }

    fn merged(&self, o: Overrides) -> Overrides {
        let base = self.inner.fallthrough.lock().map(|f| f.clone()).unwrap_or_default();
        Overrides {
            url: o.url.or(base.url),
            method: o.method.or(base.method),
            headers: o.headers.or(base.headers),
            post_data: o.post_data.or(base.post_data),
        }
    }

    /// Answer with `response`; the request never reaches the network.
    pub async fn fulfill(&self, response: Fulfill) -> Result<()> {
        self.take()?;
        let mut headers = response.headers.clone();
        if let Some(ct) = &response.content_type {
            headers.insert("content-type".into(), ct.clone());
        }
        let mut req = self.call("vs_net_fulfill").flag_value("status", response.status.unwrap_or(200).to_string());
        if !headers.is_empty() {
            req = req.flag_value("headers", header_lines(&headers));
        }
        if !response.body.is_empty() {
            req = req.flag_value("body-b64", b64(&response.body));
        }
        self.inner.request.inner.wire.call(&req).await.map(|_| ())
    }

    /// Send the request on, with `overrides` applied.
    pub async fn continue_(&self, overrides: Overrides) -> Result<()> {
        self.take()?;
        let o = self.merged(overrides);
        let req = Self::with_overrides(self.call("vs_net_continue"), &o);
        self.inner.request.inner.wire.call(&req).await.map(|_| ())
    }

    /// Fail the request (`failed` by default, or e.g. `connectionrefused`).
    pub async fn abort(&self, error: Option<&str>) -> Result<()> {
        self.take()?;
        if let Ok(mut f) = self.inner.request.inner.failure.lock() {
            *f = Some(error.unwrap_or("failed").to_string());
        }
        let req = self.call("vs_net_abort").flag_value("error", error.unwrap_or("failed"));
        self.inner.request.inner.wire.call(&req).await.map(|_| ())
    }

    /// Let the next matching handler decide, or the network; `overrides` carry over.
    pub fn fallback(&self, overrides: Overrides) -> Result<()> {
        let mut s = self.inner.state.lock().map_err(|_| Error::usage("route: poisoned"))?;
        if *s != Settled::Pending {
            return Err(Error::usage("Route is already handled!"));
        }
        *s = Settled::FellBack;
        drop(s);
        let merged = self.merged(overrides);
        if let Ok(mut f) = self.inner.fallthrough.lock() {
            *f = merged;
        }
        Ok(())
    }

    /// Perform the request (with `overrides`) and return its response,
    /// without delivering it: the handler then fulfills with it, or changes it.
    pub async fn fetch(&self, overrides: Overrides) -> Result<Response> {
        let o = self.merged(overrides);
        let req = Self::with_overrides(self.call("vs_net_fetch"), &o);
        let resp = self.inner.request.inner.wire.call(&req).await?;
        let mut parsed = parse_response_block(&resp.body);
        let body = resp.body.iter().find_map(|l| l.strip_prefix("body ")).map(unb64).unwrap_or_default();
        parsed.body = Some(body);
        Ok(Response {
            inner: Arc::new(ResponseInner {
                id: self.inner.request.inner.id,
                url: parsed.url,
                status: parsed.status,
                status_text: parsed.status_text,
                headers: parsed.headers,
                from_service_worker: false,
                request: self.inner.request.clone(),
                body: parsed.body,
            }),
        })
    }
}

/// A response block: `res <id> <status> <url> <reason>` and `h` lines.
#[derive(Debug, Default)]
pub(crate) struct ParsedResponse {
    pub id: u64,
    pub status: u16,
    pub url: String,
    pub status_text: String,
    pub headers: Headers,
    pub body: Option<Vec<u8>>,
}

pub(crate) fn parse_response_block(lines: &[String]) -> ParsedResponse {
    let mut out = ParsedResponse::default();
    for line in lines {
        if let Some(rest) = line.strip_prefix("res ") {
            let mut parts = rest.splitn(4, ' ');
            out.id = parts.next().and_then(|s| s.parse().ok()).unwrap_or(0);
            out.status = parts.next().and_then(|s| s.parse().ok()).unwrap_or(0);
            out.url = parts.next().unwrap_or_default().to_string();
            out.status_text = parts.next().unwrap_or_default().to_string();
        } else if let Some(h) = line.strip_prefix("h ") {
            add_header(&mut out.headers, h);
        }
    }
    out
}

pub(crate) fn add_header(headers: &mut Headers, line: &str) {
    let (k, v) = line.split_once(": ").unwrap_or((line, ""));
    let k = k.to_ascii_lowercase();
    match headers.get_mut(&k) {
        Some(prev) => {
            prev.push_str(", ");
            prev.push_str(v);
        }
        None => {
            headers.insert(k, v.to_string());
        }
    }
}

/// One event of the session stream, parsed (vibesurfer PRIMITIVES.md 19b).
#[derive(Debug, Clone, PartialEq)]
pub(crate) enum StreamEvent {
    Req { id: u64, method: String, url: String, kind: String, nav: bool, main_frame: bool, headers: Headers, body: Option<Vec<u8>> },
    Res { id: u64, status: u16, url: String, reason: String, headers: Headers },
    Fin { id: u64 },
    Fail { id: u64, error: String },
    Page { opener: String, page: String, url: String },
    Close { page: String },
    Crash { page: String },
    Dialog { page: String, id: u64, kind: String, message: String, default: String },
    /// Page events, as JSON.
    Ev { page: String, events: Vec<serde_json::Value> },
    /// A response a service worker built (base64 JSON).
    Sw { info: serde_json::Value },
    /// A file the page saved, captured by the daemon.
    Download { page: String, id: u64, filename: String, size: u64, mime: String, url: String, error: Option<String> },
}

fn field<'a>(parts: &[&'a str], key: &str) -> Option<&'a str> {
    parts.iter().find_map(|p| p.strip_prefix(key)?.strip_prefix('='))
}

/// Split a `vs_net_poll` body into events.
pub(crate) fn parse_stream(lines: &[String]) -> Vec<StreamEvent> {
    let mut out: Vec<StreamEvent> = Vec::new();
    for line in lines {
        if let Some(h) = line.strip_prefix("h ") {
            match out.last_mut() {
                Some(StreamEvent::Req { headers, .. } | StreamEvent::Res { headers, .. }) => add_header(headers, h),
                _ => {}
            }
            continue;
        }
        if let Some(b) = line.strip_prefix("body ") {
            if let Some(StreamEvent::Req { body, .. }) = out.last_mut() {
                *body = Some(unb64(b));
            }
            continue;
        }
        let parts: Vec<&str> = line.split(' ').collect();
        let num = |i: usize| parts.get(i).and_then(|s| s.parse::<u64>().ok()).unwrap_or(0);
        let text = |i: usize| parts.get(i).copied().unwrap_or_default().to_string();
        let ev = match parts.first().copied() {
            Some("req") => StreamEvent::Req {
                id: num(1),
                method: text(2),
                url: text(3),
                kind: field(&parts, "type").unwrap_or("other").to_string(),
                nav: field(&parts, "nav") == Some("1"),
                main_frame: field(&parts, "frame") != Some("sub"),
                headers: Headers::new(),
                body: None,
            },
            Some("res") => StreamEvent::Res {
                id: num(1),
                status: u16::try_from(num(2)).unwrap_or(0),
                url: text(3),
                reason: parts.get(4..).map(|r| r.join(" ")).unwrap_or_default(),
                headers: Headers::new(),
            },
            Some("fin") => StreamEvent::Fin { id: num(1) },
            Some("fail") => StreamEvent::Fail { id: num(1), error: parts.get(2..).map(|r| r.join(" ")).unwrap_or_default() },
            Some("page") => StreamEvent::Page { opener: text(1), page: text(2), url: text(3) },
            Some("close") => StreamEvent::Close { page: text(1) },
            Some("crash") => StreamEvent::Crash { page: text(1) },
            Some("dialog") => StreamEvent::Dialog {
                page: text(1),
                id: num(2),
                kind: text(3),
                message: String::from_utf8_lossy(&unb64(&text(4))).into_owned(),
                default: String::from_utf8_lossy(&unb64(&text(5))).into_owned(),
            },
            Some("ev") => StreamEvent::Ev { page: text(1), events: serde_json::from_slice(&unb64(&text(2))).unwrap_or_default() },
            Some("sw") => StreamEvent::Sw { info: serde_json::from_slice(&unb64(&text(1))).unwrap_or_default() },
            Some("download") => {
                let s = |i: usize| String::from_utf8_lossy(&unb64(&text(i))).into_owned();
                StreamEvent::Download {
                    page: text(1),
                    id: num(2),
                    filename: s(3),
                    size: num(4),
                    mime: s(5),
                    url: s(6),
                    error: field(&parts, "err").map(|e| String::from_utf8_lossy(&unb64(e)).into_owned()),
                }
            }
            _ => continue,
        };
        out.push(ev);
    }
    out
}

/// A URL matcher for routes and waits: an exact URL, a `**` glob, or a pattern.
#[derive(Debug, Clone)]
pub(crate) struct UrlMatcher {
    exact: Option<String>,
    re: Option<regex::Regex>,
}

impl UrlMatcher {
    /// `m` against the base URL when it is a relative glob or URL.
    pub(crate) fn new(m: &TextMatch, resolve: impl Fn(&str) -> String) -> Result<Self> {
        match m {
            TextMatch::Regex { source, flags } => {
                let pattern = if flags.contains('i') { format!("(?i){source}") } else { source.clone() };
                let re = regex::Regex::new(&pattern).map_err(|e| Error::usage(format!("bad URL pattern /{source}/{flags}: {e}")))?;
                Ok(Self { exact: None, re: Some(re) })
            }
            TextMatch::Text(s) => {
                let pattern = if s.starts_with('*') || s.contains("://") { s.clone() } else { resolve(s) };
                if pattern.contains(['*', '{']) {
                    let re = regex::Regex::new(&crate::navigation::glob_to_regex(&pattern)).map_err(|e| Error::usage(format!("bad URL glob {s}: {e}")))?;
                    Ok(Self { exact: None, re: Some(re) })
                } else {
                    Ok(Self { exact: Some(pattern), re: None })
                }
            }
        }
    }

    pub(crate) fn matches(&self, url: &str) -> bool {
        match (&self.exact, &self.re) {
            (Some(e), _) => e == url,
            (None, Some(re)) => re.is_match(url),
            _ => false,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn stream_lines_parse_into_events() {
        let lines: Vec<String> = [
            "req 3 GET http://h/a.png type=image nav=0",
            "h Accept: image/*",
            "res 3 200 http://h/a.png OK",
            "h Content-Type: image/png",
            "h Set-Cookie: a=1",
            "h Set-Cookie: b=2",
            "fin 3 size=10",
            "page p_1 p_2 http://h/child.html",
            "dialog p_1 7 confirm aGk= ",
        ]
        .iter()
        .map(|s| (*s).to_string())
        .collect();
        let ev = parse_stream(&lines);
        assert!(matches!(&ev[0], StreamEvent::Req { id: 3, kind, nav: false, headers, .. } if kind == "image" && headers["accept"] == "image/*"));
        assert!(matches!(&ev[1], StreamEvent::Res { status: 200, headers, .. } if headers["set-cookie"] == "a=1, b=2"));
        assert_eq!(ev[2], StreamEvent::Fin { id: 3 });
        assert!(matches!(&ev[3], StreamEvent::Page { opener, page, .. } if opener == "p_1" && page == "p_2"));
        assert!(matches!(&ev[4], StreamEvent::Dialog { id: 7, kind, message, .. } if kind == "confirm" && message == "hi"));
    }

    #[test]
    fn url_matchers_take_globs_patterns_and_urls() {
        let resolve = |s: &str| format!("http://h{s}");
        assert!(UrlMatcher::new(&"**/api/*".into(), resolve).unwrap().matches("http://h/api/items"));
        assert!(!UrlMatcher::new(&"**/api/*".into(), resolve).unwrap().matches("http://h/api/a/b"));
        assert!(UrlMatcher::new(&"/x".into(), resolve).unwrap().matches("http://h/x"));
        assert!(UrlMatcher::new(&crate::re_flags("ITEMS$", "i"), resolve).unwrap().matches("http://h/api/items"));
    }
}
