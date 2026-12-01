//! The one error type every call returns.

use std::fmt;

/// What went wrong. The message reads like Playwright's for the same
/// failure, so a test failure looks the same in Rust and in Node.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Error {
    pub kind: ErrorKind,
    pub message: String,
}

/// The kind of an [`Error`], for tests that expect a particular failure.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[non_exhaustive]
pub enum ErrorKind {
    /// An action or wait ran out of time.
    Timeout,
    /// A one-element operation matched more than one element.
    StrictMode,
    /// A web-first assertion did not hold before its timeout.
    Assertion,
    /// Code in the page threw.
    Page,
    /// The page navigated away while the call ran.
    ContextDestroyed,
    /// vibesurfer answered with an error envelope (`code` is its error code).
    Daemon,
    /// The daemon could not be found, started or reached.
    Connection,
    /// The call was used wrongly (bad arguments, a closed page).
    Usage,
}

pub type Result<T, E = Error> = std::result::Result<T, E>;

impl Error {
    pub(crate) fn new(kind: ErrorKind, message: impl Into<String>) -> Self {
        Self { kind, message: message.into() }
    }

    pub(crate) fn timeout(message: impl Into<String>) -> Self {
        Self::new(ErrorKind::Timeout, message)
    }

    pub(crate) fn usage(message: impl Into<String>) -> Self {
        Self::new(ErrorKind::Usage, message)
    }

    pub(crate) fn connection(message: impl Into<String>) -> Self {
        Self::new(ErrorKind::Connection, message)
    }

    /// An error envelope from the daemon: `! CODE args...`.
    pub(crate) fn daemon(code: &str, args: &[String]) -> Self {
        let message = if args.is_empty() { format!("vibesurfer error: {code}") } else { format!("vibesurfer error: {code} {}", args.join(" ")) };
        Self::new(ErrorKind::Daemon, message)
    }

    /// The daemon's error code, for a [`ErrorKind::Daemon`] error.
    #[must_use]
    pub fn daemon_code(&self) -> Option<&str> {
        if self.kind != ErrorKind::Daemon {
            return None;
        }
        self.message.strip_prefix("vibesurfer error: ")?.split(' ').next()
    }
}

impl fmt::Display for Error {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(&self.message)
    }
}

impl std::error::Error for Error {}

impl From<std::io::Error> for Error {
    fn from(e: std::io::Error) -> Self {
        Self::connection(format!("vibesurfer daemon: {e}"))
    }
}

impl From<serde_json::Error> for Error {
    fn from(e: serde_json::Error) -> Self {
        Self::new(ErrorKind::Daemon, format!("vibesurfer sent a reply testsurfer cannot read: {e}"))
    }
}
