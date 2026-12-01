//! lab/tests/page.spec.ts

use serde_json::{json, Value};
use testsurfer::{expect, expect_page, js, re, ByRole, Result};

use crate::support::lab;

// --- keyboard -----------------------------------------------------------

// Fields only: on macOS, WebKit's Tab skips buttons and links (Safari's default).
#[tokio::test]
async fn tab_and_shift_tab_move_focus_between_fields() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/keyboard/tab-order.html").await?;
    page.get_by_label("First").focus().await?;
    page.keyboard().press("Tab").await?;
    expect(&page.get_by_label("Second")).to_be_focused().await?;
    page.keyboard().press("Shift+Tab").await?;
    expect(&page.get_by_label("First")).to_be_focused().await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn shortcuts_with_modifiers_escape() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/keyboard/shortcut.html").await?;
    page.keyboard().press("ControlOrMeta+k").await?;
    expect(&page.locator("#o")).to_have_text("palette").await?;
    page.keyboard().press("Escape").await?;
    expect(&page.locator("#o")).to_have_text("closed").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn backspace_and_select_all_editing() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/keyboard/editing.html").await?;
    let field = page.get_by_label("Text");
    field.fill("abcdef").await?;
    field.press("Backspace").await?;
    expect(&field).to_have_value("abcde").await?;
    page.keyboard().press("ControlOrMeta+a").await?;
    page.keyboard().type_text("new").await?;
    expect(&field).to_have_value("new").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn arrow_keys_in_a_listbox() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/keyboard/arrows.html").await?;
    page.get_by_role("listbox", ByRole::default()).focus().await?;
    page.keyboard().press("ArrowDown").await?;
    page.keyboard().press("ArrowDown").await?;
    expect(&page.get_by_role("option", ByRole::default().name("Three"))).to_have_attribute("aria-selected", Some("true".into())).await?;
    l.close().await;
    Ok(())
}

// --- page ---------------------------------------------------------------

#[tokio::test]
async fn evaluate_with_arguments_of_many_types() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/page/nav-b.html").await?;
    let r: Value = page
        .evaluate(
            "({ d, n, re, nested }) => ({ year: d.getUTCFullYear(), big: n + 1n, flags: re.flags, deep: nested.a[1].b, back: new Date(0) })",
            json!({ "d": js::date("2024-01-01T00:00:00.000Z"), "n": js::bigint("41"), "re": js::regex("x", "gi"), "nested": { "a": [0, { "b": "ok" }] } }),
        )
        .await?;
    // A BigInt comes back as its digits, a Date as its ISO string.
    assert_eq!(r, json!({ "year": 2024, "big": "42", "flags": "gi", "deep": "ok", "back": "1970-01-01T00:00:00.000Z" }));
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn expose_function_and_add_init_script() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.expose_function("double", |args| async move { Ok(json!(args[0].as_i64().unwrap_or(0) * 2)) }).await?;
    page.add_init_script("window.early = 'before page scripts';").await?;
    page.goto("/page/nav-b.html").await?;
    let early: String = page.evaluate("window.early", Value::Null).await?;
    assert_eq!(early, "before page scripts");
    let doubled: i64 = page.evaluate("window.double(21)", Value::Null).await?;
    assert_eq!(doubled, 42);
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn dialogs_confirm_and_prompt() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/page/dialogs.html").await?;
    page.once_dialog(|d| async move { d.accept(None).await });
    page.get_by_role("button", ByRole::default().name("Confirm")).click().await?;
    expect(&page.locator("#o")).to_have_text("yes").await?;
    page.once_dialog(|d| async move { d.accept(Some("Ada")).await });
    page.get_by_role("button", ByRole::default().name("Prompt")).click().await?;
    expect(&page.locator("#o")).to_have_text("Ada").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn evaluate_handle_and_js_handle() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/page/nav-b.html").await?;
    let h = page.evaluate_handle("() => document.querySelector('h1')", Value::Null).await?;
    let text: String = h.evaluate("(el) => el.textContent", Value::Null).await?;
    assert_eq!(text, "B");
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn set_content_and_content() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.set_content("<main><p>Set from the test</p></main>").await?;
    expect(&page.get_by_text("Set from the test")).to_be_visible().await?;
    assert!(page.content().await?.contains("<main>"));
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn back_forward_reload_wait_for_url() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/page/nav-a.html").await?;
    page.get_by_role("link", ByRole::default().name("To B")).click().await?;
    page.wait_for_url("**/nav-b.html").await?;
    page.go_back().await?;
    expect_page(page).to_have_url(re("nav-a\\.html$")).await?;
    page.go_forward().await?;
    expect_page(page).to_have_url(re("nav-b\\.html$")).await?;
    page.reload().await?;
    expect(&page.get_by_role("heading", ByRole::default())).to_have_text("B").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn wait_for_function() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/page/timer.html").await?;
    page.wait_for_function("window.ready === true", std::time::Duration::from_secs(10)).await?;
    expect(&page.locator("#o")).to_have_text("ready").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn screenshots_element_and_page() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.set_viewport_size(400, 300).await?;
    page.goto("/page/visual.html").await?;
    let dpr: f64 = page.evaluate("devicePixelRatio", Value::Null).await?;
    let width = |png: &[u8]| f64::from(u32::from_be_bytes([png[16], png[17], png[18], png[19]]));
    let shot = page.locator("#box").screenshot().await?;
    assert_eq!(&shot[1..4], b"PNG");
    assert_eq!(width(&shot), 120.0 * dpr);
    let full = page.screenshot(false).await?;
    assert_eq!(width(&full), 400.0 * dpr);
    let b = page.locator("#box").bounding_box().await?.expect("rendered");
    assert_eq!((b.width, b.height), (120.0, 80.0));
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn each_test_starts_with_its_own_storage() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/page/storage.html").await?;
    expect(&page.locator("#o")).to_have_text("empty").await?;
    page.get_by_role("button", ByRole::default().name("Save")).click().await?;
    page.reload().await?;
    expect(&page.locator("#o")).to_have_text("had v").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn a_second_test_sees_none_of_the_first_ones_storage() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/page/storage.html").await?;
    expect(&page.locator("#o")).to_have_text("empty").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn a_second_page_in_the_same_context_shares_storage() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/page/storage.html").await?;
    page.get_by_role("button", ByRole::default().name("Save")).click().await?;
    let other = l.context.new_page().await?;
    other.goto("/page/storage.html").await?;
    expect(&other.locator("#o")).to_have_text("had v").await?;
    l.close().await;
    Ok(())
}

// --- pointer ------------------------------------------------------------

#[tokio::test]
async fn mouse_click_at_coordinates_on_a_canvas() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/canvas/draw.html").await?;
    let b = page.locator("#c").bounding_box().await?.expect("the canvas is rendered");
    page.mouse().click(b.x + 50.0, b.y + 40.0).await?;
    expect(&page.locator("#o")).to_have_attribute("data-click", Some(re("^(49|50|51),(39|40|41)$"))).await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn mouse_drag_draws_a_stroke() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/canvas/draw.html").await?;
    let b = page.locator("#c").bounding_box().await?.expect("the canvas is rendered");
    let mouse = page.mouse();
    mouse.move_to(b.x + 20.0, b.y + 20.0).await?;
    mouse.down().await?;
    mouse.move_to(b.x + 200.0, b.y + 150.0).await?;
    mouse.up().await?;
    expect(&page.locator("#o")).to_have_text(re("stroke \\d+")).await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn a_range_slider_by_keyboard() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/canvas/slider.html").await?;
    page.get_by_label("Volume").focus().await?;
    for _ in 0..5 {
        page.keyboard().press("ArrowRight").await?;
    }
    expect(&page.locator("#o")).to_have_text("5").await?;
    l.close().await;
    Ok(())
}
