//! End-to-end tests for the web, with Playwright's locators, actions and
//! web-first assertions, on the web view the OS already ships: `WKWebView`
//! on macOS, `WebKitGTK` on Linux, `WebView2` on Windows. No browser download.
//!
//! testsurfer drives a local [vibesurfer](https://github.com/frane/vibesurfer)
//! daemon, fetched and started on first use. Locators resolve and wait in
//! the daemon, so a test here behaves as the same test in testsurfer for
//! Node, and both behave as Playwright's.
//!
//! ```no_run
//! use testsurfer::{expect, Browser, ByRole};
//!
//! #[tokio::test]
//! async fn sign_in() -> testsurfer::Result<()> {
//!     let browser = Browser::launch(Default::default()).await?;
//!     let page = browser.new_page().await?;
//!     page.goto("https://example.com/login").await?;
//!     page.get_by_label("Email").fill("ada@example.com").await?;
//!     page.get_by_role("button", ByRole::default().name("Sign in")).click().await?;
//!     expect(&page.get_by_role("heading", ByRole::default().name("Dashboard"))).to_be_visible().await?;
//!     browser.close().await
//! }
//! ```

mod api;
mod aria;
mod browser;
mod clock;
mod context;
mod cookies;
mod daemon;
mod download;
mod emulation;
mod engine;
mod events;
mod error;
mod expect;
mod frame;
mod handle;
mod har;
mod hooks;
mod input;
pub mod js;
mod locator;
mod locator_more;
mod net;
mod navigation;
mod page;
mod page_events;
mod query;
mod recording;
mod selector;
mod serialize;
mod snapshot;
mod storage;
mod tracing;
mod wire;

pub use api::{request, ApiContextOptions, ApiRequestContext, ApiResponse, RequestOptions};
pub use browser::{Browser, LaunchOptions, Timeouts};
pub use clock::{Clock, ClockTime};
pub use context::{BrowserContext, ContextOptions};
pub use cookies::{Cookie, CookieFilter, NewCookie};
pub use daemon::PINNED_VIBESURFER;
pub use download::Download;
pub use recording::{Disposable, RecordVideo, Screencast, ScreencastFrame, ScreencastOptions, Video};
pub use storage::{NameValue, OriginState, PersistentContext, StorageState, WebStorage};
pub use tracing::{TraceOptions, Tracing};
pub use snapshot::{match_snapshot, snapshot_path, ScreenshotOptions};
pub use emulation::{Geolocation, HttpCredentials, Media};
pub use error::{Error, ErrorKind, Result};
pub use frame::{Frame, FrameLocator};
pub use events::{BoxFuture, ConsoleMessage, Dialog, Event, PageError};
pub use handle::JsHandle;
pub use har::{HarNotFound, RecordHar};
pub use hooks::{FileChooser, WebSocket, WebSocketRoute, Worker, WsEvent, WsPayload};
pub use net::{Fulfill, Headers, Overrides, Request, Response, Route};
pub use input::{Keyboard, Mouse};
pub use expect::{expect, expect_page, expect_poll, LocatorAssertions, PageAssertions, Poll, TextOptions};
pub use locator::{BoundingBox, ClickOptions, InputFile, Locator, MouseButton, SelectOption};
pub use page::{InputMode, Page};
pub use query::{re, re_flags, ByRole, Filter, TextMatch, Tristate};
