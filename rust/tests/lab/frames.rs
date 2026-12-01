//! lab/tests/frames-shadow-popups.spec.ts (frames and shadow DOM)

use serde_json::Value;
use testsurfer::{expect, ByRole, Result};

use crate::support::lab;

#[tokio::test]
async fn frame_locator_into_a_same_origin_iframe() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/frames/same-origin.html").await?;
    let f = page.frame_locator("iframe[title=\"Inner\"]");
    f.get_by_label("Frame input").fill("lab").await?;
    f.get_by_role("button", ByRole::default().name("Greet")).click().await?;
    expect(&f.locator("#o")).to_have_text("hi lab").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn nested_iframes() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/frames/nested.html").await?;
    let deep = page.frame_locator("iframe[title=\"Middle\"]").frame_locator("iframe[title=\"Deepest\"]");
    deep.get_by_role("button", ByRole::default().name("Greet")).click().await?;
    expect(&deep.locator("#o")).to_have_text("hi ").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn srcdoc_iframe() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/frames/srcdoc.html").await?;
    let f = page.frame_locator("iframe[title=\"Srcdoc\"]");
    f.get_by_role("button", ByRole::default()).click().await?;
    expect(&f.get_by_role("button", ByRole::default())).to_have_text("pressed").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn frames_and_frame_evaluate() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/frames/same-origin.html").await?;
    page.wait_for_load_state().await?;
    let frames = page.frames().await?;
    let frame = frames.iter().find(|f| f.url().ends_with("/frames/inner.html")).expect("the inner frame is listed");
    let title: String = frame.evaluate("document.title", Value::Null).await?;
    assert_eq!(title, "inner");
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn a_cross_origin_iframe() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/frames/cross-origin.html").await?;
    let f = page.frame_locator("iframe[title=\"Other origin\"]");
    f.get_by_label("Frame input").fill("x").await?;
    f.get_by_role("button", ByRole::default().name("Greet")).click().await?;
    expect(&f.locator("#o")).to_have_text("hi x").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn slotted_content_and_shadow_buttons() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/shadow/slots.html").await?;
    expect(&page.get_by_role("heading", ByRole::default().name("Slotted title"))).to_be_visible().await?;
    expect(&page.get_by_role("button", ByRole::default().name("Card action"))).to_be_visible().await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn a_form_inside_a_custom_element() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/shadow/form.html").await?;
    page.get_by_label("User").fill("ada").await?;
    page.get_by_role("button", ByRole::default().name("Sign in")).click().await?;
    expect(&page.get_by_text("hi ada")).to_be_visible().await?;
    l.close().await;
    Ok(())
}
