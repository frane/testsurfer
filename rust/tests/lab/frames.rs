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

// --- popups --------------------------------------------------------------

#[tokio::test]
async fn window_open_gives_a_popup_with_an_opener() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/popups/opener.html").await?;
    let popup = page.wait_for_popup();
    page.get_by_role("button", ByRole::default().name("Open window")).click().await?;
    let popup = popup.await?;
    popup.wait_for_load_state().await?;
    expect(&popup.get_by_role("heading", ByRole::default())).to_have_text("Child window").await?;
    expect(&popup.locator("#o")).to_have_text("has opener").await?;
    assert!(popup.opener().is_some_and(|o| o.same(page)), "the opener is the page");
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn target_blank_opens_a_new_page_in_the_context() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/popups/opener.html").await?;
    let child = l.context.wait_for_page();
    page.get_by_role("link", ByRole::default().name("New tab link")).click().await?;
    let child = child.await?;
    child.wait_for_load_state().await?;
    testsurfer::expect_page(&child).to_have_url(testsurfer::re("child\\.html$")).await?;
    testsurfer::expect_page(page).to_have_url(testsurfer::re("opener\\.html$")).await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn a_popup_that_closes_itself() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/popups/opener.html").await?;
    let popup = page.wait_for_popup();
    page.get_by_role("button", ByRole::default().name("Open window")).click().await?;
    let popup = popup.await?;
    popup.wait_for_load_state().await?;
    let closed = popup.wait_for_close();
    popup.get_by_role("button", ByRole::default().name("Close me")).click().await?;
    closed.await?;
    assert!(popup.is_closed());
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
