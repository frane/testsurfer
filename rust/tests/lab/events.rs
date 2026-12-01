//! lab/tests/events.spec.ts

use std::sync::{Arc, Mutex};
use std::time::Duration;

use testsurfer::{expect_poll, ByRole, Event, Result};

use crate::support::lab;

#[tokio::test]
async fn download_from_a_link_and_from_a_blob() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    page.goto("/page/download.html").await?;
    let d1 = page.wait_for_event(|e| matches!(e, Event::Download(_)), None);
    page.get_by_text("Download the report").click().await?;
    let Event::Download(d1) = d1.await? else { unreachable!() };
    assert_eq!(d1.suggested_filename(), "report.txt");
    assert_eq!(std::fs::read_to_string(d1.path().await?).expect("saved"), "lab report");
    let d2 = page.wait_for_event(|e| matches!(e, Event::Download(_)), None);
    page.get_by_role("button", ByRole::default().name("Save a blob")).click().await?;
    let Event::Download(d2) = d2.await? else { unreachable!() };
    assert_eq!(d2.suggested_filename(), "made.txt");
    assert_eq!(std::fs::read_to_string(d2.path().await?).expect("saved"), "made here");
    l.close().await;
    Ok(())
}

#[tokio::test]
async fn load_domcontentloaded_and_framenavigated() -> Result<()> {
    let l = lab().await;
    let page = &l.page;
    let seen = Arc::new(Mutex::new(Vec::<String>::new()));
    let log = seen.clone();
    page.on(move |e| {
        let s = match e {
            Event::DomContentLoaded => "dom".to_string(),
            Event::Load => "load".to_string(),
            Event::FrameNavigated(u) => format!("nav {}", u.split_once("://").and_then(|(_, r)| r.find('/').map(|i| r[i..].to_string())).unwrap_or_default()),
            _ => return,
        };
        log.lock().unwrap().push(s);
    });
    page.goto("/page/nav-a.html").await?;
    let s = seen.clone();
    expect_poll(move || {
        let v = s.lock().unwrap().clone();
        async move { Ok(v.contains(&"load".to_string()) && v.contains(&"dom".to_string())) }
    })
    .with_timeout(Duration::from_secs(5))
    .to_equal(true)
    .await?;
    assert!(seen.lock().unwrap().contains(&"nav /page/nav-a.html".to_string()), "{:?}", seen.lock().unwrap());
    l.close().await;
    Ok(())
}
