//! lab/tests/clock.spec.ts

use std::time::Duration;

use serde_json::Value;
use testsurfer::{expect, ClockTime, Result};

use crate::support::lab;

async fn iso(page: &testsurfer::Page) -> Result<String> {
    page.evaluate("new Date().toISOString()", Value::Null).await
}

#[tokio::test]
async fn install_fast_forward_and_run_for_drive_timers_and_date() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.clock().install(Some(ClockTime::from("2024-02-02T08:00:00Z"))).await?;
    page.goto("/page/timer5.html").await?;
    assert!(iso(page).await?.starts_with("2024-02-02T08:00:0"));
    expect(&page.locator("#o")).to_have_text("wait").await?;
    page.clock().run_for(Duration::from_millis(5100)).await?;
    expect(&page.locator("#o")).to_have_text("ready").await?;
    page.clock().fast_forward_str("01:00:00").await?;
    assert!(iso(page).await?.starts_with("2024-02-02T09:00:"));
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn pause_at_holds_time_resume_lets_it_run() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/page/timer.html").await?;
    page.clock().pause_at("2030-01-01T00:00:00Z").await?;
    let a: f64 = page.evaluate("Date.now()", Value::Null).await?;
    page.wait_for_timeout(Duration::from_millis(200)).await;
    assert_eq!(page.evaluate::<f64>("Date.now()", Value::Null).await?, a);
    page.clock().resume().await?;
    page.wait_for_timeout(Duration::from_millis(200)).await;
    assert!(page.evaluate::<f64>("Date.now()", Value::Null).await? > a);
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn set_fixed_time_and_set_system_time() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.clock().set_fixed_time("2020-05-05T00:00:00Z").await?;
    page.goto("/page/timer.html").await?;
    assert_eq!(iso(page).await?, "2020-05-05T00:00:00.000Z");
    expect(&page.locator("#o")).to_have_text("ready").await?;
    l.close().await;
    Ok(())
}
