using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>
/// Events, routes and bindings on a page. The events come from the context's
/// stream; a page in a context opened without interception has none, and
/// these calls say so.
/// </summary>
internal sealed partial class Page
{
    public event EventHandler<IConsoleMessage>? Console;
    public event EventHandler<PageError>? PageError;
    public event EventHandler<IRequest>? Request;
    public event EventHandler<IResponse>? Response;
    public event EventHandler<IRequest>? RequestFinished;
    public event EventHandler<IRequest>? RequestFailed;
    public event EventHandler<IPage>? Popup;
    public event EventHandler<IDialog>? Dialog;
    public event EventHandler<string>? FrameNavigated;
    public event EventHandler<IPage>? DOMContentLoaded;
    public event EventHandler<IPage>? Load;
    public event EventHandler<IPage>? Close;
    public event EventHandler<IPage>? Crash;
    public event EventHandler<IDownload>? Download;
    public event EventHandler<IWebSocket>? WebSocket;
    public event EventHandler<IWorker>? Worker;
    public event EventHandler<IFileChooser>? FileChooser;

    void RaiseEvent(Ev e)
    {
        switch (e.Name)
        {
            case "console": Fire(Console, (IConsoleMessage)e.Payload!); break;
            case "pageerror": Fire(PageError, (PageError)e.Payload!); break;
            case "request": Fire(Request, (IRequest)e.Payload!); break;
            case "response": Fire(Response, (IResponse)e.Payload!); break;
            case "requestfinished": Fire(RequestFinished, (IRequest)e.Payload!); break;
            case "requestfailed": Fire(RequestFailed, (IRequest)e.Payload!); break;
            case "popup": Fire(Popup, (IPage)e.Payload!); break;
            case "dialog": Fire(Dialog, (IDialog)e.Payload!); break;
            case "framenavigated": Fire(FrameNavigated, (string)e.Payload!); break;
            case "domcontentloaded": Fire<IPage>(DOMContentLoaded, this); break;
            case "load": Fire<IPage>(Load, this); break;
            case "close": Fire<IPage>(Close, this); break;
            case "crash": Fire<IPage>(Crash, this); break;
            case "download": Fire(Download, (IDownload)e.Payload!); break;
            case "websocket": Fire(WebSocket, (IWebSocket)e.Payload!); break;
            case "worker": Fire(Worker, (IWorker)e.Payload!); break;
            case "filechooser": Fire(FileChooser, (IFileChooser)e.Payload!); break;
        }
    }

    /// <summary>Call each handler on its own, so one that throws does not keep the event from the rest.</summary>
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

    /// <summary>A dialog on this page: delivered, then answered by the handlers, or dismissed when there are none.</summary>
    internal void OnDialog(Dialog dialog)
    {
        var handled = Dialog != null;
        Events.Deliver(new Ev("dialog", dialog));
        if (!handled)
        {
            // No handler: dismissed, as Playwright does.
            _ = Task.Run(async () =>
            {
                try
                {
                    await dialog.DismissAsync().ConfigureAwait(false);
                }
                catch (Exception)
                {
                }
            });
        }
    }

    void NeedEvents(string what)
    {
        if (!Context.HasEvents)
        {
            throw TestsurferException.Usage($"{what} needs an intercepting context (the default BrowserNewContextOptions)");
        }
    }

    TimeSpan EventTimeout(float? ms) => ms is { } t ? TimeSpan.FromMilliseconds(t) : CurrentTimeouts.Action;

    /// <summary>The next event called <paramref name="name"/> the options' predicate accepts. Registered at once, so call before the action.</summary>
    async Task<T> WaitForAsync<T>(string name, WaitForEventOptions<T>? options, Func<T, bool>? extra = null)
    {
        var pred = options?.Predicate;
        var waiter = Events.Waiter(e => e.Name == name && e.Payload is T t && (pred == null || pred(t)) && (extra == null || extra(t)));
        var ev = await Emitter.WaitAsync(waiter, EventTimeout(options?.Timeout), "page.waitForEvent").ConfigureAwait(false);
        return (T)ev.Payload!;
    }

    static async Task<T> RunAndWaitAsync<T>(Func<Task> action, Task<T> wait)
    {
        await action().ConfigureAwait(false);
        return await wait.ConfigureAwait(false);
    }

    public Task<IPage> WaitForPopupAsync(WaitForEventOptions<IPage>? options = null) => WaitForAsync("popup", options);

    public Task<IPage> RunAndWaitForPopupAsync(Func<Task> action, WaitForEventOptions<IPage>? options = null) => RunAndWaitAsync(action, WaitForPopupAsync(options));

    public Task<IDownload> WaitForDownloadAsync(WaitForEventOptions<IDownload>? options = null) => WaitForAsync("download", options);

    public Task<IDownload> RunAndWaitForDownloadAsync(Func<Task> action, WaitForEventOptions<IDownload>? options = null) => RunAndWaitAsync(action, WaitForDownloadAsync(options));

    public Task<IConsoleMessage> WaitForConsoleMessageAsync(WaitForEventOptions<IConsoleMessage>? options = null) => WaitForAsync("console", options);

    public Task<IConsoleMessage> RunAndWaitForConsoleMessageAsync(Func<Task> action, WaitForEventOptions<IConsoleMessage>? options = null) =>
        RunAndWaitAsync(action, WaitForConsoleMessageAsync(options));

    public Task<PageError> WaitForPageErrorAsync(WaitForEventOptions<PageError>? options = null) => WaitForAsync("pageerror", options);

    public Task<IDialog> WaitForDialogAsync(WaitForEventOptions<IDialog>? options = null) => WaitForAsync("dialog", options);

    public async Task WaitForCloseAsync(WaitForEventOptions<IPage>? options = null) => await WaitForAsync("close", options).ConfigureAwait(false);

    public Task<IRequest> WaitForRequestAsync(TextMatch url, WaitForEventOptions<IRequest>? options = null)
    {
        var m = UrlMatcher.Of(url, ResolveUrl);
        return WaitForAsync("request", options, r => m.Matches(r.Url));
    }

    public Task<IRequest> WaitForRequestAsync(Func<IRequest, bool> predicate, WaitForEventOptions<IRequest>? options = null) =>
        WaitForAsync("request", options, predicate);

    public Task<IRequest> RunAndWaitForRequestAsync(Func<Task> action, TextMatch url, WaitForEventOptions<IRequest>? options = null) =>
        RunAndWaitAsync(action, WaitForRequestAsync(url, options));

    public Task<IResponse> WaitForResponseAsync(TextMatch url, WaitForEventOptions<IResponse>? options = null)
    {
        var m = UrlMatcher.Of(url, ResolveUrl);
        return WaitForAsync("response", options, r => m.Matches(r.Url));
    }

    public Task<IResponse> WaitForResponseAsync(Func<IResponse, bool> predicate, WaitForEventOptions<IResponse>? options = null) =>
        WaitForAsync("response", options, predicate);

    public Task<IResponse> RunAndWaitForResponseAsync(Func<Task> action, TextMatch url, WaitForEventOptions<IResponse>? options = null) =>
        RunAndWaitAsync(action, WaitForResponseAsync(url, options));

    public Task<IWebSocket> WaitForWebSocketAsync(WaitForEventOptions<IWebSocket>? options = null) => WaitForAsync("websocket", options);

    public Task<IWebSocket> RunAndWaitForWebSocketAsync(Func<Task> action, WaitForEventOptions<IWebSocket>? options = null) =>
        RunAndWaitAsync(action, WaitForWebSocketAsync(options));

    public Task<IWorker> WaitForWorkerAsync(WaitForEventOptions<IWorker>? options = null) => WaitForAsync("worker", options);

    public Task<IWorker> RunAndWaitForWorkerAsync(Func<Task> action, WaitForEventOptions<IWorker>? options = null) =>
        RunAndWaitAsync(action, WaitForWorkerAsync(options));

    public Task<IFileChooser> WaitForFileChooserAsync(WaitForEventOptions<IFileChooser>? options = null) => WaitForAsync("filechooser", options);

    public Task<IFileChooser> RunAndWaitForFileChooserAsync(Func<Task> action, WaitForEventOptions<IFileChooser>? options = null) =>
        RunAndWaitAsync(action, WaitForFileChooserAsync(options));

    public Task<IReadOnlyList<IConsoleMessage>> ConsoleMessagesAsync() => Task.FromResult<IReadOnlyList<IConsoleMessage>>(Events.Console());

    public Task<IReadOnlyList<PageError>> PageErrorsAsync() => Task.FromResult(Events.Errors());

    public Task<IReadOnlyList<IRequest>> RequestsAsync() => Task.FromResult<IReadOnlyList<IRequest>>(Events.Requests());

    public Task RouteAsync(TextMatch url, Func<IRoute, Task> handler, PageRouteOptions? options = null) =>
        AddRouteAsync(UrlMatcher.Of(url, ResolveUrl), handler, options);

    public Task RouteAsync(TextMatch url, Action<IRoute> handler, PageRouteOptions? options = null) =>
        RouteAsync(url, r => { handler(r); return Task.CompletedTask; }, options);

    public Task RouteAsync(Func<string, bool> url, Func<IRoute, Task> handler, PageRouteOptions? options = null) =>
        AddRouteAsync(UrlMatcher.Of(url), handler, options);

    async Task AddRouteAsync(UrlMatcher matcher, Func<IRoute, Task> handler, PageRouteOptions? options)
    {
        NeedEvents("page.route");
        Events.AddRoute(new RouteEntry { Matcher = matcher, Handler = handler, Times = options?.Times });
        await Context.Hub.SyncRoutingAsync(Wire, SessionId).ConfigureAwait(false);
    }

    public async Task UnrouteAllAsync()
    {
        Events.ClearRoutes();
        await Context.Hub.SyncRoutingAsync(Wire, SessionId).ConfigureAwait(false);
    }

    /// <summary>The daemon replays per session, so the page's context answers from the HAR too.</summary>
    public Task RouteFromHARAsync(string har, RouteFromHAROptions? options = null) => Context.RouteFromHARAsync(har, options);

    public async Task ExposeFunctionAsync(string name, Func<JsonElement[], Task<object?>> callback)
    {
        NeedEvents("page.exposeFunction");
        Events.AddBinding(name, callback);
        var script = Hub.BindingScript(name);
        await AddInitScriptAsync(script).ConfigureAwait(false);
        if (PageIdOrNull != null)
        {
            try
            {
                await EvaluateAsync<JsonNode?>($"({script}, 0)").ConfigureAwait(false);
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

    // --- reads on selectors ---------------------------------------------

    public async Task<T> EvalOnSelectorAsync<T>(string selector, string expression, object? arg = null)
    {
        var req = Sel(selector).Request("eval", new JsonObject { ["arg"] = Serialize.EncodeArg(arg) });
        req.First = true;
        var r = await LocateAsync(req, new LocateOptions { Func = expression }).ConfigureAwait(false);
        if (r.K == "none")
        {
            throw TestsurferException.Usage($"page.$eval: Failed to find element matching selector \"{selector}\"");
        }
        return Serialize.As<T>(r.V, "page.$eval");
    }

    public Task<T> EvalOnSelectorAllAsync<T>(string selector, string expression, object? arg = null) =>
        Sel(selector).EvaluateAllAsync<T>(expression, arg);

    public Task<byte[]> PdfAsync() =>
        Task.FromException<byte[]>(TestsurferException.Usage("page.pdf: PDF generation is only supported for Headless Chromium"));

    public async Task EmulateMediaAsync(PageEmulateMediaOptions options)
    {
        var cfg = Emulation.MediaFields(options.Media, options.ColorScheme, options.ReducedMotion, options.ForcedColors, options.Contrast);
        if (cfg.Count == 0)
        {
            return;
        }
        var pageId = await EnsureOpenAsync().ConfigureAwait(false);
        await Wire.CallAsync(new WireRequest("vs_emulate").Arg(Emulation.B64(cfg)).Flag("session", SessionId).Flag("page", pageId)).ConfigureAwait(false);
    }

    public async Task<string> AriaSnapshotAsync() => (await Aria.CallAsync(this, null, null, TimeSpan.Zero).ConfigureAwait(false)).Text;
}

/// <summary>Converters for exposed functions with typed arguments.</summary>
internal static class Binding
{
    public static T Arg<T>(JsonElement[] args, int i)
    {
        if (i >= args.Length)
        {
            return default!;
        }
        if (typeof(T) == typeof(JsonElement))
        {
            return (T)(object)args[i];
        }
        return args[i].Deserialize<T>(Serialize.Read)!;
    }

    public static async Task<object?> Result(object? v)
    {
        if (v is not Task t)
        {
            return v;
        }
        await t.ConfigureAwait(false);
        var type = t.GetType();
        if (type.IsGenericType && type.GetProperty("Result") is { } p && p.PropertyType.Name != "VoidTaskResult")
        {
            return p.GetValue(t);
        }
        return null;
    }
}
