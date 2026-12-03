using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>A WebSocket message: text, or binary.</summary>
public sealed class WebSocketFrame : IEquatable<WebSocketFrame>
{
    internal WebSocketFrame(string? text, byte[]? binary)
    {
        Text = text;
        Binary = binary;
    }

    public static WebSocketFrame FromText(string text) => new(text, null);

    public static WebSocketFrame FromBinary(byte[] binary) => new(null, binary);

    /// <summary>A text message's text; null for a binary one.</summary>
    public string? Text { get; }

    /// <summary>A binary message's bytes; null for a text one.</summary>
    public byte[]? Binary { get; }

    /// <summary>The text of a text message, a binary one as lossy UTF-8.</summary>
    public string AsText() => Text ?? Encoding.UTF8.GetString(Binary ?? Array.Empty<byte>());

    internal static WebSocketFrame FromWire(JsonNode? d)
    {
        if (d == null)
        {
            return new WebSocketFrame("", null);
        }
        if (Serialize.Str(d["b"]) is { } b)
        {
            return new WebSocketFrame(null, Net.Unb64(b));
        }
        return new WebSocketFrame(Serialize.Str(d["s"]) ?? "", null);
    }

    internal JsonNode Wire() => Text != null
        ? new JsonObject { ["s"] = Text }
        : new JsonObject { ["b"] = Convert.ToBase64String(Binary ?? Array.Empty<byte>()) };

    public bool Equals(WebSocketFrame? other) =>
        other != null && Text == other.Text && (Binary ?? Array.Empty<byte>()).SequenceEqual(other.Binary ?? Array.Empty<byte>());

    public override bool Equals(object? obj) => Equals(obj as WebSocketFrame);

    public override int GetHashCode() => Text?.GetHashCode() ?? Binary?.Length ?? 0;

    public override string ToString() => Text ?? $"<{Binary?.Length ?? 0} bytes>";
}

/// <summary>A WebSocket the page opened (Playwright's <c>page.WebSocket</c> event).</summary>
internal sealed class WebSocket : IWebSocket
{
    internal enum Kind
    {
        FrameSent,
        FrameReceived,
        Close,
        Error,
    }

    readonly object _lock = new();
    readonly List<(Kind Kind, WebSocketFrame? Frame)> _history = new();
    TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int _closed;

    internal WebSocket(string url)
    {
        Url = url;
    }

    public string Url { get; }

    public bool IsClosed => Volatile.Read(ref _closed) == 1;

    public event EventHandler<WebSocketFrame>? FrameSent;
    public event EventHandler<WebSocketFrame>? FrameReceived;
    public event EventHandler<IWebSocket>? Close;
    public event EventHandler<string>? SocketError;

    internal void Push(Kind kind, WebSocketFrame? frame = null)
    {
        if (kind == Kind.Close && Interlocked.Exchange(ref _closed, 1) == 1)
        {
            return;
        }
        TaskCompletionSource changed;
        lock (_lock)
        {
            _history.Add((kind, frame));
            changed = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        changed.TrySetResult();
        try
        {
            switch (kind)
            {
                case Kind.FrameSent: FrameSent?.Invoke(this, frame!); break;
                case Kind.FrameReceived: FrameReceived?.Invoke(this, frame!); break;
                case Kind.Close: Close?.Invoke(this, this); break;
                case Kind.Error: SocketError?.Invoke(this, "error"); break;
            }
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// The first event of <paramref name="kind"/> that <paramref name="test"/> accepts, from the socket's
    /// start (events nobody waited for are kept, so none is missed).
    /// </summary>
    async Task<WebSocketFrame?> WaitAsync(Kind kind, Func<WebSocketFrame, bool>? test, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            Task changed;
            lock (_lock)
            {
                foreach (var (k, f) in _history)
                {
                    if (k == kind && (test == null || (f != null && test(f))))
                    {
                        return f;
                    }
                }
                changed = _changed.Task;
            }
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero || await Task.WhenAny(changed, Task.Delay(left)).ConfigureAwait(false) != changed)
            {
                throw TestsurferException.Timeout($"webSocket.waitForEvent: Timeout {(long)timeout.TotalMilliseconds}ms exceeded");
            }
        }
    }

    static TimeSpan Budget(WaitForEventOptions<WebSocketFrame>? options) =>
        options?.Timeout is { } t ? TimeSpan.FromMilliseconds(t) : TimeSpan.FromSeconds(30);

    /// <summary>The first frame the page sent (that the predicate accepts).</summary>
    public async Task<WebSocketFrame> WaitForFrameSentAsync(WaitForEventOptions<WebSocketFrame>? options = null) =>
        (await WaitAsync(Kind.FrameSent, options?.Predicate, Budget(options)).ConfigureAwait(false))!;

    /// <summary>The first frame the page received (that the predicate accepts).</summary>
    public async Task<WebSocketFrame> WaitForFrameReceivedAsync(WaitForEventOptions<WebSocketFrame>? options = null) =>
        (await WaitAsync(Kind.FrameReceived, options?.Predicate, Budget(options)).ConfigureAwait(false))!;

    /// <summary>Resolves when the socket closes.</summary>
    public async Task WaitForCloseAsync(WaitForEventOptions<WebSocketFrame>? options = null) =>
        await WaitAsync(Kind.Close, null, Budget(options)).ConfigureAwait(false);

    public override string ToString() => $"WebSocket({Url})";
}

public sealed class WebSocketRouteCloseOptions
{
    public int? Code { get; set; }
    public string? Reason { get; set; }
}

/// <summary>
/// A socket the page opened that a <c>RouteWebSocketAsync</c> handler answers.
/// The page side talks to the page; <c>ConnectToServer</c> gives the side that
/// talks to the real server.
/// </summary>
internal sealed class WebSocketRoute : IWebSocketRoute
{
    readonly Page _page;
    readonly long _id;
    readonly bool _serverSide;
    readonly object _lock = new();
    Func<WebSocketFrame, Task>? _onMessage;
    Func<int?, string?, Task>? _onClose;
    WebSocketRoute? _server;

    internal WebSocketRoute(Page page, long id, string url, bool serverSide)
    {
        _page = page;
        _id = id;
        Url = url;
        _serverSide = serverSide;
    }

    public string Url { get; }

    /// <summary>Send to the page (page side) or to the server (server side).</summary>
    public async Task SendAsync(WebSocketFrame message)
    {
        if (!_serverSide)
        {
            _page.Socket(_id)?.Push(WebSocket.Kind.FrameReceived, message);
        }
        await _page.WsCallAsync(_serverSide ? "wsServerSend" : "wsDeliver", new JsonArray(_id, message.Wire())).ConfigureAwait(false);
    }

    public Task SendAsync(string message) => SendAsync(WebSocketFrame.FromText(message));

    public Task SendAsync(byte[] message) => SendAsync(WebSocketFrame.FromBinary(message));

    /// <summary>Close the page's socket (page side) or the server's (server side).</summary>
    public async Task CloseAsync(WebSocketRouteCloseOptions? options = null) =>
        await _page.WsCallAsync(_serverSide ? "wsServerClose" : "wsCloseFake", new JsonArray(_id, options?.Code ?? 1000, options?.Reason ?? "")).ConfigureAwait(false);

    /// <summary>Handle each message instead of passing it on.</summary>
    public void OnMessage(Func<WebSocketFrame, Task> handler)
    {
        lock (_lock)
        {
            _onMessage = handler;
        }
    }

    public void OnMessage(Action<WebSocketFrame> handler) => OnMessage(m => { handler(m); return Task.CompletedTask; });

    /// <summary>Handle the close instead of passing it on.</summary>
    public void OnClose(Func<int?, string?, Task> handler)
    {
        lock (_lock)
        {
            _onClose = handler;
        }
    }

    public void OnClose(Action<int?, string?> handler) => OnClose((c, r) => { handler(c, r); return Task.CompletedTask; });

    IWebSocketRoute IWebSocketRoute.ConnectToServer() => ConnectToServer();

    /// <summary>Connect to the real server; messages flow through unless a handler takes them.</summary>
    public WebSocketRoute ConnectToServer()
    {
        if (_serverSide)
        {
            throw TestsurferException.Usage("connectToServer must be called on the page side");
        }
        lock (_lock)
        {
            if (_server != null)
            {
                return _server;
            }
            _server = new WebSocketRoute(_page, _id, Url, true);
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await _page.WsCallAsync("wsConnect", new JsonArray(_id)).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }
        });
        return _server;
    }

    WebSocketRoute? Server
    {
        get
        {
            lock (_lock)
            {
                return _server;
            }
        }
    }

    Func<WebSocketFrame, Task>? MessageHandler
    {
        get
        {
            lock (_lock)
            {
                return _onMessage;
            }
        }
    }

    Func<int?, string?, Task>? CloseHandler
    {
        get
        {
            lock (_lock)
            {
                return _onClose;
            }
        }
    }

    internal async Task OnPageMessageAsync(WebSocketFrame m)
    {
        if (MessageHandler is { } h)
        {
            await h(m).ConfigureAwait(false);
        }
        else if (Server is { } s)
        {
            await s.SendAsync(m).ConfigureAwait(false);
        }
    }

    internal async Task OnServerMessageAsync(WebSocketFrame m)
    {
        if (Server?.MessageHandler is { } h)
        {
            await h(m).ConfigureAwait(false);
        }
        else
        {
            await SendAsync(m).ConfigureAwait(false);
        }
    }

    internal async Task PageClosedAsync(int? code, string? reason)
    {
        if (CloseHandler is { } h)
        {
            await h(code, reason).ConfigureAwait(false);
        }
        else if (Server is { } s)
        {
            await s.CloseAsync(new WebSocketRouteCloseOptions { Code = code, Reason = reason }).ConfigureAwait(false);
        }
        await _page.WsCallAsync("wsCloseFake", new JsonArray(_id, code ?? 1000, reason ?? "")).ConfigureAwait(false);
    }

    internal async Task ServerClosedAsync(int? code, string? reason)
    {
        if (Server?.CloseHandler is { } h)
        {
            await h(code, reason).ConfigureAwait(false);
        }
        else
        {
            await CloseAsync(new WebSocketRouteCloseOptions { Code = code, Reason = reason }).ConfigureAwait(false);
        }
    }
}

/// <summary>A dedicated worker the page started.</summary>
internal sealed class Worker : IWorker
{
    readonly Page _page;
    readonly long _id;

    internal Worker(Page page, long id, string url)
    {
        _page = page;
        _id = id;
        Url = url;
    }

    public string Url { get; }

    /// <summary>Run a function (or an expression) in the worker and return its result.</summary>
    public Task<T> EvaluateAsync<T>(string expression, object? arg = null)
    {
        var src = IsFunction(expression) ? expression : $"() => ({expression})";
        return _page.EvaluateAsync<T>("([id, fn, arg]) => window.__ts.workerEval(id, fn, arg)", new JsonArray(_id, src, Serialize.Plain(arg)));
    }

    /// <summary>Whether <paramref name="src"/> is a function (<c>function ...</c>, <c>(a) =&gt; ...</c>, <c>a =&gt; ...</c>, any of them <c>async</c>), not an expression.</summary>
    internal static bool IsFunction(string src)
    {
        var s = src.TrimStart();
        if (s.StartsWith("async", StringComparison.Ordinal))
        {
            s = s.Substring(5).TrimStart();
        }
        if (s.StartsWith('(') || s.StartsWith("function", StringComparison.Ordinal))
        {
            return true;
        }
        var end = 0;
        while (end < s.Length && (char.IsLetterOrDigit(s[end]) || s[end] == '_' || s[end] == '$'))
        {
            end++;
        }
        return end > 0 && s.Substring(end).TrimStart().StartsWith("=>", StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => obj is Worker w && w._id == _id && ReferenceEquals(w._page, _page);

    public override int GetHashCode() => _id.GetHashCode();

    public override string ToString() => $"Worker({Url})";
}

/// <summary>A file input the page tried to open (Playwright's <c>FileChooser</c>).</summary>
internal sealed class FileChooser : IFileChooser
{
    readonly long _id;

    internal FileChooser(Page page, long id, bool multiple)
    {
        Page = page;
        _id = id;
        IsMultiple = multiple;
    }

    public Page Page { get; }

    IPage IFileChooser.Page => Page;

    public bool IsMultiple { get; }

    public Task SetFilesAsync(string files) => SetFilesAsync(new[] { files });

    public async Task SetFilesAsync(IEnumerable<string> files)
    {
        var list = new List<FilePayload>();
        foreach (var f in files)
        {
            var p = await Testsurfer.Locator.ReadFileAsync("fileChooser.setFiles", f).ConfigureAwait(false);
            p.MimeType = "";
            list.Add(p);
        }
        await SetFilesAsync(list).ConfigureAwait(false);
    }

    public Task SetFilesAsync(FilePayload files) => SetFilesAsync(new[] { files });

    /// <summary>Put the files in the input, as a user picking them would.</summary>
    public async Task SetFilesAsync(IEnumerable<FilePayload> files)
    {
        var list = new JsonArray(files.Select(f => (JsonNode?)new JsonObject
        {
            ["name"] = f.Name,
            ["type"] = f.MimeType,
            ["b64"] = Convert.ToBase64String(f.Buffer),
        }).ToArray());
        await Page.EvaluateAsync<JsonNode?>(@"([id, files]) => {
                  const input = window.__ts.fcEls[id];
                  const dt = new DataTransfer();
                  for (const f of files) {
                    const bin = atob(f.b64), u = new Uint8Array(bin.length);
                    for (let i = 0; i < bin.length; i++) u[i] = bin.charCodeAt(i);
                    dt.items.add(new File([u], f.name, { type: f.type }));
                  }
                  input.files = dt.files;
                  input.dispatchEvent(new Event('input', { bubbles: true, composed: true }));
                  input.dispatchEvent(new Event('change', { bubbles: true }));
                  return null;
                }", new JsonArray(_id, list)).ConfigureAwait(false);
    }
}

/// <summary>A page's sockets, socket routes and workers, from what the page shims report on the session stream.</summary>
internal sealed class HookState
{
    public readonly object Lock = new();
    public readonly Dictionary<long, WebSocket> Sockets = new();
    public readonly Dictionary<long, WebSocketRoute> Routed = new();
    public readonly List<(UrlMatcher Matcher, Func<IWebSocketRoute, Task> Handler)> Routes = new();
    public readonly Dictionary<long, Worker> Workers = new();
}

internal static class HookEvents
{
    /// <summary>A shim row for sockets, workers or file choosers. False for other rows.</summary>
    public static bool HookEvent(Page page, JsonNode e)
    {
        var t = Serialize.Str(e["t"]) ?? "";
        var id = Serialize.Long(e["id"]) ?? 0;
        if (t.StartsWith("ws", StringComparison.Ordinal))
        {
            return SocketEvent(page, t, id, e);
        }
        switch (t)
        {
            case "worker":
            {
                var w = new Worker(page, id, Serialize.Str(e["url"]) ?? "");
                lock (page.Hooks.Lock)
                {
                    page.Hooks.Workers[id] = w;
                }
                page.Events.Deliver(new Ev("worker", w));
                return true;
            }
            case "workerClose":
                lock (page.Hooks.Lock)
                {
                    page.Hooks.Workers.Remove(id);
                }
                return true;
            case "filechooser":
                page.Events.Deliver(new Ev("filechooser", new FileChooser(page, id, Serialize.Bool(e["multiple"]))));
                return true;
            default:
                return false;
        }
    }

    /// <summary>A WebSocket shim row (type <paramref name="t"/>, socket <paramref name="id"/>). False for an unknown type.</summary>
    static bool SocketEvent(Page page, string t, long id, JsonNode e)
    {
        WebSocketFrame D() => WebSocketFrame.FromWire(e["d"]);
        var code = Serialize.Long(e["code"]) is { } c ? (int?)c : null;
        var reason = Serialize.Str(e["reason"]);
        switch (t)
        {
            case "ws":
            {
                var ws = new WebSocket(Serialize.Str(e["url"]) ?? "");
                lock (page.Hooks.Lock)
                {
                    page.Hooks.Sockets[id] = ws;
                }
                page.Events.Deliver(new Ev("websocket", ws));
                return true;
            }
            case "wsSent":
                page.Socket(id)?.Push(WebSocket.Kind.FrameSent, D());
                return true;
            case "wsRecv":
                page.Socket(id)?.Push(WebSocket.Kind.FrameReceived, D());
                return true;
            case "wsClose":
            case "wsError":
                if (page.Socket(id) is { } s)
                {
                    if (t == "wsError")
                    {
                        s.Push(WebSocket.Kind.Error);
                    }
                    s.Push(WebSocket.Kind.Close);
                }
                return true;
            case "wsRouted":
                RoutedSocket(page, id, Serialize.Str(e["url"]) ?? "");
                return true;
            case "wsPageSend":
            {
                page.Socket(id)?.Push(WebSocket.Kind.FrameSent, D());
                if (page.Routed(id) is { } r)
                {
                    var m = D();
                    _ = Task.Run(() => Quiet(r.OnPageMessageAsync(m)));
                }
                return true;
            }
            case "wsPageClose":
                if (page.Routed(id) is { } pr)
                {
                    _ = Task.Run(() => Quiet(pr.PageClosedAsync(code, reason)));
                }
                page.Socket(id)?.Push(WebSocket.Kind.Close);
                return true;
            case "wsServerMsg":
                if (page.Routed(id) is { } sr)
                {
                    var m = D();
                    _ = Task.Run(() => Quiet(sr.OnServerMessageAsync(m)));
                }
                return true;
            case "wsServerClose":
                if (page.Routed(id) is { } cr)
                {
                    _ = Task.Run(() => Quiet(cr.ServerClosedAsync(code, reason)));
                }
                return true;
            case "wsServerOpen":
            case "wsServerError":
                return true;
            default:
                return false;
        }
    }

    static async Task Quiet(Task t)
    {
        try
        {
            await t.ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>A socket the page opened while routing is on: kept, delivered, then handed to the first route matching its URL, or connected to the server.</summary>
    static void RoutedSocket(Page page, long id, string url)
    {
        var route = new WebSocketRoute(page, id, url, false);
        var ws = new WebSocket(url);
        Func<IWebSocketRoute, Task>? handler;
        lock (page.Hooks.Lock)
        {
            page.Hooks.Sockets[id] = ws;
            page.Hooks.Routed[id] = route;
            handler = page.Hooks.Routes.FirstOrDefault(r => r.Matcher.Matches(url)).Handler;
        }
        page.Events.Deliver(new Ev("websocket", ws));
        _ = Task.Run(async () =>
        {
            try
            {
                await page.WsCallAsync("wsOpen", new JsonArray(id)).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }
            if (handler != null)
            {
                await Quiet(handler(route)).ConfigureAwait(false);
            }
            else
            {
                route.ConnectToServer();
            }
        });
    }
}

internal sealed partial class Page
{
    internal readonly HookState Hooks = new();

    internal WebSocket? Socket(long id)
    {
        lock (Hooks.Lock)
        {
            return Hooks.Sockets.TryGetValue(id, out var s) ? s : null;
        }
    }

    internal WebSocketRoute? Routed(long id)
    {
        lock (Hooks.Lock)
        {
            return Hooks.Routed.TryGetValue(id, out var r) ? r : null;
        }
    }

    internal async Task WsCallAsync(string f, JsonArray args)
    {
        var script = $"(a) => {{ if (window.__ts && window.__ts.{f}) window.__ts.{f}(...a); return null; }}";
        await EvaluateAsync<JsonNode?>(script, args).ConfigureAwait(false);
    }

    /// <summary>The page's running workers.</summary>
    public IReadOnlyList<IWorker> Workers
    {
        get
        {
            lock (Hooks.Lock)
            {
                return Hooks.Workers.Values.ToList();
            }
        }
    }

    internal Worker? WorkerById(long id)
    {
        lock (Hooks.Lock)
        {
            return Hooks.Workers.TryGetValue(id, out var w) ? w : null;
        }
    }

    /// <summary>Answer the page's WebSockets whose URL matches with <paramref name="handler"/> instead of the server (later routes go first).</summary>
    public async Task RouteWebSocketAsync(TextMatch url, Func<IWebSocketRoute, Task> handler)
    {
        var matcher = UrlMatcher.Of(url, s => ReplaceFirst(ResolveUrl(s), "http", "ws"));
        lock (Hooks.Lock)
        {
            Hooks.Routes.Insert(0, (matcher, handler));
        }
        const string on = "window.__ts && (window.__ts.wsRouting = true);";
        await AddInitScriptAsync(on).ConfigureAwait(false);
        if (PageIdOrNull != null)
        {
            await EvaluateAsync<JsonNode?>($"() => {{ {on} return null; }}").ConfigureAwait(false);
        }
    }

    public Task RouteWebSocketAsync(TextMatch url, Action<IWebSocketRoute> handler) =>
        RouteWebSocketAsync(url, r => { handler(r); return Task.CompletedTask; });

    static string ReplaceFirst(string s, string what, string with)
    {
        var i = s.IndexOf(what, StringComparison.Ordinal);
        return i < 0 ? s : s.Substring(0, i) + with + s.Substring(i + what.Length);
    }
}
