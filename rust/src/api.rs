//! API requests (Playwright's `APIRequestContext`): HTTP from the
//! daemon (`vs_request`), which follows redirects and keeps cookies.
//! `page.request()` and `context.request()` share the context's jar with
//! its pages, both ways; `request::new_context` has a jar of its own.

use std::sync::atomic::AtomicU64;

use base64::Engine as _;
use serde::de::DeserializeOwned;
use serde_json::{json, Value};
use vs_protocol::Request as WireRequest;

use crate::browser::Browser;
use crate::context::BrowserContext;
use crate::cookies::Cookie;
use crate::error::{Error, Result};
use crate::net::{parse_response_block, Headers};
use crate::storage::StorageState;

/// What a request carries besides its method and URL.
#[derive(Debug, Clone, Default)]
pub struct RequestOptions {
    pub headers: Vec<(String, String)>,
    /// A raw body.
    pub data: Option<Vec<u8>>,
    /// A JSON body (sets `Content-Type: application/json`).
    pub json: Option<Value>,
    /// Form fields, URL-encoded (sets `Content-Type`).
    pub form: Vec<(String, String)>,
    /// Redirects to follow (default 20; 0 returns the first response).
    pub max_redirects: Option<u32>,
}

/// A response to an API request, body included.
#[derive(Debug, Clone)]
pub struct ApiResponse {
    status: u16,
    status_text: String,
    url: String,
    headers: Headers,
    body: Vec<u8>,
}

impl ApiResponse {
    #[must_use]
    pub fn status(&self) -> u16 {
        self.status
    }

    #[must_use]
    pub fn status_text(&self) -> &str {
        &self.status_text
    }

    /// 2xx.
    #[must_use]
    pub fn ok(&self) -> bool {
        (200..300).contains(&self.status)
    }

    /// The URL that answered, after redirects.
    #[must_use]
    pub fn url(&self) -> &str {
        &self.url
    }

    #[must_use]
    pub fn headers(&self) -> &Headers {
        &self.headers
    }

    #[must_use]
    pub fn body(&self) -> &[u8] {
        &self.body
    }

    #[must_use]
    pub fn text(&self) -> String {
        String::from_utf8_lossy(&self.body).into_owned()
    }

    pub fn json<T: DeserializeOwned>(&self) -> Result<T> {
        serde_json::from_slice(&self.body).map_err(|e| Error::usage(format!("apiResponse.json: {e}")))
    }
}

enum Jar {
    /// The context's jar, through one of its pages.
    Context(BrowserContext),
    /// A jar in the daemon, by name; dropped with the request context.
    Named(String),
}

/// Sends API requests. Cheap to clone.
#[derive(Clone)]
pub struct ApiRequestContext {
    inner: std::sync::Arc<ApiInner>,
}

struct ApiInner {
    browser: Browser,
    jar: Jar,
    base_url: Option<String>,
    extra_headers: Vec<(String, String)>,
    /// `request::new_context` launched the browser for it.
    owns_browser: bool,
}

/// Options for [`request::new_context`].
#[derive(Debug, Clone, Default)]
pub struct ApiContextOptions {
    pub base_url: Option<String>,
    pub extra_http_headers: Vec<(String, String)>,
    pub storage_state: Option<StorageState>,
}

static JAR_SEQ: AtomicU64 = AtomicU64::new(1);

fn percent(s: &str) -> String {
    s.bytes()
        .map(|b| match b {
            b'A'..=b'Z' | b'a'..=b'z' | b'0'..=b'9' | b'-' | b'_' | b'.' | b'~' => (b as char).to_string(),
            b' ' => "+".to_string(),
            _ => format!("%{b:02X}"),
        })
        .collect()
}

impl ApiRequestContext {
    fn url(&self, url: &str) -> String {
        crate::page::resolve_against(self.inner.base_url.as_deref(), url)
    }

    /// Send a request; `method` is GET, POST, ...
    pub async fn fetch(&self, method: &str, url: &str, options: RequestOptions) -> Result<ApiResponse> {
        let url = self.url(url);
        let mut headers = self.inner.extra_headers.clone();
        let mut body = options.data.clone();
        if let Some(j) = &options.json {
            headers.push(("content-type".into(), "application/json".into()));
            body = Some(j.to_string().into_bytes());
        } else if !options.form.is_empty() {
            headers.push(("content-type".into(), "application/x-www-form-urlencoded".into()));
            body = Some(options.form.iter().map(|(k, v)| format!("{}={}", percent(k), percent(v))).collect::<Vec<_>>().join("&").into_bytes());
        }
        for (k, v) in options.headers {
            headers.retain(|(n, _)| !n.eq_ignore_ascii_case(&k));
            headers.push((k, v));
        }
        let mut spec = json!({ "method": method.to_ascii_uppercase(), "url": url, "headers": headers });
        if let Some(b) = body {
            spec["body"] = json!(base64::engine::general_purpose::STANDARD.encode(b));
        }
        if let Some(n) = options.max_redirects {
            spec["maxRedirects"] = json!(n);
        }
        let b = &self.inner.browser.inner;
        let mut req = WireRequest::new("vs_request")
            .arg("fetch")
            .arg(base64::engine::general_purpose::STANDARD.encode(spec.to_string()));
        req = match &self.inner.jar {
            Jar::Context(ctx) => req.flag_value("session", ctx.inner.session_id.clone()).flag_value("page", ctx.jar_page().await?),
            Jar::Named(name) => req.flag_value("session", b.session_id.clone()).flag_value("jar", name.clone()),
        };
        let resp = b.wire.call(&req).await?;
        let block = parse_response_block(&resp.body);
        let body = resp
            .body
            .iter()
            .find_map(|l| l.strip_prefix("body "))
            .and_then(|s| base64::engine::general_purpose::STANDARD.decode(s.trim()).ok())
            .unwrap_or_default();
        Ok(ApiResponse { status: block.status, status_text: block.status_text, url: block.url, headers: block.headers, body })
    }

    pub async fn get(&self, url: &str) -> Result<ApiResponse> {
        self.fetch("GET", url, RequestOptions::default()).await
    }

    pub async fn head(&self, url: &str) -> Result<ApiResponse> {
        self.fetch("HEAD", url, RequestOptions::default()).await
    }

    pub async fn post(&self, url: &str, options: RequestOptions) -> Result<ApiResponse> {
        self.fetch("POST", url, options).await
    }

    pub async fn put(&self, url: &str, options: RequestOptions) -> Result<ApiResponse> {
        self.fetch("PUT", url, options).await
    }

    pub async fn patch(&self, url: &str, options: RequestOptions) -> Result<ApiResponse> {
        self.fetch("PATCH", url, options).await
    }

    pub async fn delete(&self, url: &str) -> Result<ApiResponse> {
        self.fetch("DELETE", url, RequestOptions::default()).await
    }

    /// The jar's cookies (a request context has no storage of its own).
    pub async fn storage_state(&self) -> Result<StorageState> {
        let cookies = match &self.inner.jar {
            Jar::Context(ctx) => ctx.cookies(&[]).await?,
            Jar::Named(name) => {
                let req = WireRequest::new("vs_request").arg("jar").arg(name.clone()).arg("list");
                let resp = self.inner.browser.inner.wire.call(&req).await?;
                jar_cookies(resp.body.first().map_or("[]", String::as_str))
            }
        };
        Ok(StorageState { cookies, origins: Vec::new() })
    }

    /// Drop the jar (and the browser `request::new_context` launched).
    pub async fn dispose(&self) -> Result<()> {
        if let Jar::Named(name) = &self.inner.jar {
            let req = WireRequest::new("vs_request").arg("jar").arg(name.clone()).arg("drop");
            let _ = self.inner.browser.inner.wire.call(&req).await;
        }
        if self.inner.owns_browser {
            self.inner.browser.close().await?;
        }
        Ok(())
    }
}

/// The daemon's jar JSON (`vs_cookies`' shape) as cookies.
fn jar_cookies(json: &str) -> Vec<Cookie> {
    #[derive(serde::Deserialize)]
    struct Wire {
        name: String,
        value: String,
        domain: String,
        path: String,
        #[serde(default)]
        expires_unix: Option<i64>,
        #[serde(default)]
        secure: bool,
        #[serde(default)]
        http_only: bool,
        #[serde(default)]
        same_site: Option<String>,
    }
    let list: Vec<Wire> = serde_json::from_str(json).unwrap_or_default();
    list.into_iter()
        .map(|c| Cookie {
            name: c.name,
            value: c.value,
            domain: c.domain,
            path: c.path,
            expires: c.expires_unix.unwrap_or(-1),
            http_only: c.http_only,
            secure: c.secure,
            same_site: match c.same_site.unwrap_or_default().to_ascii_lowercase().as_str() {
                "strict" => "Strict".into(),
                "lax" => "Lax".into(),
                _ => "None".into(),
            },
        })
        .collect()
}

impl BrowserContext {
    /// API requests that share this context's cookies.
    #[must_use]
    pub fn request(&self) -> ApiRequestContext {
        ApiRequestContext {
            inner: std::sync::Arc::new(ApiInner {
                browser: self.inner.browser.clone(),
                jar: Jar::Context(self.clone()),
                base_url: self.inner.browser.inner.options.base_url.clone(),
                extra_headers: Vec::new(),
                owns_browser: false,
            }),
        }
    }
}

impl crate::page::Page {
    /// API requests that share the page's context cookies.
    #[must_use]
    pub fn request(&self) -> ApiRequestContext {
        self.inner.context.request()
    }
}

/// `request.newContext`: API requests with a jar of their own.
pub mod request {
    use super::{ApiContextOptions, ApiInner, ApiRequestContext, Jar, JAR_SEQ};
    use crate::browser::{Browser, LaunchOptions};
    use crate::error::Result;
    use std::sync::atomic::Ordering;

    pub async fn new_context(options: ApiContextOptions) -> Result<ApiRequestContext> {
        let browser = Browser::launch(LaunchOptions { base_url: options.base_url.clone(), ..LaunchOptions::default() }).await?;
        let name = format!("api-{}-{}", std::process::id(), JAR_SEQ.fetch_add(1, Ordering::Relaxed));
        let ctx = ApiRequestContext {
            inner: std::sync::Arc::new(ApiInner {
                browser,
                jar: Jar::Named(name.clone()),
                base_url: options.base_url,
                extra_headers: options.extra_http_headers,
                owns_browser: true,
            }),
        };
        if let Some(state) = options.storage_state {
            super::set_named(&ctx, &name, &state.cookies).await?;
        }
        Ok(ctx)
    }
}

async fn set_named(ctx: &ApiRequestContext, name: &str, cookies: &[Cookie]) -> Result<()> {
    let wire: Vec<Value> = cookies
        .iter()
        .map(|c| {
            json!({ "name": c.name, "value": c.value, "domain": c.domain, "path": c.path,
                "expires_unix": (c.expires > 0).then_some(c.expires), "secure": c.secure,
                "http_only": c.http_only, "same_site": c.same_site })
        })
        .collect();
    let req = WireRequest::new("vs_request")
        .arg("jar")
        .arg(name)
        .arg("set")
        .arg(base64::engine::general_purpose::STANDARD.encode(Value::Array(wire).to_string()));
    ctx.inner.browser.inner.wire.call(&req).await.map(|_| ())
}
