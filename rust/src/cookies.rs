//! Cookies of a context, read and written in the engine's jar
//! (`vs_cookies`), HttpOnly ones included.

use std::time::{SystemTime, UNIX_EPOCH};

use base64::Engine as _;
use serde::{Deserialize, Serialize};
use vs_protocol::Request;

use crate::context::BrowserContext;
use crate::error::{Error, Result};

/// A cookie, as Playwright reports one (and saves it in a storage state).
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Cookie {
    pub name: String,
    pub value: String,
    pub domain: String,
    pub path: String,
    /// Unix seconds; -1 for a session cookie.
    pub expires: i64,
    pub http_only: bool,
    pub secure: bool,
    /// `Strict`, `Lax` or `None`.
    pub same_site: String,
}

/// A cookie to add: with a `url`, or a `domain` and `path`.
#[derive(Debug, Clone, Default)]
pub struct NewCookie {
    pub name: String,
    pub value: String,
    pub url: Option<String>,
    pub domain: Option<String>,
    pub path: Option<String>,
    /// Unix seconds; none for a session cookie.
    pub expires: Option<i64>,
    pub http_only: bool,
    pub secure: Option<bool>,
    pub same_site: Option<String>,
}

impl From<&Cookie> for NewCookie {
    fn from(c: &Cookie) -> Self {
        Self {
            name: c.name.clone(),
            value: c.value.clone(),
            url: None,
            domain: Some(c.domain.clone()),
            path: Some(c.path.clone()),
            expires: (c.expires > 0).then_some(c.expires),
            http_only: c.http_only,
            secure: Some(c.secure),
            same_site: Some(c.same_site.clone()),
        }
    }
}

impl NewCookie {
    /// A cookie for `url`.
    #[must_use]
    pub fn for_url(name: &str, value: &str, url: &str) -> Self {
        Self { name: name.into(), value: value.into(), url: Some(url.into()), ..Self::default() }
    }
}

/// Which cookies `clear_cookies` removes; empty clears all.
#[derive(Debug, Clone, Default)]
pub struct CookieFilter {
    pub name: Option<String>,
    pub domain: Option<String>,
    pub path: Option<String>,
}

#[derive(Debug, Serialize, Deserialize)]
struct WireCookie {
    name: String,
    value: String,
    domain: String,
    path: String,
    #[serde(skip_serializing_if = "Option::is_none", default)]
    expires_unix: Option<i64>,
    secure: bool,
    http_only: bool,
    #[serde(skip_serializing_if = "Option::is_none", default)]
    same_site: Option<String>,
}

impl From<WireCookie> for Cookie {
    fn from(c: WireCookie) -> Self {
        let ss = c.same_site.unwrap_or_default().to_ascii_lowercase();
        Self {
            name: c.name,
            value: c.value,
            domain: c.domain,
            path: if c.path.is_empty() { "/".into() } else { c.path },
            expires: c.expires_unix.unwrap_or(-1),
            http_only: c.http_only,
            secure: c.secure,
            same_site: match ss.as_str() {
                "strict" => "Strict".into(),
                "lax" => "Lax".into(),
                _ => "None".into(),
            },
        }
    }
}

/// The scheme, lowercase host and path of a URL.
fn url_parts(url: &str) -> Option<(String, String, String)> {
    let (scheme, rest) = url.split_once("://")?;
    let end = rest.find(['/', '?', '#']).unwrap_or(rest.len());
    let authority = &rest[..end];
    let host = authority.rsplit_once('@').map_or(authority, |(_, h)| h);
    let host = if host.starts_with('[') { host.split_inclusive(']').next().unwrap_or(host) } else { host.split(':').next().unwrap_or(host) };
    let path_end = rest[end..].find(['?', '#']).map_or(rest.len(), |i| end + i);
    let path = if end == path_end { "/".to_string() } else { rest[end..path_end].to_string() };
    Some((scheme.to_ascii_lowercase(), host.to_ascii_lowercase(), path))
}

fn to_wire(c: &NewCookie) -> Result<WireCookie> {
    let parts = c.url.as_deref().and_then(url_parts);
    let domain = c.domain.clone().or_else(|| parts.as_ref().map(|p| p.1.clone())).ok_or_else(|| Error::usage("browserContext.addCookies: a cookie needs url or domain"))?;
    let path = c.path.clone().unwrap_or_else(|| match &parts {
        Some((_, _, p)) => p.rfind('/').map_or("/".to_string(), |i| p[..=i].to_string()),
        None => "/".into(),
    });
    Ok(WireCookie {
        name: c.name.clone(),
        value: c.value.clone(),
        domain,
        path,
        expires_unix: c.expires.filter(|e| *e > 0),
        secure: c.secure.unwrap_or_else(|| parts.as_ref().is_some_and(|p| p.0 == "https")),
        http_only: c.http_only,
        same_site: c.same_site.clone(),
    })
}

/// Whether `c` goes with a request to `url` (RFC 6265 domain, path and secure rules).
fn goes_with(c: &Cookie, url: &str) -> bool {
    let Some((scheme, host, path)) = url_parts(url) else { return false };
    let d = c.domain.to_ascii_lowercase();
    let domain_ok = match d.strip_prefix('.') {
        Some(bare) => host == bare || host.ends_with(&d),
        None => host == d,
    };
    let path_ok = path == c.path || (path.starts_with(&c.path) && (c.path.ends_with('/') || path[c.path.len()..].starts_with('/')));
    let loopback = host == "localhost" || host == "127.0.0.1" || host == "[::1]";
    let now = SystemTime::now().duration_since(UNIX_EPOCH).map(|d| i64::try_from(d.as_secs()).unwrap_or(i64::MAX)).unwrap_or(0);
    domain_ok && path_ok && !(c.secure && scheme != "https" && !loopback) && !(c.expires > 0 && c.expires < now)
}

impl BrowserContext {
    /// A page whose jar the cookie calls go through.
    pub(crate) async fn jar_page(&self) -> Result<String> {
        for p in self.pages().await {
            if let Some(id) = p.inner.page_id().await {
                return Ok(id);
            }
        }
        let page = self.new_page().await?;
        page.inner.ensure_open().await
    }

    async fn jar(&self, op: &str, list: Option<&[WireCookie]>) -> Result<Vec<Cookie>> {
        let page = self.jar_page().await?;
        let mut req = Request::new("vs_cookies").arg(page).arg(op).flag_value("session", self.inner.session_id.clone());
        if let Some(l) = list {
            let json = serde_json::to_vec(l).map_err(|e| Error::usage(format!("cookies: {e}")))?;
            req = req.arg(base64::engine::general_purpose::STANDARD.encode(json));
        }
        let resp = self.inner.browser.inner.wire.call(&req).await?;
        let wire: Vec<WireCookie> = serde_json::from_str(resp.body.first().map_or("[]", String::as_str)).unwrap_or_default();
        Ok(wire.into_iter().map(Cookie::from).collect())
    }

    /// Add cookies to the context's jar.
    pub async fn add_cookies(&self, cookies: &[NewCookie]) -> Result<()> {
        let list = cookies.iter().map(to_wire).collect::<Result<Vec<_>>>()?;
        self.jar("set", Some(&list)).await.map(|_| ())
    }

    /// The context's cookies, HttpOnly included; with `urls`, only those
    /// that go with a request to one of them.
    pub async fn cookies(&self, urls: &[&str]) -> Result<Vec<Cookie>> {
        let all = self.jar("list", None).await?;
        Ok(if urls.is_empty() { all } else { all.into_iter().filter(|c| urls.iter().any(|u| goes_with(c, u))).collect() })
    }

    /// Remove the cookies `filter` matches (all, when it is empty).
    pub async fn clear_cookies(&self, filter: CookieFilter) -> Result<()> {
        let keep: Vec<Cookie> = if filter.name.is_none() && filter.domain.is_none() && filter.path.is_none() {
            Vec::new()
        } else {
            let test = |want: &Option<String>, v: &str| want.as_deref().is_none_or(|w| w == v);
            self.jar("list", None)
                .await?
                .into_iter()
                .filter(|c| !(test(&filter.name, &c.name) && test(&filter.domain, &c.domain) && test(&filter.path, &c.path)))
                .collect()
        };
        self.jar("clear", None).await?;
        if !keep.is_empty() {
            let list: Vec<WireCookie> = keep
                .into_iter()
                .map(|c| WireCookie {
                    name: c.name,
                    value: c.value,
                    domain: c.domain,
                    path: c.path,
                    expires_unix: (c.expires > 0).then_some(c.expires),
                    secure: c.secure,
                    http_only: c.http_only,
                    same_site: Some(c.same_site),
                })
                .collect();
            self.jar("set", Some(&list)).await?;
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn urls_split_into_what_cookies_check() {
        assert_eq!(url_parts("http://127.0.0.1:4173/a/b.html?x"), Some(("http".into(), "127.0.0.1".into(), "/a/b.html".into())));
        assert_eq!(url_parts("https://Ex.com"), Some(("https".into(), "ex.com".into(), "/".into())));
    }

    #[test]
    fn a_cookie_goes_with_its_domain_and_path() {
        let c = Cookie { name: "a".into(), value: "1".into(), domain: "h.test".into(), path: "/app".into(), expires: -1, http_only: false, secure: false, same_site: "Lax".into() };
        assert!(goes_with(&c, "http://h.test/app/x"));
        assert!(!goes_with(&c, "http://h.test/apple"));
        assert!(!goes_with(&c, "http://other.test/app"));
        let w = to_wire(&NewCookie::for_url("n", "v", "http://h.test/a/b.html")).unwrap();
        assert_eq!((w.domain.as_str(), w.path.as_str()), ("h.test", "/a/"));
    }
}
