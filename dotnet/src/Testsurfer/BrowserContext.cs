using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>A set of pages sharing cookies and storage: a vibesurfer session.</summary>
internal sealed partial class BrowserContext : IBrowserContext
{
    readonly object _lock = new();
    /// <summary>Opened for this context, so closing it closes the session.</summary>
    readonly bool _own;
    readonly List<Page> _pages = new();
    readonly List<string> _initScripts = new();
    /// <summary>Permissions granted so far (<c>GrantPermissionsAsync</c> adds to them).</summary>
    readonly List<string> _granted = new();
    int _closed;
    /// <summary>A HAR is recording; <c>CloseAsync</c> writes it.</summary>
    bool _recordingHar;
    /// <summary>For a persistent context: the file its state goes to on close.</summary>
    string? _persistFile;

    BrowserContext(Browser browser, string sessionId, bool own, bool events, string? recordVideoDir, int? recordVideoWidth)
    {
        Browser = browser;
        SessionId = sessionId;
        _own = own;
        HasEvents = events;
        RecordVideoDir = recordVideoDir;
        RecordVideoWidth = recordVideoWidth;
        Hub.State.Raise = RaiseEvent;
        Clock = new Clock(null, this);
        Tracing = new Tracing(this);
        APIRequest = new APIRequestContext(browser, this, null, browser.Options.BaseURL, null, false);
    }

    internal static async Task<BrowserContext> OpenAsync(Browser browser, BrowserNewContextOptions options)
    {
        var req = new WireRequest("vs_session_open");
        var intercept = options.Intercept && options.Isolated;
        if (options.Isolated)
        {
            req.Flag("isolated");
        }
        if (intercept)
        {
            // Popups open as their own pages, and page events reach the same stream as the network's.
            req.Flag("intercept").Flag("popups").Flag("events");
            if (options.IgnoreHTTPSErrors)
            {
                req.Flag("ignore-https-errors");
            }
        }
        var resp = await browser.Wire.CallAsync(req).ConfigureAwait(false);
        var sessionId = resp.Body.FirstOrDefault() ?? throw TestsurferException.Connection("vs_session_open returned no session id");
        var ctx = new BrowserContext(browser, sessionId, true, intercept, options.RecordVideoDir, options.RecordVideoSize?.Width);
        lock (ctx._lock)
        {
            ctx._granted.AddRange(options.Permissions ?? Enumerable.Empty<string>());
        }
        if (intercept)
        {
            Hub.Start(ctx);
        }
        await ctx.EmulateAsync(Emulation.Initial(options)).ConfigureAwait(false);
        var state = options.StorageState != null ? StorageState.Parse(options.StorageState)
            : options.StorageStatePath != null ? StorageState.Load(options.StorageStatePath) : null;
        if (state != null)
        {
            await ctx.ApplyStorageStateAsync(state).ConfigureAwait(false);
        }
        if (options.RecordHarPath != null)
        {
            await ctx.StartHarAsync(options.RecordHarPath, options.RecordHarUrlFilter, options.RecordHarContent).ConfigureAwait(false);
            ctx._recordingHar = true;
        }
        return ctx;
    }

    /// <summary>The browser's own session as a context.</summary>
    internal static BrowserContext Shared(Browser browser) => new(browser, browser.SessionId, false, false, null, null);

    internal void MakePersistent(string file) => _persistFile = file;

    /// <summary>The browser this context belongs to.</summary>
    public Browser Browser { get; }

    internal string SessionId { get; }

    /// <summary>Events and routes work (an intercepting session with page events).</summary>
    internal bool HasEvents { get; }

    internal readonly Hub Hub = new();

    internal string? RecordVideoDir { get; }

    internal int? RecordVideoWidth { get; }

    internal bool IsClosedInternal => Volatile.Read(ref _closed) == 1;

    /// <summary>Fake time for every page of the context.</summary>
    public Clock Clock { get; }

    /// <summary>Trace the context's actions, screenshots and network.</summary>
    public Tracing Tracing { get; }

    /// <summary>API requests that share this context's cookies.</summary>
    public APIRequestContext APIRequest { get; }

    IBrowser IBrowserContext.Browser => Browser;

    IClock IBrowserContext.Clock => Clock;

    ITracing IBrowserContext.Tracing => Tracing;

    IAPIRequestContext IBrowserContext.APIRequest => APIRequest;

    public event EventHandler<IPage>? Page;
    public event EventHandler<IRequest>? Request;
    public event EventHandler<IResponse>? Response;
    public event EventHandler<IRequest>? RequestFinished;
    public event EventHandler<IRequest>? RequestFailed;

    void RaiseEvent(Ev e)
    {
        switch (e.Name)
        {
            case "page": Fire(Page, (IPage)e.Payload!); break;
            case "request": Fire(Request, (IRequest)e.Payload!); break;
            case "response": Fire(Response, (IResponse)e.Payload!); break;
            case "requestfinished": Fire(RequestFinished, (IRequest)e.Payload!); break;
            case "requestfailed": Fire(RequestFailed, (IRequest)e.Payload!); break;
        }
    }

    void Fire<T>(EventHandler<T>? handler, T payload)
    {
        if (handler == null)
        {
            return;
        }
        foreach (var d in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler<T>)d)(this, payload);
            }
            catch (Exception)
            {
            }
        }
    }

    void NeedEvents(string what)
    {
        if (!HasEvents)
        {
            throw TestsurferException.Usage($"{what} needs an intercepting context (the default BrowserNewContextOptions)");
        }
    }

    /// <summary>Keep a page the context did not open itself (a popup).</summary>
    internal void Remember(Page page)
    {
        lock (_lock)
        {
            _pages.Add(page);
        }
    }

    internal List<string> InitScripts()
    {
        lock (_lock)
        {
            return _initScripts.ToList();
        }
    }

    /// <summary>A new page; <c>GotoAsync</c> loads a URL.</summary>
    public Task<IPage> NewPageAsync() => Task.FromResult<IPage>(NewPageConcrete());

    internal Page NewPageConcrete()
    {
        var page = new Page(this, null, "about:blank");
        lock (_lock)
        {
            _pages.Add(page);
        }
        return page;
    }

    internal List<Page> PagesList()
    {
        lock (_lock)
        {
            _pages.RemoveAll(p => p.IsClosed);
            return _pages.ToList();
        }
    }

    /// <summary>The pages open in this context, popups included.</summary>
    public IReadOnlyList<IPage> Pages => PagesList();

    /// <summary>A script every page of the context runs at the start of each document, before the page's own.</summary>
    public async Task AddInitScriptAsync(string script)
    {
        lock (_lock)
        {
            _initScripts.Add(script);
        }
        foreach (var p in PagesList())
        {
            await p.InstallInitScriptAsync(script).ConfigureAwait(false);
        }
    }

    /// <summary>Make <c>name(...args)</c> in every page call <paramref name="callback"/> here, as Playwright's <c>exposeFunction</c>.</summary>
    public async Task ExposeFunctionAsync(string name, Func<JsonElement[], Task<object?>> callback)
    {
        NeedEvents("context.exposeFunction");
        Hub.State.AddBinding(name, callback);
        var script = Hub.BindingScript(name);
        await AddInitScriptAsync(script).ConfigureAwait(false);
        foreach (var p in PagesList())
        {
            try
            {
                await p.EvaluateAsync<JsonNode?>($"({script}, 0)").ConfigureAwait(false);
            }
            catch (TestsurferException)
            {
            }
        }
    }

    public Task ExposeFunctionAsync<TResult>(string name, Func<TResult> callback) =>
        ExposeFunctionAsync(name, _ => Binding.Result(callback()));

    public Task ExposeFunctionAsync<T1, TResult>(string name, Func<T1, TResult> callback) =>
        ExposeFunctionAsync(name, a => Binding.Result(callback(Binding.Arg<T1>(a, 0))));

    public Task ExposeFunctionAsync<T1, T2, TResult>(string name, Func<T1, T2, TResult> callback) =>
        ExposeFunctionAsync(name, a => Binding.Result(callback(Binding.Arg<T1>(a, 0), Binding.Arg<T2>(a, 1))));

    public Task ExposeFunctionAsync<T1, T2, T3, TResult>(string name, Func<T1, T2, T3, TResult> callback) =>
        ExposeFunctionAsync(name, a => Binding.Result(callback(Binding.Arg<T1>(a, 0), Binding.Arg<T2>(a, 1), Binding.Arg<T3>(a, 2))));

    /// <summary>Answer every request of the context's pages whose URL matches with <paramref name="handler"/>.</summary>
    public Task RouteAsync(TextMatch url, Func<IRoute, Task> handler, PageRouteOptions? options = null) =>
        AddRouteAsync(UrlMatcher.Of(url, s => Testsurfer.Page.ResolveAgainst(Browser.Options.BaseURL, s)), handler, options);

    public Task RouteAsync(TextMatch url, Action<IRoute> handler, PageRouteOptions? options = null) =>
        RouteAsync(url, r => { handler(r); return Task.CompletedTask; }, options);

    public Task RouteAsync(Func<string, bool> url, Func<IRoute, Task> handler, PageRouteOptions? options = null) =>
        AddRouteAsync(UrlMatcher.Of(url), handler, options);

    async Task AddRouteAsync(UrlMatcher matcher, Func<IRoute, Task> handler, PageRouteOptions? options)
    {
        NeedEvents("context.route");
        Hub.State.AddRoute(new RouteEntry { Matcher = matcher, Handler = handler, Times = options?.Times });
        await Hub.SyncRoutingAsync(Browser.Wire, SessionId).ConfigureAwait(false);
    }

    /// <summary>Remove every route of the context.</summary>
    public async Task UnrouteAllAsync()
    {
        Hub.State.ClearRoutes();
        await Hub.SyncRoutingAsync(Browser.Wire, SessionId).ConfigureAwait(false);
    }

    /// <summary>The next page opened in the context. Call before the action that opens it.</summary>
    public async Task<IPage> WaitForPageAsync(WaitForEventOptions<IPage>? options = null)
    {
        var pred = options?.Predicate;
        var waiter = Hub.State.Waiter(e => e.Name == "page" && e.Payload is IPage p && (pred == null || pred(p)));
        var timeout = options?.Timeout is { } t ? TimeSpan.FromMilliseconds(t) : Browser.DefaultTimeouts.Action;
        var ev = await Emitter.WaitAsync(waiter, timeout, "browserContext.waitForEvent").ConfigureAwait(false);
        return (IPage)ev.Payload!;
    }

    public async Task<IPage> RunAndWaitForPageAsync(Func<Task> action, WaitForEventOptions<IPage>? options = null)
    {
        var wait = WaitForPageAsync(options);
        await action().ConfigureAwait(false);
        return await wait.ConfigureAwait(false);
    }

    /// <summary>Close every page, and the context's session with its cookies and storage.</summary>
    public async Task CloseAsync()
    {
        if (_persistFile is { } file)
        {
            _persistFile = null;
            // Save the state to the directory, then close the context and the browser.
            try
            {
                var state = await StorageStateObjectAsync().ConfigureAwait(false);
                state.Cookies = state.Cookies.Where(c => c.Expires > 0).ToList();
                state.Save(file);
            }
            catch (TestsurferException e) when (e.Kind != ErrorKind.Usage)
            {
            }
            await CloseContextAsync().ConfigureAwait(false);
            await Browser.CloseAsync().ConfigureAwait(false);
            return;
        }
        await CloseContextAsync().ConfigureAwait(false);
    }

    async Task CloseContextAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1)
        {
            return;
        }
        List<Page> pages;
        lock (_lock)
        {
            pages = _pages.ToList();
            _pages.Clear();
        }
        foreach (var p in pages)
        {
            try
            {
                await p.CloseAsync().ConfigureAwait(false);
            }
            catch (TestsurferException)
            {
            }
        }
        if (_recordingHar)
        {
            _recordingHar = false;
            await StopHarAsync().ConfigureAwait(false);
        }
        if (_own)
        {
            try
            {
                await Browser.Wire.CallAsync(new WireRequest("vs_session_close").Arg(SessionId)).ConfigureAwait(false);
            }
            catch (TestsurferException)
            {
            }
            Browser.Forget(this);
        }
    }

    public async ValueTask DisposeAsync() => await CloseAsync().ConfigureAwait(false);

    // --- HAR ----------------------------------------------------------

    Task HarAsync(WireRequest req) => Browser.Wire.CallAsync(req.Flag("session", SessionId));

    async Task StartHarAsync(string path, string? urlFilter, HarContentPolicy? content)
    {
        var req = new WireRequest("vs_net_har").Arg("record").Arg(path);
        if (urlFilter != null)
        {
            req.Flag("url-filter", urlFilter);
        }
        if (content is { } c)
        {
            req.Flag("content", c.ToString().ToLowerInvariant());
        }
        await HarAsync(req).ConfigureAwait(false);
    }

    /// <summary>Write the HAR the context is recording (closing it does too).</summary>
    async Task StopHarAsync() => await HarAsync(new WireRequest("vs_net_har").Arg("stop")).ConfigureAwait(false);

    /// <summary>Answer the context's requests from a HAR file, before any route.</summary>
    public async Task RouteFromHARAsync(string har, RouteFromHAROptions? options = null)
    {
        var req = new WireRequest("vs_net_har").Arg("replay").Arg(har);
        if (options?.Url != null)
        {
            req.Flag("url", options.Url);
        }
        if (options?.NotFound == HarNotFound.Fallback)
        {
            req.Flag("not-found", "fallback");
        }
        await HarAsync(req).ConfigureAwait(false);
    }
}

/// <summary>A context's tracing (Playwright's <c>context.Tracing</c>), recorded by the daemon (<c>vs_trace</c>).</summary>
internal sealed class Tracing : ITracing
{
    readonly BrowserContext _ctx;

    internal Tracing(BrowserContext ctx)
    {
        _ctx = ctx;
    }

    async Task CallAsync(WireRequest req) => await _ctx.Browser.Wire.CallAsync(req.Flag("session", _ctx.SessionId)).ConfigureAwait(false);

    public Task StartAsync(TracingStartOptions? options = null)
    {
        var req = new WireRequest("vs_trace").Arg("start");
        if (options?.Screenshots == true)
        {
            req.Flag("screenshots");
        }
        if (options?.Snapshots == true)
        {
            req.Flag("snapshots");
        }
        if (options?.Title != null)
        {
            req.Flag("title", options.Title);
        }
        return CallAsync(req);
    }

    /// <summary>Write the trace zip (open it with <c>npx playwright show-trace</c>) and stop.</summary>
    public Task StopAsync(TracingStopOptions? options = null)
    {
        var req = new WireRequest("vs_trace").Arg("stop");
        if (options?.Path != null)
        {
            req.Arg(options.Path);
        }
        return CallAsync(req);
    }

    /// <summary>Write the trace so far and go on with a new chunk.</summary>
    public Task StopChunkAsync(TracingStopOptions? options = null)
    {
        var req = new WireRequest("vs_trace").Arg("chunk");
        if (options?.Path != null)
        {
            req.Arg(options.Path);
        }
        return CallAsync(req);
    }

    /// <summary>Nest the calls until <see cref="GroupEndAsync"/> under <paramref name="name"/>.</summary>
    public Task GroupAsync(string name, TracingGroupOptions? options = null) => CallAsync(new WireRequest("vs_trace").Arg("group").Arg(name));

    public Task GroupEndAsync() => CallAsync(new WireRequest("vs_trace").Arg("group-end"));
}
