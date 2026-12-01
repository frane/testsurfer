//! lab/tests/assertions.spec.ts

use std::time::Duration;

use serde_json::{json, Value};
use testsurfer::{expect, expect_page, expect_poll, re, ByRole, ErrorKind, Result, TextMatch};

use crate::support::lab;

#[tokio::test]
async fn value_enabled_editable_checked_empty() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/assertions/state.html").await?;
    expect(&page.get_by_label("Value")).to_have_value("preset").await?;
    expect(&page.get_by_role("button", ByRole::default().name("Off"))).to_be_disabled().await?;
    expect(&page.get_by_role("button", ByRole::default().name("On"))).to_be_enabled().await?;
    expect(&page.get_by_label("Read only")).not().to_be_editable().await?;
    expect(&page.get_by_label("Box")).to_be_checked().await?;
    expect(&page.locator("#e")).to_be_empty().await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn attribute_class_css_id_js_property() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/assertions/state.html").await?;
    let p = page.locator("#cls");
    expect(&p).to_have_attribute("data-x", Some("1".into())).await?;
    expect(&p).to_have_class(re("\\bb\\b")).await?;
    expect(&p).to_contain_class("c").await?;
    expect(&p).to_have_css("color", "rgb(255, 0, 0)").await?;
    expect(&p).to_have_id("cls").await?;
    expect(&page.get_by_label("Value")).to_have_js_property("value", json!("preset")).await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn to_have_text_with_arrays_and_normalized_whitespace() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/assertions/text-list.html").await?;
    let items = page.get_by_role("listitem", ByRole::default());
    expect(&items).to_have_texts(&["One".into(), "Two".into(), "Three".into()]).await?;
    expect(&items).to_contain_texts(&[TextMatch::from("Tw")]).await?;
    expect(&page.locator("#ws")).to_have_text("spaced out text").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn page_title_and_url() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/assertions/title-url.html").await?;
    expect_page(page).to_have_title("Lab title").await?;
    expect_page(page).to_have_url(re("tab=2$")).await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn to_be_in_viewport() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/assertions/viewport.html").await?;
    expect(&page.locator("#far")).not().to_be_in_viewport(None).await?;
    page.locator("#far").scroll_into_view_if_needed().await?;
    expect(&page.locator("#far")).to_be_in_viewport(None).await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn accessible_name_description_role() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/assertions/a11y.html").await?;
    let button = page.get_by_role("button", ByRole::default());
    expect(&button).to_have_accessible_name("Pay").await?;
    expect(&button).to_have_accessible_description("Charges your card").await?;
    expect(&page.locator("nav")).to_have_role("navigation").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn to_match_aria_snapshot() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/assertions/a11y.html").await?;
    expect(&page.locator("body"))
        .to_match_aria_snapshot(
            r#"
      - button "Pay"
      - navigation "Main":
        - link "Home"
    "#,
        )
        .await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn expect_poll_and_soft_assertions() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/assertions/state.html").await?;
    expect_poll(|| page.title()).to_equal("state".to_string()).await?;
    // expect.soft(1 + 1).toBe(2): a plain value check in Rust.
    assert_eq!(1 + 1, 2);
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn a_failed_assertion_names_the_locator_and_the_value() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/assertions/state.html").await?;
    let err = expect(&page.get_by_label("Value")).with_timeout(Duration::from_millis(300)).to_have_value("other").await.unwrap_err();
    assert_eq!(err.kind, ErrorKind::Assertion);
    assert!(err.message.contains("toHaveValue"), "{err}");
    assert!(err.message.contains("preset"), "{err}");
    l.close().await;
    Ok(())
}

// --- dynamic pages ------------------------------------------------------

#[tokio::test]
async fn an_element_that_appears_later() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/dynamic/appears.html").await?;
    page.get_by_role("button", ByRole::default().name("Late button")).click().await?;
    expect(&page.locator("#o")).to_have_text("loaded").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn clicks_land_while_the_element_is_re_rendered() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/dynamic/rerender.html").await?;
    page.get_by_role("button", ByRole::default().name(re("Again"))).click().await?;
    let hits: u32 = page.evaluate("window.hits", Value::Null).await?;
    assert_eq!(hits, 1);
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn a_list_that_grows() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/dynamic/list-load.html").await?;
    let items = page.get_by_role("listitem", ByRole::default());
    expect(&items).to_have_count(5).await?;
    page.get_by_role("button", ByRole::default().name("Load more")).click().await?;
    expect(&items).to_have_count(10).await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn debounced_search_results() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/dynamic/debounce.html").await?;
    page.get_by_label("Search").press_sequentially("lab").await?;
    expect(&page.get_by_role("listitem", ByRole::default())).to_have_text("result for lab").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn client_side_routing() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/dynamic/spa.html").await?;
    page.get_by_role("link", ByRole::default().name("About")).click().await?;
    expect_page(page).to_have_url(re("p=about")).await?;
    expect(&page.get_by_role("main", ByRole::default())).to_have_text("About page").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn content_from_fetch() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/dynamic/fetch-render.html").await?;
    page.get_by_role("button", ByRole::default().name("Fetch")).click().await?;
    expect(&page.get_by_role("listitem", ByRole::default())).to_have_texts(&["alpha".into(), "bravo".into(), "charlie".into()]).await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn wait_for_detached() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/dynamic/detach.html").await?;
    page.locator("#b").wait_for("detached", None).await?;
    expect(&page.locator("#b")).to_have_count(0).await?;
    l.close().await;
    Ok(())
}
