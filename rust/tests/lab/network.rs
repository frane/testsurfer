//! lab/tests/network.spec.ts

use serde_json::{json, Value};
use testsurfer::{expect, ByRole, Event, Fulfill, NewCookie, Overrides, Result};

use crate::support::{lab, server};

#[tokio::test]
async fn route_fulfill_with_json() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.route("**/api/items", |r| async move { r.fulfill(Fulfill::json(&json!({ "items": ["mocked"] }))).await }).await?;
    page.goto("/network/fetcher.html").await?;
    page.get_by_role("button", ByRole::default().name("Load")).click().await?;
    expect(&page.get_by_role("listitem", ByRole::default())).to_have_texts(&["mocked".into()]).await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn route_fetch_and_modify_the_response() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.route("**/api/items", |r| async move {
        let res = r.fetch(Overrides::default()).await?;
        let mut body: Value = res.json().await?;
        body["items"].as_array_mut().expect("items").push(json!("extra"));
        r.fulfill(Fulfill::from_response(&res).with_json(&body)).await
    })
    .await?;
    page.goto("/network/fetcher.html").await?;
    page.get_by_role("button", ByRole::default().name("Load")).click().await?;
    expect(&page.get_by_role("listitem", ByRole::default())).to_have_count(4).await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn route_abort() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.route("**/api/items", |r| async move { r.abort(None).await }).await?;
    page.goto("/network/fetcher.html").await?;
    page.get_by_role("button", ByRole::default().name("Load")).click().await?;
    expect(&page.locator("#err")).to_have_text("failed").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn route_continue_with_an_added_header() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.route("**/api/echo-headers", |r| async move {
        let mut headers = r.request().headers().clone();
        headers.insert("x-lab".into(), "yes".into());
        r.continue_(Overrides { headers: Some(headers), ..Overrides::default() }).await
    })
    .await?;
    page.goto("/network/headers.html").await?;
    page.get_by_role("button", ByRole::default().name("Send")).click().await?;
    expect(&page.locator("#o")).to_have_text("yes").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn set_extra_http_headers() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.set_extra_http_headers(&[("x-lab", "extra")]).await?;
    page.goto("/network/headers.html").await?;
    page.get_by_role("button", ByRole::default().name("Send")).click().await?;
    expect(&page.locator("#o")).to_have_text("extra").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn wait_for_response_and_request_events() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/network/fetcher.html").await?;
    let seen = std::sync::Arc::new(std::sync::Mutex::new(Vec::<String>::new()));
    let log = seen.clone();
    page.on(move |e| {
        if let Event::Request(r) = e {
            log.lock().unwrap().push(r.url().to_string());
        }
    });
    let res = page.wait_for_response("**/api/items");
    page.get_by_role("button", ByRole::default().name("Load")).click().await?;
    let res = res.await?;
    assert_eq!(res.status(), 200);
    assert_eq!(res.json::<Value>().await?, json!({ "items": ["alpha", "bravo", "charlie"] }));
    assert!(seen.lock().unwrap().iter().any(|u| u.ends_with("/api/items")));
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn a_routed_document() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.route("**/network/virtual.html", |r| async move { r.fulfill(Fulfill::body("<h1>Made up</h1>").content_type("text/html")).await }).await?;
    page.goto("/network/virtual.html").await?;
    expect(&page.get_by_role("heading", ByRole::default())).to_have_text("Made up").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn an_aborted_image() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.route("**/*.png", |r| async move { r.abort(None).await }).await?;
    page.goto("/network/image.html").await?;
    expect(&page.locator("#o")).to_have_text("error").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn goto_follows_redirects_and_returns_the_final_response() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    let res = page.goto("/redirect").await?.expect("a response");
    assert!(res.url().ends_with("/network/landed.html"), "{}", res.url());
    let from = res.request().redirected_from().expect("a redirect led here");
    assert!(from.url().ends_with("/redirect-2"), "{}", from.url());
    expect(&page.get_by_role("heading", ByRole::default())).to_have_text("Landed").await?;
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn cookies_set_by_the_server_and_add_cookies() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    l.context.add_cookies(&[NewCookie::for_url("pre", "set", &format!("{}/", server::origin()))]).await?;
    page.goto("/network/cookie.html").await?;
    page.get_by_role("button", ByRole::default().name("Cookie")).click().await?;
    expect(&page.locator("#o")).to_contain_text("lab=1").await?;
    expect(&page.locator("#o")).to_contain_text("pre=set").await?;
    l.close().await;
    Ok(())
}
