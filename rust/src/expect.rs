//! Web-first assertions. Each matcher sends vibesurfer a read and a test
//! (engine/src/expect.ts); the daemon polls until the assertion holds or
//! the expect timeout passes, and a failure prints Playwright's message.
//!
//! ```no_run
//! # async fn t(page: testsurfer::Page) -> testsurfer::Result<()> {
//! use testsurfer::{expect, re};
//! expect(&page.locator("#status")).to_have_text("Saved").await?;
//! expect(&page.locator("li")).not().to_have_count(0).await?;
//! expect(&page.locator("h1")).to_have_text(re("^Welcome")).await?;
//! # Ok(()) }
//! ```

use std::time::Duration;

use serde::Deserialize;
use serde_json::{json, Value};

use crate::engine::LocateReply;
use crate::error::{Error, ErrorKind, Result};
use crate::locator::Locator;
use crate::page::Page;
use crate::query::TextMatch;
use crate::serialize::encode;

/// Assertions on a locator.
#[must_use]
pub fn expect(locator: &Locator) -> LocatorAssertions {
    LocatorAssertions { locator: locator.clone(), negated: false, timeout: None, message: None }
}

/// Assertions on a page.
#[must_use]
pub fn expect_page(page: &Page) -> PageAssertions {
    PageAssertions { page: page.clone(), negated: false, timeout: None }
}

/// Poll `read` until its value passes, as Playwright's `expect.poll`:
/// `expect_poll(|| page.title()).to_equal("Done".to_string()).await`.
pub fn expect_poll<F, Fut, T>(read: F) -> Poll<F>
where
    F: FnMut() -> Fut,
    Fut: std::future::Future<Output = Result<T>>,
{
    Poll { read, timeout: Duration::from_secs(5), intervals: vec![100, 250, 500, 1000] }
}

/// A value assertion that polls; see [`expect_poll`].
pub struct Poll<F> {
    read: F,
    timeout: Duration,
    intervals: Vec<u64>,
}

impl<F, Fut, T> Poll<F>
where
    F: FnMut() -> Fut,
    Fut: std::future::Future<Output = Result<T>>,
    T: PartialEq + std::fmt::Debug,
{
    #[must_use]
    pub fn with_timeout(mut self, timeout: Duration) -> Self {
        self.timeout = timeout;
        self
    }

    /// Pauses between reads, in milliseconds; the last repeats.
    #[must_use]
    pub fn with_intervals(mut self, intervals: &[u64]) -> Self {
        if !intervals.is_empty() {
            self.intervals = intervals.to_vec();
        }
        self
    }

    /// Wait until the value equals `want`.
    pub async fn to_equal(mut self, want: T) -> Result<()> {
        let deadline = tokio::time::Instant::now() + self.timeout;
        let mut last: Option<std::result::Result<T, Error>> = None;
        for attempt in 0usize.. {
            match (self.read)().await {
                Ok(v) if v == want => return Ok(()),
                other => last = Some(other),
            }
            if tokio::time::Instant::now() >= deadline {
                break;
            }
            let pause = self.intervals[attempt.min(self.intervals.len() - 1)];
            tokio::time::sleep(Duration::from_millis(pause)).await;
        }
        let received = match last {
            Some(Ok(v)) => format!("{v:?}"),
            Some(Err(e)) => format!("error: {e}"),
            None => "nothing".into(),
        };
        Err(Error::new(
            ErrorKind::Assertion,
            format!("expect.poll: Timeout {}ms exceeded.\n\nExpected: {want:?}\nReceived: {received}\n", self.timeout.as_millis()),
        ))
    }
}

/// What a matcher's header and lines print.
struct Spec {
    name: &'static str,
    /// What goes in the parentheses: `expected` or nothing.
    arg: String,
    expected: String,
    expected_label: Option<&'static str>,
    received_label: Option<&'static str>,
}

impl Spec {
    fn new(name: &'static str, arg: &str, expected: String) -> Self {
        Self { name, arg: arg.to_string(), expected, expected_label: None, received_label: None }
    }

    fn labels(mut self, expected: &'static str, received: &'static str) -> Self {
        self.expected_label = Some(expected);
        self.received_label = Some(received);
        self
    }
}

/// One reading of the page, as a failure prints it.
#[derive(Default)]
struct Sample {
    found: bool,
    received: Option<String>,
    /// Replaces the Expected/Received lines (array matchers).
    diff: Option<String>,
    log: Option<Vec<String>>,
}

/// A reading as vibesurfer's engine reports it.
#[derive(Debug, Default, Deserialize)]
struct EngineSample {
    #[serde(default)]
    found: bool,
    #[serde(default, rename = "missingOk")]
    missing_ok: bool,
    #[serde(default)]
    r: Value,
    #[serde(default)]
    n: Option<u64>,
    #[serde(default)]
    p: Option<String>,
    /// Per item of a list test: whether it matched.
    #[serde(default)]
    m: Vec<bool>,
}

/// A string as Playwright shows a value: JSON for strings, `/re/` for patterns.
fn show_text(t: &TextMatch) -> String {
    match t {
        TextMatch::Text(s) => serde_json::to_string(s).unwrap_or_default(),
        TextMatch::Regex { .. } => t.literal(),
    }
}

fn show(v: &Value) -> String {
    match v {
        Value::Null => "null".into(),
        other => serde_json::to_string(other).unwrap_or_default(),
    }
}

/// Playwright's text normalization: zero-width characters out, whitespace collapsed.
fn normalize(s: &str) -> String {
    s.replace(['\u{200b}', '\u{ad}'], "").split_whitespace().collect::<Vec<_>>().join(" ")
}

/// jest-style diff of two string lists, as Playwright prints array mismatches.
fn array_diff(expected: &[TextMatch], received: &[String], matched: &[bool]) -> String {
    let mut lines = Vec::new();
    let (mut minus, mut plus) = (0, 0);
    for i in 0..expected.len().max(received.len()) {
        let e = expected.get(i).map(show_text);
        let r = received.get(i).map(|s| serde_json::to_string(s).unwrap_or_default());
        if e.is_some() && r.is_some() && matched.get(i).copied().unwrap_or(false) {
            lines.push(format!("    {},", r.unwrap_or_default()));
            continue;
        }
        if let Some(e) = e {
            lines.push(format!("-   {e},"));
            minus += 1;
        }
        if let Some(r) = r {
            lines.push(format!("+   {r},"));
            plus += 1;
        }
    }
    let mut out = vec![format!("- Expected  - {minus}"), format!("+ Received  + {plus}"), String::new(), "  Array [".into()];
    out.extend(lines);
    out.push("  ]".into());
    out.join("\n")
}

/// An array matcher's printed result: a diff, or plain lines when negated.
fn array_out(expected: &[TextMatch], received: &[String], matched: &[bool], negated: bool) -> Sample {
    if negated {
        return Sample { found: true, received: Some(serde_json::to_string(received).unwrap_or_default()), ..Sample::default() };
    }
    Sample { found: true, diff: Some(array_diff(expected, received, matched)), ..Sample::default() }
}

fn resolved_log(n: u64) -> Vec<String> {
    vec![format!("locator resolved to {n} element{}", if n == 1 { "" } else { "s" })]
}

fn list_json(items: &[TextMatch]) -> String {
    let shown: Vec<String> = items
        .iter()
        .map(|t| match t {
            TextMatch::Text(s) => s.clone(),
            TextMatch::Regex { .. } => t.literal(),
        })
        .collect();
    serde_json::to_string(&shown).unwrap_or_default()
}

/// The failure message, in Playwright's layout.
#[allow(clippy::too_many_arguments)]
fn render(subject: &str, locator: Option<&str>, spec: &Spec, negated: bool, timeout: Duration, last: Option<&Sample>, error: Option<&str>, custom: Option<&str>) -> String {
    let not = if negated { "not." } else { "" };
    let ms = timeout.as_millis();
    let mut out: Vec<String> = Vec::new();
    if let Some(c) = custom {
        out.push(c.to_string());
        out.push(String::new());
    }
    out.push(format!("expect({subject}).{not}{}({}) failed", spec.name, spec.arg));
    out.push(String::new());
    let expected = format!("{}{}", if negated && !spec.expected.starts_with("predicate to") { "not " } else { "" }, spec.expected);
    let loc: Vec<(&str, &str)> = locator.map(|l| vec![("Locator", l)]).unwrap_or_default();
    if let Some(err) = error {
        for (k, v) in &loc {
            out.push(format!("{k}: {v}"));
        }
        out.push(format!("Expected: {expected}"));
        out.push(err.to_string());
    } else if last.is_none_or(|s| !s.found) {
        for (k, v) in &loc {
            out.push(format!("{k}: {v}"));
        }
        out.push(format!("Expected: {expected}"));
        out.push(format!("Timeout: {ms}ms"));
        out.push("Error: element(s) not found".into());
    } else if let Some(diff) = last.and_then(|s| s.diff.as_ref()) {
        for (k, v) in &loc {
            out.push(format!("{k}: {v}"));
        }
        out.push(format!("Timeout: {ms}ms"));
        out.push(diff.clone());
    } else {
        let received = last.and_then(|s| s.received.clone()).unwrap_or_default();
        let el = spec.expected_label.unwrap_or("Expected");
        let rl = spec.received_label.unwrap_or("Received");
        if el == "Expected" && rl == "Received" {
            for (k, v) in &loc {
                out.push(format!("{k}:  {v}"));
            }
            out.push(format!("Expected: {expected}"));
            out.push(format!("Received: {received}"));
            out.push(format!("Timeout:  {ms}ms"));
        } else {
            // Playwright aligns the two values, except in a negated message.
            let w = if negated { 0 } else { el.len().max(rl.len()) + 2 };
            for (k, v) in &loc {
                out.push(format!("{k}: {v}"));
            }
            let label = |l: &str| if w > 0 { format!("{:<w$}", format!("{l}:")) } else { format!("{l}: ") };
            out.push(format!("{}{expected}", label(el)));
            out.push(format!("{}{received}", label(rl)));
            out.push(format!("Timeout: {ms}ms"));
        }
    }
    let mut log = vec![format!("Expect \"{}{}\" with timeout {ms}ms", if negated { "not " } else { "" }, spec.name)];
    if let Some(l) = locator {
        log.push(format!("waiting for {l}"));
    }
    if let Some(lines) = last.and_then(|s| s.log.as_ref()) {
        log.extend(lines.iter().cloned());
    }
    if let (Some(s), None) = (last, error) {
        if s.found && s.diff.is_none() {
            if let Some(r) = &s.received {
                let v = if r.starts_with(['"', '[', '{']) { r.clone() } else { serde_json::to_string(r).unwrap_or_default() };
                log.push(format!("  - unexpected value {v}"));
            }
        }
    }
    out.push(String::new());
    out.push("Call log:".into());
    for l in log {
        out.push(if l.starts_with("  ") { format!("  {l}") } else { format!("  - {l}") });
    }
    out.push(String::new());
    out.join("\n")
}

/// An error during an assertion as one "Error: ..." line; whether it is fatal.
fn error_line(e: &Error) -> (String, bool) {
    let fatal = e.kind == ErrorKind::StrictMode || e.message.starts_with("Error: ");
    let msg = e.message.trim_end_matches('\n');
    // "locator.x: Error: ..." and "Error: ..." both print as one "Error: ..." line.
    let bare = match msg.find(": Error: ") {
        Some(i) if !msg[..i].contains(' ') => &msg[i + 2..],
        _ => msg,
    };
    if bare.starts_with("Error: ") {
        return (bare.to_string(), fatal);
    }
    let stripped = match bare.find(": ") {
        Some(i) if !bare[..i].contains(' ') => &bare[i + 2..],
        _ => bare,
    };
    (format!("Error: {stripped}"), fatal)
}

/// What an assertion asks the engine: a read and a test.
struct Check {
    read: Value,
    test: Value,
    missing_ok: bool,
}

/// Assertions on a locator; see [`expect`].
#[derive(Clone)]
pub struct LocatorAssertions {
    locator: Locator,
    negated: bool,
    timeout: Option<Duration>,
    message: Option<String>,
}

/// Options of the text matchers.
#[derive(Debug, Clone, Copy, Default)]
pub struct TextOptions {
    pub ignore_case: Option<bool>,
    /// Compare `innerText` instead of `textContent`.
    pub use_inner_text: bool,
}

impl LocatorAssertions {
    /// The opposite assertion.
    // Mirrors Playwright's expect(locator).not; it is not std::ops::Not.
    #[allow(clippy::should_implement_trait)]
    #[must_use]
    pub fn not(mut self) -> Self {
        self.negated = !self.negated;
        self
    }

    /// Poll this long instead of the expect timeout.
    #[must_use]
    pub fn with_timeout(mut self, timeout: Duration) -> Self {
        self.timeout = Some(timeout);
        self
    }

    /// A message printed above the failure.
    #[must_use]
    pub fn with_message(mut self, message: &str) -> Self {
        self.message = Some(message.to_string());
        self
    }

    fn budget(&self) -> Duration {
        self.timeout.unwrap_or_else(|| self.locator.page().inner.timeouts().expect)
    }

    /// The locator, the time to poll, and whether the assertion is negated.
    pub(crate) fn parts(&self) -> (&Locator, Duration, bool) {
        (&self.locator, self.budget(), self.negated)
    }

    fn fail(&self, spec: &Spec, last: Option<&Sample>, error: Option<&str>) -> Error {
        let message = render("locator", Some(&self.locator.to_string()), spec, self.negated, self.budget(), last, error, self.message.as_deref());
        Error::new(ErrorKind::Assertion, message)
    }

    /// Send the check, let the daemon poll it, and render a failure.
    async fn check(&self, spec: Spec, c: Check, to_sample: impl Fn(&EngineSample) -> Sample) -> Result<()> {
        let budget = self.budget();
        let deadline = tokio::time::Instant::now() + budget;
        let args = json!({ "read": c.read, "test": c.test, "missingOk": c.missing_ok, "not": self.negated });
        let req = self.locator.request("expect", args).map(crate::engine::LocateRequest::many);
        let req = match req {
            Ok(r) => r,
            Err(e) => return Err(self.fail(&spec, None, Some(&error_line(&e).0))),
        };
        loop {
            let left = deadline.saturating_duration_since(tokio::time::Instant::now()).max(Duration::from_millis(1));
            let r: LocateReply = match self.locator.page().locate_waiting(&req, left, None, None).await {
                Ok(r) => r,
                Err(e) => {
                    let (line, fatal) = error_line(&e);
                    if fatal || tokio::time::Instant::now() >= deadline {
                        return Err(self.fail(&spec, None, Some(&line)));
                    }
                    // Not fatal (a navigation under the call): wait on.
                    tokio::time::sleep(Duration::from_millis(50)).await;
                    continue;
                }
            };
            if r.is("ok") {
                return Ok(());
            }
            if r.is("strict") {
                let (line, _) = error_line(&self.locator.strict_error(&format!("expect.{}", spec.name), &r));
                return Err(self.fail(&spec, None, Some(&line)));
            }
            let s: EngineSample = serde_json::from_value(r.sample).unwrap_or_default();
            if !s.found && !s.missing_ok {
                return Err(self.fail(&spec, Some(&Sample::default()), None));
            }
            let mut out = to_sample(&s);
            if out.log.is_none() {
                if let Some(p) = &s.p {
                    out.log = Some(vec![format!("locator resolved to {p}")]);
                }
            }
            return Err(self.fail(&spec, Some(&out), None));
        }
    }

    /// A boolean element state: passes when `op` reads `want`.
    async fn state(&self, name: &'static str, yes: &'static str, no: &'static str, op: &str, want: bool) -> Result<()> {
        let spec = Spec::new(name, "", (if want { yes } else { no }).to_string());
        let c = Check { read: json!({ "op": op }), test: json!({ "t": "eq", "v": want }), missing_ok: false };
        self.check(spec, c, |s| Sample { found: true, received: Some((if s.r.as_bool() == Some(true) { yes } else { no }).into()), ..Sample::default() })
            .await
    }

    pub async fn to_be_visible(&self) -> Result<()> {
        let spec = Spec::new("toBeVisible", "", "visible".into());
        let c = Check { read: json!({ "op": "visible" }), test: json!({ "t": "eq", "v": true }), missing_ok: self.negated };
        self.check(spec, c, |s| Sample { found: s.found, received: Some((if s.r.as_bool() == Some(true) { "visible" } else { "hidden" }).into()), ..Sample::default() })
            .await
    }

    pub async fn to_be_hidden(&self) -> Result<()> {
        let spec = Spec::new("toBeHidden", "", "hidden".into());
        let c = Check { read: json!({ "op": "visible" }), test: json!({ "t": "eq", "v": false }), missing_ok: !self.negated };
        self.check(spec, c, |s| Sample { found: s.found, received: Some((if s.r.as_bool() == Some(true) { "visible" } else { "hidden" }).into()), ..Sample::default() })
            .await
    }

    pub async fn to_be_attached(&self) -> Result<()> {
        let spec = Spec::new("toBeAttached", "", "attached".into());
        let c = Check { read: json!({ "op": "count", "many": true }), test: json!({ "t": "attached", "v": true }), missing_ok: false };
        self.check(spec, c, |s| Sample { found: true, received: Some((if s.n.unwrap_or(0) > 0 { "attached" } else { "detached" }).into()), ..Sample::default() })
            .await
    }

    pub async fn to_be_checked(&self) -> Result<()> {
        self.checked(true).await
    }

    async fn checked(&self, want: bool) -> Result<()> {
        let word = |c: bool| if c { "checked" } else { "unchecked" };
        let arg = if want { String::new() } else { "{ checked: false }".into() };
        let spec = Spec::new("toBeChecked", &arg, word(want).into());
        let c = Check { read: json!({ "op": "checkedMixed" }), test: json!({ "t": "checked", "want": want }), missing_ok: false };
        self.check(spec, c, |s| match s.r.get("c").and_then(Value::as_bool) {
            Some(c) => Sample { found: true, received: Some(word(c).into()), ..Sample::default() },
            None => Sample::default(),
        })
        .await
    }

    pub async fn to_be_unchecked(&self) -> Result<()> {
        self.checked(false).await
    }

    pub async fn to_be_disabled(&self) -> Result<()> {
        self.state("toBeDisabled", "disabled", "enabled", "disabled", true).await
    }

    pub async fn to_be_enabled(&self) -> Result<()> {
        self.state("toBeEnabled", "disabled", "enabled", "disabled", false).await
    }

    pub async fn to_be_editable(&self) -> Result<()> {
        self.state("toBeEditable", "editable", "readOnly", "editable", true).await
    }

    pub async fn to_be_focused(&self) -> Result<()> {
        self.state("toBeFocused", "focused", "inactive", "focused", true).await
    }

    pub async fn to_be_empty(&self) -> Result<()> {
        self.state("toBeEmpty", "empty", "notEmpty", "empty", true).await
    }

    /// The element intersects the viewport (by at least `ratio` when given).
    pub async fn to_be_in_viewport(&self, ratio: Option<f64>) -> Result<()> {
        let arg = ratio.map(|r| format!("{{ ratio: {r} }}")).unwrap_or_default();
        let spec = Spec::new("toBeInViewport", &arg, "in viewport".into());
        let c = Check { read: json!({ "op": "inViewport" }), test: json!({ "t": "ratio", "min": ratio }), missing_ok: false };
        self.check(spec, c, |s| Sample { found: true, received: Some(format!("viewport ratio {}", s.r.as_f64().unwrap_or(0.0))), ..Sample::default() })
            .await
    }

    /// The element's text equals `expected` (whitespace-normalized) or matches the pattern.
    pub async fn to_have_text(&self, expected: impl Into<TextMatch>) -> Result<()> {
        self.text("toHaveText", expected.into(), false, TextOptions::default()).await
    }

    pub async fn to_have_text_with(&self, expected: impl Into<TextMatch>, options: TextOptions) -> Result<()> {
        self.text("toHaveText", expected.into(), false, options).await
    }

    /// The element's text contains `expected` or matches the pattern.
    pub async fn to_contain_text(&self, expected: impl Into<TextMatch>) -> Result<()> {
        self.text("toContainText", expected.into(), true, TextOptions::default()).await
    }

    pub async fn to_contain_text_with(&self, expected: impl Into<TextMatch>, options: TextOptions) -> Result<()> {
        self.text("toContainText", expected.into(), true, options).await
    }

    /// The matches' texts, one per element, in order.
    pub async fn to_have_texts(&self, expected: &[TextMatch]) -> Result<()> {
        self.texts("toHaveText", expected, false, TextOptions::default()).await
    }

    /// Matches whose texts contain the expected ones, in order.
    pub async fn to_contain_texts(&self, expected: &[TextMatch]) -> Result<()> {
        self.texts("toContainText", expected, true, TextOptions::default()).await
    }

    async fn text(&self, name: &'static str, expected: TextMatch, substring: bool, o: TextOptions) -> Result<()> {
        let mut spec = Spec::new(name, "expected", show_text(&expected));
        if expected.is_regex() {
            spec = spec.labels("Expected pattern", "Received string");
        } else if substring {
            spec = spec.labels("Expected substring", "Received string");
        }
        let op = if o.use_inner_text { "innerText" } else { "elText" };
        let is_re = expected.is_regex();
        let c = Check {
            read: json!({ "op": op }),
            test: json!({ "t": "text", "e": expected.wire_plain(), "substring": substring, "ignoreCase": o.ignore_case }),
            missing_ok: false,
        };
        self.check(spec, c, |s| {
            let t = s.r.as_str().unwrap_or_default();
            let shown = if is_re { t.to_string() } else { normalize(t) };
            Sample { found: true, received: Some(serde_json::to_string(&shown).unwrap_or_default()), ..Sample::default() }
        })
        .await
    }

    async fn texts(&self, name: &'static str, expected: &[TextMatch], substring: bool, o: TextOptions) -> Result<()> {
        let spec = Spec::new(name, "expected", list_json(expected));
        let op = if o.use_inner_text { "innerTexts" } else { "elTexts" };
        let wire: Vec<Value> = expected.iter().map(TextMatch::wire_plain).collect();
        let c = Check {
            read: json!({ "op": op, "many": true }),
            test: json!({ "t": "texts", "e": wire, "substring": substring, "ignoreCase": o.ignore_case }),
            missing_ok: false,
        };
        let negated = self.negated;
        self.check(spec, c, |s| {
            let texts: Vec<String> = serde_json::from_value(s.r.clone()).unwrap_or_default();
            let mut out = array_out(expected, &texts, &s.m, negated);
            out.log = Some(resolved_log(texts.len() as u64));
            out
        })
        .await
    }

    /// The field's value equals `expected` exactly, or matches the pattern.
    pub async fn to_have_value(&self, expected: impl Into<TextMatch>) -> Result<()> {
        let expected = expected.into();
        let spec = Spec::new("toHaveValue", "expected", show_text(&expected));
        let c = Check { read: json!({ "op": "value" }), test: json!({ "t": "text", "e": expected.wire_plain(), "normalize": false }), missing_ok: false };
        self.check(spec, c, |s| Sample { found: true, received: Some(show(&s.r)), ..Sample::default() }).await
    }

    /// A multi-select's selected values.
    pub async fn to_have_values(&self, expected: &[TextMatch]) -> Result<()> {
        let spec = Spec::new("toHaveValues", "expected", list_json(expected));
        let wire: Vec<Value> = expected.iter().map(TextMatch::wire_plain).collect();
        let c = Check { read: json!({ "op": "values" }), test: json!({ "t": "texts", "e": wire, "normalize": false }), missing_ok: false };
        let negated = self.negated;
        self.check(spec, c, |s| {
            let v: Vec<String> = serde_json::from_value(s.r.clone()).unwrap_or_default();
            // A one-element read carries no per-item matches; compare as shown.
            let m: Vec<bool> = v.iter().zip(expected).map(|(x, e)| matches!(e, TextMatch::Text(t) if t == x)).collect();
            array_out(expected, &v, &m, negated)
        })
        .await
    }

    /// The attribute is present, and with `value`, equals it or matches the pattern.
    pub async fn to_have_attribute(&self, name: &str, value: Option<TextMatch>) -> Result<()> {
        let spec = match &value {
            None => Spec::new("toHaveAttribute", "expected", "have attribute".into()),
            Some(v) if v.is_regex() => Spec::new("toHaveAttribute", "expected", show_text(v)).labels("Expected pattern", "Received string"),
            Some(v) => Spec::new("toHaveAttribute", "expected", show_text(v)),
        };
        let mut test = json!({ "t": "attr", "normalize": false });
        if let Some(v) = &value {
            test["e"] = v.wire_plain();
        }
        let c = Check { read: json!({ "op": "attr", "args": { "name": name } }), test, missing_ok: false };
        self.check(spec, c, |s| {
            let received = match (&value, s.r.as_str()) {
                (None, Some(_)) => "have attribute".into(),
                (None, None) => "not have attribute".into(),
                // null and "" print alike, so say that instead of a confusing "null".
                (Some(v), None) if v.is_regex() => "\"\"".into(),
                (Some(TextMatch::Text(t)), None) if t.is_empty() => "serializes to the same string".into(),
                (Some(_), None) => "null".into(),
                (Some(_), Some(v)) => serde_json::to_string(v).unwrap_or_default(),
            };
            Sample { found: true, received: Some(received), ..Sample::default() }
        })
        .await
    }

    /// The class attribute equals `expected` (whitespace-normalized) or matches the pattern.
    pub async fn to_have_class(&self, expected: impl Into<TextMatch>) -> Result<()> {
        let expected = expected.into();
        let mut spec = Spec::new("toHaveClass", "expected", show_text(&expected));
        if expected.is_regex() {
            spec = spec.labels("Expected pattern", "Received string");
        }
        let c = Check { read: json!({ "op": "attr", "args": { "name": "class" } }), test: json!({ "t": "text", "e": expected.wire_plain() }), missing_ok: false };
        self.check(spec, c, |s| Sample { found: true, received: Some(serde_json::to_string(s.r.as_str().unwrap_or_default()).unwrap_or_default()), ..Sample::default() })
            .await
    }

    /// Every class in `expected` is present.
    pub async fn to_contain_class(&self, expected: &str) -> Result<()> {
        let spec = Spec::new("toContainClass", "expected", serde_json::to_string(expected).unwrap_or_default()).labels("Expected", "Received");
        let c = Check { read: json!({ "op": "attr", "args": { "name": "class" } }), test: json!({ "t": "classes", "e": expected }), missing_ok: false };
        self.check(spec, c, |s| Sample { found: true, received: Some(serde_json::to_string(s.r.as_str().unwrap_or_default()).unwrap_or_default()), ..Sample::default() })
            .await
    }

    pub async fn to_have_id(&self, expected: impl Into<TextMatch>) -> Result<()> {
        let expected = expected.into();
        let spec = Spec::new("toHaveId", "expected", show_text(&expected));
        let c = Check { read: json!({ "op": "attr", "args": { "name": "id" } }), test: json!({ "t": "text", "e": expected.wire_plain(), "normalize": false }), missing_ok: false };
        self.check(spec, c, |s| Sample { found: true, received: Some(serde_json::to_string(s.r.as_str().unwrap_or_default()).unwrap_or_default()), ..Sample::default() })
            .await
    }

    /// A computed style property equals `value` or matches the pattern.
    pub async fn to_have_css(&self, name: &str, value: impl Into<TextMatch>) -> Result<()> {
        let value = value.into();
        let spec = Spec::new("toHaveCSS", "expected", show_text(&value));
        let c = Check { read: json!({ "op": "css", "args": { "name": name } }), test: json!({ "t": "text", "e": value.wire_plain(), "normalize": false }), missing_ok: false };
        self.check(spec, c, |s| Sample { found: true, received: Some(show(&s.r)), ..Sample::default() }).await
    }

    /// A JavaScript property of the element equals `value` (deeply).
    pub async fn to_have_js_property(&self, name: &str, value: Value) -> Result<()> {
        let spec = Spec::new("toHaveJSProperty", "expected", show(&value));
        let c = Check { read: json!({ "op": "prop", "args": { "name": name } }), test: json!({ "t": "eq", "v": encode(&value), "ser": true }), missing_ok: false };
        self.check(spec, c, |s| Sample { found: true, received: Some(show(&s.r)), ..Sample::default() }).await
    }

    pub async fn to_have_role(&self, role: &str) -> Result<()> {
        let spec = Spec::new("toHaveRole", "expected", serde_json::to_string(role).unwrap_or_default());
        let c = Check { read: json!({ "op": "role" }), test: json!({ "t": "eq", "v": role }), missing_ok: false };
        self.check(spec, c, |s| Sample { found: true, received: Some(show(&s.r)), ..Sample::default() }).await
    }

    pub async fn to_have_accessible_name(&self, name: impl Into<TextMatch>) -> Result<()> {
        let name = name.into();
        let spec = Spec::new("toHaveAccessibleName", "expected", show_text(&name));
        let c = Check { read: json!({ "op": "name" }), test: json!({ "t": "text", "e": name.wire_plain() }), missing_ok: false };
        self.check(spec, c, |s| Sample { found: true, received: Some(show(&s.r)), ..Sample::default() }).await
    }

    pub async fn to_have_accessible_description(&self, description: impl Into<TextMatch>) -> Result<()> {
        let description = description.into();
        let spec = Spec::new("toHaveAccessibleDescription", "expected", show_text(&description));
        let c = Check { read: json!({ "op": "description" }), test: json!({ "t": "text", "e": description.wire_plain() }), missing_ok: false };
        self.check(spec, c, |s| Sample { found: true, received: Some(show(&s.r)), ..Sample::default() }).await
    }

    /// The locator matches `count` elements.
    pub async fn to_have_count(&self, count: usize) -> Result<()> {
        let spec = Spec::new("toHaveCount", "expected", count.to_string());
        let c = Check { read: json!({ "op": "count", "many": true }), test: json!({ "t": "count", "v": count }), missing_ok: false };
        self.check(spec, c, |s| {
            let n = s.r.as_u64().unwrap_or(0);
            Sample { found: true, received: Some(n.to_string()), log: Some(resolved_log(n)), ..Sample::default() }
        })
        .await
    }
}

/// Assertions on a page; see [`expect_page`].
#[derive(Clone)]
pub struct PageAssertions {
    page: Page,
    negated: bool,
    timeout: Option<Duration>,
}

impl PageAssertions {
    // Mirrors Playwright's expect(page).not; it is not std::ops::Not.
    #[allow(clippy::should_implement_trait)]
    #[must_use]
    pub fn not(mut self) -> Self {
        self.negated = !self.negated;
        self
    }

    #[must_use]
    pub fn with_timeout(mut self, timeout: Duration) -> Self {
        self.timeout = Some(timeout);
        self
    }

    /// The page, the time to poll, and whether the assertion is negated.
    pub(crate) fn parts(&self) -> (&Page, Duration, bool) {
        (&self.page, self.timeout.unwrap_or_else(|| self.page.inner.timeouts().expect), self.negated)
    }

    /// Poll `expr` (a page expression yielding `[value, pass]`) until it
    /// passes, or fails when negated. The test runs in the page, so a
    /// pattern is a JavaScript regular expression, as everywhere else.
    async fn poll(&self, spec: Spec, expr: String) -> Result<()> {
        const BACKOFF: [u64; 6] = [0, 20, 50, 100, 100, 250];
        let budget = self.timeout.unwrap_or_else(|| self.page.inner.timeouts().expect);
        let deadline = tokio::time::Instant::now() + budget;
        let mut last = None;
        for attempt in 0usize.. {
            if let Ok((v, pass)) = self.page.evaluate::<(String, bool)>(&expr, Value::Null).await {
                if pass != self.negated {
                    return Ok(());
                }
                last = Some(v);
            }
            if tokio::time::Instant::now() >= deadline {
                break;
            }
            tokio::time::sleep(Duration::from_millis(BACKOFF[attempt.min(BACKOFF.len() - 1)])).await;
        }
        let sample = last.map(|v| Sample { found: true, received: Some(serde_json::to_string(&v).unwrap_or_default()), ..Sample::default() });
        Err(Error::new(ErrorKind::Assertion, render("page", None, &spec, self.negated, budget, sample.as_ref(), None, None)))
    }

    /// The page URL equals `expected` (resolved against the base URL) or matches the pattern.
    pub async fn to_have_url(&self, expected: impl Into<TextMatch>) -> Result<()> {
        let expected = match expected.into() {
            TextMatch::Text(s) => TextMatch::Text(self.page.resolve_url(&s)),
            re @ TextMatch::Regex { .. } => re,
        };
        let spec = Spec::new("toHaveURL", "expected", show_text(&expected));
        self.poll(spec, page_test("location.href", &expected, false)).await
    }

    /// The document title equals `expected` (whitespace-normalized) or matches the pattern.
    pub async fn to_have_title(&self, expected: impl Into<TextMatch>) -> Result<()> {
        let expected = expected.into();
        let spec = Spec::new("toHaveTitle", "expected", show_text(&expected));
        self.poll(spec, page_test("document.title", &expected, true)).await
    }
}

/// A page expression yielding `[value, matches]` for `value_expr`
/// against `want`: whitespace-normalized when `normalized`, a pattern
/// tested as a JavaScript regular expression.
fn page_test(value_expr: &str, want: &TextMatch, normalized: bool) -> String {
    let norm = "(function(s){return String(s).replace(/[\\u200b\\u00ad]/g,'').trim().replace(/\\s+/g,' ');})";
    let test = match want {
        TextMatch::Regex { source, flags } => format!(
            "new RegExp({}, {}).test(v)",
            serde_json::to_string(source).unwrap_or_default(),
            serde_json::to_string(flags).unwrap_or_default()
        ),
        TextMatch::Text(s) if normalized => format!("{norm}(v) === {norm}({})", serde_json::to_string(s).unwrap_or_default()),
        TextMatch::Text(s) => format!("v === {}", serde_json::to_string(s).unwrap_or_default()),
    };
    format!("(function(){{var v={value_expr};return [v, {test}];}})()")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_text_failure_reads_as_playwright_prints_it() {
        let spec = Spec::new("toHaveText", "expected", "\"Saved\"".into());
        let last = Sample { found: true, received: Some("\"Saving\"".into()), ..Sample::default() };
        let msg = render("locator", Some("locator('#s')"), &spec, false, Duration::from_millis(5000), Some(&last), None, None);
        assert_eq!(
            msg,
            "expect(locator).toHaveText(expected) failed\n\nLocator:  locator('#s')\nExpected: \"Saved\"\nReceived: \"Saving\"\nTimeout:  5000ms\n\nCall log:\n  - Expect \"toHaveText\" with timeout 5000ms\n  - waiting for locator('#s')\n    - unexpected value \"Saving\"\n"
        );
    }

    #[test]
    fn a_missing_element_says_not_found() {
        let spec = Spec::new("toBeVisible", "", "visible".into());
        let msg = render("locator", Some("locator('#x')"), &spec, false, Duration::from_millis(100), Some(&Sample::default()), None, None);
        assert!(msg.contains("Expected: visible\nTimeout: 100ms\nError: element(s) not found"), "{msg}");
    }

    #[test]
    fn list_diffs_mark_what_did_not_match() {
        let d = array_diff(&["a".into(), "b".into()], &["a".to_string(), "c".to_string()], &[true, false]);
        assert_eq!(d, "- Expected  - 1\n+ Received  + 1\n\n  Array [\n    \"a\",\n-   \"b\",\n+   \"c\",\n  ]");
    }

    #[test]
    fn errors_print_as_one_error_line() {
        // As the Node client: only a message that starts with "Error: " is fatal.
        let e = Error::new(ErrorKind::Page, "locator.x: Error: bad selector");
        assert_eq!(error_line(&e), ("Error: bad selector".into(), false));
        let e = Error::new(ErrorKind::Page, "Error: bad selector");
        assert_eq!(error_line(&e), ("Error: bad selector".into(), true));
        let e = Error::new(ErrorKind::ContextDestroyed, "Execution context was destroyed");
        assert_eq!(error_line(&e), ("Error: Execution context was destroyed".into(), false));
    }
}
