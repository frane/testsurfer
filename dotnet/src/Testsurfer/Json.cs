using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Testsurfer;

/// <summary>
/// JavaScript values JSON has no form for, as <c>EvaluateAsync</c> arguments.
/// .NET values map on their own (a <see cref="DateTime"/> becomes a Date,
/// a <see cref="BigInteger"/> a BigInt, a <see cref="Regex"/> a RegExp,
/// <see cref="double.NaN"/> NaN); these cover the rest.
/// </summary>
public static class Js
{
    /// <summary><c>undefined</c>.</summary>
    public static readonly object Undefined = new UndefinedValue();

    /// <summary>A Date from an ISO 8601 string, e.g. <c>2024-01-01T00:00:00.000Z</c>.</summary>
    public static object Date(string iso) => new Tagged(new JsonObject { ["$t"] = "d", ["v"] = iso });

    /// <summary>A Date at <paramref name="ms"/> milliseconds since the epoch.</summary>
    public static object DateMs(long ms) => Date(Serialize.IsoFromMs(ms));

    /// <summary>A BigInt from its decimal digits.</summary>
    public static object BigInt(string digits) => new Tagged(new JsonObject { ["$t"] = "b", ["v"] = digits });

    /// <summary>A RegExp with JavaScript source and flags.</summary>
    public static object RegExp(string source, string flags = "") =>
        new Tagged(new JsonObject { ["$t"] = "r", ["v"] = new JsonArray(source, flags) });

    sealed class UndefinedValue
    {
        public override string ToString() => "undefined";
    }

    /// <summary>A value already in the page engine's tagged form.</summary>
    internal sealed class Tagged
    {
        public JsonNode Node { get; }

        public Tagged(JsonNode node)
        {
            Node = node;
        }
    }

    internal static bool IsUndefined(object? o) => o is UndefinedValue;
}

/// <summary>
/// Values between .NET and the page, in the page engine's tagged form
/// (vibesurfer <c>engine/src/serialize.js</c>): JSON, with
/// <c>{ "$t": tag, "v": ... }</c> for what JSON cannot say.
/// </summary>
internal static class Serialize
{
    /// <summary>JSON as JavaScript and serde print it: non-ASCII characters stay as they are.</summary>
    internal static readonly JsonSerializerOptions Relaxed = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static readonly JsonSerializerOptions Read = new()
    {
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString,
    };

    /// <summary>The key that marks a handle in a JSON argument.</summary>
    internal const string HandleKey = "$handle";

    /// <summary>The key that marks a value already in the tagged form.</summary>
    internal const string RawKey = "$js";

    /// <summary>A string as a JSON (and JavaScript) literal.</summary>
    internal static string Quote(string s) => JsonSerializer.Serialize(s, Relaxed);

    internal static string ToJson(JsonNode? node) => node is null ? "null" : node.ToJsonString(Relaxed);

    /// <summary>A .NET value as an argument for the page, in the tagged form.</summary>
    internal static JsonNode? EncodeArg(object? v)
    {
        switch (v)
        {
            case null:
                return null;
            case JsonNode n:
                return Encode(n);
            case JsonElement e:
                return e.ValueKind == JsonValueKind.Undefined ? new JsonObject { ["$t"] = "u" } : Encode(JsonNode.Parse(e.GetRawText()));
            case Js.Tagged t:
                return t.Node.DeepClone();
            case JSHandle h:
                return new JsonObject { ["$t"] = "h", ["v"] = h.Id };
            case string s:
                return JsonValue.Create(s);
            case char c:
                return JsonValue.Create(c.ToString());
            case bool b:
                return JsonValue.Create(b);
            case double d:
                return Number(d);
            case float f:
                return Number(f);
            case decimal m:
                return JsonValue.Create(m);
            case int or long or short or byte or sbyte or uint or ulong or ushort:
                return JsonValue.Create(Convert.ToDecimal(v, CultureInfo.InvariantCulture));
            case BigInteger bi:
                return new JsonObject { ["$t"] = "b", ["v"] = bi.ToString(CultureInfo.InvariantCulture) };
            case DateTime dt:
                return new JsonObject { ["$t"] = "d", ["v"] = dt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) };
            case DateTimeOffset dto:
                return new JsonObject { ["$t"] = "d", ["v"] = dto.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) };
            case Regex re:
                var tm = (TextMatch)re;
                return new JsonObject { ["$t"] = "r", ["v"] = new JsonArray(tm.Source, tm.Flags) };
            case Uri u:
                return JsonValue.Create(u.ToString());
            case Enum en:
                return JsonValue.Create(en.ToString());
            case IDictionary dict:
            {
                var fields = new JsonObject();
                foreach (DictionaryEntry kv in dict)
                {
                    fields[Convert.ToString(kv.Key, CultureInfo.InvariantCulture) ?? ""] = EncodeArg(kv.Value);
                }
                return new JsonObject { ["$t"] = "o", ["v"] = fields };
            }
            case IEnumerable list:
            {
                var arr = new JsonArray();
                foreach (var x in list)
                {
                    arr.Add(EncodeArg(x));
                }
                return arr;
            }
        }
        if (Js.IsUndefined(v))
        {
            return new JsonObject { ["$t"] = "u" };
        }
        var obj = new JsonObject();
        foreach (var p in v.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.GetIndexParameters().Length > 0 || !p.CanRead)
            {
                continue;
            }
            obj[p.Name] = EncodeArg(p.GetValue(v));
        }
        return new JsonObject { ["$t"] = "o", ["v"] = obj };
    }

    static JsonNode Number(double d)
    {
        if (double.IsNaN(d))
        {
            return new JsonObject { ["$t"] = "n", ["v"] = "NaN" };
        }
        if (double.IsInfinity(d))
        {
            return new JsonObject { ["$t"] = "n", ["v"] = d > 0 ? "Infinity" : "-Infinity" };
        }
        if (d == 0 && double.IsNegative(d))
        {
            return new JsonObject { ["$t"] = "n", ["v"] = "-0" };
        }
        return JsonValue.Create(d);
    }

    /// <summary>Encode a JSON argument for the page.</summary>
    internal static JsonNode? Encode(JsonNode? v)
    {
        switch (v)
        {
            case null:
                return null;
            case JsonArray a:
                return new JsonArray(a.Select(Encode).ToArray());
            case JsonObject o:
                if (o.Count == 1 && o.TryGetPropertyValue(HandleKey, out var h) && h is JsonValue hv && hv.TryGetValue<long>(out var id))
                {
                    return new JsonObject { ["$t"] = "h", ["v"] = id };
                }
                if (o.Count == 1 && o.TryGetPropertyValue(RawKey, out var raw))
                {
                    return raw?.DeepClone();
                }
                var fields = new JsonObject();
                foreach (var (k, x) in o)
                {
                    fields[k] = Encode(x);
                }
                return new JsonObject { ["$t"] = "o", ["v"] = fields };
            default:
                return v.DeepClone();
        }
    }

    /// <summary>
    /// Decode a value from the page into JSON. What JSON cannot hold comes
    /// back as its nearest JSON form: undefined, NaN and the infinities as
    /// null, dates as ISO strings, regexes as <c>/source/flags</c>, maps as
    /// objects (or <c>[key, value]</c> pairs when a key is not a string),
    /// sets as arrays, DOM nodes and windows as empty objects.
    /// </summary>
    internal static JsonNode? Decode(JsonNode? v)
    {
        if (v is JsonArray arr)
        {
            return new JsonArray(arr.Select(Decode).ToArray());
        }
        if (v is not JsonObject o)
        {
            return v?.DeepClone();
        }
        var tag = o["$t"] is JsonValue tv && tv.TryGetValue<string>(out var ts) ? ts : null;
        var inner = o["v"];
        switch (tag)
        {
            case null:
            {
                var fields = new JsonObject();
                foreach (var (k, x) in o)
                {
                    fields[k] = Decode(x);
                }
                return fields;
            }
            case "u":
                return null;
            case "n":
                return Str(inner) == "-0" ? JsonValue.Create(-0.0) : null;
            case "b":
            case "d":
            case "url":
                return inner?.DeepClone();
            case "r":
                return JsonValue.Create($"/{Str(inner?[0])}/{Str(inner?[1])}");
            case "e":
                return new JsonObject { ["name"] = inner?["name"]?.DeepClone(), ["message"] = inner?["message"]?.DeepClone() };
            case "node":
            case "win":
            case "cyc":
                return new JsonObject();
            case "map":
            {
                var pairs = (inner as JsonArray ?? new JsonArray())
                    .OfType<JsonArray>()
                    .Where(p => p.Count >= 2)
                    .Select(p => (K: Decode(p[0]), V: Decode(p[1])))
                    .ToList();
                if (pairs.All(p => p.K is JsonValue kv && kv.GetValueKind() == JsonValueKind.String))
                {
                    var fields = new JsonObject();
                    foreach (var (k, x) in pairs)
                    {
                        fields[Str(k) ?? ""] = x;
                    }
                    return fields;
                }
                return new JsonArray(pairs.Select(p => (JsonNode?)new JsonArray(p.K, p.V)).ToArray());
            }
            case "set":
                return new JsonArray((inner as JsonArray ?? new JsonArray()).Select(Decode).ToArray());
            case "o":
            {
                var fields = new JsonObject();
                if (inner is JsonObject io)
                {
                    foreach (var (k, x) in io)
                    {
                        fields[k] = Decode(x);
                    }
                }
                return fields;
            }
            default:
                return o.DeepClone();
        }
    }

    internal static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    internal static bool Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    internal static long? Long(JsonNode? n)
    {
        if (n is not JsonValue v)
        {
            return null;
        }
        if (v.TryGetValue<long>(out var l))
        {
            return l;
        }
        if (v.TryGetValue<double>(out var d))
        {
            return (long)d;
        }
        return null;
    }

    internal static double? Double(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

    /// <summary>A decoded value as <typeparamref name="T"/>: JSON node and element types pass through.</summary>
    internal static T As<T>(JsonNode? v, string api)
    {
        var t = typeof(T);
        if (t == typeof(JsonNode) || (v != null && t.IsInstanceOfType(v) && t != typeof(object)))
        {
            return (T)(object?)v!;
        }
        if (t == typeof(object) || t == typeof(JsonElement) || t == typeof(JsonElement?))
        {
            var e = JsonSerializer.SerializeToElement(v, Relaxed);
            return (T)(object)e;
        }
        if (v is null)
        {
            if (t.IsValueType && Nullable.GetUnderlyingType(t) == null)
            {
                throw TestsurferException.Usage($"{api}: the result does not fit the type asked for: null is not a {t.Name}");
            }
            return default!;
        }
        try
        {
            return v.Deserialize<T>(Read)!;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException or InvalidCastException or NullReferenceException)
        {
            throw TestsurferException.Usage($"{api}: the result does not fit the type asked for: {ex.Message}");
        }
    }

    /// <summary><paramref name="ms"/> since the epoch as <c>YYYY-MM-DDTHH:MM:SS.mmmZ</c> (UTC).</summary>
    internal static string IsoFromMs(long ms) =>
        DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>A .NET value as plain JSON (not tagged), for binding results and request bodies.</summary>
    internal static JsonNode? Plain(object? v) => v switch
    {
        null => null,
        JsonNode n => n.DeepClone(),
        JsonElement e => JsonNode.Parse(e.GetRawText()),
        _ => JsonSerializer.SerializeToNode(v, v.GetType(), Relaxed),
    };
}
