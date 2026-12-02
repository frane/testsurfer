//! lab/tests/newer.spec.ts

use serde_json::Value;
use testsurfer::{expect, expect_poll, request, ApiContextOptions, Browser, ContextOptions, InputFile, LaunchOptions, Result};

use crate::support::{lab, server};

#[tokio::test]
async fn console_messages_page_errors_and_requests() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/page/nav-a.html").await?;
    let _: Value = page
        .evaluate("() => { console.log('one'); console.warn('two'); setTimeout(() => { throw new Error('boom'); }, 0); }", Value::Null)
        .await?;
    expect_poll(|| async { Ok(page.page_errors().iter().any(|e| e.message == "boom")) }).to_equal(true).await?;
    let msgs = page.console_messages();
    assert!(msgs.iter().any(|m| m.text() == "one"));
    assert_eq!(msgs.iter().find(|m| m.text() == "two").map(|m| m.kind().to_string()).as_deref(), Some("warning"));
    let _: Value = page.evaluate("fetch('/api/items').then(() => null)", Value::Null).await?;
    expect_poll(|| async { Ok(page.requests().iter().any(|r| r.url().ends_with("/api/items"))) }).to_equal(true).await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn page_local_storage_and_session_storage() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/page/storage.html").await?;
    page.local_storage().set_item("k", "v").await?;
    assert_eq!(page.local_storage().get_item("k").await?.as_deref(), Some("v"));
    assert_eq!(page.evaluate::<String>("localStorage.getItem('k')", Value::Null).await?, "v");
    page.session_storage().set_item("s", "1").await?;
    assert_eq!(page.session_storage().items().await?.iter().find(|i| i.name == "s").map(|i| i.value.as_str()), Some("1"));
    page.local_storage().clear().await?;
    assert_eq!(page.local_storage().items().await?, Vec::new());
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn request_new_context_keeps_its_own_cookies() -> Result<()> {
    let api = request::new_context(ApiContextOptions { base_url: Some(server::origin().to_string()), ..ApiContextOptions::default() }).await?;
    api.get("/set-cookie").await?;
    let echoed: Value = api.get("/cookies").await?.json()?;
    assert!(echoed["cookie"].as_str().unwrap_or_default().contains("lab=1"), "{echoed}");
    let state = api.storage_state().await?;
    assert!(state.cookies.iter().any(|c| c.name == "lab"));
    api.dispose().await
}

#[tokio::test]
async fn locator_normalize_and_locator_drop() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/page/dropzone.html").await?;
    let n = page.locator("#zone").normalize().await?;
    expect(&n).to_have_text("Drop here").await?;
    let file = InputFile::Buffer { name: "n.txt".into(), mime_type: "text/plain".into(), buffer: b"hey".to_vec() };
    page.locator("#zone").drop(vec![file], &[("text/plain", "plain")]).await?;
    expect(&page.locator("#out")).to_have_text("n.txt:hey|plain").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn page_eval_reads_the_first_match_page_eval_all_of_them() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.set_content("<ul><li>a</li><li>b</li><li>c</li></ul>").await?;
    let first: String = page.eval_on_selector("li", "(e) => e.textContent", ()).await?;
    assert_eq!(first, "a");
    let all: String = page.eval_on_selector_all("li", "(es) => es.map((e) => e.textContent).join('')", ()).await?;
    assert_eq!(all, "abc");
    let err = page.eval_on_selector::<String>("p", "(e) => e.textContent", ()).await.expect_err("no <p>");
    assert!(err.message.contains("page.$eval: Failed to find element matching selector \"p\""), "{err:?}");
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn chromium_only_apis_fail_as_on_playwright_webkit() -> Result<()> {
    let l = lab().await;
    let err = l.page.pdf().await.expect_err("pdf needs Chromium");
    assert!(err.message.to_lowercase().contains("only supported"), "{err:?}");
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn launch_persistent_context_keeps_cookies_and_storage_in_its_directory() -> Result<()> {
    let dir = std::env::temp_dir().join(format!("lab-profile-{}", std::process::id()));
    let _ = std::fs::remove_dir_all(&dir);
    let url = format!("{}/page/storage.html", server::origin());
    let a = Browser::launch_persistent_context(&dir, LaunchOptions::default(), ContextOptions::default()).await?;
    let p1 = a.new_page().await?;
    p1.goto(&url).await?;
    let _: Value = p1.evaluate("localStorage.setItem('kept', 'yes')", Value::Null).await?;
    let later = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map_or(0, |d| d.as_secs()) + 3600;
    a.add_cookies(&[
        testsurfer::NewCookie { expires: Some(i64::try_from(later).unwrap_or(i64::MAX)), ..testsurfer::NewCookie::for_url("kept", "yes", &url) },
        testsurfer::NewCookie::for_url("session", "gone", &url),
    ])
    .await?;
    a.close().await?;
    let b = Browser::launch_persistent_context(&dir, LaunchOptions::default(), ContextOptions::default()).await?;
    let p2 = b.new_page().await?;
    p2.goto(&url).await?;
    assert_eq!(p2.evaluate::<Option<String>>("localStorage.getItem('kept')", Value::Null).await?.as_deref(), Some("yes"));
    let cookies: String = p2.evaluate("document.cookie", Value::Null).await?;
    assert!(cookies.contains("kept=yes"), "{cookies}");
    assert!(!cookies.contains("session="), "{cookies}");
    b.close().await?;
    let _ = std::fs::remove_dir_all(&dir);
    Ok(())
}
