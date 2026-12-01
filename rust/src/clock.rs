//! Playwright's Clock: fake time in the page, done by the daemon (`vs_clock`).

use std::time::{Duration, SystemTime, UNIX_EPOCH};

use base64::Engine as _;
use serde_json::{json, Value};
use vs_protocol::Request;

use crate::context::BrowserContext;
use crate::error::{Error, Result};
use crate::page::Page;

/// A point in time: Unix milliseconds, a `SystemTime`, or an ISO 8601 string.
#[derive(Debug, Clone)]
pub enum ClockTime {
    Millis(i64),
    System(SystemTime),
    Iso(String),
}

impl From<i64> for ClockTime {
    fn from(ms: i64) -> Self {
        Self::Millis(ms)
    }
}

impl From<SystemTime> for ClockTime {
    fn from(t: SystemTime) -> Self {
        Self::System(t)
    }
}

impl From<&str> for ClockTime {
    fn from(s: &str) -> Self {
        Self::Iso(s.to_string())
    }
}

/// `2024-02-02T08:00:00Z` (or with an offset or fraction) as Unix milliseconds.
fn iso_millis(s: &str) -> Option<i64> {
    let (date, rest) = s.split_once('T').unwrap_or((s, "00:00:00Z"));
    let mut ymd = date.split('-').map(|p| p.parse::<i64>().ok());
    let (year, month, day) = (ymd.next()??, ymd.next()??, ymd.next()??);
    let (time, offset_min) = if let Some(t) = rest.strip_suffix('Z') {
        (t, 0)
    } else if let Some(i) = rest.rfind(['+', '-']) {
        let (clock, offset) = rest.split_at(i);
        let sign = if offset.starts_with('-') { -1 } else { 1 };
        let mut hm = offset[1..].split(':').map(|p| p.parse::<i64>().ok());
        (clock, sign * (hm.next()?? * 60 + hm.next().flatten().unwrap_or(0)))
    } else {
        (rest, 0)
    };
    let mut hms = time.split(':');
    let hour: i64 = hms.next()?.parse().ok()?;
    let minute: i64 = hms.next().unwrap_or("0").parse().ok()?;
    let sec: f64 = hms.next().unwrap_or("0").parse().ok()?;
    // Days from the civil date (Howard Hinnant's algorithm).
    let (yy, mm) = if month <= 2 { (year - 1, month + 9) } else { (year, month - 3) };
    let era = yy.div_euclid(400);
    let yoe = yy - era * 400;
    let doy = (153 * mm + 2) / 5 + day - 1;
    let doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
    let days = era * 146_097 + doe - 719_468;
    #[allow(clippy::cast_possible_truncation)]
    let ms = (sec * 1000.0).round() as i64;
    Some(((days * 24 + hour) * 60 + minute - offset_min) * 60_000 + ms)
}

impl ClockTime {
    fn millis(&self) -> Result<i64> {
        match self {
            Self::Millis(ms) => Ok(*ms),
            Self::System(t) => Ok(t
                .duration_since(UNIX_EPOCH)
                .map_or(0, |d| i64::try_from(d.as_millis()).unwrap_or(i64::MAX))),
            Self::Iso(s) => iso_millis(s).ok_or_else(|| Error::usage(format!("clock: not a time: {s:?}"))),
        }
    }
}

/// A span: milliseconds, a `Duration`, or `"01:00"` / `"02:34:10"`.
fn span_ms(s: &str) -> Result<i64> {
    let mut ms = 0i64;
    for p in s.split(':') {
        ms = ms * 60 + p.trim().parse::<i64>().map_err(|_| Error::usage(format!("clock: not a duration: {s:?}")))?;
    }
    Ok(ms * 1000)
}

/// Fake time for a page or every page of a context.
pub struct Clock {
    target: Target,
}

enum Target {
    Page(Page),
    Context(BrowserContext),
}

impl Clock {
    async fn run(&self, op: Value) -> Result<()> {
        let arg = base64::engine::general_purpose::STANDARD.encode(op.to_string());
        let (wire, req) = match &self.target {
            Target::Page(p) => {
                let id = p.inner.ensure_open().await?;
                (p.inner.wire.clone(), Request::new("vs_clock").arg(arg).flag_value("session", p.inner.session_id.clone()).flag_value("page", id))
            }
            Target::Context(c) => (c.inner.browser.inner.wire.clone(), Request::new("vs_clock").arg(arg).flag_value("session", c.inner.session_id.clone())),
        };
        wire.call(&req).await.map(|_| ())
    }

    /// Fake Date, timers, animation frames and performance.now, from `time` (now by default).
    pub async fn install(&self, time: Option<ClockTime>) -> Result<()> {
        let mut op = json!({ "kind": "install" });
        if let Some(t) = time {
            op["time"] = json!(t.millis()?);
        }
        self.run(op).await
    }

    /// Jump ahead by `ms`, firing each due timer at most once.
    pub async fn fast_forward(&self, by: Duration) -> Result<()> {
        self.run(json!({ "kind": "fastForward", "ms": by.as_millis() })).await
    }

    /// `fast_forward` with a span such as `"01:00:00"`.
    pub async fn fast_forward_str(&self, by: &str) -> Result<()> {
        self.run(json!({ "kind": "fastForward", "ms": span_ms(by)? })).await
    }

    /// Advance by `ms`, firing every timer that comes due on the way.
    pub async fn run_for(&self, by: Duration) -> Result<()> {
        self.run(json!({ "kind": "runFor", "ms": by.as_millis() })).await
    }

    /// Advance to `time`, firing timers on the way, and stop the clock there.
    pub async fn pause_at(&self, time: impl Into<ClockTime>) -> Result<()> {
        self.run(json!({ "kind": "pauseAt", "time": time.into().millis()? })).await
    }

    /// Let a paused clock run again.
    pub async fn resume(&self) -> Result<()> {
        self.run(json!({ "kind": "resume" })).await
    }

    /// `Date.now()` and `new Date()` always answer `time`; timers run as usual.
    pub async fn set_fixed_time(&self, time: impl Into<ClockTime>) -> Result<()> {
        self.run(json!({ "kind": "fixed", "time": time.into().millis()? })).await
    }

    /// Change the wall-clock time without firing timers.
    pub async fn set_system_time(&self, time: impl Into<ClockTime>) -> Result<()> {
        self.run(json!({ "kind": "system", "time": time.into().millis()? })).await
    }
}

impl Page {
    /// Fake time for this page.
    #[must_use]
    pub fn clock(&self) -> Clock {
        Clock { target: Target::Page(self.clone()) }
    }
}

impl BrowserContext {
    /// Fake time for every page of the context.
    #[must_use]
    pub fn clock(&self) -> Clock {
        Clock { target: Target::Context(self.clone()) }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn iso_times_and_spans() {
        assert_eq!(iso_millis("2024-02-02T08:00:00Z"), Some(1_706_860_800_000));
        assert_eq!(iso_millis("2030-01-01T00:00:00Z"), Some(1_893_456_000_000));
        assert_eq!(iso_millis("2024-02-02T09:00:00+01:00"), Some(1_706_860_800_000));
        assert_eq!(span_ms("01:00:00").unwrap(), 3_600_000);
        assert_eq!(span_ms("30").unwrap(), 30_000);
    }
}
