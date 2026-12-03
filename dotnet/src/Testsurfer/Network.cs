using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>
/// A request a page made (any kind: documents, scripts, images, fetch, XHR).
/// Every request passes vibesurfer's proxy in an intercepting context.
/// </summary>
internal sealed class Request : IRequest
{
    internal long Id { get; }
    readonly SortedDictionary<string, string> _headers;
    readonly byte[]? _postData;
    readonly object _lock = new();
    Response? _response;
    string? _failure;
    Request? _redirectedFrom;
    Request? _redirectedTo;
    internal readonly Wire Wire;
    internal readonly string SessionId;
    internal bool MainFrame { get; }

    internal Request(long id, string url, string method, SortedDictionary<string, string> headers, byte[]? postData, string resourceType,
        bool navigation, bool mainFrame, Request? redirectedFrom, Wire wire, string sessionId)
    {
        Id = id;
        Url = url;
        Method = method;
        _headers = headers;
        _postData = postData;
        ResourceType = resourceType;
        IsNavigationRequest = navigation;
        MainFrame = mainFrame;
        _redirectedFrom = redirectedFrom;
        Wire = wire;
        SessionId = sessionId;
    }

    public string Url { get; }

    public string Method { get; }

    /// <summary>The headers, lowercase names (repeated names joined by <c>, </c>).</summary>
    public Dictionary<string, string> Headers => new(_headers);

    internal SortedDictionary<string, string> HeadersSorted => _headers;

    /// <summary>One header's value, by name in any case.</summary>
    public Task<string?> HeaderValueAsync(string name) =>
        Task.FromResult(_headers.TryGetValue(name.ToLowerInvariant(), out var v) ? v : null);

    /// <summary>The request body, as text.</summary>
    public string? PostData => _postData == null ? null : Encoding.UTF8.GetString(_postData);

    public byte[]? PostDataBuffer => _postData;

    /// <summary><c>document</c>, <c>script</c>, <c>stylesheet</c>, <c>image</c>, <c>font</c>, <c>media</c>, <c>fetch</c>, <c>websocket</c>, <c>manifest</c> or <c>other</c>.</summary>
    public string ResourceType { get; }

    public bool IsNavigationRequest { get; }

    /// <summary>The response, once it arrived.</summary>
    public Task<IResponse?> ResponseAsync()
    {
        lock (_lock)
        {
            return Task.FromResult<IResponse?>(_response);
        }
    }

    internal Response? CurrentResponse
    {
        get
        {
            lock (_lock)
            {
                return _response;
            }
        }
        set
        {
            lock (_lock)
            {
                _response = value;
            }
        }
    }

    /// <summary>Why the request failed (<c>net::ERR_...</c> or the route's abort reason).</summary>
    public string? Failure
    {
        get
        {
            lock (_lock)
            {
                return _failure;
            }
        }
    }

    internal void SetFailure(string error, bool keepFirst)
    {
        lock (_lock)
        {
            if (!keepFirst || _failure == null)
            {
                _failure = error;
            }
        }
    }

    /// <summary>The request whose redirect led to this one.</summary>
    IRequest? IRequest.RedirectedFrom => RedirectedFrom;

    IRequest? IRequest.RedirectedTo => RedirectedTo;

    public Request? RedirectedFrom
    {
        get
        {
            lock (_lock)
            {
                return _redirectedFrom;
            }
        }
    }

    /// <summary>The request this one redirected to.</summary>
    public Request? RedirectedTo
    {
        get
        {
            lock (_lock)
            {
                return _redirectedTo;
            }
        }
        internal set
        {
            lock (_lock)
            {
                _redirectedTo = value;
            }
        }
    }

    public override string ToString() => $"Request({Method} {Url})";
}

/// <summary>A response to a request.</summary>
internal sealed class Response : IResponse
{
    internal long Id { get; }
    readonly SortedDictionary<string, string> _headers;
    /// <summary>Set for a response already in hand (<c>route.FetchAsync</c>, service workers).</summary>
    internal byte[]? KnownBody { get; }

    internal Response(long id, string url, int status, string statusText, SortedDictionary<string, string> headers, bool fromServiceWorker,
        Request request, byte[]? body)
    {
        Id = id;
        Url = url;
        Status = status;
        StatusText = statusText;
        _headers = headers;
        FromServiceWorker = fromServiceWorker;
        Request = request;
        KnownBody = body;
    }

    public string Url { get; }

    public int Status { get; }

    public string StatusText { get; }

    /// <summary>Status in the 2xx range.</summary>
    public bool Ok => Status >= 200 && Status < 300;

    /// <summary>The headers, lowercase names (repeated names joined by <c>, </c>).</summary>
    public Dictionary<string, string> Headers => new(_headers);

    internal SortedDictionary<string, string> HeadersSorted => _headers;

    public Task<string?> HeaderValueAsync(string name) =>
        Task.FromResult(_headers.TryGetValue(name.ToLowerInvariant(), out var v) ? v : null);

    /// <summary>A service worker built or took the response.</summary>
    public bool FromServiceWorker { get; }

    public Request Request { get; }

    IRequest IResponse.Request => Request;

    /// <summary>The body, as the proxy delivered it.</summary>
    public async Task<byte[]> BodyAsync()
    {
        if (KnownBody != null)
        {
            return KnownBody;
        }
        var resp = await Request.Wire.CallAsync(new WireRequest("vs_net_body").Arg(Id.ToString()).Flag("session", Request.SessionId)).ConfigureAwait(false);
        return Net.Unb64(resp.Field("body ") ?? "");
    }

    public async Task<string> TextAsync() => Encoding.UTF8.GetString(await BodyAsync().ConfigureAwait(false));

    /// <summary>The body parsed as JSON.</summary>
    public async Task<JsonElement?> JsonAsync()
    {
        var text = await TextAsync().ConfigureAwait(false);
        try
        {
            return JsonDocument.Parse(text).RootElement.Clone();
        }
        catch (JsonException e)
        {
            throw TestsurferException.Usage($"response.json: {e.Message}");
        }
    }

    /// <summary>The body parsed as JSON into <typeparamref name="T"/>.</summary>
    public async Task<T?> JsonAsync<T>()
    {
        var text = await TextAsync().ConfigureAwait(false);
        try
        {
            return JsonSerializer.Deserialize<T>(text, Serialize.Read);
        }
        catch (JsonException e)
        {
            throw TestsurferException.Usage($"response.json: {e.Message}");
        }
    }

    public override string ToString() => $"Response({Status} {Url})";
}

/// <summary>Changes <c>ContinueAsync</c>, <c>FallbackAsync</c> or <c>FetchAsync</c> make to a request.</summary>
public class RouteContinueOptions
{
    public string? Url { get; set; }
    public string? Method { get; set; }
    public IEnumerable<KeyValuePair<string, string>>? Headers { get; set; }
    /// <summary>A body as text, bytes, or (anything else) JSON.</summary>
    public object? PostData { get; set; }

    internal Overrides ToOverrides() => new()
    {
        Url = Url,
        Method = Method,
        Headers = Headers == null ? null : new SortedDictionary<string, string>(Headers.ToDictionary(kv => kv.Key, kv => kv.Value), StringComparer.Ordinal),
        PostData = PostData switch
        {
            null => null,
            string s => Encoding.UTF8.GetBytes(s),
            byte[] b => b,
            var o => Encoding.UTF8.GetBytes(Serialize.ToJson(Serialize.Plain(o))),
        },
    };
}

public sealed class RouteFallbackOptions : RouteContinueOptions
{
}

public sealed class RouteFetchOptions : RouteContinueOptions
{
}

/// <summary>A response a route answers with.</summary>
public sealed class RouteFulfillOptions
{
    /// <summary>Default 200, or the status of <see cref="Response"/>.</summary>
    public int? Status { get; set; }
    public IEnumerable<KeyValuePair<string, string>>? Headers { get; set; }
    public string? ContentType { get; set; }
    /// <summary>The body as text.</summary>
    public string? Body { get; set; }
    public byte[]? BodyBytes { get; set; }
    /// <summary>The body as JSON (sets the content type).</summary>
    public object? Json { get; set; }
    /// <summary>The body from a file.</summary>
    public string? Path { get; set; }
    /// <summary>A response from <c>route.FetchAsync</c>, to pass on or change.</summary>
    public IResponse? Response { get; set; }
}

internal sealed class Overrides
{
    public string? Url;
    public string? Method;
    public SortedDictionary<string, string>? Headers;
    public byte[]? PostData;

    public Overrides Clone() => new() { Url = Url, Method = Method, Headers = Headers, PostData = PostData };
}

internal enum Settled
{
    Pending,
    Decided,
    /// <summary>The handler fell back: the next handler, or the network, decides.</summary>
    FellBack,
}

/// <summary>A held request a route handler decides: fulfill, continue, abort, or fall back.</summary>
internal sealed class Route : IRoute
{
    readonly object _lock = new();
    Settled _state = Settled.Pending;
    Overrides _fallthrough;

    internal Route(Request request, Overrides fallthrough)
    {
        Request = request;
        _fallthrough = fallthrough;
    }

    public Request Request { get; }

    IRequest IRoute.Request => Request;

    internal Settled State
    {
        get
        {
            lock (_lock)
            {
                return _state;
            }
        }
    }

    internal Overrides Fallthrough
    {
        get
        {
            lock (_lock)
            {
                return _fallthrough.Clone();
            }
        }
    }

    void Take()
    {
        lock (_lock)
        {
            if (_state != Settled.Pending)
            {
                throw TestsurferException.Usage("Route is already handled!");
            }
            _state = Settled.Decided;
        }
    }

    WireRequest Call(string primitive) => new WireRequest(primitive).Arg(Request.Id.ToString()).Flag("session", Request.SessionId);

    static WireRequest WithOverrides(WireRequest req, Overrides o)
    {
        if (o.Url != null)
        {
            req.Flag("url", o.Url);
        }
        if (o.Method != null)
        {
            req.Flag("method", o.Method);
        }
        if (o.Headers != null)
        {
            req.Flag("headers", Net.HeaderLines(o.Headers));
        }
        if (o.PostData != null)
        {
            req.Flag("body-b64", Convert.ToBase64String(o.PostData));
        }
        return req;
    }

    Overrides Merged(Overrides o)
    {
        var b = Fallthrough;
        return new Overrides
        {
            Url = o.Url ?? b.Url,
            Method = o.Method ?? b.Method,
            Headers = o.Headers ?? b.Headers,
            PostData = o.PostData ?? b.PostData,
        };
    }

    /// <summary>Answer with a response; the request never reaches the network.</summary>
    public async Task FulfillAsync(RouteFulfillOptions? options = null)
    {
        options ??= new RouteFulfillOptions();
        Take();
        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal);
        byte[] body = Array.Empty<byte>();
        var status = 200;
        if (options.Response is Response from)
        {
            status = from.Status;
            foreach (var (k, v) in from.HeadersSorted)
            {
                // The body may change; the daemon sets its length.
                if (k is "content-length" or "content-encoding" or "transfer-encoding")
                {
                    continue;
                }
                headers[k] = v;
            }
            body = from.KnownBody ?? await from.BodyAsync().ConfigureAwait(false);
        }
        if (options.Headers != null)
        {
            foreach (var (k, v) in options.Headers)
            {
                headers[k.ToLowerInvariant()] = v;
            }
        }
        if (options.Status is { } s)
        {
            status = s;
        }
        if (options.Json != null)
        {
            body = Encoding.UTF8.GetBytes(Serialize.ToJson(Serialize.Plain(options.Json)));
            headers["content-type"] = "application/json";
        }
        else if (options.Body != null)
        {
            body = Encoding.UTF8.GetBytes(options.Body);
        }
        else if (options.BodyBytes != null)
        {
            body = options.BodyBytes;
        }
        else if (options.Path != null)
        {
            body = await File.ReadAllBytesAsync(options.Path).ConfigureAwait(false);
        }
        if (options.ContentType != null)
        {
            headers["content-type"] = options.ContentType;
        }
        var req = Call("vs_net_fulfill").Flag("status", status.ToString());
        if (headers.Count > 0)
        {
            req.Flag("headers", Net.HeaderLines(headers));
        }
        if (body.Length > 0)
        {
            req.Flag("body-b64", Convert.ToBase64String(body));
        }
        await Request.Wire.CallAsync(req).ConfigureAwait(false);
    }

    /// <summary>Send the request on, with the options' changes applied.</summary>
    public async Task ContinueAsync(RouteContinueOptions? options = null)
    {
        Take();
        var o = Merged(options?.ToOverrides() ?? new Overrides());
        await Request.Wire.CallAsync(WithOverrides(Call("vs_net_continue"), o)).ConfigureAwait(false);
    }

    /// <summary>Fail the request (<c>failed</c> by default, or e.g. <c>connectionrefused</c>).</summary>
    public async Task AbortAsync(string? errorCode = null)
    {
        Take();
        var error = errorCode ?? "failed";
        Request.SetFailure(error, keepFirst: false);
        await Request.Wire.CallAsync(Call("vs_net_abort").Flag("error", error)).ConfigureAwait(false);
    }

    /// <summary>Let the next matching handler decide, or the network; the options' changes carry over.</summary>
    public Task FallbackAsync(RouteFallbackOptions? options = null)
    {
        var merged = Merged(options?.ToOverrides() ?? new Overrides());
        lock (_lock)
        {
            if (_state != Settled.Pending)
            {
                throw TestsurferException.Usage("Route is already handled!");
            }
            _state = Settled.FellBack;
            _fallthrough = merged;
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Perform the request (with the options' changes) and return its
    /// response without delivering it: the handler then fulfills with it, or changes it.
    /// </summary>
    public async Task<IResponse> FetchAsync(RouteFetchOptions? options = null)
    {
        var o = Merged(options?.ToOverrides() ?? new Overrides());
        var resp = await Request.Wire.CallAsync(WithOverrides(Call("vs_net_fetch"), o)).ConfigureAwait(false);
        var parsed = Net.ParseResponseBlock(resp.Body);
        var body = resp.Field("body ") is { } b ? Net.Unb64(b) : Array.Empty<byte>();
        return new Response(Request.Id, parsed.Url, parsed.Status, parsed.StatusText, parsed.Headers, false, Request, body);
    }
}

/// <summary>One event of the session stream (vibesurfer PRIMITIVES.md 19b).</summary>
internal abstract record StreamEvent
{
    public sealed record Req(long Id, string Method, string Url, string Kind, bool Nav, bool MainFrame) : StreamEvent
    {
        public SortedDictionary<string, string> Headers { get; } = new(StringComparer.Ordinal);
        public byte[]? Body { get; set; }
    }

    public sealed record Res(long Id, int Status, string Url, string Reason) : StreamEvent
    {
        public SortedDictionary<string, string> Headers { get; } = new(StringComparer.Ordinal);
    }

    public sealed record Fin(long Id) : StreamEvent;
    public sealed record Fail(long Id, string Error) : StreamEvent;
    public sealed record PageOpened(string Opener, string Page, string Url) : StreamEvent;
    public sealed record Close(string Page) : StreamEvent;
    public sealed record Crash(string Page) : StreamEvent;
    public sealed record Dialog(string Page, long Id, string Kind, string Message, string Default) : StreamEvent;
    /// <summary>Page events, as JSON.</summary>
    public sealed record Ev(string Page, JsonArray Events) : StreamEvent;
    /// <summary>A response a service worker built (base64 JSON).</summary>
    public sealed record Sw(JsonNode? Info) : StreamEvent;
    /// <summary>A file the page saved, captured by the daemon.</summary>
    public sealed record Download(string Page, long Id, string Filename, long Size, string Mime, string Url, string? Error) : StreamEvent;
}

/// <summary>A response block: <c>res &lt;id&gt; &lt;status&gt; &lt;url&gt; &lt;reason&gt;</c> and <c>h</c> lines.</summary>
internal sealed class ParsedResponse
{
    public long Id;
    public int Status;
    public string Url = "";
    public string StatusText = "";
    public SortedDictionary<string, string> Headers = new(StringComparer.Ordinal);
}

internal static class Net
{
    public static byte[] Unb64(string s)
    {
        try
        {
            return Convert.FromBase64String(s.Trim());
        }
        catch (FormatException)
        {
            return Array.Empty<byte>();
        }
    }

    public static string HeaderLines(IEnumerable<KeyValuePair<string, string>> h) =>
        string.Join("\n", h.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}: {kv.Value}"));

    public static ParsedResponse ParseResponseBlock(IEnumerable<string> lines)
    {
        var o = new ParsedResponse();
        foreach (var line in lines)
        {
            if (line.StartsWith("res ", StringComparison.Ordinal))
            {
                var parts = line.Substring(4).Split(' ', 4);
                o.Id = parts.Length > 0 && long.TryParse(parts[0], out var id) ? id : 0;
                o.Status = parts.Length > 1 && int.TryParse(parts[1], out var st) ? st : 0;
                o.Url = parts.Length > 2 ? parts[2] : "";
                o.StatusText = parts.Length > 3 ? parts[3] : "";
            }
            else if (line.StartsWith("h ", StringComparison.Ordinal))
            {
                AddHeader(o.Headers, line.Substring(2));
            }
        }
        return o;
    }

    public static void AddHeader(SortedDictionary<string, string> headers, string line)
    {
        var i = line.IndexOf(": ", StringComparison.Ordinal);
        var (k, v) = i < 0 ? (line, "") : (line.Substring(0, i), line.Substring(i + 2));
        k = k.ToLowerInvariant();
        headers[k] = headers.TryGetValue(k, out var prev) ? $"{prev}, {v}" : v;
    }

    static string? Field(string[] parts, string key)
    {
        foreach (var p in parts)
        {
            if (p.StartsWith(key, StringComparison.Ordinal) && p.Length > key.Length && p[key.Length] == '=')
            {
                return p.Substring(key.Length + 1);
            }
        }
        return null;
    }

    static string Text64(string s) => Encoding.UTF8.GetString(Unb64(s));

    /// <summary>Split a <c>vs_net_poll</c> body into events.</summary>
    public static List<StreamEvent> ParseStream(IEnumerable<string> lines)
    {
        var outList = new List<StreamEvent>();
        foreach (var line in lines)
        {
            if (line.StartsWith("h ", StringComparison.Ordinal))
            {
                switch (outList.LastOrDefault())
                {
                    case StreamEvent.Req r:
                        AddHeader(r.Headers, line.Substring(2));
                        break;
                    case StreamEvent.Res r:
                        AddHeader(r.Headers, line.Substring(2));
                        break;
                }
                continue;
            }
            if (line.StartsWith("body ", StringComparison.Ordinal))
            {
                if (outList.LastOrDefault() is StreamEvent.Req r)
                {
                    r.Body = Unb64(line.Substring(5));
                }
                continue;
            }
            var parts = line.Split(' ');
            long Num(int i) => i < parts.Length && long.TryParse(parts[i], out var n) ? n : 0;
            string Text(int i) => i < parts.Length ? parts[i] : "";
            StreamEvent? ev = parts[0] switch
            {
                "req" => new StreamEvent.Req(Num(1), Text(2), Text(3), Field(parts, "type") ?? "other", Field(parts, "nav") == "1", Field(parts, "frame") != "sub"),
                "res" => new StreamEvent.Res(Num(1), (int)Num(2), Text(3), parts.Length > 4 ? string.Join(" ", parts.Skip(4)) : ""),
                "fin" => new StreamEvent.Fin(Num(1)),
                "fail" => new StreamEvent.Fail(Num(1), parts.Length > 2 ? string.Join(" ", parts.Skip(2)) : ""),
                "page" => new StreamEvent.PageOpened(Text(1), Text(2), Text(3)),
                "close" => new StreamEvent.Close(Text(1)),
                "crash" => new StreamEvent.Crash(Text(1)),
                "dialog" => new StreamEvent.Dialog(Text(1), Num(2), Text(3), Text64(Text(4)), Text64(Text(5))),
                "ev" => new StreamEvent.Ev(Text(1), ParseArray(Unb64(Text(2)))),
                "sw" => new StreamEvent.Sw(ParseNode(Unb64(Text(1)))),
                "download" => new StreamEvent.Download(Text(1), Num(2), Text64(Text(3)), Num(4), Text64(Text(5)), Text64(Text(6)),
                    Field(parts, "err") is { } e ? Text64(e) : null),
                _ => null,
            };
            if (ev != null)
            {
                outList.Add(ev);
            }
        }
        return outList;
    }

    static JsonNode? ParseNode(byte[] bytes)
    {
        try
        {
            return bytes.Length == 0 ? null : JsonNode.Parse(bytes);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static JsonArray ParseArray(byte[] bytes) => ParseNode(bytes) as JsonArray ?? new JsonArray();
}

/// <summary>A URL matcher for routes and waits: an exact URL, a <c>**</c> glob, a regex, or a predicate.</summary>
internal sealed class UrlMatcher
{
    readonly string? _exact;
    readonly Regex? _re;
    readonly Func<string, bool>? _predicate;

    UrlMatcher(string? exact, Regex? re, Func<string, bool>? predicate)
    {
        _exact = exact;
        _re = re;
        _predicate = predicate;
    }

    public static UrlMatcher Of(Func<string, bool> predicate) => new(null, null, predicate);

    /// <summary><paramref name="m"/>, against the base URL when it is a relative glob or URL.</summary>
    public static UrlMatcher Of(TextMatch m, Func<string, string> resolve)
    {
        if (m.IsRegex)
        {
            try
            {
                return new UrlMatcher(null, m.ToRegex(), null);
            }
            catch (ArgumentException e)
            {
                throw TestsurferException.Usage($"bad URL pattern /{m.Source}/{m.Flags}: {e.Message}");
            }
        }
        var s = m.Text!;
        var pattern = s.StartsWith('*') || s.Contains("://", StringComparison.Ordinal) ? s : resolve(s);
        if (pattern.IndexOfAny(new[] { '*', '{' }) >= 0)
        {
            try
            {
                return new UrlMatcher(null, new Regex(Navigation.GlobToRegex(pattern)), null);
            }
            catch (ArgumentException e)
            {
                throw TestsurferException.Usage($"bad URL glob {s}: {e.Message}");
            }
        }
        return new UrlMatcher(pattern, null, null);
    }

    public bool Matches(string url)
    {
        if (_exact != null)
        {
            return _exact == url;
        }
        if (_re != null)
        {
            return _re.IsMatch(url);
        }
        return _predicate?.Invoke(url) ?? false;
    }
}
