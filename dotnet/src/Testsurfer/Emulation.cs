using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>
/// Context and media emulation: Playwright's context options, done by the
/// daemon (<c>vs_emulate</c>). The page side runs at each document's start;
/// headers, credentials, offline and script policy are done by the session's proxy.
/// </summary>
internal static class Emulation
{
    public static JsonObject MediaFields(Media? media, ColorScheme? colorScheme, ReducedMotion? reducedMotion, ForcedColors? forcedColors, Contrast? contrast)
    {
        var o = new JsonObject();
        if (media is { } m)
        {
            o["media"] = EnumWire.Kebab(m);
        }
        if (colorScheme is { } c)
        {
            o["colorScheme"] = EnumWire.Kebab(c);
        }
        if (reducedMotion is { } r)
        {
            o["reducedMotion"] = EnumWire.Kebab(r);
        }
        if (forcedColors is { } f)
        {
            o["forcedColors"] = EnumWire.Kebab(f);
        }
        if (contrast is { } k)
        {
            o["contrast"] = EnumWire.Kebab(k);
        }
        return o;
    }

    /// <summary>The <c>vs_emulate</c> options a new context starts with.</summary>
    public static JsonObject Initial(BrowserNewContextOptions o)
    {
        var m = new JsonObject();
        if (o.UserAgent != null)
        {
            m["userAgent"] = o.UserAgent;
        }
        if (o.Locale != null)
        {
            m["locale"] = o.Locale;
        }
        if (o.TimezoneId != null)
        {
            m["timezoneId"] = o.TimezoneId;
        }
        if (o.HasTouch || o.IsMobile)
        {
            m["hasTouch"] = true;
        }
        if (o.IsMobile)
        {
            m["isMobile"] = true;
        }
        if (!o.JavaScriptEnabled)
        {
            m["javaScriptEnabled"] = false;
        }
        if (o.BypassCSP)
        {
            m["bypassCSP"] = true;
        }
        if (o.Geolocation != null)
        {
            m["geolocation"] = Geo(o.Geolocation);
        }
        if (o.Permissions != null && o.Permissions.Any())
        {
            m["permissions"] = new JsonArray(o.Permissions.Select(p => (JsonNode?)p).ToArray());
        }
        if (o.Offline)
        {
            m["offline"] = true;
        }
        if (o.ExtraHTTPHeaders != null && o.ExtraHTTPHeaders.Any())
        {
            m["extraHTTPHeaders"] = Headers(o.ExtraHTTPHeaders);
        }
        if (o.HttpCredentials != null)
        {
            m["httpCredentials"] = Credentials(o.HttpCredentials);
        }
        foreach (var (k, v) in MediaFields(o.Media, o.ColorScheme, o.ReducedMotion, o.ForcedColors, o.Contrast).ToList())
        {
            m[k] = v?.DeepClone();
        }
        return m;
    }

    public static JsonNode Geo(Geolocation g) => new JsonObject
    {
        ["latitude"] = g.Latitude,
        ["longitude"] = g.Longitude,
        ["accuracy"] = g.Accuracy ?? 0,
    };

    public static JsonNode Headers(IEnumerable<KeyValuePair<string, string>> h)
    {
        var o = new JsonObject();
        foreach (var (k, v) in h)
        {
            o[k.ToLowerInvariant()] = v;
        }
        return o;
    }

    public static JsonNode Credentials(HttpCredentials c) => new JsonObject
    {
        ["username"] = c.Username,
        ["password"] = c.Password,
        ["origin"] = c.Origin,
    };

    public static string B64(JsonNode n) => Convert.ToBase64String(Encoding.UTF8.GetBytes(Serialize.ToJson(n)));
}

internal sealed partial class BrowserContext
{
    internal async Task EmulateAsync(JsonObject cfg)
    {
        if (cfg.Count == 0)
        {
            return;
        }
        await Browser.Wire.CallAsync(new WireRequest("vs_emulate").Arg(Emulation.B64(cfg)).Flag("session", SessionId)).ConfigureAwait(false);
    }

    static JsonObject Set(string key, JsonNode? v) => new() { [key] = v };

    /// <summary>Fail every request, and report <c>navigator.onLine</c> false, while offline.</summary>
    public Task SetOfflineAsync(bool offline) => EmulateAsync(Set("offline", offline));

    /// <summary>The position <c>navigator.geolocation</c> reports; null makes it unavailable.</summary>
    public Task SetGeolocationAsync(Geolocation? geolocation) => EmulateAsync(Set("geolocation", geolocation == null ? null : Emulation.Geo(geolocation)));

    /// <summary>Grant permissions (<c>geolocation</c>, <c>notifications</c>, ...), as <c>navigator.permissions</c> reports them.</summary>
    public Task GrantPermissionsAsync(IEnumerable<string> permissions)
    {
        List<string> all;
        lock (_lock)
        {
            foreach (var p in permissions)
            {
                if (!_granted.Contains(p))
                {
                    _granted.Add(p);
                }
            }
            all = _granted.ToList();
        }
        return EmulateAsync(Set("permissions", new JsonArray(all.Select(p => (JsonNode?)p).ToArray())));
    }

    public Task ClearPermissionsAsync()
    {
        lock (_lock)
        {
            _granted.Clear();
        }
        return EmulateAsync(Set("permissions", new JsonArray()));
    }

    /// <summary>Headers every request of the context carries.</summary>
    public Task SetExtraHTTPHeadersAsync(IEnumerable<KeyValuePair<string, string>> headers) => EmulateAsync(Set("extraHTTPHeaders", Emulation.Headers(headers)));

    /// <summary>Credentials for HTTP authentication; null stops sending them.</summary>
    public Task SetHTTPCredentialsAsync(HttpCredentials? httpCredentials) =>
        EmulateAsync(Set("httpCredentials", httpCredentials == null ? null : Emulation.Credentials(httpCredentials)));
}
