//! Events, routes and bindings on a page. The events come from the
//! context's stream (see `events`); a page in a context opened without
//! interception has none, and these calls say so.

use std::future::Future;
use std::sync::Arc;
use std::time::Duration;

use serde_json::Value;

use crate::error::{Error, Result};
use crate::events::{self, BoxFuture, ConsoleMessage, Dialog, Event, PageError};
use crate::net::{Request, Response, Route, UrlMatcher};
use crate::page::Page;
use crate::query::TextMatch;

impl Page {
    fn need_events(&self, what: &str) -> Result<()> {
        if self.inner.context.inner.events {
            Ok(())
        } else {
            Err(Error::usage(format!("{what} needs an intercepting context (ContextOptions::default())")))
        }
    }

    fn event_timeout(&self) -> Duration {
        self.inner.timeouts().action
    }

    /// Run `f` for every event this page reports. Returns an id for `remove_listener`.
    pub fn on(&self, f: impl Fn(&Event) + Send + Sync + 'static) -> u64 {
        events::add_listener(&self.inner.events, Arc::new(f))
    }

    pub fn remove_listener(&self, id: u64) {
        events::remove_listener(&self.inner.events, id);
    }

    /// Answer every dialog with `handler` (accept or dismiss it there).
    /// A dialog with no handler is dismissed, as in Playwright.
    pub fn on_dialog<F, Fut>(&self, handler: F)
    where
        F: Fn(Dialog) -> Fut + Send + Sync + 'static,
        Fut: Future<Output = Result<()>> + Send + 'static,
    {
        events::add_dialog_handler(&self.inner.events, Arc::new(move |d| Box::pin(handler(d)) as BoxFuture<Result<()>>), false);
    }

    /// Answer the next dialog with `handler`.
    pub fn once_dialog<F, Fut>(&self, handler: F)
    where
        F: Fn(Dialog) -> Fut + Send + Sync + 'static,
        Fut: Future<Output = Result<()>> + Send + 'static,
    {
        events::add_dialog_handler(&self.inner.events, Arc::new(move |d| Box::pin(handler(d)) as BoxFuture<Result<()>>), true);
    }

    /// Make `name(...args)` in the page call `f` here and resolve with its
    /// result, as Playwright's `exposeFunction`. Survives navigations.
    pub async fn expose_function<F, Fut>(&self, name: &str, f: F) -> Result<()>
    where
        F: Fn(Vec<Value>) -> Fut + Send + Sync + 'static,
        Fut: Future<Output = Result<Value>> + Send + 'static,
    {
        self.need_events("page.exposeFunction")?;
        events::add_binding(&self.inner.events, name, Arc::new(move |args| Box::pin(f(args)) as BoxFuture<Result<Value>>))?;
        let script = events::binding_script(name);
        self.add_init_script(&script).await?;
        if self.inner.page_id().await.is_some() {
            let _: Value = self.evaluate(&format!("({script}, 0)"), Value::Null).await.unwrap_or(Value::Null);
        }
        Ok(())
    }

    /// Answer every request of this page whose URL matches with `handler`
    /// (a `**` glob, an exact URL, or a pattern). Later routes go first.
    pub async fn route<F, Fut>(&self, url: impl Into<TextMatch>, handler: F) -> Result<()>
    where
        F: Fn(Route) -> Fut + Send + Sync + 'static,
        Fut: Future<Output = Result<()>> + Send + 'static,
    {
        self.route_times(url, None, handler).await
    }

    /// `route`, for the first `times` matching requests only.
    pub async fn route_times<F, Fut>(&self, url: impl Into<TextMatch>, times: Option<u32>, handler: F) -> Result<()>
    where
        F: Fn(Route) -> Fut + Send + Sync + 'static,
        Fut: Future<Output = Result<()>> + Send + 'static,
    {
        self.need_events("page.route")?;
        let matcher = UrlMatcher::new(&url.into(), |s| self.resolve_url(s))?;
        events::add_route(&self.inner.events, matcher, Arc::new(move |r| Box::pin(handler(r))), times);
        let ctx = &self.inner.context.inner;
        ctx.hub.sync_routing(&ctx.browser.inner.wire, &ctx.session_id).await
    }

    /// Remove every route of this page.
    pub async fn unroute_all(&self) -> Result<()> {
        events::clear_routes(&self.inner.events);
        let ctx = &self.inner.context.inner;
        ctx.hub.sync_routing(&ctx.browser.inner.wire, &ctx.session_id).await
    }

    /// The next event `test` accepts. Call before the action that causes it.
    pub fn wait_for_event(
        &self,
        test: impl Fn(&Event) -> bool + Send + 'static,
        timeout: Option<Duration>,
    ) -> impl Future<Output = Result<Event>> + Send + 'static {
        let rx = events::waiter(&self.inner.events, test);
        let timeout = timeout.unwrap_or_else(|| self.event_timeout());
        events::wait(rx, timeout, "page.waitForEvent")
    }

    /// The next popup this page opens. Call before the action that opens it.
    pub fn wait_for_popup(&self) -> impl Future<Output = Result<Page>> + Send + 'static {
        let wait = self.wait_for_event(|e| matches!(e, Event::Popup(_)), None);
        async move {
            match wait.await? {
                Event::Popup(p) => Ok(p),
                _ => Err(Error::usage("unexpected event")),
            }
        }
    }

    /// Resolves when the page closes.
    pub fn wait_for_close(&self) -> impl Future<Output = Result<()>> + Send + 'static {
        let wait = self.wait_for_event(|e| matches!(e, Event::Close), None);
        async move { wait.await.map(|_| ()) }
    }

    /// The next console message.
    pub fn wait_for_console_message(&self) -> impl Future<Output = Result<ConsoleMessage>> + Send + 'static {
        let wait = self.wait_for_event(|e| matches!(e, Event::Console(_)), None);
        async move {
            match wait.await? {
                Event::Console(m) => Ok(m),
                _ => Err(Error::usage("unexpected event")),
            }
        }
    }

    /// The next request whose URL matches. Call before the action that makes it.
    pub fn wait_for_request(&self, url: impl Into<TextMatch>) -> impl Future<Output = Result<Request>> + Send + 'static {
        let matcher = UrlMatcher::new(&url.into(), |s| self.resolve_url(s));
        let wait = matcher.map(|m| self.wait_for_event(move |e| matches!(e, Event::Request(r) if m.matches(r.url())), None));
        async move {
            match wait?.await? {
                Event::Request(r) => Ok(r),
                _ => Err(Error::usage("unexpected event")),
            }
        }
    }

    /// The next response whose URL matches. Call before the action that causes it.
    pub fn wait_for_response(&self, url: impl Into<TextMatch>) -> impl Future<Output = Result<Response>> + Send + 'static {
        let matcher = UrlMatcher::new(&url.into(), |s| self.resolve_url(s));
        let wait = matcher.map(|m| self.wait_for_event(move |e| matches!(e, Event::Response(r) if m.matches(r.url())), None));
        async move {
            match wait?.await? {
                Event::Response(r) => Ok(r),
                _ => Err(Error::usage("unexpected event")),
            }
        }
    }

    /// Up to 200 recent console messages.
    #[must_use]
    pub fn console_messages(&self) -> Vec<ConsoleMessage> {
        self.inner.events.lock().map(|s| s.console.clone()).unwrap_or_default()
    }

    /// Up to 200 recent uncaught errors.
    #[must_use]
    pub fn page_errors(&self) -> Vec<PageError> {
        self.inner.events.lock().map(|s| s.errors.clone()).unwrap_or_default()
    }

    /// Up to 100 recent requests.
    #[must_use]
    pub fn requests(&self) -> Vec<Request> {
        self.inner.events.lock().map(|s| s.requests.clone()).unwrap_or_default()
    }
}
