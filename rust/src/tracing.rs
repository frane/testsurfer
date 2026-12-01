//! Playwright traces, recorded by the daemon (`vs_trace`): the context's
//! actions, screenshots after them, and its network.

use std::path::Path;

use vs_protocol::Request;

use crate::context::BrowserContext;
use crate::error::Result;

/// Options for [`Tracing::start`].
#[derive(Debug, Clone, Default)]
pub struct TraceOptions {
    /// A screenshot after each action.
    pub screenshots: bool,
    /// The DOM before and after each action, for the viewer to replay.
    pub snapshots: bool,
    pub title: Option<String>,
}

/// A context's tracing (Playwright's `context.tracing`).
pub struct Tracing {
    ctx: BrowserContext,
}

impl Tracing {
    async fn call(&self, req: Request) -> Result<()> {
        let c = &self.ctx.inner;
        c.browser.inner.wire.call(&req.flag_value("session", c.session_id.clone())).await.map(|_| ())
    }

    pub async fn start(&self, options: TraceOptions) -> Result<()> {
        let mut req = Request::new("vs_trace").arg("start");
        if options.screenshots {
            req = req.flag("screenshots");
        }
        if options.snapshots {
            req = req.flag("snapshots");
        }
        if let Some(t) = options.title {
            req = req.flag_value("title", t);
        }
        self.call(req).await
    }

    /// Write the trace zip (open it with `npx playwright show-trace`) and stop.
    pub async fn stop(&self, path: impl AsRef<Path>) -> Result<()> {
        self.call(Request::new("vs_trace").arg("stop").arg(path.as_ref().to_string_lossy().into_owned())).await
    }

    /// Write the trace so far to `path` and go on with a new chunk.
    pub async fn stop_chunk(&self, path: impl AsRef<Path>) -> Result<()> {
        self.call(Request::new("vs_trace").arg("chunk").arg(path.as_ref().to_string_lossy().into_owned())).await
    }

    /// Nest the calls until `group_end` under `name`.
    pub async fn group(&self, name: &str) -> Result<()> {
        self.call(Request::new("vs_trace").arg("group").arg(name)).await
    }

    pub async fn group_end(&self) -> Result<()> {
        self.call(Request::new("vs_trace").arg("group-end")).await
    }
}

impl BrowserContext {
    /// Trace the context's actions, screenshots and network.
    #[must_use]
    pub fn tracing(&self) -> Tracing {
        Tracing { ctx: self.clone() }
    }
}
