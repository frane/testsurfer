//! lab/tests/locators.spec.ts

use std::time::Duration;

use testsurfer::{expect, re_flags, ByRole, ClickOptions, ErrorKind, Filter, Result};

use crate::support::lab;

fn role(name: &str) -> ByRole {
    ByRole::default().name(name)
}

#[tokio::test]
async fn get_by_role_with_name_exact_and_substring() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/locators/role-name.html").await?;
    expect(&page.get_by_role("button", role("Save"))).to_have_count(2).await?;
    expect(&page.get_by_role("button", role("Save").exact(true))).to_have_text("Save").await?;
    expect(&page.get_by_role("link", role("Save link"))).to_be_visible().await?;
    expect(&page.get_by_role("heading", role("Settings").level(2))).to_be_visible().await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn get_by_label_for_wrapping_aria_labelledby() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/locators/label-for.html").await?;
    expect(&page.get_by_label("Email")).to_have_attribute("id", Some("e".into())).await?;
    expect(&page.get_by_label("Name")).to_have_attribute("id", Some("n".into())).await?;
    expect(&page.get_by_label("Phone")).to_have_attribute("id", Some("p".into())).await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn aria_label_names() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/locators/aria-label.html").await?;
    expect(&page.get_by_role("button", role("Close dialog"))).to_have_text("×").await?;
    expect(&page.get_by_label("Search the site")).to_be_visible().await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn get_by_placeholder() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/locators/placeholder.html").await?;
    page.get_by_placeholder("Your email").fill("a@b.co").await?;
    expect(&page.get_by_placeholder("Your email")).to_have_value("a@b.co").await?;
    expect(&page.get_by_placeholder("Comment")).to_be_editable().await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn get_by_alt_text_and_get_by_title() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/locators/alt-title.html").await?;
    expect(&page.get_by_alt_text("Company logo")).to_be_attached().await?;
    expect(&page.get_by_title("Due date")).to_have_text("Fri").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn get_by_test_id_scopes_a_chain() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/locators/test-id.html").await?;
    expect(&page.get_by_test_id("cart").get_by_role("button", role("Remove"))).to_have_count(1).await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn get_by_text_substring_exact_regexp() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/locators/text.html").await?;
    expect(&page.get_by_text("hello world")).to_have_count(2).await?;
    expect(&page.get_by_text_exact("Hello World")).to_have_count(1).await?;
    expect(&page.get_by_text(re_flags("total: \\d+ items", "i"))).to_be_visible().await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn css_pierces_open_shadow_roots() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/locators/css-shadow.html").await?;
    expect(&page.locator("button.inner")).to_have_text("Inside shadow").await?;
    expect(&page.locator(".deep")).to_have_text("Deep text").await?;
    expect(&page.get_by_role("button", role("Inside shadow"))).to_be_visible().await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn xpath() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/locators/xpath.html").await?;
    expect(&page.locator("xpath=//li[@class=\"pick\"]")).to_have_text("two").await?;
    expect(&page.locator("//li")).to_have_count(3).await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn first_last_nth() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/locators/nth.html").await?;
    let items = page.get_by_role("listitem", ByRole::default());
    expect(&items.first()).to_have_text("a").await?;
    expect(&items.last()).to_have_text("d").await?;
    expect(&items.nth(2)).to_have_text("c").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn filter_by_text_by_child_visible() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/locators/filter.html").await?;
    let rows = page.get_by_role("listitem", ByRole::default());
    expect(&rows.filter(Filter::default().has_text("Banana")).get_by_role("button", ByRole::default())).to_have_text("Buy").await?;
    let sold_out = page.get_by_role("button", role("Sold out"));
    expect(&rows.filter(Filter::default().has(&sold_out))).to_contain_text("Cherry").await?;
    expect(&rows.filter(Filter::default().has_not_text("Apple"))).to_have_count(2).await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn and_or() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/locators/and-or.html").await?;
    expect(&page.get_by_role("button", ByRole::default()).and(&page.locator(".primary"))).to_have_text("Go").await?;
    expect(&page.get_by_role("button", role("Go too")).or(&page.get_by_role("link", ByRole::default()))).to_have_count(2).await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn strict_mode_reports_every_match() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/locators/strict.html").await?;
    let err = page
        .get_by_role("button", role("Delete"))
        .click_with(ClickOptions { timeout: Some(Duration::from_secs(1)), ..ClickOptions::default() })
        .await
        .unwrap_err();
    assert_eq!(err.kind, ErrorKind::StrictMode);
    assert!(err.message.contains("strict mode violation"), "{err}");
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn hidden_elements_are_skipped_by_role_counted_by_css() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/locators/hidden.html").await?;
    expect(&page.get_by_role("button", ByRole::default())).to_have_count(1).await?;
    expect(&page.locator("button")).to_have_count(3).await?;
    expect(&page.locator("button:visible")).to_have_text("Visible").await?;
    l.close().await;
    Ok(())
}
