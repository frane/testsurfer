//! Accessibility snapshots, rendered and matched by the daemon (`vs_aria`).

use std::time::Duration;

use base64::Engine as _;
use serde_json::json;
use vs_protocol::Request;

use crate::error::{Error, ErrorKind, Result};
use crate::expect::LocatorAssertions;
use crate::locator::Locator;
use crate::page::{Page, PageInner};

/// What `vs_aria` answered.
pub(crate) struct Aria {
    pub found: bool,
    pub matched: Option<bool>,
    pub text: String,
}

/// One `vs_aria` call: the page, or the element `scope` finds (strict).
pub(crate) async fn aria(page: &PageInner, scope: Option<&Locator>, template: Option<&str>, timeout: Duration) -> Result<Aria> {
    let page_id = page.ensure_open().await?;
    let mut req = Request::new("vs_aria")
        .arg(page_id)
        .flag_value("session", page.session_id.clone())
        .flag_value("timeout", timeout.as_millis().to_string());
    if let Some(l) = scope {
        let r = l.request("refs", json!({}))?;
        req = req.flag_value("locate", json!({ "steps": r.steps, "op": "refs", "args": {} }).to_string());
    }
    if let Some(t) = template {
        req = req.flag_value("expect", base64::engine::general_purpose::STANDARD.encode(t));
    }
    let resp = page.wire.call(&req).await?;
    let field = |k: &str| resp.body.iter().find_map(|l| l.strip_prefix(k)?.strip_prefix(' ').map(str::to_string));
    let text = field("text").and_then(|b| base64::engine::general_purpose::STANDARD.decode(b.trim()).ok()).map(|b| String::from_utf8_lossy(&b).into_owned()).unwrap_or_default();
    Ok(Aria { found: field("found").as_deref() == Some("1"), matched: field("match").map(|m| m == "1"), text })
}

impl Page {
    /// The whole page's accessibility tree as template text (see `to_match_aria_snapshot`).
    pub async fn aria_snapshot(&self) -> Result<String> {
        Ok(aria(&self.inner, None, None, Duration::ZERO).await?.text)
    }
}

impl Locator {
    /// The element's accessibility subtree as template text, ready to
    /// paste into `to_match_aria_snapshot` and trim.
    pub async fn aria_snapshot(&self) -> Result<String> {
        let got = aria(&self.page.inner, Some(self), None, Duration::ZERO).await?;
        if !got.found {
            return Err(Error::new(ErrorKind::Timeout, format!("locator.ariaSnapshot: {self:?} not found")));
        }
        Ok(got.text)
    }
}

impl LocatorAssertions {
    /// The element's accessibility subtree matches `template` (one
    /// `- role "name"` line per node, children indented under a colon;
    /// see vibesurfer's docs/PRIMITIVES.md 19g).
    pub async fn to_match_aria_snapshot(&self, template: &str) -> Result<()> {
        let (locator, budget, negated) = self.parts();
        let got = aria(&locator.page.inner, Some(locator), Some(template), if negated { Duration::ZERO } else { budget }).await?;
        let pass = got.matched == Some(true);
        if pass != negated {
            return Ok(());
        }
        let not = if negated { "not." } else { "" };
        let received = if got.found { format!("\n{}", got.text) } else { "<element(s) not found>".to_string() };
        Err(Error::new(
            ErrorKind::Assertion,
            format!(
                "expect(locator).{not}toMatchAriaSnapshot(expected) failed\n\nLocator: {locator}\nExpected: \n{}\nReceived: {received}\nTimeout: {}ms\n",
                template.trim(),
                budget.as_millis()
            ),
        ))
    }
}
