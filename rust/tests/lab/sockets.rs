//! lab/tests/websocket.spec.ts, worker.spec.ts and filechooser.spec.ts

use serde_json::{json, Value};
use testsurfer::{expect, expect_poll, ByRole, Event, InputFile, Result, WsPayload};

use crate::support::{lab, server};

fn ws_url() -> String {
    format!("{}/ws", server::origin().replacen("http", "ws", 1))
}

#[tokio::test]
async fn page_websocket_events_report_frames_both_ways() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/page/nav-a.html").await?;
    let ws = page.wait_for_web_socket();
    let _: Value = page
        .evaluate(
            "(u) => { const s = new WebSocket(u); window.__got = new Promise((r) => (s.onmessage = (e) => r(e.data))); s.onopen = () => s.send('hi'); return null; }",
            json!(ws_url()),
        )
        .await?;
    let ws = ws.await?;
    assert_eq!(ws.url(), ws_url());
    assert_eq!(ws.wait_for_frame_sent().await?, WsPayload::from("hi"));
    assert_eq!(ws.wait_for_frame_received().await?, WsPayload::from("echo:hi"));
    assert_eq!(page.evaluate::<String>("window.__got", Value::Null).await?, "echo:hi");
    l.close().await;
    Ok(())
}

const ASK: &str = "(u) => new Promise((r) => { const s = new WebSocket(u); s.onopen = () => s.send(window.__say); s.onmessage = (e) => r(e.data); })";

#[tokio::test]
async fn route_web_socket_answers_without_a_server() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.route_web_socket("**/mock", |ws| async move {
        let reply = ws.clone();
        ws.on_message(move |m| {
            let reply = reply.clone();
            async move { reply.send(format!("mocked:{}", m.text())).await }
        });
        Ok(())
    })
    .await?;
    page.goto("/page/nav-a.html").await?;
    let _: Value = page.evaluate("(window.__say = 'ping', null)", Value::Null).await?;
    let got: String = page.evaluate(ASK, json!(ws_url().replace("/ws", "/mock"))).await?;
    assert_eq!(got, "mocked:ping");
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn route_web_socket_with_connect_to_server_changes_what_the_server_says() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.route_web_socket("**/ws", |ws| async move {
        let server = ws.connect_to_server()?;
        let page_side = ws.clone();
        server.on_message(move |m| {
            let page_side = page_side.clone();
            async move { page_side.send(m.text().to_uppercase()).await }
        });
        Ok(())
    })
    .await?;
    page.goto("/page/nav-a.html").await?;
    let _: Value = page.evaluate("(window.__say = 'abc', null)", Value::Null).await?;
    let got: String = page.evaluate(ASK, json!(ws_url())).await?;
    assert_eq!(got, "ECHO:ABC");
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn worker_events_and_worker_evaluate() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/page/nav-a.html").await?;
    let worker = page.wait_for_worker();
    let _: Value = page.evaluate("(window.w = new Worker('/page/worker.js'), null)", Value::Null).await?;
    let worker = worker.await?;
    assert!(worker.url().contains("/page/worker.js"));
    expect_poll(|| async { worker.evaluate::<i64>("() => self.counter + 1", Value::Null).await }).to_equal(42).await?;
    assert_eq!(page.workers().len(), 1);
    let reply: String = page
        .evaluate("() => new Promise((r) => { window.w.onmessage = (e) => r(e.data); window.w.postMessage('hi'); })", Value::Null)
        .await?;
    assert_eq!(reply, "worker got hi");
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn console_messages_from_a_worker() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/page/nav-a.html").await?;
    let msg = page.wait_for_event(|e| matches!(e, Event::Console(m) if m.text() == "from the worker"), None);
    let _: Value = page
        .evaluate("() => { new Worker(URL.createObjectURL(new Blob(['console.log(\"never\")']))); window.w2 = new Worker('/page/worker-log.js'); return null; }", Value::Null)
        .await?;
    let Event::Console(m) = msg.await? else { unreachable!() };
    assert!(m.worker().is_some());
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn filechooser_from_a_button_that_clicks_the_input() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/page/upload.html").await?;
    let chooser = page.wait_for_file_chooser();
    page.get_by_role("button", ByRole::default().name("Choose files")).click().await?;
    let chooser = chooser.await?;
    assert!(chooser.is_multiple());
    chooser
        .set_files(&[
            InputFile::Buffer { name: "a.txt".into(), mime_type: "text/plain".into(), buffer: b"a".to_vec() },
            InputFile::Buffer { name: "b.txt".into(), mime_type: "text/plain".into(), buffer: b"b".to_vec() },
        ])
        .await?;
    expect(&page.locator("#names")).to_have_text("a.txt,b.txt").await?;
    l.close().await;
    Ok(())
}
