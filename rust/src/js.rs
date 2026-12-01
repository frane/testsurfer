//! JavaScript values JSON has no form for, as `evaluate` arguments:
//! `page.evaluate("({ d }) => d.getUTCFullYear()", json!({ "d": js::date_ms(0) }))`.
//!
//! Results come back as their nearest JSON form (see the crate docs):
//! a date as its ISO string, a `BigInt` as its decimal string.

use serde_json::{json, Value};

/// The key that marks a value already in the page's tagged form.
pub(crate) const RAW_KEY: &str = "$js";

fn raw(tagged: &Value) -> Value {
    json!({ RAW_KEY: tagged })
}

/// `undefined`.
#[must_use]
pub fn undefined() -> Value {
    raw(&json!({ "$t": "u" }))
}

/// A `Date` at `ms` milliseconds since the epoch.
#[must_use]
pub fn date_ms(ms: i64) -> Value {
    raw(&json!({ "$t": "d", "v": iso_from_ms(ms) }))
}

/// A `Date` from an ISO 8601 string, e.g. `2024-01-01T00:00:00.000Z`.
#[must_use]
pub fn date(iso: &str) -> Value {
    raw(&json!({ "$t": "d", "v": iso }))
}

/// A `BigInt` from its decimal digits.
#[must_use]
pub fn bigint(digits: &str) -> Value {
    raw(&json!({ "$t": "b", "v": digits }))
}

/// A `RegExp`.
#[must_use]
pub fn regex(source: &str, flags: &str) -> Value {
    raw(&json!({ "$t": "r", "v": [source, flags] }))
}

/// `NaN`, `Infinity` or `-Infinity` (`f64` values JSON cannot hold).
#[must_use]
pub fn number(v: f64) -> Value {
    if v.is_nan() {
        raw(&json!({ "$t": "n", "v": "NaN" }))
    } else if v.is_infinite() {
        raw(&json!({ "$t": "n", "v": if v > 0.0 { "Infinity" } else { "-Infinity" } }))
    } else {
        json!(v)
    }
}

/// `ms` since the epoch as `YYYY-MM-DDTHH:MM:SS.mmmZ` (proleptic Gregorian, UTC).
fn iso_from_ms(ms: i64) -> String {
    let secs = ms.div_euclid(1000);
    let milli = ms.rem_euclid(1000);
    let days = secs.div_euclid(86_400);
    let rem = secs.rem_euclid(86_400);
    // Civil date from days since 1970-01-01 (Howard Hinnant's algorithm).
    let z = days + 719_468;
    let era = z.div_euclid(146_097);
    let doe = z.rem_euclid(146_097);
    let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let day = doy - (153 * mp + 2) / 5 + 1;
    let month = if mp < 10 { mp + 3 } else { mp - 9 };
    let year = yoe + era * 400 + i64::from(month <= 2);
    format!("{year:04}-{month:02}-{day:02}T{:02}:{:02}:{:02}.{milli:03}Z", rem / 3600, rem % 3600 / 60, rem % 60)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn dates_print_as_javascript_does() {
        assert_eq!(iso_from_ms(0), "1970-01-01T00:00:00.000Z");
        assert_eq!(iso_from_ms(1_704_067_200_000), "2024-01-01T00:00:00.000Z");
        assert_eq!(iso_from_ms(-1), "1969-12-31T23:59:59.999Z");
    }
}
