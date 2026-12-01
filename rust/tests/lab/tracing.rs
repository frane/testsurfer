//! lab/tests/tracing.spec.ts

use std::io::Read;

use testsurfer::{expect, ByRole, Result, TraceOptions};

use crate::support::lab;

/// The entries of a zip (stored or deflated).
fn unzip(buf: &[u8]) -> Vec<(String, Vec<u8>)> {
    let u16le = |at: usize| usize::from(u16::from_le_bytes([buf[at], buf[at + 1]]));
    let u32le = |at: usize| u32::from_le_bytes([buf[at], buf[at + 1], buf[at + 2], buf[at + 3]]) as usize;
    let mut eocd = buf.len() - 22;
    while u32le(eocd) != 0x0605_4b50 {
        eocd -= 1;
    }
    let mut p = u32le(eocd + 16);
    let mut out = Vec::new();
    for _ in 0..u16le(eocd + 10) {
        let (method, size, n, x, c, local) = (u16le(p + 10), u32le(p + 20), u16le(p + 28), u16le(p + 30), u16le(p + 32), u32le(p + 42));
        let name = String::from_utf8_lossy(&buf[p + 46..p + 46 + n]).into_owned();
        let start = local + 30 + u16le(local + 26) + u16le(local + 28);
        let data = &buf[start..start + size];
        let mut bytes = Vec::new();
        if method == 8 {
            flate2::read::DeflateDecoder::new(data).read_to_end(&mut bytes).expect("inflate");
        } else {
            bytes = data.to_vec();
        }
        out.push((name, bytes));
        p += 46 + n + x + c;
    }
    out
}

#[tokio::test]
async fn tracing_writes_a_trace_with_actions_screenshots_and_network() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    let file = std::env::var("KEEP_TRACE").map_or_else(|_| std::env::temp_dir().join(format!("lab-trace-{}.zip", std::process::id())), std::path::PathBuf::from);
    l.context.tracing().start(TraceOptions { screenshots: true, ..TraceOptions::default() }).await?;
    page.goto("/network/fetcher.html").await?;
    page.get_by_role("button", ByRole::default().name("Load")).click().await?;
    expect(&page.get_by_role("listitem", ByRole::default())).to_have_count(3).await?;
    l.context.tracing().stop(&file).await?;
    let files = unzip(&std::fs::read(&file).expect("the trace"));
    let get = |suffix: &str| files.iter().find(|(n, _)| n.ends_with(suffix)).map(|(_, b)| String::from_utf8_lossy(b).into_owned()).unwrap_or_default();
    let events: Vec<serde_json::Value> = get(".trace").lines().map(|l| serde_json::from_str(l).expect("JSON line")).collect();
    assert_eq!(events[0]["type"], "context-options");
    assert!(events.iter().any(|e| e["type"] == "before" && e["method"] == "click"));
    assert!(events.iter().any(|e| e["type"] == "screencast-frame"));
    assert!(get(".network").contains("/api/items"));
    l.close().await;
    Ok(())
}
