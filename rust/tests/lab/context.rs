//! lab/tests/context.spec.ts

use serde_json::Value;
use testsurfer::{expect, ContextOptions, Geolocation, HttpCredentials, Media, Result};

use crate::support::{lab, lab_with};

async fn eval<T: serde::de::DeserializeOwned>(page: &testsurfer::Page, expr: &str) -> Result<T> {
    page.evaluate(expr, Value::Null).await
}

#[tokio::test]
async fn color_scheme_locale_timezone_and_user_agent_from_options() -> Result<()> {
    let l = lab_with(ContextOptions {
        media: Media { color_scheme: Some("dark".into()), ..Media::default() },
        locale: Some("de-DE".into()),
        timezone_id: Some("Asia/Tokyo".into()),
        user_agent: Some("LabAgent/1.0".into()),
        ..ContextOptions::default()
    })
    .await;
    let page = &l.page;
    page.goto("/network/headers.html").await?;
    assert!(eval::<bool>(page, "matchMedia('(prefers-color-scheme: dark)').matches").await?);
    assert_eq!(eval::<String>(page, "navigator.language").await?, "de-DE");
    assert_eq!(eval::<String>(page, "(1234.5).toLocaleString()").await?, "1.234,5");
    assert_eq!(eval::<String>(page, "Intl.DateTimeFormat().resolvedOptions().timeZone").await?, "Asia/Tokyo");
    assert_eq!(eval::<i64>(page, "new Date(Date.UTC(2024, 0, 1, 0, 0)).getHours()").await?, 9);
    assert_eq!(eval::<String>(page, "new Date(2024, 0, 1, 9, 0).toISOString()").await?, "2024-01-01T00:00:00.000Z");
    assert_eq!(eval::<i64>(page, "new Date(Date.UTC(2024, 0, 1)).getTimezoneOffset()").await?, -540);
    assert_eq!(eval::<String>(page, "navigator.userAgent").await?, "LabAgent/1.0");
    let sent: Value = eval(page, "fetch('/api/echo-headers').then(r => r.json())").await?;
    assert_eq!(sent["user-agent"], "LabAgent/1.0");
    assert!(sent["accept-language"].as_str().unwrap_or_default().contains("de-DE"), "{sent}");
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn geolocation_with_a_granted_permission() -> Result<()> {
    let l = lab_with(ContextOptions {
        geolocation: Some(Geolocation::new(52.52, 13.4)),
        permissions: vec!["geolocation".into()],
        ..ContextOptions::default()
    })
    .await;
    let page = &l.page;
    page.goto("/network/headers.html").await?;
    let here = "new Promise((ok, err) => navigator.geolocation.getCurrentPosition((p) => ok([p.coords.latitude, p.coords.longitude]), err))";
    assert_eq!(eval::<Vec<f64>>(page, here).await?, vec![52.52, 13.4]);
    l.context.set_geolocation(Some(Geolocation::new(1.0, 2.0))).await?;
    page.reload().await?;
    assert_eq!(eval::<Vec<f64>>(page, here).await?[0], 1.0);
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn set_offline_fails_requests_and_flips_navigator_online() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/network/fetcher.html").await?;
    l.context.set_offline(true).await?;
    assert!(!eval::<bool>(page, "navigator.onLine").await?);
    assert_eq!(eval::<String>(page, "fetch('/api/items').then(() => 'ok', () => 'failed')").await?, "failed");
    l.context.set_offline(false).await?;
    assert!(eval::<bool>(page, "navigator.onLine").await?);
    assert_eq!(eval::<i64>(page, "fetch('/api/items').then((r) => r.status)").await?, 200);
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn http_credentials_answer_a_basic_auth_challenge() -> Result<()> {
    let l = lab_with(ContextOptions {
        http_credentials: Some(HttpCredentials { username: "lab".into(), password: "secret".into(), origin: None }),
        ..ContextOptions::default()
    })
    .await;
    l.page.goto("/basic-auth").await?;
    expect(&l.page.locator("#who")).to_have_text("signed in").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn java_script_enabled_false_runs_no_page_script() -> Result<()> {
    let l = lab_with(ContextOptions { java_script_enabled: false, ..ContextOptions::default() }).await;
    l.page.goto("/page/timer.html").await?;
    l.page.wait_for_timeout(std::time::Duration::from_millis(900)).await;
    expect(&l.page.locator("#o")).to_have_text("wait").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn expose_function_on_the_context_reaches_its_pages() -> Result<()> {
    let l = lab().await;
    l.context
        .expose_function("labAdd", |args| async move {
            let n = |i: usize| args.get(i).and_then(Value::as_i64).unwrap_or(0);
            Ok(Value::from(n(0) + n(1)))
        })
        .await?;
    l.page.goto("/network/headers.html").await?;
    assert_eq!(eval::<i64>(&l.page, "window.labAdd(2, 3)").await?, 5);
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn extra_http_headers_and_has_touch_from_options() -> Result<()> {
    let l = lab_with(ContextOptions {
        extra_http_headers: vec![("x-lab".into(), "ctx".into())],
        has_touch: true,
        ..ContextOptions::default()
    })
    .await;
    let page = &l.page;
    page.goto("/network/headers.html").await?;
    let sent: Value = eval(page, "fetch('/api/echo-headers').then(r => r.json())").await?;
    assert_eq!(sent["x-lab"], "ctx");
    assert!(eval::<bool>(page, "'ontouchstart' in window").await?);
    l.close().await;
    Ok(())
}

// --- mobile ---------------------------------------------------------------

#[tokio::test]
async fn is_mobile_lays_a_page_without_a_viewport_tag_out_980_px_wide() -> Result<()> {
    let l = lab_with(ContextOptions { is_mobile: true, has_touch: true, ..ContextOptions::default() }).await;
    let page = &l.page;
    page.set_viewport_size(390, 664).await?;
    page.goto("/actions/click.html").await?;
    let width = |p: testsurfer::Page| async move { p.evaluate::<i64>("window.innerWidth", Value::Null).await };
    testsurfer::expect_poll(|| width(page.clone())).to_equal(980).await?;
    page.set_content("<meta name=\"viewport\" content=\"width=device-width\"><button onclick=\"this.textContent='hit'\" style=\"margin-left:300px\">go</button>").await?;
    testsurfer::expect_poll(|| width(page.clone())).to_equal(390).await?;
    let button = page.get_by_role("button", testsurfer::ByRole::default());
    button.click().await?;
    expect(&button).to_have_text("hit").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn browser_version_and_connection() -> Result<()> {
    let l = lab().await;
    assert!(!l.browser.version().is_empty());
    assert!(l.browser.is_connected());
    l.close().await;
    Ok(())
}
