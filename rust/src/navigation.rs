//! History moves and URL waits for a page.

use std::time::Duration;

use serde_json::Value;

use crate::error::{Error, Result};
use crate::page::Page;
use crate::query::TextMatch;

/// How long `go_back` / `go_forward` wait for the URL to change before
/// taking the move for a no-op (nothing in history).
const HISTORY_SETTLE: Duration = Duration::from_secs(2);
const URL_POLL: Duration = Duration::from_millis(50);

/// A Playwright URL glob as a JavaScript regular expression source:
/// `**` any characters, `*` any but `/`, `{a,b}` alternatives.
pub(crate) fn glob_to_regex(glob: &str) -> String {
    let mut out = String::from("^");
    let chars: Vec<char> = glob.chars().collect();
    let mut in_group = false;
    let mut i = 0;
    while i < chars.len() {
        let c = chars[i];
        match c {
            '\\' if i + 1 < chars.len() => {
                // A backslash makes the next character literal.
                i += 1;
                let next = chars[i];
                if "\\^$.|?+()[]{}*".contains(next) {
                    out.push('\\');
                }
                out.push(next);
            }
            '*' if chars.get(i + 1) == Some(&'*') => {
                out.push_str(".*");
                i += 1;
                // `**/` also matches nothing, so `**/api` matches `/api`.
                if chars.get(i + 1) == Some(&'/') {
                    out.push_str("/?");
                    i += 1;
                }
            }
            '*' => out.push_str("[^/]*"),
            '{' => {
                in_group = true;
                out.push('(');
            }
            '}' if in_group => {
                in_group = false;
                out.push(')');
            }
            ',' if in_group => out.push('|'),
            c if "\\^$.|?+()[]".contains(c) => {
                out.push('\\');
                out.push(c);
            }
            c => out.push(c),
        }
        i += 1;
    }
    out.push('$');
    out
}

/// A URL matcher as a JavaScript test of `u`: an exact URL, a glob
/// (resolved against the base URL when relative), or a pattern.
pub(crate) fn url_test_js(page: &Page, matcher: &TextMatch) -> String {
    match matcher {
        TextMatch::Regex { source, flags } => format!("new RegExp({}, {}).test(u)", json_str(source), json_str(flags)),
        TextMatch::Text(s) => {
            let pattern = if s.starts_with('*') || s.contains("://") { s.clone() } else { page.resolve_url(s) };
            if pattern.contains(['*', '{']) {
                format!("new RegExp({}).test(u)", json_str(&glob_to_regex(&pattern)))
            } else {
                format!("u === {}", json_str(&pattern))
            }
        }
    }
}

fn json_str(s: &str) -> String {
    serde_json::to_string(s).unwrap_or_default()
}

impl Page {
    /// Wait until the URL matches (an exact URL, a `**` glob, or a pattern).
    pub async fn wait_for_url(&self, url: impl Into<TextMatch>) -> Result<()> {
        let matcher = url.into();
        let budget = self.inner.timeouts().navigation;
        let deadline = tokio::time::Instant::now() + budget;
        let script = format!("(function(){{var u=location.href;return [u, {}];}})()", url_test_js(self, &matcher));
        let mut now = String::new();
        loop {
            if let Ok((u, hit)) = self.evaluate::<(String, bool)>(&script, Value::Null).await {
                if hit {
                    return Ok(());
                }
                now = u;
            }
            if tokio::time::Instant::now() >= deadline {
                return Err(Error::timeout(format!("page.waitForURL: Timeout {}ms exceeded; URL is {now}", budget.as_millis())));
            }
            tokio::time::sleep(URL_POLL).await;
        }
    }

    /// History back; returns once the URL changed (or at once when there is no history).
    pub async fn go_back(&self) -> Result<()> {
        self.history_move(-1).await
    }

    pub async fn go_forward(&self) -> Result<()> {
        self.history_move(1).await
    }

    async fn history_move(&self, delta: i32) -> Result<()> {
        let before: String = self.evaluate("location.href", Value::Null).await?;
        let _: Value = self.evaluate(&format!("(history.go({delta}), 'ok')"), Value::Null).await?;
        let deadline = tokio::time::Instant::now() + HISTORY_SETTLE;
        while tokio::time::Instant::now() < deadline {
            tokio::time::sleep(URL_POLL).await;
            match self.evaluate::<String>("location.href", Value::Null).await {
                Ok(now) if now != before => break,
                _ => {}
            }
        }
        Ok(())
    }

    /// Load the current URL again.
    pub async fn reload(&self) -> Result<()> {
        let here: String = self.evaluate("location.href", Value::Null).await?;
        self.goto(&here).await.map(|_| ())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn globs_become_patterns() {
        assert_eq!(glob_to_regex("**/nav-b.html"), "^.*/?nav-b\\.html$");
        assert_eq!(glob_to_regex("http://h/*.{png,jpg}"), "^http://h/[^/]*\\.(png|jpg)$");
        assert_eq!(glob_to_regex("index\\?hello"), "^index\\?hello$");
    }
}
