//! toHaveScreenshot and toMatchSnapshot, as test/screenshot.test.ts
//! checks them for Node: a missing baseline is written and fails, the
//! same page then matches, and a changed page fails with a diff.

mod support;

use std::time::Duration;

use testsurfer::{expect, expect_page, match_snapshot, Result, ScreenshotOptions};

#[tokio::test]
async fn screenshots_match_their_baselines() -> Result<()> {
    let dir = std::env::temp_dir().join(format!("ts-shots-{}", std::process::id()));
    let _ = std::fs::remove_dir_all(&dir);
    // One test in this binary, so the process-wide settings are its own.
    std::env::set_var("TESTSURFER_SNAPSHOT_DIR", dir.join("baselines"));
    std::env::set_var("TESTSURFER_OUTPUT_DIR", dir.join("results"));
    std::env::remove_var("TESTSURFER_UPDATE_SNAPSHOTS");

    let l = support::lab().await;
    let page = &l.page;
    page.set_content("<div id=box style='width:80px;height:40px;background:#08f'></div>").await?;
    let opts = || ScreenshotOptions { timeout: Some(Duration::from_secs(2)), ..ScreenshotOptions::default() };
    let box_ = page.locator("#box");

    let first = expect(&box_).to_have_screenshot("box.png", opts()).await.expect_err("no baseline yet");
    assert!(first.message.contains("no baseline; wrote"), "{first:?}");
    expect(&box_).to_have_screenshot("box.png", opts()).await?;
    expect_page(page).to_have_screenshot("whole.png", opts()).await.expect_err("first page shot writes its baseline");
    expect_page(page).to_have_screenshot("whole.png", opts()).await?;

    page.evaluate::<serde_json::Value>("document.getElementById('box').style.background = '#f80'", ()).await?;
    let changed = expect(&box_).to_have_screenshot("box.png", opts()).await.expect_err("the box changed colour");
    assert!(changed.message.contains("pixels differ"), "{changed:?}");
    assert!(dir.join("results").join("box-actual.png").exists());
    assert!(dir.join("results").join("box-diff.png").exists());

    // Bytes that are not images compare byte for byte.
    match_snapshot(b"hello", "greeting.txt", &ScreenshotOptions::default()).expect_err("written first");
    match_snapshot(b"hello", "greeting.txt", &ScreenshotOptions::default())?;
    match_snapshot(b"bye", "greeting.txt", &ScreenshotOptions::default()).expect_err("differs");

    l.close().await;
    let _ = std::fs::remove_dir_all(&dir);
    Ok(())
}
