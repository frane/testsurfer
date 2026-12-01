//! Storage: a context's storage state (cookies and each origin's
//! localStorage), persistent contexts kept in a directory, and a page's
//! localStorage and sessionStorage.

use std::path::{Path, PathBuf};

use serde::{Deserialize, Serialize};
use serde_json::{json, Value};

use crate::browser::{Browser, LaunchOptions};
use crate::context::{BrowserContext, ContextOptions};
use crate::cookies::{Cookie, NewCookie};
use crate::error::{Error, Result};
use crate::net::Fulfill;
use crate::page::Page;

/// One name and value of a Web Storage area.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct NameValue {
    pub name: String,
    pub value: String,
}

/// An origin's localStorage.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct OriginState {
    pub origin: String,
    pub local_storage: Vec<NameValue>,
}

/// Cookies and localStorage, as Playwright saves them (`storageState`).
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct StorageState {
    pub cookies: Vec<Cookie>,
    pub origins: Vec<OriginState>,
}

impl StorageState {
    /// Read a state saved with `storage_state(Some(path))`.
    pub fn load(path: impl AsRef<Path>) -> Result<Self> {
        let text = std::fs::read_to_string(path.as_ref()).map_err(|e| Error::usage(format!("storageState {}: {e}", path.as_ref().display())))?;
        serde_json::from_str(&text).map_err(|e| Error::usage(format!("storageState {}: {e}", path.as_ref().display())))
    }

    fn save(&self, path: &Path) -> Result<()> {
        if let Some(dir) = path.parent() {
            std::fs::create_dir_all(dir).map_err(|e| Error::usage(format!("storageState: {e}")))?;
        }
        let text = serde_json::to_string_pretty(self).map_err(|e| Error::usage(format!("storageState: {e}")))?;
        std::fs::write(path, text).map_err(|e| Error::usage(format!("storageState {}: {e}", path.display())))
    }
}

const READ_ORIGIN: &str = "() => {
  const o = location.origin;
  if (!o || o === 'null') return null;
  const items = [];
  for (let i = 0; i < localStorage.length; i++) {
    const k = localStorage.key(i);
    if (k !== null) items.push({ name: k, value: localStorage.getItem(k) ?? '' });
  }
  return { origin: o, localStorage: items };
}";

impl BrowserContext {
    /// The context's cookies and the localStorage of its pages' origins;
    /// with `path`, also written there as JSON.
    pub async fn storage_state(&self, path: Option<&Path>) -> Result<StorageState> {
        let cookies = self.cookies(&[]).await?;
        let mut origins: Vec<OriginState> = Vec::new();
        for p in self.pages().await {
            if p.inner.page_id().await.is_none() {
                continue;
            }
            if let Ok(Some(o)) = p.evaluate::<Option<OriginState>>(READ_ORIGIN, Value::Null).await {
                if !o.local_storage.is_empty() && !origins.iter().any(|x| x.origin == o.origin) {
                    origins.push(o);
                }
            }
        }
        let state = StorageState { cookies, origins };
        if let Some(p) = path {
            state.save(p)?;
        }
        Ok(state)
    }

    /// Put `state`'s cookies in the jar and its localStorage in each origin.
    pub(crate) async fn apply_storage_state(&self, state: &StorageState) -> Result<()> {
        if !state.cookies.is_empty() {
            let list: Vec<NewCookie> = state.cookies.iter().map(NewCookie::from).collect();
            self.add_cookies(&list).await?;
        }
        let origins: Vec<&OriginState> = state.origins.iter().filter(|o| !o.local_storage.is_empty()).collect();
        if origins.is_empty() {
            return Ok(());
        }
        // A page at each origin, its document made up by a route, sets the items.
        let page = self.new_page().await?;
        for o in origins {
            let url = format!("{}/__testsurfer_storage_state__", o.origin);
            page.route(url.as_str(), |r| async move { r.fulfill(Fulfill::body("<!doctype html><title>storage</title>").content_type("text/html")).await })
                .await?;
            page.goto(&url).await?;
            let _: Value = page
                .evaluate("(items) => { for (const i of items) localStorage.setItem(i.name, i.value); }", json!(o.local_storage))
                .await?;
            page.unroute_all().await?;
        }
        page.close().await
    }
}

/// A context whose cookies and localStorage live in a directory: loaded
/// on launch, written back on `close`, so a later launch with the same
/// directory starts where this one ended. Session cookies end with it.
pub struct PersistentContext {
    browser: Browser,
    context: BrowserContext,
    file: PathBuf,
}

impl std::ops::Deref for PersistentContext {
    type Target = BrowserContext;

    fn deref(&self) -> &BrowserContext {
        &self.context
    }
}

impl PersistentContext {
    #[must_use]
    pub fn context(&self) -> &BrowserContext {
        &self.context
    }

    /// Save the state to the directory, then close the context and the browser.
    pub async fn close(self) -> Result<()> {
        if let Ok(mut state) = self.context.storage_state(None).await {
            state.cookies.retain(|c| c.expires > 0);
            state.save(&self.file)?;
        }
        self.context.close().await?;
        self.browser.close().await
    }
}

impl Browser {
    /// Launch with a context kept in `user_data_dir` (see [`PersistentContext`]).
    pub async fn launch_persistent_context(user_data_dir: impl AsRef<Path>, launch: LaunchOptions, mut options: ContextOptions) -> Result<PersistentContext> {
        let dir = user_data_dir.as_ref();
        std::fs::create_dir_all(dir).map_err(|e| Error::usage(format!("launchPersistentContext {}: {e}", dir.display())))?;
        let file = dir.join("testsurfer-state.json");
        if file.exists() {
            options.storage_state = Some(StorageState::load(&file)?);
        }
        let browser = Browser::launch(launch).await?;
        let context = browser.new_context(options).await?;
        Ok(PersistentContext { browser, context, file })
    }
}

/// A page's localStorage or sessionStorage, for its current origin.
pub struct WebStorage {
    page: Page,
    area: &'static str,
}

impl WebStorage {
    async fn call<T: serde::de::DeserializeOwned>(&self, body: &str, arg: Value) -> Result<T> {
        self.page.evaluate(&format!("(a) => {{ const s = window.{}; {body} }}", self.area), arg).await
    }

    pub async fn get_item(&self, name: &str) -> Result<Option<String>> {
        self.call("return s.getItem(a);", json!(name)).await
    }

    pub async fn set_item(&self, name: &str, value: &str) -> Result<()> {
        self.call::<Value>("s.setItem(a[0], a[1]); return null;", json!([name, value])).await.map(|_| ())
    }

    pub async fn remove_item(&self, name: &str) -> Result<()> {
        self.call::<Value>("s.removeItem(a); return null;", json!(name)).await.map(|_| ())
    }

    pub async fn clear(&self) -> Result<()> {
        self.call::<Value>("s.clear(); return null;", Value::Null).await.map(|_| ())
    }

    /// Every item, in key order.
    pub async fn items(&self) -> Result<Vec<NameValue>> {
        self.call("const out = []; for (let i = 0; i < s.length; i++) { const k = s.key(i); out.push({ name: k, value: s.getItem(k) ?? '' }); } return out;", Value::Null)
            .await
    }
}

impl Page {
    /// The page's localStorage, for its current origin.
    #[must_use]
    pub fn local_storage(&self) -> WebStorage {
        WebStorage { page: self.clone(), area: "localStorage" }
    }

    /// The page's sessionStorage, for its current origin.
    #[must_use]
    pub fn session_storage(&self) -> WebStorage {
        WebStorage { page: self.clone(), area: "sessionStorage" }
    }
}
