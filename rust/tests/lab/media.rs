//! lab/tests/har.spec.ts (recordVideo) and screencast.spec.ts

use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::Arc;
use std::time::Duration;

use testsurfer::{ContextOptions, RecordVideo, Result, ScreencastOptions};

use crate::support::{lab, server};

fn temp_dir(name: &str) -> std::path::PathBuf {
    let d = std::env::temp_dir().join(format!("{name}-{}-{}", std::process::id(), std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map_or(0, |d| d.as_nanos())));
    std::fs::create_dir_all(&d).expect("temp dir");
    d
}

fn is_webm(path: &std::path::Path) -> bool {
    std::fs::read(path).is_ok_and(|b| b.len() > 1000 && b[..4] == [0x1a, 0x45, 0xdf, 0xa3])
}

#[tokio::test]
async fn record_video_writes_a_video_when_the_page_closes() -> Result<()> {
    let l = lab().await;
    let dir = temp_dir("lab-video");
    let ctx = l.browser.new_context(ContextOptions { record_video: Some(RecordVideo { dir: dir.clone(), width: None }), ..Default::default() }).await?;
    let page = ctx.new_page().await?;
    page.goto(&format!("{}/page/nav-a.html", server::origin())).await?;
    page.wait_for_timeout(Duration::from_millis(500)).await;
    page.close().await?;
    let file = page.video().expect("a video").path().await?;
    assert!(is_webm(&file), "{}", file.display());
    assert_eq!(file.parent(), Some(dir.as_path()));
    assert_eq!(file.extension().and_then(|e| e.to_str()), Some("webm"));
    ctx.close().await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn screencast_frames_a_video_and_annotations() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    let file = temp_dir("lab-cast").join("cast.webm");
    let frames = Arc::new(AtomicUsize::new(0));
    let count = frames.clone();
    page.goto("/actions/click.html").await?;
    let cast = page
        .screencast()
        .start(ScreencastOptions {
            path: Some(file.clone()),
            on_frame: Some(Arc::new(move |_| {
                count.fetch_add(1, Ordering::SeqCst);
            })),
            ..Default::default()
        })
        .await?;
    page.screencast().show_chapter("Clicking", Some("one button"), Some(Duration::from_millis(300))).await?;
    let overlay = page.screencast().show_overlay("<b id=\"note\">note</b>").await?;
    page.wait_for_timeout(Duration::from_millis(600)).await;
    overlay.dispose().await?;
    cast.dispose().await?;
    assert!(frames.load(Ordering::SeqCst) > 0);
    assert!(is_webm(&file), "{}", file.display());
    l.close().await;
    Ok(())
}
