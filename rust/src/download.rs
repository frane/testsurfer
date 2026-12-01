//! Downloads: files a page saved. A headless web view has nowhere to put
//! them, so the daemon captures each one and reports it on the stream;
//! `path` fetches the bytes to disk on first use.

use std::path::{Path, PathBuf};
use std::sync::Arc;

use tokio::sync::OnceCell;
use vs_protocol::Request;

use crate::error::{Error, Result};
use crate::page::Page;

pub(crate) struct DownloadInner {
    pub page: Page,
    pub id: u64,
    pub filename: String,
    pub size: u64,
    pub mime: String,
    pub url: String,
    pub error: Option<String>,
    pub saved: OnceCell<PathBuf>,
}

/// A file the page saved (Playwright's `Download`).
#[derive(Clone)]
pub struct Download {
    pub(crate) inner: Arc<DownloadInner>,
}

impl std::fmt::Debug for Download {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "Download({:?})", self.inner.filename)
    }
}

impl Download {
    #[must_use]
    pub fn page(&self) -> Page {
        self.inner.page.clone()
    }

    #[must_use]
    pub fn url(&self) -> &str {
        &self.inner.url
    }

    /// The name the page gave it (`download` attribute or `Content-Disposition`).
    #[must_use]
    pub fn suggested_filename(&self) -> &str {
        &self.inner.filename
    }

    #[must_use]
    pub fn mime(&self) -> &str {
        &self.inner.mime
    }

    #[must_use]
    pub fn size(&self) -> u64 {
        self.inner.size
    }

    /// Why the capture failed, or `None`.
    #[must_use]
    pub fn failure(&self) -> Option<&str> {
        self.inner.error.as_deref()
    }

    /// Where the file is on disk, fetching it on first call.
    pub async fn path(&self) -> Result<PathBuf> {
        self.inner
            .saved
            .get_or_try_init(|| async {
                if let Some(e) = &self.inner.error {
                    return Err(Error::usage(format!("download.path: {e}")));
                }
                let dir = std::env::temp_dir().join(format!("testsurfer-dl-{}-{}", std::process::id(), self.inner.id));
                std::fs::create_dir_all(&dir).map_err(|e| Error::usage(format!("download.path: {e}")))?;
                let name = if self.inner.filename.is_empty() { format!("download-{}", self.inner.id) } else { self.inner.filename.clone() };
                self.fetch(&dir.join(name)).await
            })
            .await
            .cloned()
    }

    async fn fetch(&self, dest: &Path) -> Result<PathBuf> {
        let p = &self.inner.page.inner;
        let page_id = p.ensure_open().await?;
        let req = Request::new("vs_download")
            .arg(page_id)
            .flag_value("session", p.session_id.clone())
            .flag_value("id", self.inner.id.to_string())
            .flag_value("dest", dest.to_string_lossy().into_owned());
        let resp = p.wire.call(&req).await?;
        Ok(resp.body.iter().find_map(|l| l.strip_prefix("path\t")).map_or_else(|| dest.to_path_buf(), PathBuf::from))
    }

    /// Copy the file to `to`.
    pub async fn save_as(&self, to: impl AsRef<Path>) -> Result<()> {
        let from = self.path().await?;
        let to = to.as_ref();
        if let Some(dir) = to.parent() {
            std::fs::create_dir_all(dir).map_err(|e| Error::usage(format!("download.saveAs: {e}")))?;
        }
        std::fs::copy(from, to).map(|_| ()).map_err(|e| Error::usage(format!("download.saveAs: {e}")))
    }

    /// Remove the fetched file.
    // Stays async to mirror Playwright's download.delete(), which returns a promise.
    #[allow(clippy::unused_async, clippy::unused_async_trait_impl)]
    pub async fn delete(&self) -> Result<()> {
        if let Some(p) = self.inner.saved.get() {
            let _ = std::fs::remove_file(p);
        }
        Ok(())
    }
}
