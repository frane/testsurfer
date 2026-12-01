//! Values between Rust and the page, in the page engine's tagged form
//! (vibesurfer `engine/src/serialize.js`): JSON, with `{ "$t": tag, "v": ... }`
//! for what JSON cannot say (undefined, NaN, dates, maps, handles).

use serde_json::{json, Map, Number, Value};

/// The key that marks a handle in an argument (see `JsHandle::as_arg`).
pub(crate) const HANDLE_KEY: &str = "$handle";

/// Encode an argument for the page.
pub(crate) fn encode(v: &Value) -> Value {
    match v {
        Value::Array(a) => Value::Array(a.iter().map(encode).collect()),
        Value::Object(o) => {
            if let (1, Some(id)) = (o.len(), o.get(HANDLE_KEY).and_then(Value::as_u64)) {
                return json!({ "$t": "h", "v": id });
            }
            // A value already in the tagged form (see the `js` module).
            if let (1, Some(tagged)) = (o.len(), o.get(crate::js::RAW_KEY)) {
                return tagged.clone();
            }
            let fields: Map<String, Value> = o.iter().map(|(k, x)| (k.clone(), encode(x))).collect();
            json!({ "$t": "o", "v": fields })
        }
        other => other.clone(),
    }
}

/// Decode a value from the page into JSON. What JSON cannot hold comes
/// back as its nearest JSON form: undefined, NaN and the infinities as
/// null, dates as ISO strings, regexes as `/source/flags`, maps as
/// objects (or `[key, value]` pairs when a key is not a string), sets as
/// arrays, DOM nodes and windows as empty objects (as Playwright does).
pub(crate) fn decode(v: &Value) -> Value {
    let Value::Object(o) = v else {
        return match v {
            Value::Array(a) => Value::Array(a.iter().map(decode).collect()),
            other => other.clone(),
        };
    };
    let tag = o.get("$t").and_then(Value::as_str);
    let inner = o.get("v").unwrap_or(&Value::Null);
    match tag {
        None => Value::Object(o.iter().map(|(k, x)| (k.clone(), decode(x))).collect()),
        Some("u") => Value::Null,
        Some("n") => match inner.as_str() {
            Some("-0") => Number::from_f64(-0.0).map_or(Value::Null, Value::Number),
            _ => Value::Null,
        },
        Some("b" | "d" | "url") => inner.clone(),
        Some("r") => {
            let src = inner.get(0).and_then(Value::as_str).unwrap_or("");
            let flags = inner.get(1).and_then(Value::as_str).unwrap_or("");
            Value::String(format!("/{src}/{flags}"))
        }
        Some("e") => json!({ "name": inner.get("name"), "message": inner.get("message") }),
        Some("node" | "win" | "cyc") => json!({}),
        Some("map") => {
            let pairs: Vec<(Value, Value)> =
                inner.as_array().into_iter().flatten().filter_map(|p| Some((decode(p.get(0)?), decode(p.get(1)?)))).collect();
            if pairs.iter().all(|(k, _)| k.is_string()) {
                Value::Object(pairs.into_iter().map(|(k, x)| (k.as_str().unwrap_or_default().to_string(), x)).collect())
            } else {
                Value::Array(pairs.into_iter().map(|(k, x)| json!([k, x])).collect())
            }
        }
        Some("set") => Value::Array(inner.as_array().into_iter().flatten().map(decode).collect()),
        Some("o") => Value::Object(inner.as_object().into_iter().flatten().map(|(k, x)| (k.clone(), decode(x))).collect()),
        Some(_) => v.clone(),
    }
}

/// A string literal for a JavaScript expression.
pub(crate) fn js_string(s: &str) -> String {
    serde_json::to_string(s).unwrap_or_else(|_| "\"\"".into())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn objects_round_trip_through_the_tagged_form() {
        let v = json!({ "a": [1, "x", { "b": null }] });
        let tagged = encode(&v);
        assert_eq!(tagged["$t"], "o");
        assert_eq!(decode(&tagged), v);
    }

    #[test]
    fn what_json_cannot_hold_comes_back_close() {
        assert_eq!(decode(&json!({ "$t": "u" })), Value::Null);
        assert_eq!(decode(&json!({ "$t": "n", "v": "NaN" })), Value::Null);
        assert_eq!(decode(&json!({ "$t": "d", "v": "2026-01-02T03:04:05.000Z" })), json!("2026-01-02T03:04:05.000Z"));
        assert_eq!(decode(&json!({ "$t": "r", "v": ["a+", "gi"] })), json!("/a+/gi"));
        assert_eq!(decode(&json!({ "$t": "node", "v": "DIV" })), json!({}));
        assert_eq!(decode(&json!({ "$t": "map", "v": [["k", 1]] })), json!({ "k": 1 }));
        assert_eq!(decode(&json!({ "$t": "set", "v": [1, 2] })), json!([1, 2]));
    }

    #[test]
    fn handles_pass_by_reference() {
        assert_eq!(encode(&json!({ HANDLE_KEY: 7 })), json!({ "$t": "h", "v": 7 }));
    }
}
