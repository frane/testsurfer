//! Locators: lazy, re-resolving element queries.
//!
//! A locator holds a chain of queries, never an element. Each action
//! and read resolves the chain again in the page, so locators survive
//! re-renders and navigations. One-element operations are strict: more
//! than one match fails unless `first`, `last` or `nth` picks one.
//! Actions wait, in the daemon, until the element is attached, visible,
//! enabled and not covered, then act with trusted native input.

use std::time::Duration;

use serde::de::DeserializeOwned;
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use vs_protocol::Request;

use crate::engine::{LocateOptions, LocateReply, LocateRequest};
use crate::error::{Error, ErrorKind, Result};
use crate::page::Page;
use crate::query::{ByRole, Chain, Filter, Query, Step, TextMatch};
use crate::serialize::encode;

/// A rectangle in CSS pixels, relative to the main frame's viewport.
#[derive(Debug, Clone, Copy, PartialEq, Deserialize, Serialize)]
pub struct BoundingBox {
    pub x: f64,
    pub y: f64,
    pub width: f64,
    pub height: f64,
}

/// A mouse button.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum MouseButton {
    #[default]
    Left,
    Right,
    Middle,
}

/// Options of `click`.
#[derive(Debug, Clone, Default)]
pub struct ClickOptions {
    pub button: MouseButton,
    /// 2 for a double click.
    pub click_count: u32,
    /// `Shift`, `Control`, `Alt`, `Meta`, or `ControlOrMeta`.
    pub modifiers: Vec<String>,
    /// Where to click, relative to the element's top left corner.
    pub position: Option<(f64, f64)>,
    /// Skip the actionability checks.
    pub force: bool,
    /// Wait for the element and stop before clicking.
    pub trial: bool,
    pub timeout: Option<Duration>,
}

/// A set of elements a chain of queries finds. Cheap to clone.
#[derive(Clone)]
pub struct Locator {
    pub(crate) page: Page,
    chain: Chain,
    description: Option<String>,
}

impl std::fmt::Debug for Locator {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str(&self.to_string())
    }
}

impl std::fmt::Display for Locator {
    /// The locator in Playwright's notation, as error messages print it.
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match &self.description {
            Some(d) => f.write_str(d),
            None => f.write_str(&self.chain.describe()),
        }
    }
}

fn modifier_wire(m: &str) -> String {
    match m {
        "ControlOrMeta" if cfg!(target_os = "macos") => "meta".into(),
        "ControlOrMeta" | "Control" => "ctrl".into(),
        other => other.to_ascii_lowercase(),
    }
}

impl Locator {
    pub(crate) fn new(page: Page, chain: Chain) -> Self {
        Self { page, chain, description: None }
    }

    pub(crate) fn chain(&self) -> &Chain {
        &self.chain
    }

    /// The page this locator belongs to.
    #[must_use]
    pub fn page(&self) -> &Page {
        &self.page
    }

    fn with(&self, chain: Chain) -> Self {
        Self::new(self.page.clone(), chain)
    }

    fn timeout(&self, t: Option<Duration>) -> Duration {
        t.unwrap_or_else(|| self.page.inner.timeouts().action)
    }

    /// The same locator, printed as `description` in messages.
    #[must_use]
    pub fn describe(&self, description: &str) -> Self {
        Self { description: Some(description.to_string()), ..self.clone() }
    }

    // --- narrowing ----------------------------------------------------

    #[must_use]
    pub fn first(&self) -> Self {
        self.nth(0)
    }

    #[must_use]
    pub fn last(&self) -> Self {
        self.nth(-1)
    }

    /// The match at `index`; negative counts from the end.
    #[must_use]
    pub fn nth(&self, index: i64) -> Self {
        self.with(self.chain.with_last(|s| s.index = Some(index)))
    }

    /// Only the matches that pass `filter`.
    #[must_use]
    pub fn filter(&self, filter: Filter) -> Self {
        self.with(self.chain.with_last(|s| s.filters.push(filter)))
    }

    /// Matches of both this and `other`.
    #[must_use]
    pub fn and(&self, other: &Locator) -> Self {
        self.with(Chain(vec![Step::of(Query::And(self.chain.clone(), other.chain.clone()))]))
    }

    /// Matches of this or `other`.
    #[must_use]
    pub fn or(&self, other: &Locator) -> Self {
        self.with(Chain(vec![Step::of(Query::Or(self.chain.clone(), other.chain.clone()))]))
    }

    /// Elements inside this one's matches that `selector` finds.
    #[must_use]
    pub fn locator(&self, selector: &str) -> Self {
        self.with(self.chain.then_all(&crate::selector::steps(selector)))
    }

    /// Elements inside this one's matches that `inner` finds.
    #[must_use]
    pub fn locator_in(&self, inner: &Locator) -> Self {
        self.with(self.chain.then_all(&inner.chain))
    }

    /// The document of the iframe this locator matches.
    #[must_use]
    pub fn content_frame(&self) -> Self {
        self.with(self.chain.then(Step::of(Query::Frame)))
    }

    #[must_use]
    pub fn get_by_role(&self, role: &str, options: ByRole) -> Self {
        self.with(self.chain.then(Step::of(Query::Role { role: role.to_string(), options })))
    }

    #[must_use]
    pub fn get_by_text(&self, text: impl Into<TextMatch>) -> Self {
        self.with(self.chain.then(Step::of(Query::Text { text: text.into(), exact: false, light: false, legacy: false })))
    }

    #[must_use]
    pub fn get_by_text_exact(&self, text: &str) -> Self {
        self.with(self.chain.then(Step::of(Query::Text { text: text.into(), exact: true, light: false, legacy: false })))
    }

    #[must_use]
    pub fn get_by_label(&self, text: impl Into<TextMatch>) -> Self {
        self.with(self.chain.then(Step::of(Query::Label { text: text.into(), exact: false })))
    }

    #[must_use]
    pub fn get_by_placeholder(&self, text: impl Into<TextMatch>) -> Self {
        self.with(self.chain.then(Step::of(Query::Attr { method: "getByPlaceholder", attr: "placeholder".into(), value: text.into(), exact: false })))
    }

    #[must_use]
    pub fn get_by_alt_text(&self, text: impl Into<TextMatch>) -> Self {
        self.with(self.chain.then(Step::of(Query::Attr { method: "getByAltText", attr: "alt".into(), value: text.into(), exact: false })))
    }

    #[must_use]
    pub fn get_by_title(&self, text: impl Into<TextMatch>) -> Self {
        self.with(self.chain.then(Step::of(Query::Attr { method: "getByTitle", attr: "title".into(), value: text.into(), exact: false })))
    }

    #[must_use]
    pub fn get_by_test_id(&self, id: impl Into<TextMatch>) -> Self {
        let attr = self.page.inner.test_id_attribute.lock().map_or_else(|_| "data-testid".into(), |a| a.clone());
        self.with(self.chain.then(Step::of(Query::Attr { method: "getByTestId", attr, value: id.into(), exact: true })))
    }

    // --- engine calls -------------------------------------------------

    fn steps(&self) -> Result<Value> {
        self.chain.wire_checked().map_err(|m| Error::new(ErrorKind::Page, m))
    }

    pub(crate) fn request(&self, op: &'static str, args: Value) -> Result<LocateRequest> {
        Ok(LocateRequest::new(self.steps()?, op, args))
    }

    pub(crate) fn strict_error(&self, api: &str, r: &LocateReply) -> Error {
        let list: Vec<String> = r.strict.iter().enumerate().map(|(i, p)| format!("    {}) {p}", i + 1)).collect();
        Error::new(
            ErrorKind::StrictMode,
            format!("{api}: Error: strict mode violation: {self} resolved to {} elements:\n{}\n", r.n.unwrap_or(0), list.join("\n")),
        )
    }

    /// The value of a waited-on reply, or the error Playwright gives for it.
    fn settled(&self, api: &str, budget: Duration, r: LocateReply) -> Result<Value> {
        if r.is("strict") {
            return Err(self.strict_error(api, &r));
        }
        if r.is("ok") {
            return Ok(r.v);
        }
        let why = r.why.map(|w| format!("\n  - {w}")).unwrap_or_default();
        Err(Error::timeout(format!("{api}: Timeout {}ms exceeded.\nCall log:\n  - waiting for {self}{why}", budget.as_millis())))
    }

    /// Wait for one element and run `op` on it, as the daemon judges it ready.
    async fn wait_one(&self, api: &str, op: &'static str, args: Value, timeout: Option<Duration>, func: Option<String>) -> Result<Value> {
        let budget = self.timeout(timeout);
        let req = self.request(op, args)?;
        let r = self.page.locate_waiting(&req, budget, func, None).await?;
        self.settled(api, budget, r)
    }

    /// One-element op, no waiting: `None` when nothing matches.
    async fn peek(&self, api: &str, op: &'static str, args: Value) -> Result<Option<Value>> {
        let req = self.request(op, args)?;
        let r = self.page.inner.locate(&req, &LocateOptions::default()).await?;
        if r.is("strict") {
            return Err(self.strict_error(api, &r));
        }
        Ok(if r.is("none") { None } else { Some(r.v) })
    }

    /// An op over all current matches.
    async fn many(&self, op: &'static str, args: Value, func: Option<String>) -> Result<Value> {
        let req = self.request(op, args)?.many();
        let r = self.page.inner.locate(&req, &LocateOptions { func, ..LocateOptions::default() }).await?;
        Ok(r.v)
    }

    // --- actions ------------------------------------------------------

    /// Click the element with trusted native input: vibesurfer waits for
    /// it, clicks, lets focus settle, and clicks again if a re-render
    /// swallowed the click.
    pub async fn click(&self) -> Result<()> {
        self.click_with(ClickOptions::default()).await
    }

    pub async fn click_with(&self, options: ClickOptions) -> Result<()> {
        let point = json!({ "position": options.position.map(|(x, y)| json!({ "x": x, "y": y })), "force": options.force });
        let budget = self.timeout(options.timeout);
        if options.trial {
            self.wait_one("locator.click", "clickPoint", point, options.timeout, None).await?;
            return Ok(());
        }
        let mut click = json!({ "mode": self.page.inner.input_mode.as_str() });
        match options.button {
            MouseButton::Left => {}
            MouseButton::Right => click["button"] = json!("right"),
            MouseButton::Middle => click["button"] = json!("middle"),
        }
        if options.click_count > 1 {
            click["count"] = json!(options.click_count.min(3));
        }
        if !options.modifiers.is_empty() {
            let mods: Vec<String> = options.modifiers.iter().map(|m| modifier_wire(m)).collect();
            click["modifiers"] = json!(mods.join(","));
        }
        let req = self.request("clickPoint", point)?;
        match self.page.locate_waiting(&req, budget, None, Some(click)).await {
            Ok(r) => self.settled("locator.click", budget, r).map(|_| ()),
            // A popup's own Close button: the click closed the page under it.
            Err(e) if self.page.closed_by_itself(&e).await => Ok(()),
            Err(e) => Err(e),
        }
    }

    pub async fn dblclick(&self) -> Result<()> {
        self.click_with(ClickOptions { click_count: 2, ..ClickOptions::default() }).await
    }

    /// Move the pointer over the element with trusted input.
    pub async fn hover(&self) -> Result<()> {
        let pt = self.wait_one("locator.hover", "clickPoint", json!({ "enabled": false }), None, None).await?;
        let (x, y) = (pt["x"].as_f64().unwrap_or(0.0), pt["y"].as_f64().unwrap_or(0.0));
        self.page.mouse_move(x, y).await
    }

    /// Replace the field's value (inputs, textareas, contenteditable).
    pub async fn fill(&self, value: &str) -> Result<()> {
        self.wait_one("locator.fill", "fill", json!({ "value": value }), None, None).await.map(|_| ())
    }

    pub async fn clear(&self) -> Result<()> {
        self.fill("").await
    }

    /// Focus the element, then type with trusted per-character key
    /// events, for editors that ignore `fill`.
    pub async fn press_sequentially(&self, text: &str) -> Result<()> {
        self.wait_one("locator.pressSequentially", "focus", json!({}), None, None).await?;
        self.page.type_trusted(text).await
    }

    /// Focus the element and press a key or chord: `Enter`, `Control+A`.
    pub async fn press(&self, key: &str) -> Result<()> {
        self.wait_one("locator.press", "press", json!({ "key": key }), None, None).await.map(|_| ())
    }

    pub async fn focus(&self) -> Result<()> {
        self.wait_one("locator.focus", "focus", json!({}), None, None).await.map(|_| ())
    }

    pub async fn blur(&self) -> Result<()> {
        self.wait_one("locator.blur", "blur", json!({}), None, None).await.map(|_| ())
    }

    /// Check or uncheck a checkbox or radio by clicking it.
    pub async fn set_checked(&self, checked: bool) -> Result<()> {
        let state = self.wait_one("locator.setChecked", "checked", json!({}), None, None).await?;
        if state.as_bool() == Some(checked) {
            return Ok(());
        }
        self.click().await?;
        // The click's events may still be on their way to the page
        // (WebKitGTK sends each once the last is acknowledged), so give
        // the state a moment to change before calling the click a failure.
        let deadline = tokio::time::Instant::now() + Duration::from_secs(1);
        loop {
            match self.peek("locator.setChecked", "checked", json!({})).await? {
                None => return Ok(()),
                Some(v) if v.as_bool() == Some(checked) => return Ok(()),
                Some(_) => {}
            }
            if tokio::time::Instant::now() >= deadline {
                return Err(Error::new(ErrorKind::Page, "Clicking the checkbox did not change its state"));
            }
            tokio::time::sleep(Duration::from_millis(10)).await;
        }
    }

    pub async fn check(&self) -> Result<()> {
        self.set_checked(true).await
    }

    pub async fn uncheck(&self) -> Result<()> {
        self.set_checked(false).await
    }

    /// Select options (by value or label, or as `SelectOption` says).
    /// Returns the selected values. An empty list deselects all.
    pub async fn select_option(&self, options: &[SelectOption]) -> Result<Vec<String>> {
        let wanted: Vec<Value> = options.iter().map(SelectOption::wire).collect();
        let r = self.wait_one("locator.selectOption", "selectOption", json!({ "values": wanted }), None, None).await?;
        Ok(serde_json::from_value(r["values"].clone()).unwrap_or_default())
    }

    /// Set the files of an `<input type=file>`.
    pub async fn set_input_files(&self, files: &[InputFile]) -> Result<()> {
        use base64::Engine as _;
        let mut payload = Vec::with_capacity(files.len());
        for f in files {
            let (name, mime, bytes) = match f {
                InputFile::Path(p) => {
                    let bytes = tokio::fs::read(p).await.map_err(|e| Error::usage(format!("locator.setInputFiles: {}: {e}", p.display())))?;
                    let name = p.file_name().map(|n| n.to_string_lossy().into_owned()).unwrap_or_default();
                    (name, mime_of(p).to_string(), bytes)
                }
                InputFile::Buffer { name, mime_type, buffer } => (name.clone(), mime_type.clone(), buffer.clone()),
            };
            payload.push(json!({ "name": name, "mimeType": mime, "b64": base64::engine::general_purpose::STANDARD.encode(bytes) }));
        }
        self.wait_one("locator.setInputFiles", "setFiles", json!({ "files": payload }), None, None).await.map(|_| ())
    }

    /// Select the element's text (inputs and contenteditable).
    pub async fn select_text(&self) -> Result<()> {
        self.wait_one("locator.selectText", "selectText", json!({}), None, None).await.map(|_| ())
    }

    /// Fire a DOM event on the element, e.g. `click` or `input`.
    pub async fn dispatch_event(&self, kind: &str, init: Value) -> Result<()> {
        self.wait_one("locator.dispatchEvent", "dispatch", json!({ "type": kind, "init": init }), None, None).await.map(|_| ())
    }

    pub async fn scroll_into_view_if_needed(&self) -> Result<()> {
        self.wait_one("locator.scrollIntoViewIfNeeded", "scroll", json!({}), None, None).await.map(|_| ())
    }

    /// Drag this element onto `target` with trusted pointer input.
    pub async fn drag_to(&self, target: &Locator) -> Result<()> {
        let from = self.bounding_box().await?.ok_or_else(|| Error::timeout(format!("locator.dragTo: {self} is not rendered")))?;
        let to = target.bounding_box().await?.ok_or_else(|| Error::timeout(format!("locator.dragTo: {target} is not rendered")))?;
        self.page
            .mouse_drag((from.x + from.width / 2.0, from.y + from.height / 2.0), (to.x + to.width / 2.0, to.y + to.height / 2.0))
            .await
    }

    /// Wait until the matches are `attached`, `detached`, `visible` (default) or `hidden`.
    pub async fn wait_for(&self, state: &str, timeout: Option<Duration>) -> Result<()> {
        let budget = self.timeout(timeout);
        let req = self.request("waitState", json!({ "state": state }))?.many();
        let r = self.page.locate_waiting(&req, budget, None, None).await?;
        if r.is("strict") {
            return Err(self.strict_error("locator.waitFor", &r));
        }
        if r.is("ok") {
            return Ok(());
        }
        Err(Error::timeout(format!(
            "locator.waitFor: Timeout {}ms exceeded.\nCall log:\n  - waiting for {self} to be {state}",
            budget.as_millis()
        )))
    }

    // --- reading ------------------------------------------------------

    pub(crate) async fn read<T: DeserializeOwned>(&self, api: &str, op: &'static str, args: Value) -> Result<T> {
        let v = self.wait_one(api, op, args, None, None).await?;
        serde_json::from_value(v).map_err(|e| Error::new(ErrorKind::Daemon, format!("{api}: unexpected value: {e}")))
    }

    pub async fn text_content(&self) -> Result<String> {
        self.read("locator.textContent", "text", json!({})).await
    }

    pub async fn inner_text(&self) -> Result<String> {
        self.read("locator.innerText", "innerText", json!({})).await
    }

    pub async fn inner_html(&self) -> Result<String> {
        self.read("locator.innerHTML", "innerHTML", json!({})).await
    }

    pub async fn get_attribute(&self, name: &str) -> Result<Option<String>> {
        self.read("locator.getAttribute", "attr", json!({ "name": name })).await
    }

    pub async fn input_value(&self) -> Result<String> {
        self.read("locator.inputValue", "value", json!({})).await
    }

    pub async fn is_checked(&self) -> Result<bool> {
        self.read("locator.isChecked", "checked", json!({})).await
    }

    pub async fn is_disabled(&self) -> Result<bool> {
        self.read("locator.isDisabled", "disabled", json!({})).await
    }

    pub async fn is_enabled(&self) -> Result<bool> {
        Ok(!self.is_disabled().await?)
    }

    pub async fn is_editable(&self) -> Result<bool> {
        self.read("locator.isEditable", "editable", json!({})).await
    }

    pub async fn is_focused(&self) -> Result<bool> {
        self.read("locator.isFocused", "focused", json!({})).await
    }

    /// Whether the element is visible right now (no waiting).
    pub async fn is_visible(&self) -> Result<bool> {
        Ok(self.peek("locator.isVisible", "visible", json!({})).await?.and_then(|v| v.as_bool()).unwrap_or(false))
    }

    pub async fn is_hidden(&self) -> Result<bool> {
        Ok(!self.is_visible().await?)
    }

    /// The number of current matches (no waiting).
    pub async fn count(&self) -> Result<usize> {
        let req = self.request("count", json!({}))?.many();
        match self.page.inner.locate(&req, &LocateOptions::default()).await {
            Ok(r) => Ok(usize::try_from(r.n.unwrap_or(0)).unwrap_or(0)),
            // A navigation under the query: nothing matched in that document.
            Err(e) if e.kind == ErrorKind::ContextDestroyed => Ok(0),
            Err(e) => Err(e),
        }
    }

    /// One locator per current match, in document order (no waiting).
    pub async fn all(&self) -> Result<Vec<Locator>> {
        let n = self.count().await?;
        Ok((0..n).map(|i| self.nth(i64::try_from(i).unwrap_or(i64::MAX))).collect())
    }

    pub async fn all_text_contents(&self) -> Result<Vec<String>> {
        Ok(serde_json::from_value(self.many("texts", json!({}), None).await?).unwrap_or_default())
    }

    pub async fn all_inner_texts(&self) -> Result<Vec<String>> {
        Ok(serde_json::from_value(self.many("innerTexts", json!({}), None).await?).unwrap_or_default())
    }

    /// The element's box, or `None` when it is not rendered.
    pub async fn bounding_box(&self) -> Result<Option<BoundingBox>> {
        self.read("locator.boundingBox", "box", json!({})).await
    }

    /// Call `function(element, arg)` in the page and return its result.
    pub async fn evaluate<T: DeserializeOwned>(&self, function: &str, arg: impl Serialize) -> Result<T> {
        let arg = serde_json::to_value(arg).map_err(|e| Error::usage(format!("locator.evaluate: argument is not serializable: {e}")))?;
        let v = self.wait_one("locator.evaluate", "eval", json!({ "arg": encode(&arg) }), None, Some(function.to_string())).await?;
        serde_json::from_value(v).map_err(|e| Error::usage(format!("locator.evaluate: the result does not fit the type asked for: {e}")))
    }

    /// Call `function(elements, arg)` with every match and return its result.
    pub async fn evaluate_all<T: DeserializeOwned>(&self, function: &str, arg: impl Serialize) -> Result<T> {
        let arg = serde_json::to_value(arg).map_err(|e| Error::usage(format!("locator.evaluateAll: argument is not serializable: {e}")))?;
        let v = self.many("evalAll", json!({ "arg": encode(&arg) }), Some(function.to_string())).await?;
        serde_json::from_value(v).map_err(|e| Error::usage(format!("locator.evaluateAll: the result does not fit the type asked for: {e}")))
    }
}

impl Page {
    /// Call `function(element, arg)` on the first element matching
    /// `selector`, without waiting and without strict mode (Playwright's
    /// `page.$eval`); an error when nothing matches.
    pub async fn eval_on_selector<T: DeserializeOwned>(&self, selector: &str, function: &str, arg: impl Serialize) -> Result<T> {
        let arg = serde_json::to_value(arg).map_err(|e| Error::usage(format!("page.$eval: argument is not serializable: {e}")))?;
        let mut req = self.locator(selector).request("eval", json!({ "arg": encode(&arg) }))?;
        req.first = true;
        let r = self.inner.locate(&req, &LocateOptions { func: Some(function.to_string()), ..LocateOptions::default() }).await?;
        if r.k.as_deref() == Some("none") {
            return Err(Error::usage(format!("page.$eval: Failed to find element matching selector \"{selector}\"")));
        }
        serde_json::from_value(r.v).map_err(|e| Error::usage(format!("page.$eval: the result does not fit the type asked for: {e}")))
    }

    /// Call `function(elements, arg)` with every element matching
    /// `selector` (Playwright's `page.$$eval`).
    pub async fn eval_on_selector_all<T: DeserializeOwned>(&self, selector: &str, function: &str, arg: impl Serialize) -> Result<T> {
        self.locator(selector).evaluate_all(function, arg).await
    }

    /// A locator request the daemon waits on until the element is ready,
    /// more than one matches, or `timeout` runs out.
    pub(crate) async fn locate_waiting(&self, req: &LocateRequest, timeout: Duration, func: Option<String>, click: Option<Value>) -> Result<LocateReply> {
        let opts = LocateOptions { func, wait: true, timeout, handlers: Vec::new(), click };
        let r = self.inner.locate(req, &opts).await?;
        if r.clicks.is_some() && !r.token.is_empty() {
            self.inner.set_token(&r.token);
        }
        Ok(r)
    }

    /// Move the pointer to (x, y) in CSS pixels with trusted input.
    pub(crate) async fn mouse_move(&self, x: f64, y: f64) -> Result<()> {
        let id = self.inner.ensure_open().await?;
        let req = Request::new("vs_move_to")
            .arg(id)
            .arg(fmt_coord(x))
            .arg(fmt_coord(y))
            .flag("css")
            .flag_value("session", self.inner.session_id.clone())
            .flag_value("mode", self.inner.input_mode.as_str());
        self.inner.wire.call(&req).await.map(|_| ())
    }

    /// Press at `from`, move along a path, release at `to`.
    pub(crate) async fn mouse_drag(&self, from: (f64, f64), to: (f64, f64)) -> Result<()> {
        let id = self.inner.ensure_open().await?;
        let token = self.inner.token.lock().map(|t| t.clone()).unwrap_or_default();
        let req = Request::new("vs_drag")
            .arg(id)
            .arg(fmt_coord(from.0))
            .arg(fmt_coord(from.1))
            .arg(fmt_coord(to.0))
            .arg(fmt_coord(to.1))
            .flag("css")
            .flag_value("session", self.inner.session_id.clone())
            .flag_value("token", if token.is_empty() { "0".into() } else { token })
            .flag_value("mode", self.inner.input_mode.as_str());
        let resp = self.inner.wire.call(&req).await?;
        self.inner.set_token(&resp.token);
        Ok(())
    }

    /// Type `text` into the focused element with trusted key events.
    pub(crate) async fn type_trusted(&self, text: &str) -> Result<()> {
        let id = self.inner.ensure_open().await?;
        let req = Request::new("vs_type")
            .arg(id)
            .arg(text)
            .flag_value("session", self.inner.session_id.clone())
            .flag_value("mode", self.inner.input_mode.as_str());
        self.inner.wire.call(&req).await.map(|_| ())
    }
}

/// One option for `select_option`.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum SelectOption {
    /// An option whose value or label is this.
    ValueOrLabel(String),
    Value(String),
    Label(String),
    Index(usize),
}

impl From<&str> for SelectOption {
    fn from(s: &str) -> Self {
        Self::ValueOrLabel(s.to_string())
    }
}

impl SelectOption {
    fn wire(&self) -> Value {
        match self {
            Self::ValueOrLabel(v) => json!({ "valueOrLabel": v }),
            Self::Value(v) => json!({ "value": v }),
            Self::Label(v) => json!({ "label": v }),
            Self::Index(i) => json!({ "index": i }),
        }
    }
}

/// A file for `set_input_files`: one on disk, or bytes with a name.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum InputFile {
    Path(std::path::PathBuf),
    Buffer { name: String, mime_type: String, buffer: Vec<u8> },
}

impl<P: AsRef<std::path::Path>> From<P> for InputFile {
    fn from(p: P) -> Self {
        Self::Path(p.as_ref().to_path_buf())
    }
}

/// MIME type by file extension, as Playwright guesses it for a path.
fn mime_of(p: &std::path::Path) -> &'static str {
    match p.extension().and_then(|e| e.to_str()).map(str::to_ascii_lowercase).as_deref() {
        Some("txt") => "text/plain",
        Some("html" | "htm") => "text/html",
        Some("css") => "text/css",
        Some("js") => "text/javascript",
        Some("json") => "application/json",
        Some("png") => "image/png",
        Some("jpg" | "jpeg") => "image/jpeg",
        Some("gif") => "image/gif",
        Some("svg") => "image/svg+xml",
        Some("pdf") => "application/pdf",
        Some("webp") => "image/webp",
        Some("csv") => "text/csv",
        Some("zip") => "application/zip",
        _ => "application/octet-stream",
    }
}

fn fmt_coord(v: f64) -> String {
    format!("{}", (v * 100.0).round() / 100.0)
}
