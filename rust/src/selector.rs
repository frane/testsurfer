//! Playwright's string selector syntax, compiled to locator steps:
//! `>>` chains, the `css=`, `text=`, `xpath=`, `id=`, `data-testid=`,
//! `role=`, `nth=` and `visible=` engines, and `*` capture parts. CSS
//! goes to the engine whole: it handles Playwright's pseudo-classes.

use crate::query::{ByRole, Chain, Filter, Query, Step, TextMatch, Tristate};

/// A selector string as chain steps. A selector that does not parse
/// becomes a step that fails when the locator is used, as in Playwright.
pub(crate) fn steps(selector: &str) -> Chain {
    match parse_steps(selector) {
        Ok(c) => c,
        Err(message) => Chain(vec![Step::of(Query::Invalid { selector: selector.to_string(), message })]),
    }
}

#[derive(Debug, Clone, PartialEq)]
enum Part {
    Query(Query),
    Nth(i64),
    Visible(bool),
}

fn parse_steps(selector: &str) -> Result<Chain, String> {
    let parts: Vec<(Part, bool)> = split_top(selector, ">>").iter().map(|p| one_part(p)).collect::<Result<_, _>>()?;
    let capture = parts.iter().position(|(_, c)| *c);
    match capture {
        Some(at) if at + 1 < parts.len() => {
            // A capture: keep the marked part's matches that contain the rest.
            let mut head = steps_of(&parts[..=at])?;
            let rest = steps_of(&parts[at + 1..])?;
            let tail = head.0.last_mut().ok_or("empty selector")?;
            tail.filters.push(Filter { has: Some(rest), ..Filter::default() });
            tail.capture = true;
            Ok(head)
        }
        _ => steps_of(&parts),
    }
}

fn steps_of(parts: &[(Part, bool)]) -> Result<Chain, String> {
    let mut steps: Vec<Step> = Vec::new();
    for (p, _) in parts {
        match p {
            Part::Nth(i) => steps.last_mut().ok_or("\"nth=\" cannot start a selector")?.index = Some(*i),
            Part::Visible(v) => steps
                .last_mut()
                .ok_or("\"visible=\" cannot start a selector")?
                .filters
                .push(Filter { visible: Some(*v), ..Filter::default() }),
            Part::Query(q) => steps.push(Step::of(q.clone())),
        }
    }
    if steps.is_empty() {
        return Err("empty selector".into());
    }
    Ok(Chain(steps))
}

/// Split on a top-level separator, ignoring it inside quotes, brackets and parentheses.
fn split_top(s: &str, sep: &str) -> Vec<String> {
    let chars: Vec<char> = s.chars().collect();
    let sep: Vec<char> = sep.chars().collect();
    let mut out = Vec::new();
    let (mut depth, mut quote, mut start) = (0i32, None::<char>, 0usize);
    let mut i = 0;
    while i < chars.len() {
        let c = chars[i];
        if let Some(q) = quote {
            if c == '\\' {
                i += 1;
            } else if c == q {
                quote = None;
            }
            i += 1;
            continue;
        }
        // A quote opens a string only where one can start: a part's
        // start, or after `=`, `(` or `,`. Elsewhere it is a literal.
        let before: String = chars[start..i].iter().collect();
        let before = before.trim_end();
        let opens = before.is_empty() || before.ends_with(['=', '(', ',']);
        if matches!(c, '"' | '\'' | '`') && opens {
            quote = Some(c);
        } else if c == '(' || c == '[' {
            depth += 1;
        } else if c == ')' || c == ']' {
            depth -= 1;
        } else if depth == 0 && chars[i..].starts_with(&sep) {
            out.push(chars[start..i].iter().collect());
            start = i + sep.len();
            i += sep.len();
            continue;
        }
        i += 1;
    }
    out.push(chars[start..].iter().collect());
    out
}

/// A quoted body: (value, quoted, trailing flag `i`/`s`).
fn unquote(v: &str) -> (String, bool, Option<char>) {
    let t = v.trim();
    let mut cs = t.chars();
    let Some(q @ ('"' | '\'' | '`')) = cs.next() else {
        return (t.to_string(), false, None);
    };
    let body: Vec<char> = cs.collect();
    let (end, flag) = match body.last() {
        Some(f @ ('i' | 's')) if body.len() >= 2 && body[body.len() - 2] == q => (body.len() - 2, Some(*f)),
        Some(c) if *c == q => (body.len() - 1, None),
        _ => return (t.to_string(), false, None),
    };
    let mut value = String::new();
    let mut it = body[..end].iter();
    while let Some(c) = it.next() {
        if *c == '\\' {
            if let Some(n) = it.next() {
                value.push(*n);
            }
        } else {
            value.push(*c);
        }
    }
    (value, true, flag)
}

/// `/source/flags` as a pattern.
fn parse_regex(v: &str) -> Option<TextMatch> {
    let t = v.trim();
    let rest = t.strip_prefix('/')?;
    let end = rest.rfind('/')?;
    let flags = &rest[end + 1..];
    flags.chars().all(|c| c.is_ascii_lowercase()).then(|| TextMatch::Regex { source: rest[..end].to_string(), flags: flags.to_string() })
}

fn text_part(body: &str) -> Query {
    if let Some(re) = parse_regex(body) {
        return Query::Text { text: re, exact: false, light: false, legacy: false };
    }
    // Only a quote right at the start makes a quoted body.
    if !body.starts_with(['"', '\'', '`']) {
        return Query::Text { text: TextMatch::Text(body.trim().to_string()), exact: false, light: false, legacy: false };
    }
    let (value, quoted, flag) = unquote(body);
    // "quoted" matches the element's own text, case-sensitively; a trailing i relaxes that.
    Query::Text { text: TextMatch::Text(value), exact: quoted && flag != Some('i'), light: false, legacy: true }
}

const ROLE_ATTRS: [&str; 8] = ["checked", "disabled", "expanded", "include-hidden", "level", "name", "pressed", "selected"];

fn role_support(key: &str) -> Option<&'static [&'static str]> {
    match key {
        "checked" => Some(&["checkbox", "menuitemcheckbox", "option", "radio", "switch", "menuitemradio", "treeitem"]),
        "pressed" => Some(&["button"]),
        "selected" => Some(&["row", "gridcell", "tab", "option", "columnheader", "rowheader", "treeitem"]),
        "level" => Some(&["heading", "listitem", "row", "treeitem"]),
        _ => None,
    }
}

/// One `[key op value flag]` of a role selector, and the rest after it.
struct RoleAttr<'a> {
    key: String,
    op: Option<&'a str>,
    raw: Option<String>,
    flag: Option<char>,
    rest: &'a str,
}

fn role_attr(s: &str) -> Option<RoleAttr<'_>> {
    let inner = s.strip_prefix('[')?;
    // The value may be quoted or a /regex/, which can hold `]`.
    let mut key_end = 0;
    for (i, c) in inner.char_indices() {
        if c == ']' || c == '=' || "*~^$|".contains(c) {
            key_end = i;
            break;
        }
        key_end = i + c.len_utf8();
    }
    let key: String = inner[..key_end].chars().filter(|c| !c.is_whitespace()).collect();
    let mut rest = inner[key_end..].trim_start();
    if let Some(r) = rest.strip_prefix(']') {
        return Some(RoleAttr { key, op: None, raw: None, flag: None, rest: r });
    }
    let op = ["*=", "~=", "^=", "$=", "|=", "="].into_iter().find(|o| rest.starts_with(o))?;
    rest = rest[op.len()..].trim_start();
    let first = rest.chars().next()?;
    let (raw, after) = if let q @ ('"' | '\'' | '/') = first {
        let mut esc = false;
        let mut end = None;
        for (i, c) in rest.char_indices().skip(1) {
            if esc {
                esc = false;
            } else if c == '\\' {
                esc = true;
            } else if c == q {
                end = Some(i);
                break;
            }
        }
        let end = end?;
        let mut stop = end + 1;
        if q == '/' {
            stop += rest[stop..].chars().take_while(char::is_ascii_lowercase).count();
        }
        (rest[..stop].to_string(), &rest[stop..])
    } else {
        let len = rest.find(|c: char| c == ']' || c.is_whitespace()).unwrap_or(rest.len());
        (rest[..len].to_string(), &rest[len..])
    };
    let mut after = after.trim_start();
    let flag = match after.chars().next() {
        Some(f @ ('i' | 's')) => {
            after = after[1..].trim_start();
            Some(f)
        }
        _ => None,
    };
    let rest = after.strip_prefix(']')?;
    Some(RoleAttr { key, op: Some(op), raw: Some(raw), flag, rest })
}

/// `role=button[name="OK"i][pressed]`, with Playwright's attribute grammar and errors.
fn role_part(body: &str) -> Result<Query, String> {
    let src = body.trim();
    let role_len = src.find(|c: char| !c.is_ascii_alphabetic()).unwrap_or(src.len());
    let role = src[..role_len].to_ascii_lowercase();
    if role.is_empty() {
        return Err("Error: Role must not be empty".into());
    }
    let mut options = ByRole::default();
    let mut rest = src[role_len..].trim();
    while !rest.is_empty() {
        let a = role_attr(rest).ok_or_else(|| format!("Error: Unexpected token while parsing role selector \"role={src}\""))?;
        rest = a.rest.trim();
        if !ROLE_ATTRS.contains(&a.key.as_str()) {
            let all: Vec<String> = ROLE_ATTRS.iter().map(|x| format!("\"{x}\"")).collect();
            return Err(format!("Error: Unknown attribute \"{}\", must be one of {}.", a.key, all.join(", ")));
        }
        if let Some(roles) = role_support(&a.key) {
            if !roles.contains(&role.as_str()) {
                let all: Vec<String> = roles.iter().map(|x| format!("\"{x}\"")).collect();
                return Err(format!("Error: \"{}\" attribute is only supported for roles: {}", a.key, all.join(", ")));
            }
        }
        let quoted = a.raw.as_deref().is_some_and(|r| r.starts_with(['"', '\'']));
        let value = a.raw.as_deref().map(|r| if quoted { unquote(r).0 } else { r.to_string() });
        if let Some(op) = a.op {
            // As testsurfer for Node: `=` everywhere, and `*=` on `name`.
            if op != "=" && !(a.key == "name" && op == "*=") {
                return Err(format!("Error: cannot use {op} in attribute with non-string matching value"));
            }
        }
        match a.key.as_str() {
            "name" => {
                let value = value.ok_or("Error: \"name\" attribute must have a value")?;
                let re = if quoted { None } else { a.raw.as_deref().and_then(parse_regex) };
                if let Some(re) = re {
                    options.name = Some(re);
                } else if a.op == Some("*=") {
                    options.name = Some(TextMatch::Text(value));
                } else {
                    options.name = Some(TextMatch::Text(value));
                    if a.flag == Some('s') {
                        options.exact = Some(true);
                    } else {
                        options.name_full = true;
                    }
                }
            }
            "level" => {
                let n = value.as_deref().filter(|_| !quoted).and_then(|v| v.parse::<u32>().ok());
                options.level = Some(n.ok_or("Error: \"level\" attribute must be compared to a number")?);
            }
            key => {
                let tri = key == "checked" || key == "pressed";
                let v = match value.as_deref() {
                    None => Tristate::True,
                    Some("true") if !quoted => Tristate::True,
                    Some("false") if !quoted => Tristate::False,
                    Some("mixed") if tri => Tristate::Mixed,
                    _ if tri => return Err(format!("Error: \"{key}\" must be one of true, false, \"mixed\"")),
                    _ => return Err(format!("Error: \"{key}\" must be one of true, false")),
                };
                let b = v == Tristate::True;
                match key {
                    "checked" => options.checked = Some(v),
                    "pressed" => options.pressed = Some(v),
                    "disabled" => options.disabled = Some(b),
                    "expanded" => options.expanded = Some(b),
                    "selected" => options.selected = Some(b),
                    _ => options.include_hidden = Some(b),
                }
            }
        }
    }
    Ok(Query::Role { role, options })
}

/// One part of a chain, and whether it is the capture (`*`) part.
fn one_part(raw: &str) -> Result<(Part, bool), String> {
    let part = raw.trim();
    // `*css=div >> span`: the result is the marked part, among those the rest matches inside.
    if let Some(rest) = part.strip_prefix('*') {
        if engine_name(rest).is_some() {
            return Ok((base_part(rest)?, true));
        }
    }
    Ok((base_part(part)?, false))
}

/// `name=` at the start of a part: the engine name and the body after `=`.
fn engine_name(part: &str) -> Option<(&str, &str)> {
    let first = part.chars().next()?;
    if !(first.is_ascii_alphabetic() || first == '_') {
        return None;
    }
    let len = part.find(|c: char| !(c.is_ascii_alphanumeric() || c == '_' || c == '-' || c == ':')).unwrap_or(part.len());
    let name = &part[..len];
    let after = part[len..].trim_start();
    let body = after.strip_prefix('=')?;
    let valid = match name.split_once(':') {
        None | Some((_, "light")) => true,
        Some(_) => false,
    };
    valid.then_some((name, body))
}

fn base_part(part: &str) -> Result<Part, String> {
    if let Some((name, body)) = engine_name(part) {
        let css = |light| Query::Css { selector: body.trim().to_string(), light };
        return Ok(match name {
            "css" => Part::Query(css(false)),
            "css:light" => Part::Query(css(true)),
            "text" => Part::Query(text_part(body)),
            "text:light" => {
                let Query::Text { text, exact, legacy, .. } = text_part(body) else { unreachable!() };
                Part::Query(Query::Text { text, exact, light: true, legacy })
            }
            "xpath" => Part::Query(Query::Xpath(body.trim().to_string())),
            "id" | "data-testid" | "data-test-id" | "data-test" => {
                Part::Query(Query::Attr { method: "locator", attr: name.to_string(), value: TextMatch::Text(unquote(body).0), exact: true })
            }
            "role" => Part::Query(role_part(body)?),
            "nth" => Part::Nth(body.trim().parse().map_err(|_| format!("Error: bad nth= index {body:?}"))?),
            "visible" => Part::Visible(body.trim() != "false"),
            _ => return Err(format!("Unknown engine \"{name}\" while parsing selector {part}")),
        });
    }
    if part.starts_with("//") || part.starts_with("..") || part.starts_with("(//") {
        return Ok(Part::Query(Query::Xpath(part.to_string())));
    }
    // A quoted string alone is a text selector.
    if part.starts_with(['"', '\'', '`']) && unquote(part).1 {
        return Ok(Part::Query(text_part(part)));
    }
    Ok(Part::Query(Query::Css { selector: part.to_string(), light: false }))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn describe(s: &str) -> String {
        steps(s).describe()
    }

    #[test]
    fn engines_and_chains() {
        assert_eq!(describe("#a >> .b"), "locator('#a').locator('.b')");
        assert_eq!(describe("text=Sign in"), "getByText('Sign in')");
        assert_eq!(describe("text=\"Sign in\""), "getByText('Sign in', { exact: true })");
        assert_eq!(describe("'Sign in'i"), "getByText('Sign in')");
        assert_eq!(describe("text=/sign in/i"), "getByText(/sign in/i)");
        assert_eq!(describe("//div[@id='x']"), "locator('xpath=//div[@id=\\'x\\']')");
        assert_eq!(describe("data-testid=save"), "locator('data-testid=save')");
        assert_eq!(describe("li >> nth=1"), "locator('li').nth(1)");
        assert_eq!(describe("button >> visible=true"), "locator('button').filter({ visible: true })");
    }

    #[test]
    fn separators_inside_quotes_and_brackets_do_not_split() {
        assert_eq!(split_top("a[title=\"x >> y\"] >> b", ">>"), vec!["a[title=\"x >> y\"] ", " b"]);
        assert_eq!(split_top("text=/let's/ >> span", ">>"), vec!["text=/let's/ ", " span"]);
    }

    #[test]
    fn role_selectors_take_playwright_attributes() {
        assert_eq!(describe("role=button[name=\"OK\"i]"), "getByRole('button', { name: 'OK' })");
        assert_eq!(describe("role=button[name=\"OK\"s]"), "getByRole('button', { name: 'OK', exact: true })");
        assert_eq!(describe("role=checkbox[checked=mixed]"), "getByRole('checkbox', { checked: 'mixed' })");
        assert_eq!(describe("role=heading[level=2]"), "getByRole('heading', { level: 2 })");
        assert_eq!(describe("role=button[name=/o+k/]"), "getByRole('button', { name: /o+k/ })");
        let bad = steps("role=button[checked]");
        assert!(matches!(&bad.0[0].query, Query::Invalid { message, .. } if message.contains("only supported for roles")));
        let bad = steps("role=button[foo=1]");
        assert!(matches!(&bad.0[0].query, Query::Invalid { message, .. } if message.contains("Unknown attribute \"foo\"")));
        // `*=` is the one other operator `name` takes; `^=` is refused, as in Node.
        assert_eq!(describe("role=button[name*=\"O\"]"), "getByRole('button', { name: 'O' })");
        let bad = steps("role=button[name^=\"O\"]");
        assert!(matches!(&bad.0[0].query, Query::Invalid { message, .. } if message.contains("cannot use ^=")));
    }

    #[test]
    fn a_capture_keeps_the_marked_part() {
        let c = steps("*css=article >> text=Read");
        assert_eq!(c.0.len(), 1);
        assert!(c.0[0].capture);
        assert!(c.0[0].filters[0].has.is_some());
    }
}
