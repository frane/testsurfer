//! Locator queries: the chain of steps a locator stores, how a chain
//! reads in messages (Playwright's notation, as the Node client prints
//! it), and the wire form vibesurfer's page engine resolves.

use std::fmt::Write as _;

use serde_json::{json, Map, Value};

/// A text to match: a string, or a JavaScript regular expression (the
/// page evaluates it, so it uses JavaScript's syntax and flags).
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum TextMatch {
    Text(String),
    Regex { source: String, flags: String },
}

/// A JavaScript regular expression, for any argument that takes a
/// string or a pattern: `re("^Sign (in|up)$")`.
#[must_use]
pub fn re(source: &str) -> TextMatch {
    TextMatch::Regex { source: source.to_string(), flags: String::new() }
}

/// A JavaScript regular expression with flags: `re_flags("sign in", "i")`.
#[must_use]
pub fn re_flags(source: &str, flags: &str) -> TextMatch {
    TextMatch::Regex { source: source.to_string(), flags: flags.to_string() }
}

impl From<&str> for TextMatch {
    fn from(s: &str) -> Self {
        Self::Text(s.to_string())
    }
}

impl From<String> for TextMatch {
    fn from(s: String) -> Self {
        Self::Text(s)
    }
}

impl From<&String> for TextMatch {
    fn from(s: &String) -> Self {
        Self::Text(s.clone())
    }
}

impl TextMatch {
    /// As a literal in Playwright's notation: `'text'` or `/source/flags`.
    pub(crate) fn literal(&self) -> String {
        match self {
            Self::Text(s) => quote(s),
            Self::Regex { source, flags } => format!("/{source}/{flags}"),
        }
    }

    /// The engine's matcher form; `exact` applies to strings only.
    pub(crate) fn wire(&self, exact: bool) -> Value {
        match self {
            Self::Text(s) => json!({ "s": s, "exact": exact }),
            Self::Regex { source, flags } => json!({ "re": [source, flags] }),
        }
    }

    /// The assertion engine's form (no `exact`).
    pub(crate) fn wire_plain(&self) -> Value {
        match self {
            Self::Text(s) => json!({ "s": s }),
            Self::Regex { source, flags } => json!({ "re": [source, flags] }),
        }
    }

    pub(crate) fn is_regex(&self) -> bool {
        matches!(self, Self::Regex { .. })
    }
}

/// `checked` / `pressed` in [`ByRole`]: on, off, or mixed.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Tristate {
    True,
    False,
    Mixed,
}

impl From<bool> for Tristate {
    fn from(b: bool) -> Self {
        if b {
            Self::True
        } else {
            Self::False
        }
    }
}

impl Tristate {
    fn json(self) -> Value {
        match self {
            Self::True => json!(true),
            Self::False => json!(false),
            Self::Mixed => json!("mixed"),
        }
    }

    fn text(self) -> &'static str {
        match self {
            Self::True => "true",
            Self::False => "false",
            Self::Mixed => "'mixed'",
        }
    }
}

/// Options of `get_by_role`, as Playwright's `getByRole` takes them.
#[derive(Debug, Clone, Default, PartialEq)]
pub struct ByRole {
    /// Accessible name. A string matches as a case-insensitive substring
    /// (whole and case-sensitive with `exact`); a pattern as given.
    pub name: Option<TextMatch>,
    pub exact: Option<bool>,
    pub checked: Option<Tristate>,
    pub disabled: Option<bool>,
    pub expanded: Option<bool>,
    pub include_hidden: Option<bool>,
    /// Heading level, from h1-h6 or aria-level.
    pub level: Option<u32>,
    pub pressed: Option<Tristate>,
    pub selected: Option<bool>,
    /// role= selector `[name="x"]`: whole string, case-insensitive.
    pub(crate) name_full: bool,
}

impl ByRole {
    /// Name to match (see [`ByRole::name`]).
    #[must_use]
    pub fn name(mut self, name: impl Into<TextMatch>) -> Self {
        self.name = Some(name.into());
        self
    }

    #[must_use]
    pub fn exact(mut self, exact: bool) -> Self {
        self.exact = Some(exact);
        self
    }

    #[must_use]
    pub fn checked(mut self, v: impl Into<Tristate>) -> Self {
        self.checked = Some(v.into());
        self
    }

    #[must_use]
    pub fn disabled(mut self, v: bool) -> Self {
        self.disabled = Some(v);
        self
    }

    #[must_use]
    pub fn expanded(mut self, v: bool) -> Self {
        self.expanded = Some(v);
        self
    }

    #[must_use]
    pub fn include_hidden(mut self, v: bool) -> Self {
        self.include_hidden = Some(v);
        self
    }

    #[must_use]
    pub fn level(mut self, v: u32) -> Self {
        self.level = Some(v);
        self
    }

    #[must_use]
    pub fn pressed(mut self, v: impl Into<Tristate>) -> Self {
        self.pressed = Some(v.into());
        self
    }

    #[must_use]
    pub fn selected(mut self, v: bool) -> Self {
        self.selected = Some(v);
        self
    }

    /// `, { name: 'x', exact: true }` as Playwright prints the options.
    fn describe(&self) -> String {
        let mut parts = Vec::new();
        if let Some(n) = &self.name {
            parts.push(format!("name: {}", n.literal()));
        }
        if let Some(v) = self.exact {
            parts.push(format!("exact: {v}"));
        }
        if let Some(v) = self.checked {
            parts.push(format!("checked: {}", v.text()));
        }
        if let Some(v) = self.disabled {
            parts.push(format!("disabled: {v}"));
        }
        if let Some(v) = self.expanded {
            parts.push(format!("expanded: {v}"));
        }
        if let Some(v) = self.include_hidden {
            parts.push(format!("includeHidden: {v}"));
        }
        if let Some(v) = self.level {
            parts.push(format!("level: {v}"));
        }
        if let Some(v) = self.pressed {
            parts.push(format!("pressed: {}", v.text()));
        }
        if let Some(v) = self.selected {
            parts.push(format!("selected: {v}"));
        }
        if parts.is_empty() {
            String::new()
        } else {
            format!(", {{ {} }}", parts.join(", "))
        }
    }

    fn wire(&self) -> Value {
        let mut o = Map::new();
        if let Some(v) = self.checked {
            o.insert("checked".into(), v.json());
        }
        if let Some(v) = self.disabled {
            o.insert("disabled".into(), json!(v));
        }
        if let Some(v) = self.expanded {
            o.insert("expanded".into(), json!(v));
        }
        if let Some(v) = self.include_hidden {
            o.insert("includeHidden".into(), json!(v));
        }
        if let Some(v) = self.level {
            o.insert("level".into(), json!(v));
        }
        if let Some(v) = self.pressed {
            o.insert("pressed".into(), v.json());
        }
        if let Some(v) = self.selected {
            o.insert("selected".into(), json!(v));
        }
        if let Some(n) = &self.name {
            let m = match n {
                TextMatch::Text(s) if self.name_full => json!({ "s": s, "full": true }),
                other => other.wire(self.exact.unwrap_or(false)),
            };
            o.insert("name".into(), m);
        }
        Value::Object(o)
    }
}

/// Filters on a locator's matches: Playwright's `filter()` options.
#[derive(Debug, Clone, Default, PartialEq)]
pub struct Filter {
    /// Keep matches whose text contains this (case-insensitive) or matches the pattern.
    pub has_text: Option<TextMatch>,
    /// Drop matches whose text contains this.
    pub has_not_text: Option<TextMatch>,
    /// Keep matches that contain an element this chain matches.
    pub(crate) has: Option<Chain>,
    /// Drop matches that contain an element this chain matches.
    pub(crate) has_not: Option<Chain>,
    /// Keep only visible (true) or only hidden (false) matches.
    pub visible: Option<bool>,
}

impl Filter {
    #[must_use]
    pub fn has_text(mut self, t: impl Into<TextMatch>) -> Self {
        self.has_text = Some(t.into());
        self
    }

    #[must_use]
    pub fn has_not_text(mut self, t: impl Into<TextMatch>) -> Self {
        self.has_not_text = Some(t.into());
        self
    }

    /// Keep matches containing an element `locator` matches.
    #[must_use]
    pub fn has(mut self, locator: &crate::Locator) -> Self {
        self.has = Some(locator.chain().clone());
        self
    }

    /// Drop matches containing an element `locator` matches.
    #[must_use]
    pub fn has_not(mut self, locator: &crate::Locator) -> Self {
        self.has_not = Some(locator.chain().clone());
        self
    }

    #[must_use]
    pub fn visible(mut self, v: bool) -> Self {
        self.visible = Some(v);
        self
    }

    fn describe(&self) -> String {
        let mut parts = Vec::new();
        if let Some(t) = &self.has_text {
            parts.push(format!("hasText: {}", t.literal()));
        }
        if let Some(t) = &self.has_not_text {
            parts.push(format!("hasNotText: {}", t.literal()));
        }
        if let Some(c) = &self.has {
            parts.push(format!("has: {}", c.describe()));
        }
        if let Some(c) = &self.has_not {
            parts.push(format!("hasNot: {}", c.describe()));
        }
        if let Some(v) = self.visible {
            parts.push(format!("visible: {v}"));
        }
        format!("filter({{ {} }})", parts.join(", "))
    }

    fn wire(&self) -> Value {
        let mut o = Map::new();
        if let Some(t) = &self.has_text {
            o.insert("hasText".into(), t.wire(false));
        }
        if let Some(t) = &self.has_not_text {
            o.insert("hasNotText".into(), t.wire(false));
        }
        if let Some(c) = &self.has {
            o.insert("has".into(), c.wire());
        }
        if let Some(c) = &self.has_not {
            o.insert("hasNot".into(), c.wire());
        }
        if let Some(v) = self.visible {
            o.insert("visible".into(), json!(v));
        }
        Value::Object(o)
    }
}

/// One kind of query a step runs.
#[derive(Debug, Clone, PartialEq)]
pub(crate) enum Query {
    Role { role: String, options: ByRole },
    Text { text: TextMatch, exact: bool, light: bool, legacy: bool },
    Label { text: TextMatch, exact: bool },
    Css { selector: String, light: bool },
    Xpath(String),
    /// `get_by_test_id` / placeholder / alt / title, and `id=`-style engines.
    Attr { method: &'static str, attr: String, value: TextMatch, exact: bool },
    And(Chain, Chain),
    Or(Chain, Chain),
    /// Into an iframe's document.
    Frame,
    /// The previous step's matches, so a filter or index can follow an index.
    SelfStep,
    /// A held element.
    Handle(u64),
    /// A selector that did not parse; using it fails with this message.
    Invalid { selector: String, message: String },
}

/// One link of a chain: a query, its filters, and an optional index.
#[derive(Debug, Clone, PartialEq)]
pub(crate) struct Step {
    pub query: Query,
    pub filters: Vec<Filter>,
    /// `nth()`; negative counts from the end (`last()` is -1).
    pub index: Option<i64>,
    /// The marked part of a `*css=` capture selector.
    pub capture: bool,
}

impl Step {
    pub(crate) fn of(query: Query) -> Self {
        Self { query, filters: Vec::new(), index: None, capture: false }
    }
}

/// A locator's chain of steps.
#[derive(Debug, Clone, Default, PartialEq)]
pub struct Chain(pub(crate) Vec<Step>);

/// A string in Playwright's locator notation: single quotes, escaped.
pub(crate) fn quote(s: &str) -> String {
    format!("'{}'", s.replace('\\', "\\\\").replace('\'', "\\'"))
}

impl Query {
    fn describe(&self) -> String {
        match self {
            Self::Role { role, options } => format!("getByRole({}{})", quote(role), options.describe()),
            Self::Text { text, exact, .. } => format!("getByText({}{})", text.literal(), if *exact { ", { exact: true }" } else { "" }),
            Self::Label { text, exact } => format!("getByLabel({}{})", text.literal(), if *exact { ", { exact: true }" } else { "" }),
            Self::Css { selector, .. } => format!("locator({})", quote(selector)),
            Self::Xpath(x) => format!("locator({})", quote(&format!("xpath={x}"))),
            Self::Attr { method, attr, value, exact } => {
                if *method == "locator" {
                    let v = match value {
                        TextMatch::Text(s) => s.clone(),
                        TextMatch::Regex { .. } => value.literal(),
                    };
                    format!("locator({})", quote(&format!("{attr}={v}")))
                } else {
                    let ex = if *exact && *method != "getByTestId" { ", { exact: true }" } else { "" };
                    format!("{method}({}{ex})", value.literal())
                }
            }
            Self::And(l, r) => format!("{}.and({})", l.describe(), r.describe()),
            Self::Or(l, r) => format!("{}.or({})", l.describe(), r.describe()),
            Self::Frame => "contentFrame()".into(),
            Self::SelfStep => String::new(),
            Self::Invalid { selector, .. } => selector.clone(),
            Self::Handle(_) => "ElementHandle".into(),
        }
    }

    fn wire(&self) -> Result<Value, String> {
        Ok(match self {
            Self::Role { role, options } => json!({ "k": "role", "role": role, "o": options.wire() }),
            Self::Text { text, exact, light, legacy } => {
                json!({ "k": "text", "t": text.wire(*exact), "light": light, "legacy": legacy })
            }
            Self::Label { text, exact } => json!({ "k": "label", "t": text.wire(*exact) }),
            Self::Css { selector, light } => json!({ "k": "css", "sel": selector, "light": light }),
            Self::Xpath(x) => json!({ "k": "xpath", "xp": x }),
            Self::Attr { method, attr, value, exact } => json!({
                "k": "attr", "a": attr, "t": value.wire(*exact),
                "testid": *method == "getByTestId" || *method == "locator",
            }),
            Self::And(l, r) => json!({ "k": "and", "l": l.wire_checked()?, "r": r.wire_checked()? }),
            Self::Or(l, r) => json!({ "k": "or", "l": l.wire_checked()?, "r": r.wire_checked()? }),
            Self::Frame => json!({ "k": "frame" }),
            Self::SelfStep => json!({ "k": "self" }),
            Self::Handle(id) => json!({ "k": "handle", "id": id }),
            Self::Invalid { message, .. } => return Err(format!("Error: {message}")),
        })
    }
}

impl Chain {
    /// The chain in Playwright's notation, as messages print it:
    /// `getByRole('button', { name: 'Go' }).first()`.
    pub(crate) fn describe(&self) -> String {
        let mut out = String::new();
        for s in &self.0 {
            let mut part = s.query.describe();
            for f in &s.filters {
                part.push('.');
                part.push_str(&f.describe());
            }
            match s.index {
                None => {}
                Some(0) => part.push_str(".first()"),
                Some(-1) => part.push_str(".last()"),
                Some(i) => {
                    let _ = write!(part, ".nth({i})");
                }
            }
            if out.is_empty() {
                out = part.trim_start_matches('.').to_string();
            } else if part.starts_with('.') {
                out.push_str(&part);
            } else {
                out.push('.');
                out.push_str(&part);
            }
        }
        out
    }

    /// The chain in the engine's wire form; an unparsable selector fails here.
    pub(crate) fn wire_checked(&self) -> Result<Value, String> {
        let mut steps = Vec::with_capacity(self.0.len());
        for (i, s) in self.0.iter().enumerate() {
            if s.capture && s.index.is_some() {
                return Err("Error: Can't query n-th element in a request with the capture.".into());
            }
            let mut q = s.query.wire()?;
            // A frame hop names its <iframe> locator in errors.
            if matches!(s.query, Query::Frame) {
                q["d"] = json!(Chain(self.0[..i].to_vec()).describe());
            }
            steps.push(json!({
                "q": q,
                "f": s.filters.iter().map(Filter::wire).collect::<Vec<_>>(),
                "i": s.index,
            }));
        }
        Ok(Value::Array(steps))
    }

    /// The wire form, for nested chains where an error surfaces later.
    pub(crate) fn wire(&self) -> Value {
        self.wire_checked().unwrap_or_else(|_| Value::Array(Vec::new()))
    }

    pub(crate) fn then(&self, step: Step) -> Self {
        let mut steps = self.0.clone();
        steps.push(step);
        Self(steps)
    }

    pub(crate) fn then_all(&self, more: &Chain) -> Self {
        let mut steps = self.0.clone();
        steps.extend(more.0.iter().cloned());
        Self(steps)
    }

    /// The same chain with `f` applied to its last step (an index, a
    /// filter), or a self step added when that step already has an index.
    pub(crate) fn with_last(&self, f: impl FnOnce(&mut Step)) -> Self {
        let mut steps = self.0.clone();
        if steps.last().is_none_or(|s| s.index.is_some()) {
            steps.push(Step::of(Query::SelfStep));
        }
        if let Some(last) = steps.last_mut() {
            f(last);
        }
        Self(steps)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn chains_read_as_playwright_prints_them() {
        let c = Chain(vec![
            Step::of(Query::Role { role: "button".into(), options: ByRole::default().name("Go") }),
            Step { index: Some(0), ..Step::of(Query::Css { selector: "span".into(), light: false }) },
        ]);
        assert_eq!(c.describe(), "getByRole('button', { name: 'Go' }).locator('span').first()");
        let t = Chain(vec![Step::of(Query::Text { text: re_flags("a'b", "i"), exact: false, light: false, legacy: false })]);
        assert_eq!(t.describe(), "getByText(/a'b/i)");
        assert_eq!(quote("it's"), "'it\\'s'");
    }

    #[test]
    fn the_wire_form_is_what_the_engine_reads() {
        let c = Chain(vec![Step::of(Query::Css { selector: "#b".into(), light: false })]);
        assert_eq!(c.wire(), json!([{ "q": { "k": "css", "sel": "#b", "light": false }, "f": [], "i": null }]));
        let role = ByRole { name: Some("OK".into()), name_full: true, ..ByRole::default() };
        assert_eq!(role.wire(), json!({ "name": { "s": "OK", "full": true } }));
        let bad = Chain(vec![Step::of(Query::Invalid { selector: "x".into(), message: "nope".into() })]);
        assert_eq!(bad.wire_checked(), Err("Error: nope".into()));
    }

    #[test]
    fn an_index_after_an_index_needs_a_self_step() {
        let c = Chain(vec![Step { index: Some(1), ..Step::of(Query::Css { selector: "li".into(), light: false }) }]);
        let again = c.with_last(|s| s.index = Some(0));
        assert_eq!(again.0.len(), 2);
        assert_eq!(again.describe(), "locator('li').nth(1).first()");
    }
}
