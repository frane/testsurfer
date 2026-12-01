//! lab/tests/har.spec.ts (recordVideo) and screencast.spec.ts

use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::Arc;
use std::time::Duration;

use testsurfer::{expect, ByRole, ContextOptions, HarNotFound, RecordHar, RecordVideo, Result, ScreencastOptions};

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
async fn record_har_writes_the_exchanges_route_from_har_answers_from_them() -> Result<()> {
    let l = lab().await;
    let file = temp_dir("lab-har").join("items.har");
    let base = server::origin();
    let rec = l
        .browser
        .new_context(ContextOptions { record_har: Some(RecordHar { path: file.clone(), url_filter: Some("**/api/**".into()), content: None }), ..Default::default() })
        .await?;
    let p1 = rec.new_page().await?;
    p1.goto(&format!("{base}/network/fetcher.html")).await?;
    p1.get_by_role("button", ByRole::default().name("Load")).click().await?;
    expect(&p1.get_by_role("listitem", ByRole::default())).to_have_count(3).await?;
    rec.close().await?;
    let mut har: serde_json::Value = serde_json::from_str(&std::fs::read_to_string(&file).expect("the HAR")).expect("JSON");
    let entries = har["log"]["entries"].as_array_mut().expect("entries");
    let entry = entries.iter_mut().find(|e| e["request"]["url"].as_str().is_some_and(|u| u.ends_with("/api/items"))).expect("the items entry");
    assert!(entry["response"]["content"]["text"].as_str().unwrap_or_default().contains("alpha"));
    entry["response"]["content"]["text"] = serde_json::json!({ "items": ["from", "the", "har", "file"] }).to_string().into();
    std::fs::write(&file, har.to_string()).expect("write the HAR");

    let ctx = l.browser.new_context(ContextOptions::default()).await?;
    let p2 = ctx.new_page().await?;
    p2.route_from_har(&file, Some("**/api/**"), HarNotFound::Abort).await?;
    p2.goto(&format!("{base}/network/fetcher.html")).await?;
    p2.get_by_role("button", ByRole::default().name("Load")).click().await?;
    expect(&p2.get_by_role("listitem", ByRole::default())).to_have_count(4).await?;
    ctx.close().await?;
    l.close().await;
    Ok(())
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
