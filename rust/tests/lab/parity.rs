//! lab/tests/parity.spec.ts (the worker-fixture cases test Playwright's runner, not the browser API)

use base64::Engine as _;
use serde_json::Value;
use testsurfer::{expect, expect_poll, CookieFilter, Fulfill, Media, NewCookie, Result};

use crate::support::{lab, server};

#[tokio::test]
async fn route_an_image_on_a_loopback_host() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    let pixel = base64::engine::general_purpose::STANDARD.decode("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7").unwrap();
    page.route("**/parity/missing.png", move |r| {
        let pixel = pixel.clone();
        async move { r.fulfill(Fulfill::body(pixel).content_type("image/gif")).await }
    })
    .await?;
    let seen = page.wait_for_request("**/parity/missing.png");
    page.goto("/parity/image.html").await?;
    seen.await?;
    expect(&page.locator("#state")).to_have_text("loaded 1").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn mouse_wheel_is_a_trusted_wheel_that_scrolls_the_box() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/parity/wheel.html").await?;
    page.mouse().move_to(150.0, 100.0).await?;
    page.mouse().wheel(0.0, 300.0).await?;
    expect(&page.locator("#log")).to_have_text("trusted down").await?;
    let scrolled = || async { page.locator("#box").evaluate::<f64>("(b) => b.scrollTop", Value::Null).await.map(|t| t > 0.0) };
    expect_poll(scrolled).to_equal(true).await?;
    assert_eq!(page.evaluate::<f64>("window.scrollY", Value::Null).await?, 0.0);
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn page_request_shares_the_context_cookies_both_ways() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/network/cookie.html").await?;
    l.context.add_cookies(&[NewCookie::for_url("from_test", "1", &format!("{}/", server::origin()))]).await?;
    let echoed: Value = page.request().get("/cookies").await?.json()?;
    assert!(echoed["cookie"].as_str().unwrap_or_default().contains("from_test=1"), "{echoed}");
    page.request().get("/set-cookie").await?;
    let names: Vec<String> = l.context.cookies(&[]).await?.into_iter().map(|c| c.name).collect();
    assert!(names.contains(&"lab".to_string()), "{names:?}");
    assert!(page.evaluate::<String>("document.cookie", Value::Null).await?.contains("lab=1"));
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn cookies_clear_cookies_and_an_http_only_cookie() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/network/cookie.html").await?;
    let url = page.url();
    l.context
        .add_cookies(&[NewCookie { http_only: true, ..NewCookie::for_url("ho", "x", &url) }, NewCookie::for_url("js", "y", &url)])
        .await?;
    let jar = l.context.cookies(&[url.as_str()]).await?;
    assert!(jar.iter().find(|c| c.name == "ho").is_some_and(|c| c.http_only));
    assert!(!page.evaluate::<String>("document.cookie", Value::Null).await?.contains("ho="));
    l.context.clear_cookies(CookieFilter { name: Some("js".into()), ..CookieFilter::default() }).await?;
    let names: Vec<String> = l.context.cookies(&[]).await?.into_iter().map(|c| c.name).collect();
    assert_eq!(names, vec!["ho".to_string()]);
    l.context.clear_cookies(CookieFilter::default()).await?;
    assert_eq!(l.context.cookies(&[]).await?, Vec::new());
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn storage_state_carries_cookies_and_local_storage_to_a_new_context() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/page/storage.html").await?;
    let _: Value = page.evaluate("localStorage.setItem('kept', 'yes')", Value::Null).await?;
    l.context.add_cookies(&[NewCookie::for_url("kept", "yes", &page.url())]).await?;
    let state = l.context.storage_state(None).await?;
    let next = l.browser.new_context(testsurfer::ContextOptions { storage_state: Some(state), ..Default::default() }).await?;
    let p2 = next.new_page().await?;
    p2.goto(&page.url()).await?;
    assert_eq!(p2.evaluate::<Option<String>>("localStorage.getItem('kept')", Value::Null).await?.as_deref(), Some("yes"));
    assert!(p2.evaluate::<String>("document.cookie", Value::Null).await?.contains("kept=yes"));
    next.close().await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn emulate_media_reaches_a_cross_origin_stylesheet() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/parity/media.html").await?;
    let bg = || async { page.evaluate::<String>("getComputedStyle(document.body).backgroundColor", Value::Null).await };
    page.emulate_media(Media { color_scheme: Some("light".into()), ..Media::default() }).await?;
    expect_poll(bg).to_equal("rgb(255, 255, 255)".to_string()).await?;
    page.emulate_media(Media { color_scheme: Some("dark".into()), ..Media::default() }).await?;
    expect_poll(bg).to_equal("rgb(0, 0, 0)".to_string()).await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn emulate_media_contrast() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/parity/media.html").await?;
    let more = "matchMedia('(prefers-contrast: more)').matches";
    page.emulate_media(Media { contrast: Some("more".into()), ..Media::default() }).await?;
    assert!(page.evaluate::<bool>(more, Value::Null).await?);
    page.emulate_media(Media { contrast: Some("no-preference".into()), ..Media::default() }).await?;
    assert!(!page.evaluate::<bool>(more, Value::Null).await?);
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn a_response_the_service_worker_builds_is_reported() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    // A non-loopback name: WebKit on macOS gives loopback pages no service workers under interception.
    let port = server::origin().rsplit(':').next().unwrap_or_default().to_string();
    page.goto(&format!("http://sw.localhost:{port}/parity/sw.html")).await?;
    expect(&page.locator("#state")).to_have_text("ready").await?;
    let res = page.wait_for_response("**/parity/built");
    assert_eq!(page.evaluate::<String>("window.ask()", Value::Null).await?, "from the worker");
    let r = res.await?;
    assert!(r.from_service_worker());
    assert_eq!(r.text().await?, "from the worker");
    l.close().await;
    Ok(())
}
