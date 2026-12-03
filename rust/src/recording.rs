//! Videos and screencasts: `vs_record` writes `WebM` in the daemon;
//! screencast frames are screenshots; chapters and overlays are page
//! elements in a top layer.

use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use serde_json::{json, Value};
use tokio::sync::watch;
use vs_protocol::Request;

use crate::error::{Error, Result};
use crate::page::Page;

const RECORD_FPS: &str = "25";

/// `record_video`: every page of the context is recorded to a `WebM` in `dir`.
#[derive(Debug, Clone)]
pub struct RecordVideo {
    pub dir: PathBuf,
    /// Frame width in px (default: the page's).
    pub width: Option<u32>,
}

/// A page's recorded video; its file is there once the page closes.
#[derive(Clone)]
pub struct Video {
    file: watch::Receiver<Option<PathBuf>>,
}

impl Video {
    /// The video's path, once the page has closed and the file is written.
    pub async fn path(&self) -> Result<PathBuf> {
        let mut rx = self.file.clone();
        let got = rx.wait_for(Option::is_some).await.map_err(|_| Error::usage("video: the recording ended without a file"))?;
        Ok(got.clone().unwrap_or_default())
    }

    /// Copy the video to `to`.
    pub async fn save_as(&self, to: impl AsRef<Path>) -> Result<()> {
        let from = self.path().await?;
        if let Some(d) = to.as_ref().parent() {
            std::fs::create_dir_all(d).map_err(|e| Error::usage(format!("video.saveAs: {e}")))?;
        }
        std::fs::copy(from, to.as_ref()).map(|_| ()).map_err(|e| Error::usage(format!("video.saveAs: {e}")))
    }
}

/// A page's recording state.
#[derive(Default)]
pub(crate) struct Recorder {
    video: Option<(PathBuf, watch::Sender<Option<PathBuf>>, Video)>,
}

impl crate::page::PageInner {
    async fn record_start_on(&self, page_id: &str, width: Option<u32>) -> Result<()> {
        let mut req = Request::new("vs_record")
            .arg("start")
            .arg(page_id)
            .flag_value("session", self.session_id.clone())
            .flag_value("fps", RECORD_FPS)
            .flag_value("format", "webm");
        if let Some(w) = width {
            req = req.flag_value("width", w.to_string());
        }
        self.wire.call(&req).await.map(|_| ())
    }

    /// Start recording a page that just opened into `opts.dir` (the context's `record_video`).
    pub(crate) async fn begin_video(&self, page_id: &str, opts: &RecordVideo) -> Result<()> {
        let (tx, rx) = watch::channel(None);
        if let Ok(mut r) = self.recorder.lock() {
            if r.video.is_some() {
                return Ok(());
            }
            r.video = Some((opts.dir.clone(), tx, Video { file: rx }));
        }
        self.record_start_on(page_id, opts.width).await
    }
}

impl Page {
    async fn record_start(&self, width: Option<u32>) -> Result<()> {
        let id = self.inner.ensure_open().await?;
        self.inner.record_start_on(&id, width).await
    }

    /// Stop recording; the file the daemon wrote.
    async fn record_stop(&self, page_id: &str) -> Option<PathBuf> {
        let req = Request::new("vs_record").arg("stop").arg(page_id).flag_value("session", self.inner.session_id.clone());
        let r = self.inner.wire.call(&req).await.ok()?;
        r.body.iter().find_map(|l| l.strip_prefix("path\t")).map(PathBuf::from)
    }

    /// Finish the video before the page's web view goes.
    pub(crate) async fn finish_video(&self, page_id: &str) {
        let Some((dir, tx, _)) = self.inner.recorder.lock().ok().and_then(|r| r.video.as_ref().map(|(d, t, v)| (d.clone(), t.clone(), v.clone()))) else { return };
        let Some(recorded) = self.record_stop(page_id).await else { return };
        let _ = std::fs::create_dir_all(&dir);
        let ext = recorded.extension().and_then(|e| e.to_str()).unwrap_or("webm").to_string();
        let to = dir.join(format!("{}-{}.{ext}", std::process::id(), NEXT.fetch_add(1, Ordering::Relaxed)));
        if std::fs::rename(&recorded, &to).is_err() {
            let _ = std::fs::copy(&recorded, &to);
        }
        let _ = tx.send(Some(to));
    }

    /// The page's video, when its context records them.
    #[must_use]
    pub fn video(&self) -> Option<Video> {
        self.inner.recorder.lock().ok()?.video.as_ref().map(|(_, _, v)| v.clone())
    }

    /// Screencast frames, video and annotations for this page.
    #[must_use]
    pub fn screencast(&self) -> Screencast {
        Screencast { page: self.clone(), state: Arc::new(CastState::default()) }
    }
}

static NEXT: AtomicU64 = AtomicU64::new(1);

/// One screencast frame: a PNG of the viewport.
#[derive(Debug, Clone)]
pub struct ScreencastFrame {
    pub data: Vec<u8>,
    /// Unix milliseconds.
    pub timestamp: u64,
}

type FrameFn = Arc<dyn Fn(ScreencastFrame) + Send + Sync>;

/// What a screencast does: frames to `on_frame` (about every 100 ms) and a video to `path`.
#[derive(Clone, Default)]
pub struct ScreencastOptions {
    pub on_frame: Option<FrameFn>,
    pub path: Option<PathBuf>,
    pub width: Option<u32>,
}

#[derive(Default)]
struct CastState {
    running: AtomicBool,
    path: Mutex<Option<PathBuf>>,
    seq: AtomicU64,
}

/// A page's screencast (Playwright's `page.screencast`).
#[derive(Clone)]
pub struct Screencast {
    page: Page,
    state: Arc<CastState>,
}

/// Ends what started it when disposed.
#[must_use = "call dispose() to end it"]
pub struct Disposable {
    end: Box<dyn FnOnce() -> crate::events::BoxFuture<Result<()>> + Send>,
}

impl Disposable {
    pub async fn dispose(self) -> Result<()> {
        (self.end)().await
    }
}

const LAYER: &str = "(() => {
  let l = document.getElementById('__ts_overlays');
  if (!l) {
    l = document.createElement('div');
    l.id = '__ts_overlays';
    l.style.cssText = 'position:fixed;inset:0;pointer-events:none;z-index:2147483647;';
    (document.body || document.documentElement).appendChild(l);
  }
  return l;
})()";

fn escape_html(s: &str) -> String {
    s.replace('&', "&amp;").replace('<', "&lt;").replace('>', "&gt;").replace('"', "&quot;")
}

impl Screencast {
    /// Start sending frames and/or recording a video.
    pub async fn start(&self, options: ScreencastOptions) -> Result<Disposable> {
        self.state.running.store(true, Ordering::SeqCst);
        if let Some(p) = &options.path {
            if let Ok(mut slot) = self.state.path.lock() {
                *slot = Some(p.clone());
            }
            self.page.record_start(options.width).await?;
        }
        if let Some(on_frame) = options.on_frame.clone() {
            // The first frame before start returns: on a busy machine a
            // short screencast could otherwise end before the loop's first
            // capture.
            if let Ok(data) = self.page.screenshot(false).await {
                let timestamp = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map_or(0, |d| u64::try_from(d.as_millis()).unwrap_or(0));
                on_frame(ScreencastFrame { data, timestamp });
            }
            let (page, state) = (self.page.clone(), self.state.clone());
            tokio::spawn(async move {
                while state.running.load(Ordering::SeqCst) {
                    if let Ok(data) = page.screenshot(false).await {
                        let timestamp = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map_or(0, |d| u64::try_from(d.as_millis()).unwrap_or(0));
                        on_frame(ScreencastFrame { data, timestamp });
                    }
                    tokio::time::sleep(Duration::from_millis(100)).await;
                }
            });
        }
        let this = self.clone();
        Ok(Disposable { end: Box::new(move || Box::pin(async move { this.stop().await })) })
    }

    /// Stop frames and the recording, copying the video to its path.
    pub async fn stop(&self) -> Result<()> {
        self.state.running.store(false, Ordering::SeqCst);
        let path = self.state.path.lock().ok().and_then(|mut p| p.take());
        if let Some(to) = path {
            let id = self.page.inner.ensure_open().await?;
            if let Some(recorded) = self.page.record_stop(&id).await {
                if let Some(d) = to.parent() {
                    std::fs::create_dir_all(d).map_err(|e| Error::usage(format!("screencast: {e}")))?;
                }
                std::fs::copy(&recorded, &to).map_err(|e| Error::usage(format!("screencast: {e}")))?;
            }
        }
        Ok(())
    }

    async fn overlay(&self, html: &str, duration: Duration, place: &str) -> Result<String> {
        let id = format!("__ts_overlay_{}", self.state.seq.fetch_add(1, Ordering::Relaxed) + 1);
        let script = format!(
            "([id, html, duration, where]) => {{
              const l = {LAYER};
              const d = document.createElement('div');
              d.id = id;
              d.style.cssText = 'position:absolute;' + where;
              d.innerHTML = html;
              l.appendChild(d);
              if (duration > 0) setTimeout(() => d.remove(), duration);
              return null;
            }}"
        );
        let _: Value = self.page.evaluate(&script, json!([id, html, duration.as_millis(), place])).await?;
        Ok(id)
    }

    /// A full-page title card for `duration` (2 s by default).
    pub async fn show_chapter(&self, title: &str, description: Option<&str>, duration: Option<Duration>) -> Result<()> {
        let desc = description.map(|d| format!("<div style=\"font:400 18px system-ui;margin-top:8px\">{}</div>", escape_html(d))).unwrap_or_default();
        let html = format!(
            "<div style=\"position:absolute;inset:0;display:flex;flex-direction:column;align-items:center;justify-content:center;background:rgba(0,0,0,.6);color:#fff;font:600 32px system-ui\">{}{desc}</div>",
            escape_html(title)
        );
        let duration = duration.unwrap_or(Duration::from_secs(2));
        self.overlay(&html, duration, "inset:0;").await?;
        tokio::time::sleep(duration).await;
        Ok(())
    }

    /// Show `html` over the page until disposed.
    pub async fn show_overlay(&self, html: &str) -> Result<Disposable> {
        let id = self.overlay(html, Duration::ZERO, "top:0;left:0;").await?;
        let page = self.page.clone();
        Ok(Disposable {
            end: Box::new(move || {
                Box::pin(async move {
                    let _: Value = page.evaluate("(id) => { const n = document.getElementById(id); if (n) n.remove(); return null; }", json!(id)).await?;
                    Ok(())
                })
            }),
        })
    }
}
