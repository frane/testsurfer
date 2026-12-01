//! The lab's fixture server (lab/server.mjs), in Rust so the test
//! binary owns it: static files from lab/fixtures, the dynamic routes the
//! network cases need, and a WebSocket echo. It listens on 127.0.0.1;
//! `localhost` on the same port is a second origin of it.

use std::fmt::Write as _;
use std::io::{BufRead, BufReader, Read, Write};
use std::net::{TcpListener, TcpStream};
use std::path::{Path, PathBuf};
use std::sync::OnceLock;
use std::thread;
use std::time::Duration;

use base64::Engine as _;
use sha1::{Digest, Sha1};

/// The server's origin, e.g. `http://127.0.0.1:53211`, started once per test binary.
pub fn origin() -> &'static str {
    static ORIGIN: OnceLock<String> = OnceLock::new();
    ORIGIN.get_or_init(|| {
        let listener = TcpListener::bind("127.0.0.1:0").expect("bind the fixture server");
        let port = listener.local_addr().expect("its address").port();
        thread::spawn(move || {
            for stream in listener.incoming().flatten() {
                thread::spawn(move || {
                    let _ = serve(stream);
                });
            }
        });
        format!("http://127.0.0.1:{port}")
    })
}

fn root() -> PathBuf {
    Path::new(env!("CARGO_MANIFEST_DIR")).join("..").join("lab").join("fixtures")
}

struct Req {
    method: String,
    path: String,
    headers: Vec<(String, String)>,
}

impl Req {
    fn header(&self, name: &str) -> Option<&str> {
        self.headers.iter().find(|(k, _)| k.eq_ignore_ascii_case(name)).map(|(_, v)| v.as_str())
    }
}

fn read_request(reader: &mut BufReader<TcpStream>) -> std::io::Result<Option<Req>> {
    let mut line = String::new();
    if reader.read_line(&mut line)? == 0 {
        return Ok(None);
    }
    let mut parts = line.split_whitespace();
    let method = parts.next().unwrap_or_default().to_string();
    let path = parts.next().unwrap_or("/").to_string();
    let mut headers = Vec::new();
    let mut length = 0usize;
    loop {
        let mut h = String::new();
        if reader.read_line(&mut h)? == 0 || h.trim().is_empty() {
            break;
        }
        if let Some((k, v)) = h.trim_end().split_once(':') {
            if k.eq_ignore_ascii_case("content-length") {
                length = v.trim().parse().unwrap_or(0);
            }
            headers.push((k.trim().to_ascii_lowercase(), v.trim().to_string()));
        }
    }
    let mut body = vec![0u8; length];
    reader.read_exact(&mut body)?;
    Ok(Some(Req { method, path, headers }))
}

fn respond(stream: &mut TcpStream, status: &str, headers: &[(&str, String)], body: &[u8]) -> std::io::Result<()> {
    let mut head = format!("HTTP/1.1 {status}\r\nContent-Length: {}\r\nConnection: close\r\n", body.len());
    for (k, v) in headers {
        let _ = write!(head, "{k}: {v}\r\n");
    }
    head.push_str("\r\n");
    stream.write_all(head.as_bytes())?;
    stream.write_all(body)?;
    stream.flush()
}

fn json(stream: &mut TcpStream, v: &serde_json::Value) -> std::io::Result<()> {
    respond(
        stream,
        "200 OK",
        &[("content-type", "application/json".into()), ("access-control-allow-origin", "*".into())],
        v.to_string().as_bytes(),
    )
}

fn content_type(path: &Path) -> &'static str {
    match path.extension().and_then(|e| e.to_str()).unwrap_or("") {
        "html" => "text/html; charset=utf-8",
        "js" => "text/javascript",
        "css" => "text/css",
        "json" => "application/json",
        "png" => "image/png",
        "svg" => "image/svg+xml",
        "txt" => "text/plain",
        _ => "application/octet-stream",
    }
}

fn serve(stream: TcpStream) -> std::io::Result<()> {
    let mut reader = BufReader::new(stream.try_clone()?);
    let mut stream = stream;
    let Some(req) = read_request(&mut reader)? else {
        return Ok(());
    };
    if req.header("upgrade").is_some_and(|u| u.eq_ignore_ascii_case("websocket")) {
        return websocket(stream, reader, &req);
    }
    let path = req.path.split(['?', '#']).next().unwrap_or("/").to_string();
    match path.as_str() {
        "/api/items" => return json(&mut stream, &serde_json::json!({ "items": ["alpha", "bravo", "charlie"] })),
        "/api/echo-headers" => {
            let map: serde_json::Map<String, serde_json::Value> = req.headers.iter().map(|(k, v)| (k.clone(), v.clone().into())).collect();
            return json(&mut stream, &serde_json::Value::Object(map));
        }
        "/api/slow" => {
            thread::sleep(Duration::from_millis(800));
            return json(&mut stream, &serde_json::json!({ "slow": true }));
        }
        "/redirect" => return respond(&mut stream, "302 Found", &[("location", "/redirect-2".into())], b""),
        "/redirect-2" => return respond(&mut stream, "301 Moved Permanently", &[("location", "/network/landed.html".into())], b""),
        "/set-cookie" => {
            return respond(&mut stream, "200 OK", &[("set-cookie", "lab=1; Path=/".into()), ("content-type", "text/plain".into())], b"ok");
        }
        "/cookies" => return json(&mut stream, &serde_json::json!({ "cookie": req.header("cookie").unwrap_or("") })),
        "/download-file" => {
            return respond(
                &mut stream,
                "200 OK",
                &[("content-type", "text/plain".into()), ("content-disposition", "attachment; filename=\"report.txt\"".into())],
                b"lab report",
            );
        }
        "/basic-auth" => {
            let want = format!("Basic {}", base64::engine::general_purpose::STANDARD.encode("lab:secret"));
            if req.header("authorization") != Some(want.as_str()) {
                return respond(
                    &mut stream,
                    "401 Unauthorized",
                    &[("www-authenticate", "Basic realm=\"lab\"".into()), ("content-type", "text/plain".into())],
                    b"no",
                );
            }
            return respond(&mut stream, "200 OK", &[("content-type", "text/html".into())], b"<!doctype html><title>auth</title><p id=\"who\">signed in</p>");
        }
        _ => {}
    }
    let _ = req.method;
    let rel = path.trim_start_matches('/');
    if rel.split('/').any(|p| p == "..") {
        return respond(&mut stream, "403 Forbidden", &[], b"");
    }
    let mut file = root().join(rel);
    if file.is_dir() {
        file = file.join("index.html");
    }
    match std::fs::read(&file) {
        Ok(body) => respond(&mut stream, "200 OK", &[("content-type", content_type(&file).into())], &body),
        Err(_) => respond(&mut stream, "404 Not Found", &[("content-type", "text/plain".into())], b"not found"),
    }
}

/// A minimal WebSocket echo server (RFC 6455): text frames come back as `echo:<text>`.
fn websocket(mut stream: TcpStream, mut reader: BufReader<TcpStream>, req: &Req) -> std::io::Result<()> {
    let key = req.header("sec-websocket-key").unwrap_or_default();
    let mut sha = Sha1::new();
    sha.update(format!("{key}258EAFA5-E914-47DA-95CA-C5AB0DC85B11").as_bytes());
    let accept = base64::engine::general_purpose::STANDARD.encode(sha.finalize());
    stream.write_all(format!("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n").as_bytes())?;
    let send = |stream: &mut TcpStream, op: u8, data: &[u8]| -> std::io::Result<()> {
        let mut frame = vec![0x80 | op];
        if data.len() < 126 {
            frame.push(u8::try_from(data.len()).unwrap_or(0));
        } else {
            frame.push(126);
            frame.extend_from_slice(&u16::try_from(data.len()).unwrap_or(u16::MAX).to_be_bytes());
        }
        frame.extend_from_slice(data);
        stream.write_all(&frame)
    };
    loop {
        let mut head = [0u8; 2];
        reader.read_exact(&mut head)?;
        let op = head[0] & 15;
        let mut len = usize::from(head[1] & 127);
        if len == 126 {
            let mut ext = [0u8; 2];
            reader.read_exact(&mut ext)?;
            len = usize::from(u16::from_be_bytes(ext));
        }
        let mut mask = [0u8; 4];
        reader.read_exact(&mut mask)?;
        let mut data = vec![0u8; len];
        reader.read_exact(&mut data)?;
        for (i, b) in data.iter_mut().enumerate() {
            *b ^= mask[i % 4];
        }
        match op {
            8 => {
                send(&mut stream, 8, &data[..data.len().min(2)])?;
                return Ok(());
            }
            1 => send(&mut stream, 1, format!("echo:{}", String::from_utf8_lossy(&data)).as_bytes())?,
            _ => {}
        }
    }
}
