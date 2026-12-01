//! `JsHandle`: a value that stays in the page, held by the test.

use serde::de::DeserializeOwned;
use serde::Serialize;
use serde_json::{json, Value};

use crate::error::{Error, Result};
use crate::page::Page;
use crate::serialize::{encode, js_string, HANDLE_KEY};

/// A page value held by the test (Playwright's `JSHandle`). Pass
/// [`JsHandle::as_arg`] to an `evaluate` to hand the value back in.
#[derive(Clone)]
pub struct JsHandle {
    page: Page,
    id: u64,
    preview: String,
}

impl std::fmt::Debug for JsHandle {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "JSHandle@{}", self.preview)
    }
}

/// What the engine answers when it adopts a value: its handle id, and
/// how the page showed it.
#[derive(serde::Deserialize)]
struct Adopted {
    id: u64,
    #[serde(default)]
    p: String,
}

impl JsHandle {
    /// The handle the expression's value (awaited) gets.
    pub(crate) async fn adopt(page: &Page, expr: &str) -> Result<Self> {
        let v = page.inner.engine_call(&format!("E.adoptValue({expr})"), None).await?;
        let a: Adopted = serde_json::from_value(v).map_err(|e| Error::usage(format!("evaluateHandle: {e}")))?;
        Ok(Self { page: page.clone(), id: a.id, preview: a.p })
    }

    fn call(&self, function: &str, arg: &Value) -> String {
        format!("({function})(E.h({}),E.des({}))", self.id, encode(arg))
    }

    /// Call `function(value, arg)` in the page and return its result.
    pub async fn evaluate<T: DeserializeOwned>(&self, function: &str, arg: impl Serialize) -> Result<T> {
        let arg = serde_json::to_value(arg).map_err(|e| Error::usage(format!("jsHandle.evaluate: {e}")))?;
        let v = self.page.inner.engine_call(&self.call(function, &arg), None).await?;
        serde_json::from_value(v).map_err(|e| Error::usage(format!("jsHandle.evaluate: the result does not fit the type asked for: {e}")))
    }

    /// Like `evaluate`, keeping the result in the page.
    pub async fn evaluate_handle(&self, function: &str, arg: impl Serialize) -> Result<JsHandle> {
        let arg = serde_json::to_value(arg).map_err(|e| Error::usage(format!("jsHandle.evaluateHandle: {e}")))?;
        Self::adopt(&self.page, &self.call(function, &arg)).await
    }

    /// The value, serialized back.
    pub async fn json_value<T: DeserializeOwned>(&self) -> Result<T> {
        let v = self.page.inner.engine_call(&format!("E.h({})", self.id), None).await?;
        serde_json::from_value(v).map_err(|e| Error::usage(format!("jsHandle.jsonValue: {e}")))
    }

    /// A handle to one property of the value.
    pub async fn get_property(&self, name: &str) -> Result<JsHandle> {
        Self::adopt(&self.page, &format!("(function(v){{return v==null?undefined:v[{}];}})(E.h({}))", js_string(name), self.id)).await
    }

    /// This value as an `evaluate` argument: the page gets the value itself.
    #[must_use]
    pub fn as_arg(&self) -> Value {
        json!({ HANDLE_KEY: self.id })
    }

    /// Let the page forget the value.
    pub async fn dispose(&self) -> Result<()> {
        let _ = self.page.inner.engine_call(&format!("E.drop({})", self.id), None).await;
        Ok(())
    }
}

impl Page {
    /// Like `evaluate`, but keeps the result in the page and returns a handle to it.
    pub async fn evaluate_handle(&self, expression: &str, arg: impl Serialize) -> Result<JsHandle> {
        let arg = serde_json::to_value(arg).map_err(|e| Error::usage(format!("page.evaluateHandle: {e}")))?;
        let body = format!("(function(){{var v=({expression});return typeof v==='function'?v(E.des({})):v;}})()", encode(&arg));
        JsHandle::adopt(self, &body).await
    }
}
