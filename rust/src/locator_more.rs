//! Locator calls built on the others: `normalize` and `drop`.

use base64::Engine as _;
use serde_json::json;
use vs_protocol::Request;

use crate::error::{Error, Result};
use crate::locator::{InputFile, Locator};
use crate::query::ByRole;

impl Locator {
    async fn unique(l: &Locator) -> bool {
        l.count().await.is_ok_and(|n| n == 1)
    }

    /// The most readable locator that finds the same single element: by
    /// test id, then by role and name, then by text; this one otherwise.
    pub async fn normalize(&self) -> Result<Locator> {
        let page = &self.page;
        let attr = page.inner.test_id_attribute.lock().map_or_else(|_| "data-testid".into(), |a| a.clone());
        if let Ok(Some(id)) = self.get_attribute(&attr).await {
            let l = page.get_by_test_id(id.as_str());
            if Self::unique(&l).await {
                return Ok(l);
            }
        }
        let (role, name) = self.role_and_name().await.unwrap_or_default();
        if !role.is_empty() && !name.is_empty() && role != "text" {
            let l = page.get_by_role(&role, ByRole::default().name(name.as_str()).exact(true));
            if Self::unique(&l).await {
                return Ok(l);
            }
        }
        let text = self.text_content().await.unwrap_or_default();
        let text = text.trim();
        if !text.is_empty() {
            let l = page.get_by_text_exact(text);
            if Self::unique(&l).await {
                return Ok(l);
            }
        }
        Ok(self.clone())
    }

    /// The element's ARIA role and accessible name, as the engine computes them.
    async fn role_and_name(&self) -> Option<(String, String)> {
        let role: String = self.read("locator.normalize", "role", json!({})).await.ok()?;
        let name: String = self.read("locator.normalize", "name", json!({})).await.ok()?;
        Some((role, name))
    }

    /// Drop files and strings on the element as a native drag from
    /// another application: `data` is MIME type to string.
    pub async fn drop(&self, files: Vec<InputFile>, data: &[(&str, &str)]) -> Result<()> {
        let b = self.bounding_box().await?.ok_or_else(|| Error::timeout(format!("locator.drop: {self:?} is not rendered")))?;
        let (x, y) = (b.x + b.width / 2.0, b.y + b.height / 2.0);
        let dir = std::env::temp_dir().join(format!("testsurfer-drop-{}-{}", std::process::id(), rand_suffix()));
        let mut paths = Vec::new();
        for f in files {
            match f {
                InputFile::Path(p) => paths.push(p.to_string_lossy().into_owned()),
                InputFile::Buffer { name, buffer, .. } => {
                    std::fs::create_dir_all(&dir).map_err(|e| Error::usage(format!("locator.drop: {e}")))?;
                    let p = dir.join(&name);
                    std::fs::write(&p, buffer).map_err(|e| Error::usage(format!("locator.drop: {e}")))?;
                    paths.push(p.to_string_lossy().into_owned());
                }
            }
        }
        let payload = json!({ "files": paths, "data": data.iter().map(|(k, v)| [k, v]).collect::<Vec<_>>() });
        let p = &self.page.inner;
        let page_id = p.ensure_open().await?;
        let req = Request::new("vs_drop")
            .arg(page_id)
            .arg(x.to_string())
            .arg(y.to_string())
            .arg(base64::engine::general_purpose::STANDARD.encode(payload.to_string()))
            .flag_value("session", p.session_id.clone());
        let got = p.wire.call(&req).await;
        let _ = std::fs::remove_dir_all(&dir);
        match got?.body.first().map(String::as_str) {
            Some("accepted") => Ok(()),
            _ => Err(Error::usage("locator.drop: the page did not accept the drop")),
        }
    }
}

impl Locator {
    /// A PNG of the element, scrolled into view first.
    pub async fn screenshot(&self) -> Result<Vec<u8>> {
        self.scroll_into_view_if_needed().await?;
        let b = self.bounding_box().await?.ok_or_else(|| Error::timeout(format!("locator.screenshot: {self:?} is not rendered")))?;
        self.page.screenshot_clip(b).await
    }
}

fn rand_suffix() -> u128 {
    std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map_or(0, |d| d.as_nanos())
}

impl crate::page::Page {
    /// PDF generation needs Chromium, as in Playwright on `WebKit`.
    // Stays async to mirror Playwright's page.pdf(), which returns a promise.
    #[allow(clippy::unused_async, clippy::unused_async_trait_impl)]
    pub async fn pdf(&self) -> Result<Vec<u8>> {
        Err(Error::usage("page.pdf: PDF generation is only supported for Headless Chromium"))
    }
}
