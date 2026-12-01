//! Calls into vibesurfer's page engine: `vs_engine` for one call,
//! `vs_locate` for a locator request the daemon may wait on.

use std::time::{Duration, Instant};

use serde::Deserialize;
use serde_json::{json, Value};
use vs_protocol::Request;

use crate::error::{Error, ErrorKind, Result};
use crate::page::PageInner;
use crate::serialize::decode;

/// The longest single vs_locate wait; longer ones are several, so each
/// stays inside the wire's request timeout.
const LOCATE_CHUNK: Duration = Duration::from_secs(30);

/// A page error as the engine reports it.
#[derive(Debug, Clone, Deserialize, Default)]
pub(crate) struct PageError {
    #[serde(default)]
    pub name: Option<String>,
    #[serde(default)]
    pub message: String,
}

impl PageError {
    /// As Playwright prints a page exception: "TypeError: Load failed".
    fn into_error(self) -> Error {
        let message = match self.name.as_deref() {
            Some(n) if n != "Error" && !n.is_empty() => format!("{n}: {}", self.message),
            _ => self.message,
        };
        Error::new(ErrorKind::Page, message)
    }
}

/// What `vs_locate` answers (vibesurfer docs/PRIMITIVES.md 19c).
#[derive(Debug, Clone, Deserialize, Default)]
pub(crate) struct LocateReply {
    #[serde(default)]
    pub k: Option<String>,
    /// The op's result, decoded.
    #[serde(default)]
    pub v: Value,
    #[serde(default)]
    pub n: Option<u64>,
    /// Preview of the element.
    #[serde(default)]
    pub p: Option<String>,
    /// Why the element was not ready.
    #[serde(default)]
    pub why: Option<String>,
    #[serde(default)]
    pub strict: Vec<String>,
    /// The handler whose locator showed up.
    #[serde(default)]
    pub i: Option<usize>,
    #[serde(default)]
    pub timeout: bool,
    /// An assertion's last reading, decoded.
    #[serde(default)]
    pub sample: Value,
    #[serde(default)]
    pub clicks: Option<u32>,
    #[serde(default)]
    pub u: Option<String>,
    #[serde(default)]
    pub e: Option<PageError>,
    #[serde(default)]
    pub gone: bool,
    /// With a click: the page's token after it, and its tree change.
    #[serde(skip)]
    pub token: String,
    #[serde(skip)]
    pub change: Vec<String>,
}

impl LocateReply {
    pub(crate) fn is(&self, k: &str) -> bool {
        self.k.as_deref() == Some(k)
    }
}

/// A locator request: the chain in wire form, an op and its arguments.
#[derive(Debug, Clone)]
pub(crate) struct LocateRequest {
    pub steps: Value,
    pub op: &'static str,
    pub args: Value,
    pub many: bool,
    pub first: bool,
}

impl LocateRequest {
    pub(crate) fn new(steps: Value, op: &'static str, args: Value) -> Self {
        Self { steps, op, args, many: false, first: false }
    }

    pub(crate) fn many(mut self) -> Self {
        self.many = true;
        self
    }

    pub(crate) fn first(mut self) -> Self {
        self.first = true;
        self
    }
}

/// How a locate call runs.
#[derive(Debug, Clone, Default)]
pub(crate) struct LocateOptions {
    /// A function source the op calls.
    pub func: Option<String>,
    pub wait: bool,
    /// Zero waits without a limit.
    pub timeout: Duration,
    /// Locator chains whose appearance interrupts the wait.
    pub handlers: Vec<Value>,
    /// Click the found point (op clickPoint).
    pub click: Option<Value>,
}

fn gone() -> Error {
    Error::new(ErrorKind::ContextDestroyed, "Execution context was destroyed, most likely because of a navigation")
}

impl PageInner {
    /// Run `body` (an expression that may use the engine as `E`) in the
    /// page, or the subframe with URL `frame`; its value, decoded.
    pub(crate) async fn engine_call(&self, body: &str, frame: Option<&str>) -> Result<Value> {
        let page_id = self.ensure_open().await?;
        let mut req = Request::new("vs_engine").arg(page_id).arg(body).flag_value("session", self.session_id.clone());
        if let Some(f) = frame {
            req = req.flag_value("frame", f);
        }
        let resp = self.wire.call(&req).await?;
        let line = resp.result_line().ok_or_else(|| Error::new(ErrorKind::Daemon, "vs_engine sent no result"))?;
        let mut r: Value = serde_json::from_str(line)?;
        if r.is_null() || r.get("gone").and_then(Value::as_bool) == Some(true) {
            return Err(gone());
        }
        if frame.is_none() {
            if let Some(u) = r.get("u").and_then(Value::as_str) {
                self.note_location(u);
            }
        }
        if let Some(e) = r.get("e") {
            let e: PageError = serde_json::from_value(e.clone()).unwrap_or_default();
            return Err(e.into_error());
        }
        Ok(decode(r.get_mut("v").map_or(&Value::Null, |v| &*v)))
    }

    /// One locator request; with `wait`, the daemon retries until the
    /// element is ready (see [`LocateReply`]).
    pub(crate) async fn locate(&self, req: &LocateRequest, opts: &LocateOptions) -> Result<LocateReply> {
        let page_id = self.ensure_open().await?;
        let deadline = (!opts.timeout.is_zero()).then(|| Instant::now() + opts.timeout);
        loop {
            let chunk = deadline.map_or(LOCATE_CHUNK, |d| d.saturating_duration_since(Instant::now()).clamp(Duration::from_millis(1), LOCATE_CHUNK));
            let mut body = json!({ "steps": req.steps, "op": req.op, "args": req.args, "wait": opts.wait });
            if req.many {
                body["many"] = json!(true);
            }
            if req.first {
                body["first"] = json!(true);
            }
            if let Some(f) = &opts.func {
                body["fn"] = json!(f);
            }
            if !opts.handlers.is_empty() {
                body["handlers"] = json!(opts.handlers);
            }
            if let Some(c) = &opts.click {
                body["click"] = c.clone();
            }
            let timeout = if opts.wait { chunk.as_millis() } else { 0 };
            let call = Request::new("vs_locate")
                .arg(page_id.clone())
                .arg(body.to_string())
                .flag_value("session", self.session_id.clone())
                .flag_value("timeout", timeout.to_string());
            let resp = self.wire.call(&call).await?;
            let line = resp.result_line().ok_or_else(|| Error::new(ErrorKind::Daemon, "vs_locate sent no result"))?;
            let mut r: LocateReply = serde_json::from_str(line)?;
            if r.gone {
                return Err(gone());
            }
            if let Some(u) = &r.u {
                self.note_location(u);
            }
            if let Some(e) = r.e.take() {
                return Err(e.into_error());
            }
            r.v = decode(&r.v);
            r.sample = decode(&r.sample);
            if r.clicks.is_some() {
                r.token.clone_from(&resp.token);
                r.change = resp.after_result().to_vec();
            }
            // A chunk of a longer wait ran out: wait on.
            if r.timeout && deadline.is_none_or(|d| Instant::now() < d) {
                continue;
            }
            return Ok(r);
        }
    }
}
