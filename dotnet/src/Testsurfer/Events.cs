using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>A console message from the page.</summary>
internal sealed class ConsoleMessage : IConsoleMessage
{
    internal ConsoleMessage(string type, string text, IReadOnlyList<JsonNode?> args, Worker? worker)
    {
        Type = type;
        Text = text;
        Args = args;
        Worker = worker;
    }

    /// <summary><c>log</c>, <c>info</c>, <c>warning</c>, <c>error</c> or <c>debug</c>.</summary>
    public string Type { get; }

    public string Text { get; }

    /// <summary>The arguments as JSON (null for what JSON cannot hold).</summary>
    public IReadOnlyList<JsonNode?> Args { get; }

    /// <summary>The worker that logged it, when a worker did.</summary>
    public Worker? Worker { get; }

    IWorker? IConsoleMessage.Worker => Worker;

    public override string ToString() => Text;
}

/// <summary>An uncaught error in the page.</summary>
public sealed class PageError
{
    internal PageError(string name, string message, string stack)
    {
        Name = name;
        Message = message;
        Stack = stack;
    }

    public string Name { get; }
    public string Message { get; }
    public string Stack { get; }

    public override string ToString() => $"{Name}: {Message}";
}

/// <summary>An <c>alert</c>, <c>confirm</c> or <c>prompt</c> the page opened. Answer it, or it is dismissed.</summary>
internal sealed class Dialog : IDialog
{
    readonly long _id;
    readonly Wire _wire;
    readonly string _sessionId;
    int _answered;

    internal Dialog(long id, string type, string message, string defaultValue, Wire wire, string sessionId, Page? page)
    {
        _id = id;
        Type = type;
        Message = message;
        DefaultValue = defaultValue;
        _wire = wire;
        _sessionId = sessionId;
        Page = page;
    }

    /// <summary><c>alert</c>, <c>confirm</c>, <c>prompt</c> or <c>beforeunload</c>.</summary>
    public string Type { get; }

    public string Message { get; }

    /// <summary>A prompt's default text.</summary>
    public string DefaultValue { get; }

    public Page? Page { get; }

    IPage? IDialog.Page => Page;

    async Task AnswerAsync(bool accept, string? text)
    {
        if (Interlocked.Exchange(ref _answered, 1) == 1)
        {
            throw TestsurferException.Usage("Cannot accept dialog which is already handled!");
        }
        var req = new WireRequest("vs_net_dialog").Arg(_id.ToString()).Arg(accept ? "accept" : "dismiss").Flag("session", _sessionId);
        if (text != null)
        {
            req.Flag("text", text);
        }
        await _wire.CallAsync(req).ConfigureAwait(false);
    }

    /// <summary>Accept (OK); a prompt gets <paramref name="promptText"/>, or its default.</summary>
    public Task AcceptAsync(string? promptText = null) => AnswerAsync(true, promptText);

    /// <summary>Dismiss (Cancel).</summary>
    public Task DismissAsync() => AnswerAsync(false, null);

    public override string ToString() => $"Dialog({Type} \"{Message}\")";
}

/// <summary>Something a page or context reported: its Playwright event name and payload.</summary>
internal sealed record Ev(string Name, object? Payload);

/// <summary>A registered route.</summary>
internal sealed class RouteEntry
{
    public required UrlMatcher Matcher;
    public required Func<IRoute, Task> Handler;
    /// <summary>Runs left; null for unlimited.</summary>
    public int? Times;
}

/// <summary>One page's (or the context's) waiters, logs, routes and bindings.</summary>
internal sealed class Emitter
{
    /// <summary>Kept per page, as Playwright keeps them.</summary>
    const int ConsoleCap = 200;
    const int RequestCap = 100;

    readonly object _lock = new();
    readonly List<(Func<Ev, bool> Test, TaskCompletionSource<Ev> Tcs)> _waiters = new();
    public readonly Dictionary<string, Func<JsonElement[], Task<object?>>> Bindings = new();
    public readonly List<RouteEntry> Routes = new();
    readonly List<ConsoleMessage> _console = new();
    readonly List<PageError> _errors = new();
    readonly List<Request> _requests = new();
    /// <summary><c>SetExtraHTTPHeadersAsync</c>, lowercase names.</summary>
    public SortedDictionary<string, string> ExtraHeaders = new(StringComparer.Ordinal);

    /// <summary>Raises the owner's public events.</summary>
    public Action<Ev>? Raise;

    public object Lock => _lock;

    /// <summary>Hand <paramref name="e"/> to waiters (once) and the owner's events.</summary>
    public void Deliver(Ev e)
    {
        List<TaskCompletionSource<Ev>> hits = new();
        lock (_lock)
        {
            for (var i = _waiters.Count - 1; i >= 0; i--)
            {
                var (test, tcs) = _waiters[i];
                if (tcs.Task.IsCompleted)
                {
                    _waiters.RemoveAt(i);
                    continue;
                }
                bool ok;
                try
                {
                    ok = test(e);
                }
                catch (Exception)
                {
                    ok = false;
                }
                if (ok)
                {
                    hits.Add(tcs);
                    _waiters.RemoveAt(i);
                }
            }
        }
        foreach (var t in hits)
        {
            t.TrySetResult(e);
        }
        try
        {
            Raise?.Invoke(e);
        }
        catch (Exception)
        {
            // A listener's failure is the listener's; the stream goes on.
        }
    }

    public Task<Ev> Waiter(Func<Ev, bool> test)
    {
        var tcs = new TaskCompletionSource<Ev>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            _waiters.Add((test, tcs));
        }
        return tcs.Task;
    }

    public void AddConsole(ConsoleMessage m) => Cap(_console, m, ConsoleCap);

    public void AddError(PageError e) => Cap(_errors, e, ConsoleCap);

    public void AddRequest(Request r) => Cap(_requests, r, RequestCap);

    void Cap<T>(List<T> list, T item, int cap)
    {
        lock (_lock)
        {
            list.Add(item);
            if (list.Count > cap)
            {
                list.RemoveAt(0);
            }
        }
    }

    public IReadOnlyList<ConsoleMessage> Console()
    {
        lock (_lock)
        {
            return _console.ToArray();
        }
    }

    public IReadOnlyList<PageError> Errors()
    {
        lock (_lock)
        {
            return _errors.ToArray();
        }
    }

    public IReadOnlyList<Request> Requests()
    {
        lock (_lock)
        {
            return _requests.ToArray();
        }
    }

    public bool HasRoutes()
    {
        lock (_lock)
        {
            return Routes.Count > 0;
        }
    }

    public bool HasExtraHeaders()
    {
        lock (_lock)
        {
            return ExtraHeaders.Count > 0;
        }
    }

    public SortedDictionary<string, string> ExtraHeadersCopy()
    {
        lock (_lock)
        {
            return new SortedDictionary<string, string>(ExtraHeaders, StringComparer.Ordinal);
        }
    }

    public void AddBinding(string name, Func<JsonElement[], Task<object?>> f)
    {
        lock (_lock)
        {
            if (Bindings.ContainsKey(name))
            {
                throw TestsurferException.Usage($"Function \"{name}\" has been already registered");
            }
            Bindings[name] = f;
        }
    }

    public Func<JsonElement[], Task<object?>>? Binding(string name)
    {
        lock (_lock)
        {
            return Bindings.TryGetValue(name, out var f) ? f : null;
        }
    }

    public void AddRoute(RouteEntry r)
    {
        lock (_lock)
        {
            Routes.Add(r);
        }
    }

    public void ClearRoutes()
    {
        lock (_lock)
        {
            Routes.Clear();
        }
    }

    /// <summary>Routes matching <paramref name="url"/>, the latest first, counting down their runs.</summary>
    public List<Func<IRoute, Task>> PickRoutes(string url)
    {
        lock (_lock)
        {
            var picked = new List<Func<IRoute, Task>>();
            for (var i = Routes.Count - 1; i >= 0; i--)
            {
                var r = Routes[i];
                if (r.Times == 0 || !r.Matcher.Matches(url))
                {
                    continue;
                }
                if (r.Times != null)
                {
                    r.Times--;
                }
                picked.Add(r.Handler);
            }
            Routes.RemoveAll(r => r.Times == 0);
            return picked;
        }
    }

    /// <summary>Await a waiter, failing after <paramref name="timeout"/> (zero: no limit).</summary>
    public static async Task<Ev> WaitAsync(Task<Ev> waiter, TimeSpan timeout, string what)
    {
        if (timeout <= TimeSpan.Zero)
        {
            return await waiter.ConfigureAwait(false);
        }
        var done = await Task.WhenAny(waiter, Task.Delay(timeout)).ConfigureAwait(false);
        if (done == waiter)
        {
            return await waiter.ConfigureAwait(false);
        }
        throw TestsurferException.Timeout($"{what}: Timeout {(long)timeout.TotalMilliseconds}ms exceeded while waiting for event");
    }
}

/// <summary>
/// The context side of events: its pages by id, the requests in flight,
/// routing. vibesurfer puts everything on the session's <c>vs_net_poll</c>
/// stream: network traffic, popups, closes and dialogs, and the page events
/// its shims record. A context reads it in one background loop and hands
/// each event to its page's waiters, events, logs, routes and bindings.
/// </summary>
internal sealed class Hub
{
    /// <summary>How long a stream read blocks in the daemon when nothing happens.</summary>
    const int PollWaitMs = 1000;

    readonly object _lock = new();
    readonly Dictionary<string, Page> _pages = new();
    /// <summary>Popups, which get their own navigation request only.</summary>
    readonly List<string> _popups = new();
    /// <summary>The popup whose navigation request comes next.</summary>
    string? _pendingPopup;
    readonly Dictionary<long, (Request Request, List<string> Owners)> _requests = new();
    int _routing;
    /// <summary>Where a redirect leads, to the request that redirected.</summary>
    readonly Dictionary<string, Request> _redirects = new();
    /// <summary>Each page's last main-document response (what <c>GotoAsync</c> returns).</summary>
    readonly Dictionary<string, Response> _lastNav = new();
    static long _swSeq = 1L << 62;

    public readonly Emitter State = new();

    public void Register(string pageId, Page page)
    {
        lock (_lock)
        {
            _pages[pageId] = page;
        }
    }

    public Page? PageById(string id)
    {
        lock (_lock)
        {
            return _pages.TryGetValue(id, out var p) ? p : null;
        }
    }

    public void ForgetNav(string id)
    {
        lock (_lock)
        {
            _lastNav.Remove(id);
        }
    }

    public Response? LastNav(string id)
    {
        lock (_lock)
        {
            return _lastNav.TryGetValue(id, out var r) ? r : null;
        }
    }

    /// <summary>Pages that get session-wide network events: every non-popup page.</summary>
    List<(string Id, Page Page)> NetPages()
    {
        lock (_lock)
        {
            return _pages.Where(kv => !_popups.Contains(kv.Key)).Select(kv => (kv.Key, kv.Value)).ToList();
        }
    }

    List<Page> AllPages()
    {
        lock (_lock)
        {
            return _pages.Values.ToList();
        }
    }

    bool AnyRoutes() => AllPages().Any(p => p.Events.HasRoutes()) || State.HasRoutes();

    bool AnyExtraHeaders() => AllPages().Any(p => p.Events.HasExtraHeaders()) || State.HasExtraHeaders();

    /// <summary>The context's extra headers, then the pages'.</summary>
    SortedDictionary<string, string> ExtraHeaders(IEnumerable<Page> pages)
    {
        var o = State.ExtraHeadersCopy();
        foreach (var p in pages)
        {
            foreach (var (k, v) in p.Events.ExtraHeadersCopy())
            {
                o[k] = v;
            }
        }
        return o;
    }

    /// <summary>Hold requests while any route or extra header exists.</summary>
    public async Task SyncRoutingAsync(Wire wire, string sessionId)
    {
        var want = AnyRoutes() || AnyExtraHeaders();
        var was = Interlocked.Exchange(ref _routing, want ? 1 : 0) == 1;
        if (was != want)
        {
            await wire.CallAsync(new WireRequest("vs_net_route").Arg(want ? "on" : "off").Flag("session", sessionId)).ConfigureAwait(false);
        }
    }

    bool Routing => Volatile.Read(ref _routing) == 1;

    /// <summary>Start reading the context's stream.</summary>
    public static void Start(BrowserContext ctx)
    {
        var weak = new WeakReference<BrowserContext>(ctx);
        var wire = ctx.Browser.Wire;
        var session = ctx.SessionId;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                if (!weak.TryGetTarget(out var c) || c.IsClosedInternal)
                {
                    break;
                }
                c = null;
                WireResponse resp;
                try
                {
                    resp = await wire.CallAsync(new WireRequest("vs_net_poll").Flag("session", session).Flag("wait-ms", PollWaitMs.ToString())).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    await Task.Delay(100).ConfigureAwait(false);
                    continue;
                }
                if (!weak.TryGetTarget(out var ctx2))
                {
                    break;
                }
                foreach (var ev in Net.ParseStream(resp.Body))
                {
                    try
                    {
                        ctx2.Hub.Dispatch(ctx2, ev);
                    }
                    catch (Exception)
                    {
                        // One bad event does not stop the stream.
                    }
                }
            }
        });
    }

    void Dispatch(BrowserContext ctx, StreamEvent ev)
    {
        switch (ev)
        {
            case StreamEvent.Ev e:
                if (PageById(e.Page) is { } p)
                {
                    foreach (var x in e.Events)
                    {
                        if (x != null)
                        {
                            PageEvents.Handle(p, x);
                        }
                    }
                }
                break;
            case StreamEvent.Req r:
                OnRequestLine(ctx, r);
                break;
            case StreamEvent.Res r:
                OnResponse(r);
                break;
            case StreamEvent.Fin f:
            {
                (Request, List<string>) entry;
                lock (_lock)
                {
                    if (!_requests.Remove(f.Id, out entry))
                    {
                        break;
                    }
                }
                DeliverTo(entry.Item2, new Ev("requestfinished", entry.Item1));
                break;
            }
            case StreamEvent.Fail f:
            {
                (Request, List<string>) entry;
                lock (_lock)
                {
                    if (!_requests.Remove(f.Id, out entry))
                    {
                        break;
                    }
                }
                entry.Item1.SetFailure(f.Error, keepFirst: true);
                DeliverTo(entry.Item2, new Ev("requestfailed", entry.Item1));
                break;
            }
            case StreamEvent.PageOpened po:
                OnPopup(ctx, po.Opener, po.Page, po.Url);
                break;
            case StreamEvent.Close c:
                if (PageById(c.Page) is { } closed)
                {
                    closed.MarkClosed();
                    closed.Events.Deliver(new Ev("close", closed));
                }
                break;
            case StreamEvent.Crash c:
                if (PageById(c.Page) is { } crashed)
                {
                    crashed.Events.Deliver(new Ev("crash", crashed));
                }
                break;
            case StreamEvent.Dialog d:
                if (PageById(d.Page) is { } dp)
                {
                    var dialog = new Dialog(d.Id, d.Kind, d.Message, d.Default, ctx.Browser.Wire, ctx.SessionId, dp);
                    dp.OnDialog(dialog);
                }
                break;
            case StreamEvent.Download d:
                if (PageById(d.Page) is { } owner)
                {
                    owner.Events.Deliver(new Ev("download", new Download(owner, d.Id, d.Filename, d.Size, d.Mime, d.Url, d.Error)));
                }
                break;
            case StreamEvent.Sw s:
                ServiceWorkerResponse(ctx, s.Info);
                break;
        }
    }

    void OnRequestLine(BrowserContext ctx, StreamEvent.Req r)
    {
        // A popup's own navigation goes to the popup; the rest to every other page.
        string? popup = null;
        if (r.Nav && r.MainFrame)
        {
            lock (_lock)
            {
                popup = _pendingPopup;
                _pendingPopup = null;
            }
        }
        List<(string Id, Page Page)> owners;
        if (popup != null && PageById(popup) is { } pp)
        {
            owners = new List<(string, Page)> { (popup, pp) };
        }
        else
        {
            owners = NetPages();
        }
        // Extra headers are part of the request, as handlers and listeners see it.
        var extra = ExtraHeaders(owners.Select(o => o.Page));
        var extended = extra.Count > 0;
        foreach (var (k, v) in extra)
        {
            r.Headers[k] = v;
        }
        // A hop of a redirect already reported: linked, and let through without routes.
        Request? from;
        lock (_lock)
        {
            _redirects.Remove(r.Url, out from);
        }
        var request = new Request(r.Id, r.Url, r.Method, r.Headers, r.Body, r.Kind, r.Nav, r.MainFrame, from, ctx.Browser.Wire, ctx.SessionId);
        if (from != null)
        {
            from.RedirectedTo = request;
        }
        lock (_lock)
        {
            _requests[request.Id] = (request, owners.Select(o => o.Id).ToList());
        }
        foreach (var (_, p) in owners)
        {
            p.Events.AddRequest(request);
            p.Events.Deliver(new Ev("request", request));
        }
        State.Deliver(new Ev("request", request));
        if (Routing)
        {
            var pages = from != null ? new List<Page>() : owners.Select(o => o.Page).ToList();
            var skip = from != null;
            _ = Task.Run(() => RouteAsync(ctx, request, pages, skip, extended));
        }
    }

    void OnResponse(StreamEvent.Res r)
    {
        (Request Request, List<string> Owners) entry;
        lock (_lock)
        {
            if (!_requests.TryGetValue(r.Id, out entry))
            {
                return;
            }
        }
        var response = new Response(r.Id, r.Url, r.Status, r.Reason, r.Headers, false, entry.Request, null);
        entry.Request.CurrentResponse = response;
        if (r.Status >= 300 && r.Status < 400)
        {
            if (r.Headers.TryGetValue("location", out var loc))
            {
                var next = Page.ResolveAgainst(response.Url, loc);
                lock (_lock)
                {
                    _redirects[next] = entry.Request;
                }
            }
        }
        else if (entry.Request.IsNavigationRequest && entry.Request.MainFrame)
        {
            lock (_lock)
            {
                foreach (var o in entry.Owners)
                {
                    _lastNav[o] = response;
                }
            }
        }
        DeliverTo(entry.Owners, new Ev("response", response));
    }

    /// <summary>A page the daemon opened as a popup: adopted, linked to its opener, and delivered to the opener and the context.</summary>
    void OnPopup(BrowserContext ctx, string opener, string pageId, string url)
    {
        var popup = Page.Adopt(ctx, pageId, url);
        lock (_lock)
        {
            _popups.Add(pageId);
            _pendingPopup = pageId;
        }
        ctx.Remember(popup);
        if (PageById(opener) is { } o)
        {
            popup.OpenerPage = o;
            o.Events.Deliver(new Ev("popup", popup));
        }
        State.Deliver(new Ev("page", popup));
    }

    /// <summary>A response a service worker built: a request and its response, body included, for every non-popup page.</summary>
    void ServiceWorkerResponse(BrowserContext ctx, JsonNode? info)
    {
        string Text(string k) => Serialize.Str(info?[k]) ?? "";
        SortedDictionary<string, string> Headers(string k)
        {
            var h = new SortedDictionary<string, string>(StringComparer.Ordinal);
            if (info?[k] is JsonArray a)
            {
                foreach (var p in a.OfType<JsonArray>())
                {
                    if (Serialize.Str(p[0]) is { } name && Serialize.Str(p[1]) is { } value)
                    {
                        h[name.ToLowerInvariant()] = value;
                    }
                }
            }
            return h;
        }
        var id = Interlocked.Increment(ref _swSeq);
        var request = new Request(id, Text("url"), Text("method"), Headers("headers"), null, "fetch", false, true, null, ctx.Browser.Wire, ctx.SessionId);
        var status = (int)(Serialize.Long(info?["status"]) ?? 200);
        var response = new Response(id, Text("url"), status, Text("statusText"), Headers("responseHeaders"), true, request, Net.Unb64(Text("body")));
        request.CurrentResponse = response;
        var owners = NetPages().Select(o => o.Id).ToList();
        DeliverTo(owners, new Ev("request", request));
        DeliverTo(owners, new Ev("response", response));
        DeliverTo(owners, new Ev("requestfinished", request));
    }

    void DeliverTo(IEnumerable<string> owners, Ev e)
    {
        foreach (var id in owners)
        {
            PageById(id)?.Events.Deliver(e);
        }
        State.Deliver(e);
    }

    /// <summary>
    /// Run the routes for a held request: the owning pages' first, then the
    /// context's; with none deciding, it continues. A redirect hop skips them.
    /// Extra headers go on whichever way it continues.
    /// </summary>
    static async Task RouteAsync(BrowserContext ctx, Request request, List<Page> pages, bool skipRoutes, bool extended)
    {
        var fallthrough = new Overrides { Headers = extended ? request.HeadersSorted : null };
        var states = skipRoutes ? new List<Emitter>() : pages.Select(p => p.Events).Append(ctx.Hub.State).ToList();
        foreach (var state in states)
        {
            // Later routes take precedence, as in Playwright.
            foreach (var handler in state.PickRoutes(request.Url))
            {
                var route = new Route(request, fallthrough.Clone());
                Exception? failed = null;
                try
                {
                    await handler(route).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    failed = e;
                }
                switch (route.State)
                {
                    case Settled.FellBack:
                        fallthrough = route.Fallthrough;
                        break;
                    case Settled.Decided:
                        return;
                    default:
                        // Returned without deciding: the request waits, as in
                        // Playwright, unless the handler failed.
                        if (failed != null)
                        {
                            try
                            {
                                await route.AbortAsync().ConfigureAwait(false);
                            }
                            catch (Exception)
                            {
                            }
                        }
                        return;
                }
            }
        }
        try
        {
            await new Route(request, fallthrough).ContinueAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>The page script that defines binding <paramref name="name"/> (calls go through the shims' queue).</summary>
    public static string BindingScript(string name)
    {
        var n = Serialize.Quote(name);
        return "(function(){if(window.top!==window)return;var ts=window.__ts;if(!ts)return;"
            + $"window[{n}]=function(){{var args=[].slice.call(arguments);return new Promise(function(res,rej){{"
            + "var id='b'+(++ts.seq);ts.wait[id]=function(d){if(d.ok)res(d.v);else rej(new Error(d.e));};"
            + "var enc;try{enc=JSON.parse(JSON.stringify(args));}catch(e){enc=[];}"
            + $"ts.ev.push({{t:'call',id:id,name:{n},args:enc}});}});}};}})();";
    }
}

/// <summary>Page events the shims recorded.</summary>
internal static class PageEvents
{
    public static void Handle(Page page, JsonNode e)
    {
        if (HookEvents.HookEvent(page, e))
        {
            return;
        }
        var state = page.Events;
        switch (Serialize.Str(e["t"]) ?? "")
        {
            case "console":
            {
                var args = (e["args"] as JsonArray)?.Select(x => x?["v"]?.DeepClone()).ToList() ?? new List<JsonNode?>();
                var workerId = Serialize.Long(e["worker"]);
                var m = new ConsoleMessage(Serialize.Str(e["type"]) ?? "log", Serialize.Str(e["text"]) ?? "", args,
                    workerId is { } w ? page.WorkerById(w) : null);
                state.AddConsole(m);
                state.Deliver(new Ev("console", m));
                break;
            }
            case "pageerror":
            {
                var err = new PageError(Serialize.Str(e["name"]) ?? "Error", Serialize.Str(e["message"]) ?? "", Serialize.Str(e["stack"]) ?? "");
                state.AddError(err);
                state.Deliver(new Ev("pageerror", err));
                break;
            }
            case "nav":
            {
                var url = Serialize.Str(e["url"]) ?? "";
                page.NoteLocation(url);
                state.Deliver(new Ev("framenavigated", url));
                break;
            }
            case "domcontentloaded":
                state.Deliver(new Ev("domcontentloaded", page));
                break;
            case "load":
                state.Deliver(new Ev("load", page));
                break;
            case "call":
            {
                var name = Serialize.Str(e["name"]) ?? "";
                var id = Serialize.ToJson(e["id"]);
                var args = (e["args"] as JsonArray)?.Select(x => JsonSerializer.SerializeToElement(x, Serialize.Relaxed)).ToArray() ?? Array.Empty<JsonElement>();
                var binding = state.Binding(name) ?? page.Context.Hub.State.Binding(name);
                _ = Task.Run(async () =>
                {
                    JsonObject d;
                    if (binding == null)
                    {
                        d = new JsonObject { ["ok"] = true };
                    }
                    else
                    {
                        try
                        {
                            var v = await binding(args).ConfigureAwait(false);
                            d = v == null ? new JsonObject { ["ok"] = true } : new JsonObject { ["ok"] = true, ["v"] = Serialize.Plain(v) };
                        }
                        catch (Exception ex)
                        {
                            d = new JsonObject { ["ok"] = false, ["e"] = ex.Message };
                        }
                    }
                    try
                    {
                        await page.EngineCallAsync($"window.__ts ? window.__ts.settle({id}, {Serialize.ToJson(d)}) : 'gone'").ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                    }
                });
                break;
            }
            // In proxy mode the stream reports every request; the shims' copies would double them.
            case "request":
            case "response":
            case "requestfailed":
                break;
            default:
                state.Deliver(new Ev("other", e.DeepClone()));
                break;
        }
    }
}
