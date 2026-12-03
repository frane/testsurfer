using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>A cookie to add: with a <see cref="Url"/>, or a <see cref="Domain"/> and <see cref="Path"/>.</summary>
public sealed class Cookie
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public string? Url { get; set; }
    public string? Domain { get; set; }
    public string? Path { get; set; }
    /// <summary>Unix seconds; none for a session cookie.</summary>
    public double? Expires { get; set; }
    public bool? HttpOnly { get; set; }
    public bool? Secure { get; set; }
    public SameSiteAttribute? SameSite { get; set; }
}

/// <summary>A cookie as the context reports it (and saves it in a storage state).</summary>
public sealed class BrowserContextCookiesResult
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("value")] public string Value { get; set; } = "";
    [JsonPropertyName("domain")] public string Domain { get; set; } = "";
    [JsonPropertyName("path")] public string Path { get; set; } = "/";
    /// <summary>Unix seconds; -1 for a session cookie.</summary>
    [JsonPropertyName("expires")] public double Expires { get; set; } = -1;
    [JsonPropertyName("httpOnly")] public bool HttpOnly { get; set; }
    [JsonPropertyName("secure")] public bool Secure { get; set; }
    /// <summary><c>Strict</c>, <c>Lax</c> or <c>None</c>.</summary>
    [JsonPropertyName("sameSite")] [JsonConverter(typeof(JsonStringEnumConverter))] public SameSiteAttribute SameSite { get; set; } = SameSiteAttribute.None;

    public override string ToString() => $"{Name}={Value}";
}

/// <summary>The daemon jar's cookie shape (<c>vs_cookies</c>).</summary>
internal sealed class WireCookie
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("value")] public string Value { get; set; } = "";
    [JsonPropertyName("domain")] public string Domain { get; set; } = "";
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("expires_unix")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? ExpiresUnix { get; set; }
    [JsonPropertyName("secure")] public bool Secure { get; set; }
    [JsonPropertyName("http_only")] public bool HttpOnly { get; set; }
    [JsonPropertyName("same_site")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? SameSite { get; set; }

    public BrowserContextCookiesResult ToResult() => new()
    {
        Name = Name,
        Value = Value,
        Domain = Domain,
        Path = string.IsNullOrEmpty(Path) ? "/" : Path,
        Expires = ExpiresUnix ?? -1,
        HttpOnly = HttpOnly,
        Secure = Secure,
        SameSite = (SameSite ?? "").ToLowerInvariant() switch
        {
            "strict" => SameSiteAttribute.Strict,
            "lax" => SameSiteAttribute.Lax,
            _ => SameSiteAttribute.None,
        },
    };

    public static WireCookie From(BrowserContextCookiesResult c) => new()
    {
        Name = c.Name,
        Value = c.Value,
        Domain = c.Domain,
        Path = c.Path,
        ExpiresUnix = c.Expires > 0 ? (long)c.Expires : null,
        Secure = c.Secure,
        HttpOnly = c.HttpOnly,
        SameSite = c.SameSite.ToString(),
    };

    public static List<WireCookie> ParseList(string? json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<WireCookie>>(json ?? "[]") ?? new List<WireCookie>();
        }
        catch (JsonException)
        {
            return new List<WireCookie>();
        }
    }
}

internal static class Cookies
{
    /// <summary>The scheme, lowercase host and path of a URL.</summary>
    public static (string Scheme, string Host, string Path)? UrlParts(string url)
    {
        var sep = url.IndexOf("://", StringComparison.Ordinal);
        if (sep < 0)
        {
            return null;
        }
        var scheme = url.Substring(0, sep);
        var rest = url.Substring(sep + 3);
        var end = rest.IndexOfAny(new[] { '/', '?', '#' });
        if (end < 0)
        {
            end = rest.Length;
        }
        var authority = rest.Substring(0, end);
        var at = authority.LastIndexOf('@');
        var host = at >= 0 ? authority.Substring(at + 1) : authority;
        if (host.StartsWith('['))
        {
            var close = host.IndexOf(']');
            host = close >= 0 ? host.Substring(0, close + 1) : host;
        }
        else
        {
            host = host.Split(':')[0];
        }
        var pathEndRel = rest.Substring(end).IndexOfAny(new[] { '?', '#' });
        var pathEnd = pathEndRel < 0 ? rest.Length : end + pathEndRel;
        var path = end == pathEnd ? "/" : rest.Substring(end, pathEnd - end);
        return (scheme.ToLowerInvariant(), host.ToLowerInvariant(), path);
    }

    public static WireCookie ToWire(Cookie c)
    {
        var parts = c.Url != null ? UrlParts(c.Url) : null;
        var domain = c.Domain ?? parts?.Host ?? throw TestsurferException.Usage("browserContext.addCookies: a cookie needs url or domain");
        var path = c.Path;
        if (path == null)
        {
            if (parts is { } p)
            {
                var i = p.Path.LastIndexOf('/');
                path = i < 0 ? "/" : p.Path.Substring(0, i + 1);
            }
            else
            {
                path = "/";
            }
        }
        return new WireCookie
        {
            Name = c.Name,
            Value = c.Value,
            Domain = domain,
            Path = path,
            ExpiresUnix = c.Expires is > 0 ? (long)c.Expires.Value : null,
            Secure = c.Secure ?? (parts?.Scheme == "https"),
            HttpOnly = c.HttpOnly ?? false,
            SameSite = c.SameSite?.ToString(),
        };
    }

    /// <summary>Whether <paramref name="c"/> goes with a request to <paramref name="url"/> (RFC 6265 domain, path and secure rules).</summary>
    public static bool GoesWith(BrowserContextCookiesResult c, string url)
    {
        if (UrlParts(url) is not var (scheme, host, path))
        {
            return false;
        }
        var d = c.Domain.ToLowerInvariant();
        var domainOk = d.StartsWith('.') ? host == d.Substring(1) || host.EndsWith(d, StringComparison.Ordinal) : host == d;
        var pathOk = path == c.Path || (path.StartsWith(c.Path, StringComparison.Ordinal) && (c.Path.EndsWith('/') || path.Substring(c.Path.Length).StartsWith('/')));
        var loopback = host is "localhost" or "127.0.0.1" or "[::1]";
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return domainOk && pathOk && !(c.Secure && scheme != "https" && !loopback) && !(c.Expires > 0 && c.Expires < now);
    }
}

internal sealed partial class BrowserContext
{
    /// <summary>A page whose jar the cookie calls go through.</summary>
    internal async Task<string> JarPageAsync()
    {
        foreach (var p in PagesList())
        {
            if (p.PageIdOrNull is { } id)
            {
                return id;
            }
        }
        var page = NewPageConcrete();
        return await page.EnsureOpenAsync().ConfigureAwait(false);
    }

    async Task<List<BrowserContextCookiesResult>> JarAsync(string op, List<WireCookie>? list)
    {
        var page = await JarPageAsync().ConfigureAwait(false);
        var req = new WireRequest("vs_cookies").Arg(page).Arg(op).Flag("session", SessionId);
        if (list != null)
        {
            req.Arg(Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(list))));
        }
        var resp = await Browser.Wire.CallAsync(req).ConfigureAwait(false);
        return WireCookie.ParseList(resp.Body.FirstOrDefault()).Select(c => c.ToResult()).ToList();
    }

    /// <summary>Add cookies to the context's jar.</summary>
    public async Task AddCookiesAsync(IEnumerable<Cookie> cookies)
    {
        var list = cookies.Select(Cookies.ToWire).ToList();
        await JarAsync("set", list).ConfigureAwait(false);
    }

    /// <summary>The context's cookies, HttpOnly included; with <paramref name="urls"/>, only those that go with a request to one of them.</summary>
    public async Task<IReadOnlyList<BrowserContextCookiesResult>> CookiesAsync(IEnumerable<string>? urls = null)
    {
        var all = await JarAsync("list", null).ConfigureAwait(false);
        var u = urls?.ToList() ?? new List<string>();
        return u.Count == 0 ? all : all.Where(c => u.Any(x => Cookies.GoesWith(c, x))).ToList();
    }

    public Task<IReadOnlyList<BrowserContextCookiesResult>> CookiesAsync(string url) => CookiesAsync(new[] { url });

    /// <summary>Remove the cookies the options match (all, when there are none).</summary>
    public async Task ClearCookiesAsync(BrowserContextClearCookiesOptions? options = null)
    {
        var keep = new List<BrowserContextCookiesResult>();
        if (options != null && (options.Name != null || options.Domain != null || options.Path != null))
        {
            static bool Test(string? want, string v) => want == null || want == v;
            keep = (await JarAsync("list", null).ConfigureAwait(false))
                .Where(c => !(Test(options.Name, c.Name) && Test(options.Domain, c.Domain) && Test(options.Path, c.Path)))
                .ToList();
        }
        await JarAsync("clear", null).ConfigureAwait(false);
        if (keep.Count > 0)
        {
            await JarAsync("set", keep.Select(WireCookie.From).ToList()).ConfigureAwait(false);
        }
    }
}
