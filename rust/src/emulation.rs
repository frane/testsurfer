//! Context and media emulation: Playwright's context options, done by
//! the daemon (`vs_emulate`). The page side runs at each document's
//! start; headers, credentials, offline and script policy are done by
//! the session's proxy.

use base64::Engine as _;
use serde_json::{json, Map, Value};
use vs_protocol::Request;

use crate::context::{BrowserContext, ContextOptions};
use crate::error::Result;
use crate::page::Page;

/// A position `navigator.geolocation` reports.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Geolocation {
    pub latitude: f64,
    pub longitude: f64,
    pub accuracy: Option<f64>,
}

impl Geolocation {
    #[must_use]
    pub fn new(latitude: f64, longitude: f64) -> Self {
        Self { latitude, longitude, accuracy: None }
    }

    fn json(self) -> Value {
        json!({ "latitude": self.latitude, "longitude": self.longitude, "accuracy": self.accuracy.unwrap_or(0.0) })
    }
}

/// Credentials for HTTP authentication, sent to `origin` (every origin when `None`).
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct HttpCredentials {
    pub username: String,
    pub password: String,
    pub origin: Option<String>,
}

/// Media features, as `page.emulateMedia` takes them. `None` leaves one as it is.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Media {
    /// `screen` or `print`.
    pub media: Option<String>,
    /// `light`, `dark` or `no-preference`.
    pub color_scheme: Option<String>,
    /// `reduce` or `no-preference`.
    pub reduced_motion: Option<String>,
    /// `active` or `none`.
    pub forced_colors: Option<String>,
    /// `more` or `no-preference`.
    pub contrast: Option<String>,
}

impl Media {
    fn fields(&self, out: &mut Map<String, Value>) {
        for (k, v) in [
            ("media", &self.media),
            ("colorScheme", &self.color_scheme),
            ("reducedMotion", &self.reduced_motion),
            ("forcedColors", &self.forced_colors),
            ("contrast", &self.contrast),
        ] {
            if let Some(v) = v {
                out.insert(k.into(), json!(v));
            }
        }
    }
}

/// The `vs_emulate` options a new context starts with.
pub(crate) fn initial(o: &ContextOptions) -> Map<String, Value> {
    let mut m = Map::new();
    let mut text = |k: &str, v: &Option<String>| {
        if let Some(v) = v {
            m.insert(k.into(), json!(v));
        }
    };
    text("userAgent", &o.user_agent);
    text("locale", &o.locale);
    text("timezoneId", &o.timezone_id);
    if o.has_touch || o.is_mobile {
        m.insert("hasTouch".into(), json!(true));
    }
    if o.is_mobile {
        m.insert("isMobile".into(), json!(true));
    }
    if !o.java_script_enabled {
        m.insert("javaScriptEnabled".into(), json!(false));
    }
    if o.bypass_csp {
        m.insert("bypassCSP".into(), json!(true));
    }
    if let Some(g) = o.geolocation {
        m.insert("geolocation".into(), g.json());
    }
    if !o.permissions.is_empty() {
        m.insert("permissions".into(), json!(o.permissions));
    }
    if o.offline {
        m.insert("offline".into(), json!(true));
    }
    if !o.extra_http_headers.is_empty() {
        m.insert("extraHTTPHeaders".into(), headers(&o.extra_http_headers));
    }
    if let Some(c) = &o.http_credentials {
        m.insert("httpCredentials".into(), credentials(c));
    }
    o.media.fields(&mut m);
    m
}

fn headers(h: &[(String, String)]) -> Value {
    Value::Object(h.iter().map(|(k, v)| (k.to_ascii_lowercase(), json!(v))).collect())
}

fn credentials(c: &HttpCredentials) -> Value {
    json!({ "username": c.username, "password": c.password, "origin": c.origin })
}

impl BrowserContext {
    pub(crate) async fn emulate(&self, cfg: Map<String, Value>) -> Result<()> {
        if cfg.is_empty() {
            return Ok(());
        }
        let req = Request::new("vs_emulate")
            .arg(base64::engine::general_purpose::STANDARD.encode(Value::Object(cfg).to_string()))
            .flag_value("session", self.inner.session_id.clone());
        self.inner.browser.inner.wire.call(&req).await.map(|_| ())
    }

    fn set(key: &str, v: Value) -> Map<String, Value> {
        let mut m = Map::new();
        m.insert(key.into(), v);
        m
    }

    /// Fail every request, and report `navigator.onLine` false, while `offline`.
    pub async fn set_offline(&self, offline: bool) -> Result<()> {
        self.emulate(Self::set("offline", json!(offline))).await
    }

    /// The position `navigator.geolocation` reports; `None` makes it unavailable.
    pub async fn set_geolocation(&self, geolocation: Option<Geolocation>) -> Result<()> {
        self.emulate(Self::set("geolocation", geolocation.map_or(Value::Null, Geolocation::json))).await
    }

    /// Grant permissions (`geolocation`, `notifications`, ...), as `navigator.permissions` reports them.
    pub async fn grant_permissions(&self, permissions: &[&str]) -> Result<()> {
        let mut all = self.inner.granted.lock().map(|g| g.clone()).unwrap_or_default();
        for p in permissions {
            if !all.iter().any(|g| g == p) {
                all.push((*p).to_string());
            }
        }
        if let Ok(mut g) = self.inner.granted.lock() {
            g.clone_from(&all);
        }
        self.emulate(Self::set("permissions", json!(all))).await
    }

    pub async fn clear_permissions(&self) -> Result<()> {
        if let Ok(mut g) = self.inner.granted.lock() {
            g.clear();
        }
        self.emulate(Self::set("permissions", json!([]))).await
    }

    /// Headers every request of the context carries.
    pub async fn set_extra_http_headers(&self, headers_: &[(&str, &str)]) -> Result<()> {
        let h: Vec<(String, String)> = headers_.iter().map(|(k, v)| ((*k).to_string(), (*v).to_string())).collect();
        self.emulate(Self::set("extraHTTPHeaders", headers(&h))).await
    }

    /// Credentials for HTTP authentication; `None` stops sending them.
    pub async fn set_http_credentials(&self, c: Option<HttpCredentials>) -> Result<()> {
        self.emulate(Self::set("httpCredentials", c.as_ref().map_or(Value::Null, credentials))).await
    }
}

impl Page {
    /// Emulate media features for this page (`page.emulateMedia`).
    pub async fn emulate_media(&self, media: Media) -> Result<()> {
        let mut cfg = Map::new();
        media.fields(&mut cfg);
        if cfg.is_empty() {
            return Ok(());
        }
        let page_id = self.inner.ensure_open().await?;
        let req = Request::new("vs_emulate")
            .arg(base64::engine::general_purpose::STANDARD.encode(Value::Object(cfg).to_string()))
            .flag_value("session", self.inner.session_id.clone())
            .flag_value("page", page_id);
        self.inner.wire.call(&req).await.map(|_| ())
    }
}
