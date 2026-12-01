//! Frames: `FrameLocator` for locators inside an iframe, and `Frame`
//! for the page's frame tree.

use serde::de::DeserializeOwned;
use serde::Serialize;
use serde_json::Value;

use crate::error::{Error, Result};
use crate::locator::Locator;
use crate::page::Page;
use crate::query::{ByRole, Chain, Query, Step, TextMatch};
use crate::serialize::{encode, js_string};

/// Locators inside the document of the iframe `frame` matches
/// (Playwright's `FrameLocator`).
#[derive(Clone, Debug)]
pub struct FrameLocator {
    frame: Locator,
}

impl FrameLocator {
    pub(crate) fn new(frame: Locator) -> Self {
        Self { frame }
    }

    /// The `<iframe>` locator itself.
    #[must_use]
    pub fn owner(&self) -> Locator {
        self.frame.clone()
    }

    fn inside(&self) -> Locator {
        self.frame.content_frame()
    }

    #[must_use]
    pub fn first(&self) -> Self {
        Self::new(self.frame.first())
    }

    #[must_use]
    pub fn last(&self) -> Self {
        Self::new(self.frame.last())
    }

    #[must_use]
    pub fn nth(&self, index: i64) -> Self {
        Self::new(self.frame.nth(index))
    }

    #[must_use]
    pub fn locator(&self, selector: &str) -> Locator {
        self.inside().locator(selector)
    }

    /// An iframe inside this one.
    #[must_use]
    pub fn frame_locator(&self, selector: &str) -> Self {
        Self::new(self.inside().locator(selector))
    }

    #[must_use]
    pub fn get_by_role(&self, role: &str, options: ByRole) -> Locator {
        self.inside().get_by_role(role, options)
    }

    #[must_use]
    pub fn get_by_text(&self, text: impl Into<TextMatch>) -> Locator {
        self.inside().get_by_text(text)
    }

    #[must_use]
    pub fn get_by_label(&self, text: impl Into<TextMatch>) -> Locator {
        self.inside().get_by_label(text)
    }

    #[must_use]
    pub fn get_by_placeholder(&self, text: impl Into<TextMatch>) -> Locator {
        self.inside().get_by_placeholder(text)
    }

    #[must_use]
    pub fn get_by_alt_text(&self, text: impl Into<TextMatch>) -> Locator {
        self.inside().get_by_alt_text(text)
    }

    #[must_use]
    pub fn get_by_title(&self, text: impl Into<TextMatch>) -> Locator {
        self.inside().get_by_title(text)
    }

    #[must_use]
    pub fn get_by_test_id(&self, id: impl Into<TextMatch>) -> Locator {
        self.inside().get_by_test_id(id)
    }
}

/// One frame of a page: the main frame or an iframe.
#[derive(Clone)]
pub struct Frame {
    page: Page,
    /// The iframe element's handle; `None` for the main frame.
    element: Option<u64>,
    parent: Option<u64>,
    name: String,
    url: String,
    cross_origin: bool,
}

impl std::fmt::Debug for Frame {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "Frame({})", self.url)
    }
}

impl Frame {
    #[must_use]
    pub fn url(&self) -> &str {
        &self.url
    }

    #[must_use]
    pub fn name(&self) -> &str {
        &self.name
    }

    #[must_use]
    pub fn is_main(&self) -> bool {
        self.element.is_none()
    }

    /// Locators in this frame.
    #[must_use]
    pub fn locator(&self, selector: &str) -> Locator {
        match self.element {
            None => self.page.locator(selector),
            Some(id) => Locator::new(self.page.clone(), Chain(vec![Step::of(Query::Handle(id)), Step::of(Query::Frame)])).locator(selector),
        }
    }

    /// Run `expression` (or a function source called with `arg`) in this frame.
    pub async fn evaluate<T: DeserializeOwned>(&self, expression: &str, arg: impl Serialize) -> Result<T> {
        let Some(id) = self.element else {
            return self.page.evaluate(expression, arg).await;
        };
        let arg = serde_json::to_value(arg).map_err(|e| Error::usage(format!("frame.evaluate: {e}")))?;
        let v = if self.cross_origin {
            let body = format!("(function(){{var v=({expression});return typeof v==='function'?v(E.des({})):v;}})()", encode(&arg));
            self.page.inner.engine_call(&body, Some(&self.url)).await?
        } else {
            let body = format!(
                "(function(){{var w=E.h({id}).contentWindow;var v=w.eval({});return typeof v==='function'?v(E.des({})):v;}})()",
                js_string(&format!("({expression})")),
                encode(&arg)
            );
            self.page.inner.engine_call(&body, None).await?
        };
        serde_json::from_value(v).map_err(|e| Error::usage(format!("frame.evaluate: the result does not fit the type asked for: {e}")))
    }

    /// The frame this one sits in, from a frame listing.
    #[must_use]
    pub fn parent_of<'a>(&self, frames: &'a [Frame]) -> Option<&'a Frame> {
        match self.element {
            None => None,
            Some(_) => match self.parent {
                None => frames.iter().find(|f| f.is_main()),
                Some(p) => frames.iter().find(|f| f.element == Some(p)),
            },
        }
    }
}

impl Page {
    /// Locators inside the iframe `selector` matches.
    #[must_use]
    pub fn frame_locator(&self, selector: &str) -> FrameLocator {
        FrameLocator::new(self.locator(selector))
    }

    /// The main frame and every iframe, depth first.
    pub async fn frames(&self) -> Result<Vec<Frame>> {
        let href = self.url();
        let mut out = vec![Frame { page: self.clone(), element: None, parent: None, name: String::new(), url: href, cross_origin: false }];
        let rows = self.inner.engine_call("E.frames()", None).await?;
        for row in rows.as_array().into_iter().flatten() {
            let Some(id) = row.get(0).and_then(Value::as_u64) else { continue };
            out.push(Frame {
                page: self.clone(),
                element: Some(id),
                parent: row.get(1).and_then(Value::as_u64),
                name: row.get(2).and_then(Value::as_str).unwrap_or_default().to_string(),
                url: row.get(3).and_then(Value::as_str).unwrap_or_default().to_string(),
                cross_origin: row.get(4).and_then(Value::as_u64) == Some(1),
            });
        }
        Ok(out)
    }

    /// The main frame.
    #[must_use]
    pub fn main_frame(&self) -> Frame {
        Frame { page: self.clone(), element: None, parent: None, name: String::new(), url: self.url(), cross_origin: false }
    }

    /// Wait until the page has loaded. `goto` already waits; this is for
    /// a page that navigated by itself.
    pub async fn wait_for_load_state(&self) -> Result<()> {
        self.wait_for_function("document.readyState === 'complete'", self.inner.timeouts().navigation).await
    }
}

impl Locator {
    /// Locators inside the iframe this locator matches.
    #[must_use]
    pub fn frame_locator(&self, selector: &str) -> FrameLocator {
        FrameLocator::new(self.locator(selector))
    }
}
