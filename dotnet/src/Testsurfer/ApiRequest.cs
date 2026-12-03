using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>What an API request carries besides its method and URL.</summary>
public sealed class APIRequestContextOptions
{
    /// <summary>The method, for <c>FetchAsync</c> (default GET).</summary>
    public string? Method { get; set; }
    public IEnumerable<KeyValuePair<string, string>>? Headers { get; set; }
    /// <summary>A body: text or bytes as they are, anything else as JSON (which sets <c>Content-Type: application/json</c>).</summary>
    public object? Data { get; set; }
    /// <summary>A JSON body (sets <c>Content-Type: application/json</c>).</summary>
    public object? DataObject { get; set; }
    /// <summary>Form fields, URL-encoded (sets <c>Content-Type</c>).</summary>
    public IEnumerable<KeyValuePair<string, string>>? Form { get; set; }
    /// <summary>Redirects to follow (default 20; 0 returns the first response).</summary>
    public int? MaxRedirects { get; set; }
}

/// <summary>Options for <see cref="APIRequest.NewContextAsync"/>.</summary>
public sealed class APIRequestNewContextOptions
{
    public string? BaseURL { get; set; }
    public IEnumerable<KeyValuePair<string, string>>? ExtraHTTPHeaders { get; set; }
    /// <summary>Cookies to start with, as the JSON <c>StorageStateAsync</c> returns.</summary>
    public string? StorageState { get; set; }
    public string? StorageStatePath { get; set; }
}

/// <summary>A response to an API request, body included.</summary>
internal sealed class APIResponse : IAPIResponse
{
    readonly SortedDictionary<string, string> _headers;
    readonly byte[] _body;

    internal APIResponse(int status, string statusText, string url, SortedDictionary<string, string> headers, byte[] body)
    {
        Status = status;
        StatusText = statusText;
        Url = url;
        _headers = headers;
        _body = body;
    }

    public int Status { get; }

    public string StatusText { get; }

    /// <summary>2xx.</summary>
    public bool Ok => Status >= 200 && Status < 300;

    /// <summary>The URL that answered, after redirects.</summary>
    public string Url { get; }

    public Dictionary<string, string> Headers => new(_headers);

    public Task<byte[]> BodyAsync() => Task.FromResult(_body);

    public Task<string> TextAsync() => Task.FromResult(Encoding.UTF8.GetString(_body));

    public Task<JsonElement?> JsonAsync()
    {
        try
        {
            return Task.FromResult<JsonElement?>(JsonDocument.Parse(_body).RootElement.Clone());
        }
        catch (JsonException e)
        {
            throw TestsurferException.Usage($"apiResponse.json: {e.Message}");
        }
    }

    public Task<T?> JsonAsync<T>()
    {
        try
        {
            return Task.FromResult(JsonSerializer.Deserialize<T>(_body, Serialize.Read));
        }
        catch (JsonException e)
        {
            throw TestsurferException.Usage($"apiResponse.json: {e.Message}");
        }
    }

    /// <summary>Nothing to release: the body is already here.</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    public override string ToString() => $"APIResponse({Status} {Url})";
}

/// <summary>
/// Sends API requests (Playwright's <c>APIRequestContext</c>): HTTP from the
/// daemon (<c>vs_request</c>), which follows redirects and keeps cookies.
/// <c>page.APIRequest</c> and <c>context.APIRequest</c> share the context's jar
/// with its pages, both ways; <see cref="APIRequest.NewContextAsync"/> has a jar of its own.
/// </summary>
internal sealed class APIRequestContext : IAPIRequestContext
{
    readonly Browser _browser;
    /// <summary>The context's jar, through one of its pages.</summary>
    readonly BrowserContext? _context;
    /// <summary>A jar in the daemon, by name; dropped with the request context.</summary>
    readonly string? _jar;
    readonly string? _baseUrl;
    readonly List<KeyValuePair<string, string>> _extraHeaders;
    /// <summary><see cref="APIRequest.NewContextAsync"/> launched the browser for it.</summary>
    readonly bool _ownsBrowser;

    internal APIRequestContext(Browser browser, BrowserContext? context, string? jar, string? baseUrl, IEnumerable<KeyValuePair<string, string>>? extraHeaders, bool ownsBrowser)
    {
        _browser = browser;
        _context = context;
        _jar = jar;
        _baseUrl = baseUrl;
        _extraHeaders = extraHeaders?.ToList() ?? new List<KeyValuePair<string, string>>();
        _ownsBrowser = ownsBrowser;
    }

    static string Percent(string s)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            var c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~')
            {
                sb.Append(c);
            }
            else if (c == ' ')
            {
                sb.Append('+');
            }
            else
            {
                sb.Append('%').Append(b.ToString("X2"));
            }
        }
        return sb.ToString();
    }

    /// <summary>Send a request; the options' method is GET, POST, ... (default GET).</summary>
    public async Task<IAPIResponse> FetchAsync(string url, APIRequestContextOptions? options = null)
    {
        options ??= new APIRequestContextOptions();
        url = Page.ResolveAgainst(_baseUrl, url);
        var headers = new List<KeyValuePair<string, string>>(_extraHeaders);
        byte[]? body = null;
        var json = options.DataObject ?? (options.Data is not (null or string or byte[]) ? options.Data : null);
        if (json != null)
        {
            headers.Add(new("content-type", "application/json"));
            body = Encoding.UTF8.GetBytes(Serialize.ToJson(Serialize.Plain(json)));
        }
        else if (options.Form != null && options.Form.Any())
        {
            headers.Add(new("content-type", "application/x-www-form-urlencoded"));
            body = Encoding.UTF8.GetBytes(string.Join("&", options.Form.Select(kv => $"{Percent(kv.Key)}={Percent(kv.Value)}")));
        }
        else if (options.Data is string s)
        {
            body = Encoding.UTF8.GetBytes(s);
        }
        else if (options.Data is byte[] bytes)
        {
            body = bytes;
        }
        foreach (var (k, v) in options.Headers ?? Enumerable.Empty<KeyValuePair<string, string>>())
        {
            headers.RemoveAll(h => string.Equals(h.Key, k, StringComparison.OrdinalIgnoreCase));
            headers.Add(new(k, v));
        }
        var spec = new JsonObject
        {
            ["method"] = (options.Method ?? "GET").ToUpperInvariant(),
            ["url"] = url,
            ["headers"] = new JsonArray(headers.Select(h => (JsonNode?)new JsonArray(h.Key, h.Value)).ToArray()),
        };
        if (body != null)
        {
            spec["body"] = Convert.ToBase64String(body);
        }
        if (options.MaxRedirects is { } n)
        {
            spec["maxRedirects"] = n;
        }
        var req = new WireRequest("vs_request").Arg("fetch").Arg(Emulation.B64(spec));
        if (_context != null)
        {
            req.Flag("session", _context.SessionId).Flag("page", await _context.JarPageAsync().ConfigureAwait(false));
        }
        else
        {
            req.Flag("session", _browser.SessionId).Flag("jar", _jar!);
        }
        var resp = await _browser.Wire.CallAsync(req).ConfigureAwait(false);
        var block = Net.ParseResponseBlock(resp.Body);
        var data = resp.Field("body ") is { } b ? Net.Unb64(b) : Array.Empty<byte>();
        return new APIResponse(block.Status, block.StatusText, block.Url, block.Headers, data);
    }

    APIRequestContextOptions WithMethod(string method, APIRequestContextOptions? o) => new()
    {
        Method = method,
        Headers = o?.Headers,
        Data = o?.Data,
        DataObject = o?.DataObject,
        Form = o?.Form,
        MaxRedirects = o?.MaxRedirects,
    };

    public Task<IAPIResponse> GetAsync(string url, APIRequestContextOptions? options = null) => FetchAsync(url, WithMethod("GET", options));

    public Task<IAPIResponse> HeadAsync(string url, APIRequestContextOptions? options = null) => FetchAsync(url, WithMethod("HEAD", options));

    public Task<IAPIResponse> PostAsync(string url, APIRequestContextOptions? options = null) => FetchAsync(url, WithMethod("POST", options));

    public Task<IAPIResponse> PutAsync(string url, APIRequestContextOptions? options = null) => FetchAsync(url, WithMethod("PUT", options));

    public Task<IAPIResponse> PatchAsync(string url, APIRequestContextOptions? options = null) => FetchAsync(url, WithMethod("PATCH", options));

    public Task<IAPIResponse> DeleteAsync(string url, APIRequestContextOptions? options = null) => FetchAsync(url, WithMethod("DELETE", options));

    /// <summary>The jar's cookies (a request context has no storage of its own), as storage state JSON.</summary>
    public async Task<string> StorageStateAsync(BrowserContextStorageStateOptions? options = null)
    {
        List<BrowserContextCookiesResult> cookies;
        if (_context != null)
        {
            cookies = (await _context.CookiesAsync().ConfigureAwait(false)).ToList();
        }
        else
        {
            var resp = await _browser.Wire.CallAsync(new WireRequest("vs_request").Arg("jar").Arg(_jar!).Arg("list")).ConfigureAwait(false);
            cookies = WireCookie.ParseList(resp.Body.FirstOrDefault()).Select(c => c.ToResult()).ToList();
        }
        var state = new StorageState { Cookies = cookies };
        if (options?.Path is { } p)
        {
            state.Save(p);
        }
        return state.ToJson();
    }

    /// <summary>Drop the jar (and the browser <see cref="APIRequest.NewContextAsync"/> launched).</summary>
    public async Task DisposeAsync()
    {
        if (_jar != null)
        {
            try
            {
                await _browser.Wire.CallAsync(new WireRequest("vs_request").Arg("jar").Arg(_jar).Arg("drop")).ConfigureAwait(false);
            }
            catch (TestsurferException)
            {
            }
        }
        if (_ownsBrowser)
        {
            await _browser.CloseAsync().ConfigureAwait(false);
        }
    }

    internal async Task SetNamedAsync(IEnumerable<BrowserContextCookiesResult> cookies)
    {
        var list = JsonSerializer.Serialize(cookies.Select(c => new WireCookie
        {
            Name = c.Name,
            Value = c.Value,
            Domain = c.Domain,
            Path = c.Path,
            ExpiresUnix = c.Expires > 0 ? (long)c.Expires : null,
            Secure = c.Secure,
            HttpOnly = c.HttpOnly,
            SameSite = c.SameSite.ToString(),
        }).ToList());
        var req = new WireRequest("vs_request").Arg("jar").Arg(_jar!).Arg("set").Arg(Convert.ToBase64String(Encoding.UTF8.GetBytes(list)));
        await _browser.Wire.CallAsync(req).ConfigureAwait(false);
    }
}

/// <summary><c>request.newContext</c>: API requests with a jar of their own.</summary>
public static class APIRequest
{
    static long _jarSeq;

    public static async Task<IAPIRequestContext> NewContextAsync(APIRequestNewContextOptions? options = null)
    {
        options ??= new APIRequestNewContextOptions();
        var browser = await Browser.LaunchConcreteAsync(new BrowserLaunchOptions { BaseURL = options.BaseURL }).ConfigureAwait(false);
        var name = $"api-{Environment.ProcessId}-{Interlocked.Increment(ref _jarSeq)}";
        var ctx = new APIRequestContext(browser, null, name, options.BaseURL, options.ExtraHTTPHeaders, true);
        var state = options.StorageState != null ? StorageState.Parse(options.StorageState)
            : options.StorageStatePath != null ? StorageState.Load(options.StorageStatePath) : null;
        if (state != null && state.Cookies.Count > 0)
        {
            await ctx.SetNamedAsync(state.Cookies).ConfigureAwait(false);
        }
        return ctx;
    }
}
