//! lab/tests/actions.spec.ts

use testsurfer::{expect, ByRole, ClickOptions, InputFile, MouseButton, Result, SelectOption, TextMatch};

use crate::support::{lab, temp_file};

#[tokio::test]
async fn click_is_a_trusted_event() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/actions/click.html").await?;
    page.locator("#b").click().await?;
    page.locator("#b").click().await?;
    expect(&page.locator("#b")).to_have_text("2").await?;
    expect(&page.locator("#trust")).to_have_text("trusted").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn dblclick() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/actions/dblclick.html").await?;
    page.locator("#d").dblclick().await?;
    expect(&page.locator("#d")).to_have_text("double").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn right_click_opens_a_context_menu_handler() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/actions/right-click.html").await?;
    page.locator("#t").click_with(ClickOptions { button: MouseButton::Right, ..ClickOptions::default() }).await?;
    expect(&page.locator("#t")).to_have_text("menu 2").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn click_with_modifiers() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/actions/modifiers.html").await?;
    page.locator("#a")
        .click_with(ClickOptions { modifiers: vec!["Shift".into(), "Alt".into()], ..ClickOptions::default() })
        .await?;
    expect(&page.locator("#o")).to_have_text("shift+alt").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn hover_reveals_a_css_hover_menu() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/actions/hover-menu.html").await?;
    let sign_out = page.get_by_role("link", ByRole::default().name("Sign out"));
    expect(&sign_out).to_be_hidden().await?;
    page.get_by_text("Account").hover().await?;
    expect(&sign_out).to_be_visible().await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn fill_fires_input_events() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/actions/fill.html").await?;
    page.locator("#i").fill("hello").await?;
    page.locator("#t").fill("line one\nline two").await?;
    expect(&page.locator("#out")).to_have_text("input:hello").await?;
    expect(&page.locator("#t")).to_have_value("line one\nline two").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn fill_and_type_into_contenteditable() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/actions/contenteditable.html").await?;
    page.get_by_label("Editor").fill("Rich ").await?;
    page.get_by_label("Editor").press_sequentially("text").await?;
    expect(&page.get_by_label("Editor")).to_have_text("Rich text").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn enter_submits_a_form() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/actions/press-enter.html").await?;
    page.get_by_label("Query").fill("lab").await?;
    page.get_by_label("Query").press("Enter").await?;
    expect(&page.locator("#o")).to_have_text("submitted lab").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn check_uncheck_radio_switch() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/actions/check.html").await?;
    page.get_by_label("Agree").check().await?;
    expect(&page.get_by_label("Agree")).to_be_checked().await?;
    page.get_by_label("Agree").uncheck().await?;
    expect(&page.get_by_label("Agree")).not().to_be_checked().await?;
    page.get_by_role("radio", ByRole::default().name("Large")).check().await?;
    expect(&page.get_by_role("radio", ByRole::default().name("Small"))).not().to_be_checked().await?;
    page.get_by_role("switch", ByRole::default().name("Dark mode")).set_checked(true).await?;
    expect(&page.get_by_role("switch", ByRole::default())).to_be_checked().await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn select_option_by_label_value_several() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/actions/select.html").await?;
    page.get_by_label("Color").select_option(&["Blue".into()]).await?;
    expect(&page.get_by_label("Color")).to_have_value("Blue").await?;
    page.get_by_label("Color").select_option(&[SelectOption::Value("g".into())]).await?;
    expect(&page.get_by_label("Color")).to_have_value("g").await?;
    page.get_by_label("Tags").select_option(&["a".into(), "c".into()]).await?;
    expect(&page.get_by_label("Tags")).to_have_values(&[TextMatch::from("a"), TextMatch::from("c")]).await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn set_input_files_from_disk_and_from_a_buffer() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/actions/upload.html").await?;
    let file = temp_file("note.txt", b"hello");
    page.get_by_label("Files").set_input_files(&[InputFile::from(&file)]).await?;
    expect(&page.locator("#o")).to_have_text("note.txt:5").await?;
    page.get_by_label("Files")
        .set_input_files(&[
            InputFile::Buffer { name: "a.json".into(), mime_type: "application/json".into(), buffer: br#"{"a":1}"#.to_vec() },
            InputFile::Buffer { name: "b.txt".into(), mime_type: "text/plain".into(), buffer: b"hi".to_vec() },
        ])
        .await?;
    expect(&page.locator("#o")).to_have_text("a.json:7,b.txt:2").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn drag_to_fires_the_html5_drag_events() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/actions/drag.html").await?;
    page.get_by_text("second").drag_to(&page.locator("#drop")).await?;
    expect(&page.locator("#drop")).to_have_text("dropped y").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn click_waits_until_an_overlay_is_gone() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/actions/covered.html").await?;
    page.get_by_role("button", ByRole::default().name("Under")).click().await?;
    expect(&page.get_by_role("button", ByRole::default())).to_have_text("clicked").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn click_scrolls_inside_a_scroll_container() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/actions/scroll-container.html").await?;
    page.get_by_role("button", ByRole::default().name("Far away")).click().await?;
    expect(&page.get_by_role("button", ByRole::default())).to_have_text("reached").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn focus_and_blur() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/actions/focus-blur.html").await?;
    page.get_by_label("A").focus().await?;
    expect(&page.locator("#o")).to_have_text("a focused").await?;
    expect(&page.get_by_label("A")).to_be_focused().await?;
    page.get_by_label("A").blur().await?;
    expect(&page.locator("#o")).to_have_text("a blurred").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn click_waits_for_a_disabled_button_to_enable() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/actions/disabled-waits.html").await?;
    page.get_by_role("button", ByRole::default().name("Go")).click().await?;
    expect(&page.get_by_role("button", ByRole::default())).to_have_text("ran").await?;
    l.close().await;
    Ok(())
}
