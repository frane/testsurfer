//! Keyboard and mouse at page level, as Playwright's `page.keyboard`
//! and `page.mouse`. Pointer input is native and trusted (vibesurfer's
//! cursor primitives); keys go to the focused element.

use std::time::Duration;

use serde_json::Value;
use vs_protocol::Request;

use crate::error::Result;
use crate::locator::MouseButton;
use crate::page::Page;
use crate::serialize::js_string;

/// The keyboard of a page.
#[derive(Clone)]
pub struct Keyboard {
    page: Page,
}

impl Keyboard {
    pub(crate) fn new(page: Page) -> Self {
        Self { page }
    }

    /// Press a key or chord on the focused element: `Enter`, `Shift+Tab`, `ControlOrMeta+a`.
    pub async fn press(&self, key: &str) -> Result<()> {
        self.page.inner.engine_call(&format!("E.key({})", js_string(key)), None).await.map(|_| ())
    }

    pub async fn down(&self, key: &str) -> Result<()> {
        self.page.inner.engine_call(&format!("E.key({},'down')", js_string(key)), None).await.map(|_| ())
    }

    pub async fn up(&self, key: &str) -> Result<()> {
        self.page.inner.engine_call(&format!("E.key({},'up')", js_string(key)), None).await.map(|_| ())
    }

    /// Type `text` with trusted per-character key events.
    pub async fn type_text(&self, text: &str) -> Result<()> {
        self.page.type_trusted(text).await
    }

    /// Insert `text` as an input event, without key events.
    pub async fn insert_text(&self, text: &str) -> Result<()> {
        self.page.inner.engine_call(&format!("E.insertText({})", js_string(text)), None).await.map(|_| ())
    }
}

/// Where the pointer is, and where it was pressed.
#[derive(Debug, Clone, Copy, Default)]
pub(crate) struct PointerState {
    pub at: (f64, f64),
    pub pressed_at: Option<(f64, f64)>,
}

/// The mouse of a page. Coordinates are CSS pixels in the viewport.
#[derive(Clone)]
pub struct Mouse {
    page: Page,
}

impl Mouse {
    pub(crate) fn new(page: Page) -> Self {
        Self { page }
    }

    fn state(&self) -> PointerState {
        self.page.inner.pointer.lock().map(|p| *p).unwrap_or_default()
    }

    fn set_state(&self, f: impl FnOnce(&mut PointerState)) {
        if let Ok(mut p) = self.page.inner.pointer.lock() {
            f(&mut p);
        }
    }

    /// Move the pointer. While a button is down, the move is part of the
    /// drag `up` makes; `steps` has no effect (vibesurfer draws a path).
    pub async fn move_to(&self, x: f64, y: f64) -> Result<()> {
        self.set_state(|p| p.at = (x, y));
        if self.state().pressed_at.is_some() {
            return Ok(());
        }
        self.page.mouse_move(x, y).await
    }

    /// Click at (x, y).
    pub async fn click(&self, x: f64, y: f64) -> Result<()> {
        self.click_with(x, y, MouseButton::Left, 1).await
    }

    pub async fn dblclick(&self, x: f64, y: f64) -> Result<()> {
        self.click_with(x, y, MouseButton::Left, 2).await
    }

    pub async fn click_with(&self, x: f64, y: f64, button: MouseButton, count: u32) -> Result<()> {
        self.set_state(|p| p.at = (x, y));
        self.page.click_at(x, y, button, count).await
    }

    /// Press the button where the pointer is.
    // Stays async to mirror Playwright's mouse.down(), which returns a promise.
    #[allow(clippy::unused_async, clippy::unused_async_trait_impl)]
    pub async fn down(&self) -> Result<()> {
        self.set_state(|p| p.pressed_at = Some(p.at));
        Ok(())
    }

    /// Release it: a click where it was pressed, or a drag to where the pointer is now.
    pub async fn up(&self) -> Result<()> {
        let s = self.state();
        self.set_state(|p| p.pressed_at = None);
        let Some(from) = s.pressed_at else {
            return Ok(());
        };
        if from == s.at {
            self.page.click_at(s.at.0, s.at.1, MouseButton::Left, 1).await
        } else {
            self.page.mouse_drag(from, s.at).await
        }
    }

    /// Scroll by (dx, dy) where the pointer is, with native wheel input.
    pub async fn wheel(&self, dx: f64, dy: f64) -> Result<()> {
        let (x, y) = self.state().at;
        let id = self.page.inner.ensure_open().await?;
        let req = Request::new("vs_wheel")
            .arg(id)
            .arg(x.to_string())
            .arg(y.to_string())
            .arg(dx.to_string())
            .arg(dy.to_string())
            .flag("css")
            .flag_value("session", self.page.inner.session_id.clone())
            .flag_value("mode", self.page.inner.input_mode.as_str());
        self.page.inner.wire.call(&req).await?;
        // Let the page see the scroll before the next call reads it.
        let _: Value = self
            .page
            .evaluate("() => new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(() => done(0))))", Value::Null)
            .await
            .unwrap_or(Value::Null);
        tokio::time::sleep(Duration::ZERO).await;
        Ok(())
    }
}

impl Page {
    /// The page's keyboard.
    #[must_use]
    pub fn keyboard(&self) -> Keyboard {
        Keyboard::new(self.clone())
    }

    /// The page's mouse.
    #[must_use]
    pub fn mouse(&self) -> Mouse {
        Mouse::new(self.clone())
    }

    /// A trusted native click at (x, y) in CSS pixels.
    pub(crate) async fn click_at(&self, x: f64, y: f64, button: MouseButton, count: u32) -> Result<()> {
        let id = self.inner.ensure_open().await?;
        let token = self.inner.token.lock().map(|t| t.clone()).unwrap_or_default();
        let mut req = Request::new("vs_click_at")
            .arg(id)
            .arg(format!("{}", (x * 100.0).round() / 100.0))
            .arg(format!("{}", (y * 100.0).round() / 100.0))
            .flag("css")
            .flag_value("session", self.inner.session_id.clone())
            .flag_value("token", if token.is_empty() { "0".into() } else { token })
            .flag_value("mode", self.inner.input_mode.as_str());
        match button {
            MouseButton::Left => {}
            MouseButton::Right => req = req.flag_value("button", "right"),
            MouseButton::Middle => req = req.flag_value("button", "middle"),
        }
        if count > 1 {
            req = req.flag_value("count", count.min(3).to_string());
        }
        let resp = self.inner.wire.call(&req).await?;
        self.inner.set_token(&resp.token);
        Ok(())
    }
}
