package testsurfer

// Values between Go and the page, in the page engine's tagged form
// (vibesurfer engine/src/serialize.js): JSON, with {"$t": tag, "v": ...}
// for what JSON cannot say (undefined, NaN, dates, maps, handles).

import (
	"bytes"
	"encoding/json"
	"fmt"
	"math"
	"time"
)

// handleKey marks a handle in an argument (see JSHandle.AsArg).
const handleKey = "$handle"

// rawKey marks a value already in the page's tagged form (see JSDate and
// the other JS* constructors).
const rawKey = "$js"

// jsonText is v as compact JSON, with <, > and & left as they are so a
// value reads the same as the reference client sends it.
func jsonText(v any) string {
	var b bytes.Buffer
	enc := json.NewEncoder(&b)
	enc.SetEscapeHTML(false)
	if err := enc.Encode(v); err != nil {
		return "null"
	}
	return string(bytes.TrimRight(b.Bytes(), "\n"))
}

// jsString is a string literal for a JavaScript expression.
func jsString(s string) string { return jsonText(s) }

// normalize turns any Go value into plain JSON values (maps, slices,
// strings, json.Number, bools, nil) through a JSON round trip.
func normalize(v any) (any, error) {
	if v == nil {
		return nil, nil
	}
	raw, err := json.Marshal(v)
	if err != nil {
		return nil, err
	}
	dec := json.NewDecoder(bytes.NewReader(raw))
	dec.UseNumber()
	var out any
	if err := dec.Decode(&out); err != nil {
		return nil, err
	}
	return out, nil
}

// encodeArg encodes a normalized argument for the page.
func encodeArg(v any) any {
	switch x := v.(type) {
	case []any:
		out := make([]any, len(x))
		for i, e := range x {
			out[i] = encodeArg(e)
		}
		return out
	case map[string]any:
		if len(x) == 1 {
			if id, ok := x[handleKey]; ok {
				return map[string]any{"$t": "h", "v": id}
			}
			if tagged, ok := x[rawKey]; ok {
				return tagged
			}
		}
		fields := make(map[string]any, len(x))
		for k, e := range x {
			fields[k] = encodeArg(e)
		}
		return map[string]any{"$t": "o", "v": fields}
	}
	return v
}

// encodedArg is an evaluate argument as the engine reads it, in JSON.
func encodedArg(api string, arg []any) (string, error) {
	var a any
	if len(arg) > 0 {
		a = arg[0]
	}
	n, err := normalize(a)
	if err != nil {
		return "", newError(KindUsage, "%s: argument is not serializable: %v", api, err)
	}
	return jsonText(encodeArg(n)), nil
}

// decodeValue turns a value from the page into plain JSON values. What
// JSON cannot hold comes back as its nearest JSON form: undefined, NaN
// and the infinities as nil, dates as ISO strings, regexes as
// "/source/flags", maps as objects (or [key, value] pairs when a key is
// not a string), sets as arrays, DOM nodes and windows as empty objects.
func decodeValue(v any) any {
	switch x := v.(type) {
	case []any:
		out := make([]any, len(x))
		for i, e := range x {
			out[i] = decodeValue(e)
		}
		return out
	case map[string]any:
		tag, tagged := x["$t"].(string)
		if _, has := x["$t"]; !has || !tagged {
			out := make(map[string]any, len(x))
			for k, e := range x {
				out[k] = decodeValue(e)
			}
			return out
		}
		inner := x["v"]
		switch tag {
		case "u":
			return nil
		case "n":
			if s, _ := inner.(string); s == "-0" {
				return math.Copysign(0, -1)
			}
			return nil
		case "b", "d", "url":
			return inner
		case "r":
			arr, _ := inner.([]any)
			src, flags := "", ""
			if len(arr) > 0 {
				src, _ = arr[0].(string)
			}
			if len(arr) > 1 {
				flags, _ = arr[1].(string)
			}
			return "/" + src + "/" + flags
		case "e":
			m, _ := inner.(map[string]any)
			return map[string]any{"name": m["name"], "message": m["message"]}
		case "node", "win", "cyc":
			return map[string]any{}
		case "map":
			arr, _ := inner.([]any)
			type pair struct{ k, v any }
			var pairs []pair
			allStrings := true
			for _, p := range arr {
				kv, ok := p.([]any)
				if !ok || len(kv) < 2 {
					continue
				}
				k := decodeValue(kv[0])
				if _, ok := k.(string); !ok {
					allStrings = false
				}
				pairs = append(pairs, pair{k, decodeValue(kv[1])})
			}
			if allStrings {
				out := make(map[string]any, len(pairs))
				for _, p := range pairs {
					out[p.k.(string)] = p.v
				}
				return out
			}
			out := make([]any, len(pairs))
			for i, p := range pairs {
				out[i] = []any{p.k, p.v}
			}
			return out
		case "set":
			arr, _ := inner.([]any)
			out := make([]any, len(arr))
			for i, e := range arr {
				out[i] = decodeValue(e)
			}
			return out
		case "o":
			m, _ := inner.(map[string]any)
			out := make(map[string]any, len(m))
			for k, e := range m {
				out[k] = decodeValue(e)
			}
			return out
		}
		return v
	}
	return v
}

// parseJSON reads JSON into plain values (numbers as float64).
func parseJSON(s string) (any, error) {
	var v any
	if err := json.Unmarshal([]byte(s), &v); err != nil {
		return nil, newError(KindDaemon, "vibesurfer sent a reply testsurfer cannot read: %v", err)
	}
	return v, nil
}

// As converts a value Evaluate returned to T through JSON:
// testsurfer.As[string](page.Evaluate("document.title")).
func As[T any](v any, err error) (T, error) {
	var out T
	if err != nil {
		return out, err
	}
	raw, err := json.Marshal(v)
	if err != nil {
		return out, newError(KindUsage, "the result does not fit the type asked for: %v", err)
	}
	if err := json.Unmarshal(raw, &out); err != nil {
		return out, newError(KindUsage, "the result does not fit the type asked for: %v", err)
	}
	return out, nil
}

// JavaScript values JSON has no form for, as Evaluate arguments:
// page.Evaluate("({ d }) => d.getUTCFullYear()", map[string]any{"d": testsurfer.JSDateMillis(0)}).
// Results come back as their nearest JSON form: a date as its ISO
// string, a BigInt as its decimal string.

func jsRaw(tagged map[string]any) map[string]any { return map[string]any{rawKey: tagged} }

// JSUndefined is `undefined`.
func JSUndefined() map[string]any { return jsRaw(map[string]any{"$t": "u"}) }

// JSDateMillis is a Date at ms milliseconds since the epoch.
func JSDateMillis(ms int64) map[string]any {
	return jsRaw(map[string]any{"$t": "d", "v": isoFromMillis(ms)})
}

// JSDate is a Date from an ISO 8601 string, e.g. 2024-01-01T00:00:00.000Z.
func JSDate(iso string) map[string]any { return jsRaw(map[string]any{"$t": "d", "v": iso}) }

// JSBigInt is a BigInt from its decimal digits.
func JSBigInt(digits string) map[string]any { return jsRaw(map[string]any{"$t": "b", "v": digits}) }

// JSRegExp is a RegExp.
func JSRegExp(source, flags string) map[string]any {
	return jsRaw(map[string]any{"$t": "r", "v": []any{source, flags}})
}

// JSNumber is a float64 as the page sees it: NaN and the infinities,
// which JSON cannot hold, travel tagged.
func JSNumber(v float64) any {
	switch {
	case math.IsNaN(v):
		return jsRaw(map[string]any{"$t": "n", "v": "NaN"})
	case math.IsInf(v, 1):
		return jsRaw(map[string]any{"$t": "n", "v": "Infinity"})
	case math.IsInf(v, -1):
		return jsRaw(map[string]any{"$t": "n", "v": "-Infinity"})
	}
	return v
}

// isoFromMillis prints ms since the epoch as JavaScript's toISOString does.
func isoFromMillis(ms int64) string {
	t := time.UnixMilli(ms).UTC()
	return fmt.Sprintf("%04d-%02d-%02dT%02d:%02d:%02d.%03dZ", t.Year(), int(t.Month()), t.Day(), t.Hour(), t.Minute(), t.Second(), t.Nanosecond()/1e6)
}
