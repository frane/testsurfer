//! The line protocol to the vibesurfer daemon.
//!
//! A request is one line; a response is optional `? warning` lines, an
//! envelope (`@<token>` or `! CODE args`), body lines, and a blank line.
//! A connection carries one request at a time, so calls take a
//! connection from a pool: a call the daemon blocks on (a locator wait)
//! never holds up the others, and calls a test awaits one after another
//! still run in order.

use std::path::PathBuf;
use std::sync::Arc;
use std::time::Duration;

use tokio::io::{AsyncBufReadExt, AsyncWriteExt, BufReader};
use tokio::sync::Mutex;
use vs_protocol::{Envelope, Request};

use crate::error::{Error, Result};

/// How long a request may go unanswered: above the daemon's own 60 s
/// cap on any wait, so a timeout here means the daemon is stuck.
const REQUEST_TIMEOUT: Duration = Duration::from_secs(70);

/// One answer from the daemon.
#[derive(Debug, Clone, Default)]
pub(crate) struct Response {
    /// The state token of the `@` envelope.
    pub token: String,
    pub warnings: Vec<String>,
    pub body: Vec<String>,
}

impl Response {
    /// The JSON of a `result=` line (`vs_engine`, `vs_locate`, `vs_inspect` eval).
    pub(crate) fn result_line(&self) -> Option<&str> {
        self.body.iter().find_map(|l| l.strip_prefix("result="))
    }

    /// The lines after the `result=` line.
    pub(crate) fn after_result(&self) -> &[String] {
        match self.body.iter().position(|l| l.starts_with("result=")) {
            Some(i) => &self.body[i + 1..],
            None => &[],
        }
    }
}

#[cfg(unix)]
type Stream = tokio::net::UnixStream;
#[cfg(windows)]
type Stream = tokio::net::windows::named_pipe::NamedPipeClient;

struct Conn {
    reader: BufReader<tokio::io::ReadHalf<Stream>>,
    writer: tokio::io::WriteHalf<Stream>,
}

impl Conn {
    async fn open(address: &str) -> Result<Self> {
        #[cfg(unix)]
        let stream = tokio::net::UnixStream::connect(address).await?;
        #[cfg(windows)]
        let stream = tokio::net::windows::named_pipe::ClientOptions::new().open(address)?;
        let (r, w) = tokio::io::split(stream);
        Ok(Self { reader: BufReader::new(r), writer: w })
    }

    async fn round_trip(&mut self, line: &str) -> Result<Response> {
        self.writer.write_all(line.as_bytes()).await?;
        self.writer.flush().await?;
        let mut resp = Response::default();
        let mut envelope: Option<Envelope> = None;
        let mut raw_error: Option<(String, Vec<String>)> = None;
        let mut buf = String::new();
        loop {
            buf.clear();
            if self.reader.read_line(&mut buf).await? == 0 {
                return Err(Error::connection("vibesurfer daemon closed the connection"));
            }
            let line = buf.trim_end_matches(['\n', '\r']);
            if envelope.is_none() && raw_error.is_none() {
                if line.is_empty() {
                    continue;
                }
                if let Some(w) = line.strip_prefix('?') {
                    resp.warnings.push(w.trim().to_string());
                    continue;
                }
                match Envelope::parse(line) {
                    Ok(e) => envelope = Some(e),
                    // An error code this client does not know yet: keep it as text.
                    Err(_) if line.starts_with('!') => {
                        let mut parts = line[1..].split_whitespace().map(str::to_string);
                        let code = parts.next().unwrap_or_default();
                        raw_error = Some((code, parts.collect()));
                    }
                    Err(e) => return Err(Error::connection(format!("vibesurfer sent {line:?}: {e}"))),
                }
                continue;
            }
            if line.is_empty() {
                break;
            }
            resp.body.push(line.to_string());
        }
        match (envelope, raw_error) {
            (Some(Envelope::Success(token)), _) => {
                resp.token = token.to_string();
                Ok(resp)
            }
            (Some(Envelope::Error { code, args }), _) => Err(Error::daemon(&code.to_string(), &args)),
            (None, Some((code, args))) => Err(Error::daemon(&code, &args)),
            (None, None) => Err(Error::connection("vibesurfer sent no envelope")),
        }
    }
}

/// A pool of connections to one daemon.
#[derive(Clone)]
pub(crate) struct Wire {
    inner: Arc<Inner>,
}

struct Inner {
    address: String,
    idle: Mutex<Vec<Conn>>,
}

impl Wire {
    pub(crate) fn new(address: String) -> Self {
        Self { inner: Arc::new(Inner { address, idle: Mutex::new(Vec::new()) }) }
    }

    /// Send `req` and wait for its answer. An error envelope becomes an
    /// [`ErrorKind::Daemon`](crate::ErrorKind::Daemon) error.
    pub(crate) async fn call(&self, req: &Request) -> Result<Response> {
        let line = req.encode();
        let conn = self.inner.idle.lock().await.pop();
        let mut conn = match conn {
            Some(c) => c,
            None => Conn::open(&self.inner.address).await?,
        };
        match tokio::time::timeout(REQUEST_TIMEOUT, conn.round_trip(&line)).await {
            Ok(Ok(resp)) => {
                self.inner.idle.lock().await.push(conn);
                Ok(resp)
            }
            // An error envelope leaves the connection usable.
            Ok(Err(e)) if e.kind == crate::ErrorKind::Daemon => {
                self.inner.idle.lock().await.push(conn);
                Err(e)
            }
            // Anything else may leave half a response on it: drop it.
            Ok(Err(e)) => Err(e),
            Err(_) => Err(Error::connection(format!(
                "vibesurfer daemon did not answer {} within {}s",
                req.primitive,
                REQUEST_TIMEOUT.as_secs()
            ))),
        }
    }

    /// Whether a connection can be opened at all.
    pub(crate) async fn reachable(address: &str) -> bool {
        Conn::open(address).await.is_ok()
    }
}

/// The daemon's socket path on Unix: `$HOME/.vibesurfer/daemon.sock`.
#[cfg(unix)]
pub(crate) fn default_address() -> Option<String> {
    let home = std::env::var_os("HOME").map(PathBuf::from)?;
    Some(home.join(".vibesurfer").join("daemon.sock").to_string_lossy().into_owned())
}

/// On Windows the pipe name is a hash of the socket path; only `vs socket` knows it.
#[cfg(windows)]
pub(crate) fn default_address() -> Option<String> {
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn result_lines_split_from_what_follows() {
        let r = Response { token: "t".into(), warnings: vec![], body: vec!["result={\"k\":\"ok\"}".into(), "+3@1 btn \"Go\"".into()] };
        assert_eq!(r.result_line(), Some("{\"k\":\"ok\"}"));
        assert_eq!(r.after_result(), ["+3@1 btn \"Go\"".to_string()]);
    }
}
