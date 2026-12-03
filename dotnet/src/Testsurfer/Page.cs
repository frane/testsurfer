using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>Default waits, as Playwright's test runner sets them.</summary>
internal struct Timeouts
{
    public TimeSpan Action;
    public TimeSpan Expect;
    public TimeSpan Navigation;
}

/// <summary>One page (a web view) in a context.</summary>
internal sealed partial class Page : IPage
{
    /// <summary>How long <c>GotoAsync</c> waits for the stream reader to hand over the document's response.</summary>
    static readonly TimeSpan NavResponseGrace = TimeSpan.FromSeconds(1);

    internal readonly Wire Wire;
    internal readonly string SessionId;
    readonly object _lock = new();
    Timeouts _timeouts;
    internal readonly InputMode InputModeValue;
    internal readonly string? BaseUrl;
    internal string TestIdAttribute;
    ViewportSize? _viewport;
    readonly float _dpr;
    /// <summary>The web view, once opened (<c>GotoAsync</c>, or first use).</summary>
    readonly SemaphoreSlim _slot = new(1, 1);
    string? _pageId;
    /// <summary>The last state token the daemon handed out for this page.</summary>
    string _token = "";
    /// <summary>location.href as of the last call into the page.</summary>
    string _lastHref;
    volatile bool _closed;
    /// <summary>Listeners, waiters, logs, routes and bindings.</summary>
    internal readonly Emitter Events = new();
    /// <summary>Document-start scripts of this page (the context's come first).</summary>
    readonly List<string> _initScripts = new();

    internal Page(BrowserContext context, string? pageId, string url)
    {
        Context = context;
        var browser = context.Browser;
        var o = browser.Options;
        Wire = browser.Wire;
        SessionId = context.SessionId;
        _timeouts = browser.DefaultTimeouts;
        InputModeValue = o.InputMode;
        BaseUrl = o.BaseURL;
        TestIdAttribute = o.TestIdAttribute ?? "data-testid";
        _viewport = o.NoViewport ? null : o.ViewportSize ?? new ViewportSize { Width = 1280, Height = 720 };
        _dpr = o.DeviceScaleFactor ?? 1f;
        _pageId = pageId;
        _lastHref = url;
        Events.Raise = RaiseEvent;
        Keyboard = new Keyboard(this);
        Mouse = new Mouse(this);
        Clock = new Clock(this, null);
        LocalStorage = new WebStorage(this, "localStorage");
        SessionStorage = new WebStorage(this, "sessionStorage");
    }

    /// <summary>A page the daemon opened on its own (a popup), already at <paramref name="url"/>.</summary>
    internal static Page Adopt(BrowserContext context, string pageId, string url)
    {
        var page = new Page(context, pageId, url);
        context.Hub.Register(pageId, page);
        return page;
    }

    /// <summary>The context this page belongs to.</summary>
    public BrowserContext Context { get; }

    /// <summary>The page that opened this one, for a popup.</summary>
    internal Page? OpenerPage { get; set; }

    IBrowserContext IPage.Context => Context;

    IKeyboard IPage.Keyboard => Keyboard;

    IMouse IPage.Mouse => Mouse;

    IClock IPage.Clock => Clock;

    IWebStorage IPage.LocalStorage => LocalStorage;

    IWebStorage IPage.SessionStorage => SessionStorage;

    IAPIRequestContext IPage.APIRequest => APIRequest;

    /// <summary>The page that opened this one, for a popup; null otherwise.</summary>
    public Task<IPage?> OpenerAsync() => Task.FromResult<IPage?>(OpenerPage);

    public Keyboard Keyboard { get; }

    public Mouse Mouse { get; }

    /// <summary>Fake time for this page.</summary>
    public Clock Clock { get; }

    /// <summary>The page's localStorage, for its current origin.</summary>
    public WebStorage LocalStorage { get; }

    /// <summary>The page's sessionStorage, for its current origin.</summary>
    public WebStorage SessionStorage { get; }

    /// <summary>API requests that share the page's context cookies.</summary>
    public APIRequestContext APIRequest => Context.APIRequest;

    internal Timeouts CurrentTimeouts
    {
        get
        {
            lock (_lock)
            {
                return _timeouts;
            }
        }
    }

    internal void NoteLocation(string href)
    {
        lock (_lock)
        {
            _lastHref = href;
        }
    }

    internal string Token
    {
        get
        {
            lock (_lock)
            {
                return _token;
            }
        }
        set
        {
            lock (_lock)
            {
                _token = value;
            }
        }
    }

    internal string? PageIdOrNull
    {
        get
        {
            lock (_lock)
            {
                return _pageId;
            }
        }
    }

    /// <summary>The page id, opening a blank web view if the page has none yet.</summary>
    internal async Task<string> EnsureOpenAsync()
    {
        await _slot.WaitAsync().ConfigureAwait(false);
        try
        {
            if (PageIdOrNull is { } id)
            {
                return id;
            }
            if (_closed)
            {
                throw TestsurferException.Usage("Target page, context or browser has been closed");
            }
            id = await OpenViewAsync("about:blank").ConfigureAwait(false);
            SetPageId(id);
            return id;
        }
        finally
        {
            _slot.Release();
        }
    }

    void SetPageId(string? id)
    {
        lock (_lock)
        {
            _pageId = id;
        }
    }

    /// <summary>The context's init scripts, then this page's.</summary>
    List<string> AllInitScripts()
    {
        var all = Context.InitScripts();
        lock (_lock)
        {
            all.AddRange(_initScripts);
        }
        return all;
    }

    /// <summary>
    /// Open a web view at <paramref name="url"/>, sized to the page's viewport.
    /// Init scripts must be in place before the first document, so a page with
    /// any opens blank, installs them, then loads.
    /// </summary>
    async Task<string> OpenViewAsync(string url)
    {
        var scripts = AllInitScripts();
        var first = scripts.Count == 0 ? url : "about:blank";
        var resp = await Wire.CallAsync(new WireRequest("vs_open").Arg(first).Flag("session", SessionId)).ConfigureAwait(false);
        var id = resp.Body.FirstOrDefault() ?? throw new TestsurferException(ErrorKind.Daemon, $"vs_open returned no page id for {url}");
        Token = resp.Token;
        Context.Hub.Register(id, this);
        await ApplyViewportAsync(id).ConfigureAwait(false);
        if (Context.RecordVideoDir is { } dir)
        {
            await BeginVideoAsync(id, dir, Context.RecordVideoWidth).ConfigureAwait(false);
        }
        foreach (var s in scripts)
        {
            await Wire.CallAsync(new WireRequest("vs_init_script").Arg(id).Arg(s).Flag("session", SessionId)).ConfigureAwait(false);
        }
        if (first != url)
        {
            var nav = await Wire.CallAsync(new WireRequest("vs_goto").Arg(id).Arg(url).Flag("session", SessionId)).ConfigureAwait(false);
            Token = nav.Token;
        }
        NoteLocation(url);
        return id;
    }

    async Task ApplyViewportAsync(string pageId)
    {
        ViewportSize? size;
        lock (_lock)
        {
            size = _viewport;
        }
        if (size != null)
        {
            var req = new WireRequest("vs_viewport")
                .Arg(pageId)
                .Arg($"{size.Width}x{size.Height}")
                .Flag("session", SessionId)
                .Flag("dpr", Fmt.Num(_dpr));
            await Wire.CallAsync(req).ConfigureAwait(false);
        }
    }

    /// <summary>The page closed itself (<c>window.close()</c>).</summary>
    internal void MarkClosed() => _closed = true;

    /// <summary>
    /// Whether <paramref name="e"/> came from a popup closing itself under the
    /// call: the daemon no longer knows the page, and its close event arrives within a second.
    /// </summary>
    internal async Task<bool> ClosedByItselfAsync(TestsurferException e)
    {
        if (e.DaemonCode != "NOT_FOUND" || !e.Message.Contains("page=", StringComparison.Ordinal) || OpenerPage == null)
        {
            return false;
        }
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(1);
        while (!IsClosed && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20).ConfigureAwait(false);
        }
        return IsClosed;
    }

    /// <summary>Install <paramref name="source"/> as a document-start script, if the page has a web view.</summary>
    internal async Task InstallInitScriptAsync(string source)
    {
        if (PageIdOrNull is { } id)
        {
            await Wire.CallAsync(new WireRequest("vs_init_script").Arg(id).Arg(source).Flag("session", SessionId)).ConfigureAwait(false);
        }
    }

    /// <summary>A script the page runs at the start of each later document, before its own scripts.</summary>
    public async Task AddInitScriptAsync(string script)
    {
        lock (_lock)
        {
            _initScripts.Add(script);
        }
        await InstallInitScriptAsync(script).ConfigureAwait(false);
    }

    /// <summary><paramref name="url"/> against the base URL, when there is one and it is relative.</summary>
    internal string ResolveUrl(string url) => ResolveAgainst(BaseUrl, url);

    /// <summary>
    /// Navigate to <paramref name="url"/> (relative to the base URL when one is
    /// set) and wait for it to load. Returns the main document's response, after
    /// redirects, in a context with events; null otherwise.
    /// </summary>
    public async Task<IResponse?> GotoAsync(string url)
    {
        url = ResolveUrl(url);
        var events = Context.HasEvents;
        string id;
        await _slot.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_closed)
            {
                throw TestsurferException.Usage("page.goto: Target page, context or browser has been closed");
            }
            // With events, the page joins the hub before its document's request, so open blank first.
            if (PageIdOrNull == null && events)
            {
                SetPageId(await OpenViewAsync("about:blank").ConfigureAwait(false));
                // Routes and extra headers set before the page existed hold requests now.
                await Context.Hub.SyncRoutingAsync(Wire, SessionId).ConfigureAwait(false);
            }
            if (PageIdOrNull is { } existing)
            {
                Context.Hub.ForgetNav(existing);
                var req = new WireRequest("vs_goto").Arg(existing).Arg(url).Flag("session", SessionId);
                WireResponse resp;
                try
                {
                    resp = await Wire.CallAsync(req).ConfigureAwait(false);
                }
                catch (TestsurferException e)
                {
                    throw NavigationError(url, e);
                }
                Token = resp.Token;
                NoteLocation(url);
                id = existing;
            }
            else
            {
                try
                {
                    id = await OpenViewAsync(url).ConfigureAwait(false);
                }
                catch (TestsurferException e)
                {
                    throw NavigationError(url, e);
                }
                SetPageId(id);
            }
        }
        finally
        {
            _slot.Release();
        }
        // The engine reports the URL as loaded, which a redirect changes.
        try
        {
            if (await EngineCallAsync("location.href").ConfigureAwait(false) is JsonValue v && v.TryGetValue<string>(out var href))
            {
                NoteLocation(href);
            }
        }
        catch (TestsurferException)
        {
        }
        if (!events || url.StartsWith("about:", StringComparison.Ordinal) || url.StartsWith("data:", StringComparison.Ordinal))
        {
            return null;
        }
        // The response line is on the stream before the load ends; the reader may not have handed it over yet.
        var deadline = DateTime.UtcNow + NavResponseGrace;
        while (true)
        {
            if (Context.Hub.LastNav(id) is { } r)
            {
                return r;
            }
            if (DateTime.UtcNow >= deadline)
            {
                return null;
            }
            await Task.Delay(5).ConfigureAwait(false);
        }
    }

    /// <summary>Headers every later request of the page carries.</summary>
    public async Task SetExtraHTTPHeadersAsync(IEnumerable<KeyValuePair<string, string>> headers)
    {
        lock (Events.Lock)
        {
            Events.ExtraHeaders = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var (k, v) in headers)
            {
                Events.ExtraHeaders[k.ToLowerInvariant()] = v;
            }
        }
        await Context.Hub.SyncRoutingAsync(Wire, SessionId).ConfigureAwait(false);
    }

    /// <summary>
    /// The page's URL as of the last call into it (actions, reads and
    /// navigations all refresh it), as Playwright's <c>page.url</c>.
    /// </summary>
    public string Url
    {
        get
        {
            string href;
            lock (_lock)
            {
                href = _lastHref;
            }
            // WebKit percent-encodes data: URLs; show them as written.
            return href.StartsWith("data:", StringComparison.Ordinal) ? PercentDecode(href) : href;
        }
    }

    /// <summary>The document's title.</summary>
    public Task<string> TitleAsync() => EvaluateAsync<string>("document.title");

    /// <summary>The document's HTML, doctype included.</summary>
    public Task<string> ContentAsync() => EvaluateAsync<string>(
        "(() => { const d = document.doctype; return (d ? '<!DOCTYPE ' + d.name + '>' : '') + document.documentElement.outerHTML; })()");

    /// <summary>
    /// Replace the document with <paramref name="html"/>; its scripts run. On an
    /// http(s) page the document is rewritten in place, keeping its origin;
    /// otherwise the page loads the HTML as a data: URL.
    /// </summary>
    public async Task SetContentAsync(string html)
    {
        var here = PageIdOrNull != null ? Url : "";
        if (here.StartsWith("http:", StringComparison.Ordinal) || here.StartsWith("https:", StringComparison.Ordinal))
        {
            var script = $"(document.open(), document.write({Serialize.Quote(html)}), document.close(), 'ok')";
            await EvaluateAsync<JsonNode?>(script).ConfigureAwait(false);
            await WaitForFunctionCoreAsync("document.readyState === 'complete'", CurrentTimeouts.Navigation).ConfigureAwait(false);
            return;
        }
        await GotoAsync($"data:text/html;charset=utf-8,{PercentEncode(html)}").ConfigureAwait(false);
    }

    /// <summary>
    /// Run <paramref name="expression"/> in the page: an expression, or a
    /// function source called with <paramref name="arg"/>. Promises are awaited.
    /// </summary>
    public async Task<T> EvaluateAsync<T>(string expression, object? arg = null)
    {
        var v = await EngineCallAsync(EvalBody(expression, arg)).ConfigureAwait(false);
        return Serialize.As<T>(v, "page.evaluate");
    }

    /// <summary><see cref="EvaluateAsync{T}"/> with the result as JSON.</summary>
    public Task<System.Text.Json.JsonElement?> EvaluateAsync(string expression, object? arg = null) =>
        EvaluateAsync<System.Text.Json.JsonElement?>(expression, arg);

    internal static string EvalBody(string expression, object? arg) =>
        $"(function(){{var v=({expression});return typeof v==='function'?v(E.des({Serialize.ToJson(Serialize.EncodeArg(arg))})):v;}})()";

    /// <summary>Poll <paramref name="expression"/> until it is truthy.</summary>
    public Task WaitForFunctionAsync(string expression, PageWaitForFunctionOptions? options = null) =>
        WaitForFunctionCoreAsync(expression, options?.Timeout is { } t ? TimeSpan.FromMilliseconds(t) : CurrentTimeouts.Action);

    internal async Task WaitForFunctionCoreAsync(string expression, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var v = await EvaluateAsync<JsonNode?>(expression).ConfigureAwait(false);
            if (Truthy(v))
            {
                return;
            }
            if (DateTime.UtcNow >= deadline)
            {
                throw TestsurferException.Timeout($"page.waitForFunction: Timeout {(long)timeout.TotalMilliseconds}ms exceeded.");
            }
            await Task.Delay(16).ConfigureAwait(false);
        }
    }

    /// <summary>Wait for <paramref name="timeout"/> milliseconds. Prefer a web-first assertion: it waits only as long as it must.</summary>
    public Task WaitForTimeoutAsync(float timeout) => Task.Delay(TimeSpan.FromMilliseconds(timeout));

    /// <summary>Resize the page.</summary>
    public async Task SetViewportSizeAsync(int width, int height)
    {
        lock (_lock)
        {
            _viewport = new ViewportSize { Width = width, Height = height };
        }
        if (PageIdOrNull is { } id)
        {
            await ApplyViewportAsync(id).ConfigureAwait(false);
        }
    }

    /// <summary>The page size in CSS pixels, when one is set.</summary>
    public ViewportSize? ViewportSize
    {
        get
        {
            lock (_lock)
            {
                return _viewport == null ? null : new ViewportSize { Width = _viewport.Width, Height = _viewport.Height };
            }
        }
    }

    /// <summary>Change how long actions on this page wait, in milliseconds.</summary>
    public void SetDefaultTimeout(float timeout)
    {
        lock (_lock)
        {
            _timeouts.Action = TimeSpan.FromMilliseconds(timeout);
        }
    }

    /// <summary>Change how long navigations on this page wait, in milliseconds.</summary>
    public void SetDefaultNavigationTimeout(float timeout)
    {
        lock (_lock)
        {
            _timeouts.Navigation = TimeSpan.FromMilliseconds(timeout);
        }
    }

    /// <summary>A PNG of the viewport (or the whole page with <c>FullPage</c>), at the page's device scale factor.</summary>
    public async Task<byte[]> ScreenshotAsync(PageScreenshotOptions? options = null)
    {
        var bytes = await CaptureAsync(options?.FullPage ?? false, options?.Clip).ConfigureAwait(false);
        if (options?.Path is { } path)
        {
            WriteFile(path, bytes);
        }
        return bytes;
    }

    internal static void WriteFile(string path, byte[] bytes)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir)
        {
            Directory.CreateDirectory(dir);
        }
        File.WriteAllBytes(path, bytes);
    }

    internal async Task<byte[]> CaptureAsync(bool fullPage, BoundingBox? clip)
    {
        var id = await EnsureOpenAsync().ConfigureAwait(false);
        // At the page's own devicePixelRatio, which the screen may fix.
        var req = new WireRequest("vs_capture").Arg(id).Flag("session", SessionId).Flag("scale", "device");
        if (fullPage)
        {
            req.Flag("full-page");
        }
        if (clip != null)
        {
            req.Flag("clip", $"{Fmt.Num(clip.X)},{Fmt.Num(clip.Y)},{Fmt.Num(clip.Width)},{Fmt.Num(clip.Height)}");
        }
        var resp = await Wire.CallAsync(req).ConfigureAwait(false);
        return await ReadCaptureAsync(resp.Body).ConfigureAwait(false);
    }

    /// <summary>The PNG a <c>vs_capture</c> wrote: its body's first line is the file.</summary>
    internal static async Task<byte[]> ReadCaptureAsync(List<string> body)
    {
        var path = body.FirstOrDefault()?.Trim();
        if (string.IsNullOrEmpty(path))
        {
            throw new TestsurferException(ErrorKind.Daemon, "vs_capture returned no path");
        }
        try
        {
            return await File.ReadAllBytesAsync(path).ConfigureAwait(false);
        }
        catch (IOException e)
        {
            throw TestsurferException.Connection($"vibesurfer daemon: {e.Message}");
        }
    }

    /// <summary>Close the page's web view.</summary>
    public async Task CloseAsync()
    {
        _closed = true;
        string? id;
        await _slot.WaitAsync().ConfigureAwait(false);
        try
        {
            id = PageIdOrNull;
            SetPageId(null);
        }
        finally
        {
            _slot.Release();
        }
        if (id != null)
        {
            await FinishVideoAsync(id).ConfigureAwait(false);
            try
            {
                await Wire.CallAsync(new WireRequest("vs_close").Arg(id).Flag("session", SessionId)).ConfigureAwait(false);
            }
            catch (TestsurferException)
            {
            }
        }
    }

    public bool IsClosed => _closed;

    // --- locators -----------------------------------------------------

    Locator Root(Query q) => new(this, Chain.Of(q));

    /// <summary>Elements matching a Playwright selector, as the concrete type.</summary>
    internal Locator Sel(string selector, LocatorFilterOptions? options = null)
    {
        var l = new Locator(this, Selector.Steps(selector));
        return options == null ? l : l.WithFilter(options);
    }

    /// <summary>Elements matching a Playwright selector (CSS, <c>text=</c>, <c>role=</c>, <c>&gt;&gt;</c> chains, ...).</summary>
    public ILocator Locator(string selector, PageLocatorOptions? options = null) => Sel(selector, options);

    /// <summary>Elements by ARIA role and options, as <c>getByRole</c>.</summary>
    public ILocator GetByRole(AriaRole role, PageGetByRoleOptions? options = null) => GetByRole(EnumWire.Role(role), options);

    /// <summary>Elements by ARIA role name and options.</summary>
    public ILocator GetByRole(string role, PageGetByRoleOptions? options = null) =>
        Root(new Query.Role(role, options?.ToRole() ?? new RoleOptions()));

    /// <summary>Elements containing <paramref name="text"/> (case-insensitive substring; a regex as given; whole and case-sensitive with Exact).</summary>
    public ILocator GetByText(TextMatch text, PageGetByTextOptions? options = null) =>
        Root(new Query.Text(text, options?.Exact ?? false, false, false));

    /// <summary>Form controls by their label (or aria-label, aria-labelledby).</summary>
    public ILocator GetByLabel(TextMatch text, PageGetByLabelOptions? options = null) => Root(new Query.Label(text, options?.Exact ?? false));

    public ILocator GetByPlaceholder(TextMatch text, PageGetByPlaceholderOptions? options = null) =>
        Root(new Query.Attr("getByPlaceholder", "placeholder", text, options?.Exact ?? false));

    public ILocator GetByAltText(TextMatch text, PageGetByAltTextOptions? options = null) =>
        Root(new Query.Attr("getByAltText", "alt", text, options?.Exact ?? false));

    public ILocator GetByTitle(TextMatch text, PageGetByTitleOptions? options = null) =>
        Root(new Query.Attr("getByTitle", "title", text, options?.Exact ?? false));

    /// <summary>Elements by test id (<c>data-testid</c>, or the launch option's attribute).</summary>
    public ILocator GetByTestId(TextMatch testId) => Root(new Query.Attr("getByTestId", TestIdAttribute, testId, true));

    /// <summary>Locators inside the iframe <paramref name="selector"/> matches.</summary>
    public IFrameLocator FrameLocator(string selector) => new FrameLocator(Sel(selector));

    // --- engine -------------------------------------------------------

    static TestsurferException Gone() =>
        new(ErrorKind.ContextDestroyed, "Execution context was destroyed, most likely because of a navigation");

    static TestsurferException PageErrorOf(JsonNode? e)
    {
        var name = Serialize.Str(e?["name"]);
        var message = Serialize.Str(e?["message"]) ?? "";
        // As Playwright prints a page exception: `TypeError: Load failed`.
        return new TestsurferException(ErrorKind.Page, !string.IsNullOrEmpty(name) && name != "Error" ? $"{name}: {message}" : message);
    }

    /// <summary>
    /// Run <paramref name="body"/> (an expression that may use the engine as
    /// <c>E</c>) in the page, or the subframe with URL <paramref name="frame"/>; its value, decoded.
    /// </summary>
    internal async Task<JsonNode?> EngineCallAsync(string body, string? frame = null)
    {
        var pageId = await EnsureOpenAsync().ConfigureAwait(false);
        var req = new WireRequest("vs_engine").Arg(pageId).Arg(body).Flag("session", SessionId);
        if (frame != null)
        {
            req.Flag("frame", frame);
        }
        var resp = await Wire.CallAsync(req).ConfigureAwait(false);
        var line = resp.ResultLine() ?? throw new TestsurferException(ErrorKind.Daemon, "vs_engine sent no result");
        var r = ParseJson(line);
        if (r == null || Serialize.Bool(r["gone"]))
        {
            throw Gone();
        }
        if (frame == null && Serialize.Str(r["u"]) is { } u)
        {
            NoteLocation(u);
        }
        if (r is JsonObject ro && ro.ContainsKey("e"))
        {
            throw PageErrorOf(r["e"]);
        }
        return Serialize.Decode(r["v"]);
    }

    internal static JsonNode? ParseJson(string line)
    {
        try
        {
            return JsonNode.Parse(line);
        }
        catch (System.Text.Json.JsonException e)
        {
            throw new TestsurferException(ErrorKind.Daemon, $"vibesurfer sent a reply testsurfer cannot read: {e.Message}");
        }
    }

    /// <summary>The longest single <c>vs_locate</c> wait; longer ones are several, so each stays inside the wire's request timeout.</summary>
    static readonly TimeSpan LocateChunk = TimeSpan.FromSeconds(30);

    /// <summary>One locator request; with Wait, the daemon retries until the element is ready.</summary>
    internal async Task<LocateReply> LocateAsync(LocateRequest req, LocateOptions opts)
    {
        var pageId = await EnsureOpenAsync().ConfigureAwait(false);
        DateTime? deadline = opts.Timeout > TimeSpan.Zero ? DateTime.UtcNow + opts.Timeout : null;
        while (true)
        {
            var chunk = LocateChunk;
            if (deadline is { } d)
            {
                var left = d - DateTime.UtcNow;
                chunk = left < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : left > LocateChunk ? LocateChunk : left;
            }
            var body = new JsonObject
            {
                ["steps"] = req.Steps.DeepClone(),
                ["op"] = req.Op,
                ["args"] = req.Args.DeepClone(),
                ["wait"] = opts.Wait,
            };
            if (req.Many)
            {
                body["many"] = true;
            }
            if (req.First)
            {
                body["first"] = true;
            }
            if (opts.Func != null)
            {
                body["fn"] = opts.Func;
            }
            if (opts.Click != null)
            {
                body["click"] = opts.Click.DeepClone();
            }
            var timeout = opts.Wait ? (long)chunk.TotalMilliseconds : 0;
            var call = new WireRequest("vs_locate")
                .Arg(pageId)
                .Arg(Serialize.ToJson(body))
                .Flag("session", SessionId)
                .Flag("timeout", timeout.ToString());
            var resp = await Wire.CallAsync(call).ConfigureAwait(false);
            var line = resp.ResultLine() ?? throw new TestsurferException(ErrorKind.Daemon, "vs_locate sent no result");
            var r = LocateReply.Parse(ParseJson(line));
            if (r.Gone)
            {
                throw Gone();
            }
            if (r.U != null)
            {
                NoteLocation(r.U);
            }
            if (r.E != null)
            {
                throw PageErrorOf(r.E);
            }
            if (r.Clicks != null)
            {
                r.Token = resp.Token;
                r.Change = resp.AfterResult();
            }
            // A chunk of a longer wait ran out: wait on.
            if (r.Timeout && (deadline == null || DateTime.UtcNow < deadline))
            {
                continue;
            }
            return r;
        }
    }

    /// <summary>A locator request the daemon waits on until the element is ready, more than one matches, or the timeout runs out.</summary>
    internal async Task<LocateReply> LocateWaitingAsync(LocateRequest req, TimeSpan timeout, string? func, JsonNode? click)
    {
        var r = await LocateAsync(req, new LocateOptions { Func = func, Wait = true, Timeout = timeout, Click = click }).ConfigureAwait(false);
        if (r.Clicks != null && r.Token.Length > 0)
        {
            Token = r.Token;
        }
        return r;
    }

    // --- helpers ------------------------------------------------------

    internal static bool Truthy(JsonNode? v)
    {
        if (v is null)
        {
            return false;
        }
        if (v is JsonValue jv)
        {
            if (jv.TryGetValue<bool>(out var b))
            {
                return b;
            }
            if (jv.TryGetValue<double>(out var d))
            {
                return d != 0 && !double.IsNaN(d);
            }
            if (jv.TryGetValue<string>(out var s))
            {
                return s.Length > 0;
            }
        }
        return true;
    }

    /// <summary>A navigation failure as Playwright reports one.</summary>
    static TestsurferException NavigationError(string url, TestsurferException e) =>
        e.Kind == ErrorKind.Daemon && e.DaemonCode == "TIMEOUT"
            ? TestsurferException.Timeout($"page.goto: Timeout exceeded navigating to \"{url}\"")
            : e.WithMessage($"page.goto: {e.Message} navigating to \"{url}\"");

    /// <summary><paramref name="url"/> against the base URL, when there is one and <paramref name="url"/> is relative.</summary>
    internal static string ResolveAgainst(string? baseUrl, string url) =>
        baseUrl != null && !url.Contains("://", StringComparison.Ordinal) && !url.StartsWith("data:", StringComparison.Ordinal) && !url.StartsWith("about:", StringComparison.Ordinal)
            ? JoinUrl(baseUrl, url)
            : url;

    /// <summary><paramref name="path"/> against <paramref name="baseUrl"/>, as a browser resolves a link.</summary>
    internal static string JoinUrl(string baseUrl, string path)
    {
        var schemeEnd = baseUrl.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0)
        {
            return path;
        }
        var start = schemeEnd + 3;
        var slash = baseUrl.IndexOf('/', start);
        var schemeHost = slash < 0 ? baseUrl : baseUrl.Substring(0, slash);
        var basePath = slash < 0 ? "/" : baseUrl.Substring(slash);
        if (path.StartsWith('/'))
        {
            return schemeHost + path;
        }
        if (path.StartsWith('?') || path.StartsWith('#'))
        {
            var cut = basePath.IndexOf(path[0]);
            return schemeHost + (cut < 0 ? basePath : basePath.Substring(0, cut)) + path;
        }
        var last = basePath.LastIndexOf('/');
        var dir = basePath.Substring(0, (last < 0 ? 0 : last) + 1);
        return schemeHost + dir + path;
    }

    internal static string PercentEncode(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            var c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || "-_.!~*'()".Contains(c))
            {
                sb.Append(c);
            }
            else
            {
                sb.Append('%').Append(b.ToString("X2"));
            }
        }
        return sb.ToString();
    }

    internal static string PercentDecode(string s)
    {
        var bytes = new List<byte>(s.Length);
        var src = Encoding.UTF8.GetBytes(s);
        for (var i = 0; i < src.Length; i++)
        {
            if (src[i] == '%' && i + 2 < src.Length
                && byte.TryParse(Encoding.ASCII.GetString(src, i + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
            {
                bytes.Add(b);
                i += 2;
                continue;
            }
            bytes.Add(src[i]);
        }
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes.ToArray());
        }
        catch (DecoderFallbackException)
        {
            return s;
        }
    }

    public override string ToString() => $"Page({Url})";
}

/// <summary>What <c>vs_locate</c> answers (vibesurfer docs/PRIMITIVES.md 19c).</summary>
internal sealed class LocateReply
{
    public string? K;
    /// <summary>The op's result, decoded.</summary>
    public JsonNode? V;
    public long? N;
    /// <summary>Why the element was not ready.</summary>
    public string? Why;
    public List<string> Strict = new();
    public bool Timeout;
    /// <summary>An assertion's last reading, decoded.</summary>
    public JsonNode? Sample;
    public long? Clicks;
    public string? U;
    public JsonNode? E;
    public bool Gone;
    /// <summary>With a click: the page's token after it, and its tree change.</summary>
    public string Token = "";
    public List<string> Change = new();

    public bool Is(string k) => K == k;

    public static LocateReply Parse(JsonNode? r)
    {
        var o = new LocateReply();
        if (r is not JsonObject obj)
        {
            return o;
        }
        o.K = Serialize.Str(obj["k"]);
        o.V = Serialize.Decode(obj["v"]);
        o.N = Serialize.Long(obj["n"]);
        o.Why = Serialize.Str(obj["why"]);
        if (obj["strict"] is JsonArray s)
        {
            o.Strict = s.Select(x => Serialize.Str(x) ?? "").ToList();
        }
        o.Timeout = Serialize.Bool(obj["timeout"]);
        o.Sample = Serialize.Decode(obj["sample"]);
        o.Clicks = Serialize.Long(obj["clicks"]);
        o.U = Serialize.Str(obj["u"]);
        o.E = obj["e"]?.DeepClone();
        o.Gone = Serialize.Bool(obj["gone"]);
        return o;
    }
}

/// <summary>A locator request: the chain in wire form, an op and its arguments.</summary>
internal sealed class LocateRequest
{
    public required JsonArray Steps;
    public required string Op;
    public required JsonNode Args;
    public bool Many;
    public bool First;
}

/// <summary>How a locate call runs.</summary>
internal sealed class LocateOptions
{
    /// <summary>A function source the op calls.</summary>
    public string? Func;
    public bool Wait;
    /// <summary>Zero waits without a limit.</summary>
    public TimeSpan Timeout;
    /// <summary>Click the found point (op clickPoint).</summary>
    public JsonNode? Click;
}
