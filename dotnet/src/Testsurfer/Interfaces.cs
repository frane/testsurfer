using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>A connection to the vibesurfer daemon with a session of its own. Start one with <see cref="BrowserType.LaunchAsync"/>.</summary>
public interface IBrowser : IAsyncDisposable
{
    /// <summary>The vibesurfer daemon's version.</summary>
    string Version { get; }

    /// <summary>Whether the browser is open (<see cref="CloseAsync"/> not called yet).</summary>
    bool IsConnected { get; }

    /// <summary>The contexts this browser opened, the default one first.</summary>
    IReadOnlyList<IBrowserContext> Contexts { get; }

    /// <summary>A new context: its own session, with its own cookie and storage jar, discarded on close, as a Playwright context is.</summary>
    Task<IBrowserContext> NewContextAsync(BrowserNewContextOptions? options = null);

    /// <summary>A new page in a new context of its own, as Playwright's <c>browser.NewPageAsync</c>.</summary>
    Task<IPage> NewPageAsync(BrowserNewContextOptions? options = null);

    /// <summary>The context that shares the browser's own session (no interception).</summary>
    IBrowserContext DefaultContext();

    /// <summary>Close every context and the session.</summary>
    Task CloseAsync();
}

/// <summary>A set of pages sharing cookies and storage: a vibesurfer session.</summary>
public interface IBrowserContext : IAsyncDisposable
{
    IBrowser Browser { get; }

    /// <summary>The pages open in this context, popups included.</summary>
    IReadOnlyList<IPage> Pages { get; }

    /// <summary>Fake time for every page of the context.</summary>
    IClock Clock { get; }

    /// <summary>Trace the context's actions, screenshots and network.</summary>
    ITracing Tracing { get; }

    /// <summary>API requests that share this context's cookies.</summary>
    IAPIRequestContext APIRequest { get; }

    event EventHandler<IPage>? Page;
    event EventHandler<IRequest>? Request;
    event EventHandler<IResponse>? Response;
    event EventHandler<IRequest>? RequestFinished;
    event EventHandler<IRequest>? RequestFailed;

    /// <summary>A new page; <c>GotoAsync</c> loads a URL.</summary>
    Task<IPage> NewPageAsync();

    /// <summary>A script every page of the context runs at the start of each document, before the page's own.</summary>
    Task AddInitScriptAsync(string script);

    /// <summary>Make <c>name(...args)</c> in every page call <paramref name="callback"/> here, as Playwright's <c>exposeFunction</c>.</summary>
    Task ExposeFunctionAsync(string name, Func<JsonElement[], Task<object?>> callback);
    Task ExposeFunctionAsync<TResult>(string name, Func<TResult> callback);
    Task ExposeFunctionAsync<T1, TResult>(string name, Func<T1, TResult> callback);
    Task ExposeFunctionAsync<T1, T2, TResult>(string name, Func<T1, T2, TResult> callback);
    Task ExposeFunctionAsync<T1, T2, T3, TResult>(string name, Func<T1, T2, T3, TResult> callback);

    /// <summary>Answer every request of the context's pages whose URL matches with <paramref name="handler"/>.</summary>
    Task RouteAsync(TextMatch url, Func<IRoute, Task> handler, PageRouteOptions? options = null);
    Task RouteAsync(TextMatch url, Action<IRoute> handler, PageRouteOptions? options = null);
    Task RouteAsync(Func<string, bool> url, Func<IRoute, Task> handler, PageRouteOptions? options = null);

    /// <summary>Remove every route of the context.</summary>
    Task UnrouteAllAsync();

    /// <summary>Answer the context's requests from a HAR file, before any route.</summary>
    Task RouteFromHARAsync(string har, RouteFromHAROptions? options = null);

    /// <summary>The next page opened in the context. Call before the action that opens it.</summary>
    Task<IPage> WaitForPageAsync(WaitForEventOptions<IPage>? options = null);
    Task<IPage> RunAndWaitForPageAsync(Func<Task> action, WaitForEventOptions<IPage>? options = null);

    /// <summary>Close every page, and the context's session with its cookies and storage.</summary>
    Task CloseAsync();

    /// <summary>Add cookies to the context's jar.</summary>
    Task AddCookiesAsync(IEnumerable<Cookie> cookies);

    /// <summary>The context's cookies, HttpOnly included; with URLs, only those that go with a request to one of them.</summary>
    Task<IReadOnlyList<BrowserContextCookiesResult>> CookiesAsync(IEnumerable<string>? urls = null);
    Task<IReadOnlyList<BrowserContextCookiesResult>> CookiesAsync(string url);

    /// <summary>Remove the cookies the options match (all, when there are none).</summary>
    Task ClearCookiesAsync(BrowserContextClearCookiesOptions? options = null);

    /// <summary>The context's cookies and the localStorage of its pages' origins, as JSON; with a path, also written there.</summary>
    Task<string> StorageStateAsync(BrowserContextStorageStateOptions? options = null);

    /// <summary>Fail every request, and report <c>navigator.onLine</c> false, while offline.</summary>
    Task SetOfflineAsync(bool offline);

    /// <summary>The position <c>navigator.geolocation</c> reports; null makes it unavailable.</summary>
    Task SetGeolocationAsync(Geolocation? geolocation);

    /// <summary>Grant permissions (<c>geolocation</c>, <c>notifications</c>, ...).</summary>
    Task GrantPermissionsAsync(IEnumerable<string> permissions);
    Task ClearPermissionsAsync();

    /// <summary>Headers every request of the context carries.</summary>
    Task SetExtraHTTPHeadersAsync(IEnumerable<KeyValuePair<string, string>> headers);

    /// <summary>Credentials for HTTP authentication; null stops sending them.</summary>
    Task SetHTTPCredentialsAsync(HttpCredentials? httpCredentials);
}

/// <summary>One page (a web view) in a context.</summary>
public interface IPage
{
    IBrowserContext Context { get; }
    IKeyboard Keyboard { get; }
    IMouse Mouse { get; }

    /// <summary>Fake time for this page.</summary>
    IClock Clock { get; }

    /// <summary>The page's localStorage, for its current origin.</summary>
    IWebStorage LocalStorage { get; }

    /// <summary>The page's sessionStorage, for its current origin.</summary>
    IWebStorage SessionStorage { get; }

    /// <summary>API requests that share the page's context cookies.</summary>
    IAPIRequestContext APIRequest { get; }

    /// <summary>The page's URL as of the last call into it, as Playwright's <c>page.Url</c>.</summary>
    string Url { get; }

    bool IsClosed { get; }

    /// <summary>The page size in CSS pixels, when one is set.</summary>
    ViewportSize? ViewportSize { get; }

    /// <summary>The main frame.</summary>
    IFrame MainFrame { get; }

    /// <summary>The page's video, when its context records them.</summary>
    IVideo? Video { get; }

    /// <summary>Screencast frames, video and annotations for this page.</summary>
    IScreencast Screencast { get; }

    /// <summary>The page's running workers.</summary>
    IReadOnlyList<IWorker> Workers { get; }

    event EventHandler<IConsoleMessage>? Console;
    event EventHandler<PageError>? PageError;
    event EventHandler<IRequest>? Request;
    event EventHandler<IResponse>? Response;
    event EventHandler<IRequest>? RequestFinished;
    event EventHandler<IRequest>? RequestFailed;
    /// <summary>A popup this page opened.</summary>
    event EventHandler<IPage>? Popup;
    /// <summary>A dialog the page opened. With no handler it is dismissed, as in Playwright.</summary>
    event EventHandler<IDialog>? Dialog;
    /// <summary>The main document navigated (its URL).</summary>
    event EventHandler<string>? FrameNavigated;
    event EventHandler<IPage>? DOMContentLoaded;
    event EventHandler<IPage>? Load;
    event EventHandler<IPage>? Close;
    event EventHandler<IPage>? Crash;
    event EventHandler<IDownload>? Download;
    event EventHandler<IWebSocket>? WebSocket;
    event EventHandler<IWorker>? Worker;
    event EventHandler<IFileChooser>? FileChooser;

    /// <summary>The page that opened this one, for a popup; null otherwise.</summary>
    Task<IPage?> OpenerAsync();

    /// <summary>Navigate (relative to the base URL when one is set) and wait for the load; the main document's response, after redirects.</summary>
    Task<IResponse?> GotoAsync(string url);
    Task GoBackAsync();
    Task GoForwardAsync();
    Task ReloadAsync();

    /// <summary>Wait until the URL matches (an exact URL, a <c>**</c> glob, or a regex).</summary>
    Task WaitForURLAsync(TextMatch url, PageWaitForURLOptions? options = null);

    /// <summary>Wait until the page has loaded (for a page that navigated by itself).</summary>
    Task WaitForLoadStateAsync();

    Task<string> TitleAsync();
    Task<string> ContentAsync();

    /// <summary>Replace the document with <paramref name="html"/>; its scripts run.</summary>
    Task SetContentAsync(string html);

    /// <summary>Run an expression, or a function source called with <paramref name="arg"/>, in the page. Promises are awaited.</summary>
    Task<T> EvaluateAsync<T>(string expression, object? arg = null);
    Task<JsonElement?> EvaluateAsync(string expression, object? arg = null);

    /// <summary>Like <c>EvaluateAsync</c>, but keeps the result in the page and returns a handle to it.</summary>
    Task<IJSHandle> EvaluateHandleAsync(string expression, object? arg = null);

    /// <summary>Call <c>function(element, arg)</c> on the first element matching the selector, without waiting or strict mode.</summary>
    Task<T> EvalOnSelectorAsync<T>(string selector, string expression, object? arg = null);

    /// <summary>Call <c>function(elements, arg)</c> with every element matching the selector.</summary>
    Task<T> EvalOnSelectorAllAsync<T>(string selector, string expression, object? arg = null);

    /// <summary>Poll an expression until it is truthy.</summary>
    Task WaitForFunctionAsync(string expression, PageWaitForFunctionOptions? options = null);

    /// <summary>Wait for a number of milliseconds. Prefer a web-first assertion.</summary>
    Task WaitForTimeoutAsync(float timeout);

    Task SetViewportSizeAsync(int width, int height);
    void SetDefaultTimeout(float timeout);
    void SetDefaultNavigationTimeout(float timeout);

    /// <summary>A PNG of the viewport (or the whole page), at the page's device scale factor.</summary>
    Task<byte[]> ScreenshotAsync(PageScreenshotOptions? options = null);

    /// <summary>PDF generation needs Chromium, as in Playwright on WebKit: this always fails.</summary>
    Task<byte[]> PdfAsync();

    Task CloseAsync();

    /// <summary>A script the page runs at the start of each later document, before its own scripts.</summary>
    Task AddInitScriptAsync(string script);

    /// <summary>Headers every later request of the page carries.</summary>
    Task SetExtraHTTPHeadersAsync(IEnumerable<KeyValuePair<string, string>> headers);

    /// <summary>Emulate media features for this page.</summary>
    Task EmulateMediaAsync(PageEmulateMediaOptions options);

    /// <summary>The whole page's accessibility tree as template text.</summary>
    Task<string> AriaSnapshotAsync();

    /// <summary>The main frame and every iframe, depth first.</summary>
    Task<IReadOnlyList<IFrame>> FramesAsync();

    ILocator Locator(string selector, PageLocatorOptions? options = null);
    ILocator GetByRole(AriaRole role, PageGetByRoleOptions? options = null);
    ILocator GetByRole(string role, PageGetByRoleOptions? options = null);
    ILocator GetByText(TextMatch text, PageGetByTextOptions? options = null);
    ILocator GetByLabel(TextMatch text, PageGetByLabelOptions? options = null);
    ILocator GetByPlaceholder(TextMatch text, PageGetByPlaceholderOptions? options = null);
    ILocator GetByAltText(TextMatch text, PageGetByAltTextOptions? options = null);
    ILocator GetByTitle(TextMatch text, PageGetByTitleOptions? options = null);
    ILocator GetByTestId(TextMatch testId);
    IFrameLocator FrameLocator(string selector);

    Task<IPage> WaitForPopupAsync(WaitForEventOptions<IPage>? options = null);
    Task<IPage> RunAndWaitForPopupAsync(Func<Task> action, WaitForEventOptions<IPage>? options = null);
    Task<IDownload> WaitForDownloadAsync(WaitForEventOptions<IDownload>? options = null);
    Task<IDownload> RunAndWaitForDownloadAsync(Func<Task> action, WaitForEventOptions<IDownload>? options = null);
    Task<IConsoleMessage> WaitForConsoleMessageAsync(WaitForEventOptions<IConsoleMessage>? options = null);
    Task<IConsoleMessage> RunAndWaitForConsoleMessageAsync(Func<Task> action, WaitForEventOptions<IConsoleMessage>? options = null);
    Task<PageError> WaitForPageErrorAsync(WaitForEventOptions<PageError>? options = null);
    Task<IDialog> WaitForDialogAsync(WaitForEventOptions<IDialog>? options = null);
    Task WaitForCloseAsync(WaitForEventOptions<IPage>? options = null);
    Task<IRequest> WaitForRequestAsync(TextMatch url, WaitForEventOptions<IRequest>? options = null);
    Task<IRequest> WaitForRequestAsync(Func<IRequest, bool> predicate, WaitForEventOptions<IRequest>? options = null);
    Task<IRequest> RunAndWaitForRequestAsync(Func<Task> action, TextMatch url, WaitForEventOptions<IRequest>? options = null);
    Task<IResponse> WaitForResponseAsync(TextMatch url, WaitForEventOptions<IResponse>? options = null);
    Task<IResponse> WaitForResponseAsync(Func<IResponse, bool> predicate, WaitForEventOptions<IResponse>? options = null);
    Task<IResponse> RunAndWaitForResponseAsync(Func<Task> action, TextMatch url, WaitForEventOptions<IResponse>? options = null);
    Task<IWebSocket> WaitForWebSocketAsync(WaitForEventOptions<IWebSocket>? options = null);
    Task<IWebSocket> RunAndWaitForWebSocketAsync(Func<Task> action, WaitForEventOptions<IWebSocket>? options = null);
    Task<IWorker> WaitForWorkerAsync(WaitForEventOptions<IWorker>? options = null);
    Task<IWorker> RunAndWaitForWorkerAsync(Func<Task> action, WaitForEventOptions<IWorker>? options = null);
    Task<IFileChooser> WaitForFileChooserAsync(WaitForEventOptions<IFileChooser>? options = null);
    Task<IFileChooser> RunAndWaitForFileChooserAsync(Func<Task> action, WaitForEventOptions<IFileChooser>? options = null);

    /// <summary>Up to 200 recent console messages.</summary>
    Task<IReadOnlyList<IConsoleMessage>> ConsoleMessagesAsync();

    /// <summary>Up to 200 recent uncaught errors.</summary>
    Task<IReadOnlyList<PageError>> PageErrorsAsync();

    /// <summary>Up to 100 recent requests.</summary>
    Task<IReadOnlyList<IRequest>> RequestsAsync();

    /// <summary>Answer every request of this page whose URL matches (a <c>**</c> glob, an exact URL, or a regex). Later routes go first.</summary>
    Task RouteAsync(TextMatch url, Func<IRoute, Task> handler, PageRouteOptions? options = null);
    Task RouteAsync(TextMatch url, Action<IRoute> handler, PageRouteOptions? options = null);
    Task RouteAsync(Func<string, bool> url, Func<IRoute, Task> handler, PageRouteOptions? options = null);
    Task UnrouteAllAsync();
    Task RouteFromHARAsync(string har, RouteFromHAROptions? options = null);

    /// <summary>Answer the page's WebSockets whose URL matches instead of the server (later routes go first).</summary>
    Task RouteWebSocketAsync(TextMatch url, Func<IWebSocketRoute, Task> handler);
    Task RouteWebSocketAsync(TextMatch url, Action<IWebSocketRoute> handler);

    /// <summary>Make <c>name(...args)</c> in the page call <paramref name="callback"/> here and resolve with its result. Survives navigations.</summary>
    Task ExposeFunctionAsync(string name, Func<JsonElement[], Task<object?>> callback);
    Task ExposeFunctionAsync<TResult>(string name, Func<TResult> callback);
    Task ExposeFunctionAsync<T1, TResult>(string name, Func<T1, TResult> callback);
    Task ExposeFunctionAsync<T1, T2, TResult>(string name, Func<T1, T2, TResult> callback);
    Task ExposeFunctionAsync<T1, T2, T3, TResult>(string name, Func<T1, T2, T3, TResult> callback);
}

/// <summary>
/// A set of elements a chain of queries finds. Each action and read resolves
/// the chain again; one-element operations are strict; actions wait until the
/// element is ready and act with trusted native input.
/// </summary>
public interface ILocator
{
    /// <summary>The page this locator belongs to.</summary>
    IPage Page { get; }

    ILocator First { get; }
    ILocator Last { get; }

    /// <summary>The document of the iframe this locator matches.</summary>
    IFrameLocator ContentFrame { get; }

    /// <summary>The match at <paramref name="index"/>; negative counts from the end.</summary>
    ILocator Nth(int index);

    /// <summary>The same locator, printed as <paramref name="description"/> in messages.</summary>
    ILocator Describe(string description);

    ILocator Filter(LocatorFilterOptions? options = null);
    ILocator And(ILocator locator);
    ILocator Or(ILocator locator);
    ILocator Locator(string selector, PageLocatorOptions? options = null);
    ILocator Locator(ILocator inner);
    IFrameLocator FrameLocator(string selector);
    ILocator GetByRole(AriaRole role, PageGetByRoleOptions? options = null);
    ILocator GetByRole(string role, PageGetByRoleOptions? options = null);
    ILocator GetByText(TextMatch text, PageGetByTextOptions? options = null);
    ILocator GetByLabel(TextMatch text, PageGetByLabelOptions? options = null);
    ILocator GetByPlaceholder(TextMatch text, PageGetByPlaceholderOptions? options = null);
    ILocator GetByAltText(TextMatch text, PageGetByAltTextOptions? options = null);
    ILocator GetByTitle(TextMatch text, PageGetByTitleOptions? options = null);
    ILocator GetByTestId(TextMatch testId);

    Task ClickAsync(LocatorClickOptions? options = null);
    Task DblClickAsync(LocatorClickOptions? options = null);
    Task HoverAsync(LocatorActionOptions? options = null);
    Task FillAsync(string value, LocatorActionOptions? options = null);
    Task ClearAsync(LocatorActionOptions? options = null);
    Task PressSequentiallyAsync(string text, LocatorActionOptions? options = null);
    Task PressAsync(string key, LocatorActionOptions? options = null);
    Task FocusAsync(LocatorActionOptions? options = null);
    Task BlurAsync(LocatorActionOptions? options = null);
    Task SetCheckedAsync(bool checkedState, LocatorActionOptions? options = null);
    Task CheckAsync(LocatorActionOptions? options = null);
    Task UncheckAsync(LocatorActionOptions? options = null);
    Task<IReadOnlyList<string>> SelectOptionAsync(string values, LocatorActionOptions? options = null);
    Task<IReadOnlyList<string>> SelectOptionAsync(IEnumerable<string> values, LocatorActionOptions? options = null);
    Task<IReadOnlyList<string>> SelectOptionAsync(SelectOptionValue values, LocatorActionOptions? options = null);
    Task<IReadOnlyList<string>> SelectOptionAsync(IEnumerable<SelectOptionValue> values, LocatorActionOptions? options = null);
    Task SetInputFilesAsync(string files, LocatorActionOptions? options = null);
    Task SetInputFilesAsync(IEnumerable<string> files, LocatorActionOptions? options = null);
    Task SetInputFilesAsync(FilePayload files, LocatorActionOptions? options = null);
    Task SetInputFilesAsync(IEnumerable<FilePayload> files, LocatorActionOptions? options = null);
    Task SelectTextAsync(LocatorActionOptions? options = null);
    Task DispatchEventAsync(string type, object? eventInit = null, LocatorActionOptions? options = null);
    Task ScrollIntoViewIfNeededAsync(LocatorActionOptions? options = null);
    Task DragToAsync(ILocator target);
    Task WaitForAsync(LocatorWaitForOptions? options = null);

    /// <summary>Drop files and strings on the element as a native drag from another application.</summary>
    Task DropAsync(LocatorDropOptions options);

    /// <summary>The most readable locator that finds the same single element: by test id, role and name, or text.</summary>
    Task<ILocator> NormalizeAsync();

    Task<string?> TextContentAsync();
    Task<string> InnerTextAsync();
    Task<string> InnerHTMLAsync();
    Task<string?> GetAttributeAsync(string name);
    Task<string> InputValueAsync();
    Task<bool> IsCheckedAsync();
    Task<bool> IsDisabledAsync();
    Task<bool> IsEnabledAsync();
    Task<bool> IsEditableAsync();
    Task<bool> IsFocusedAsync();
    Task<bool> IsVisibleAsync();
    Task<bool> IsHiddenAsync();
    Task<int> CountAsync();
    Task<IReadOnlyList<ILocator>> AllAsync();
    Task<IReadOnlyList<string>> AllTextContentsAsync();
    Task<IReadOnlyList<string>> AllInnerTextsAsync();
    Task<BoundingBox?> BoundingBoxAsync();
    Task<T> EvaluateAsync<T>(string expression, object? arg = null);
    Task<JsonElement?> EvaluateAsync(string expression, object? arg = null);
    Task<T> EvaluateAllAsync<T>(string expression, object? arg = null);
    Task<byte[]> ScreenshotAsync(LocatorScreenshotOptions? options = null);
    Task<string> AriaSnapshotAsync();
}

/// <summary>Locators inside the document of the iframe a locator matches.</summary>
public interface IFrameLocator
{
    /// <summary>The <c>&lt;iframe&gt;</c> locator itself.</summary>
    ILocator Owner { get; }
    IFrameLocator First { get; }
    IFrameLocator Last { get; }
    IFrameLocator Nth(int index);
    ILocator Locator(string selector, PageLocatorOptions? options = null);
    ILocator Locator(ILocator inner);
    IFrameLocator FrameLocator(string selector);
    ILocator GetByRole(AriaRole role, PageGetByRoleOptions? options = null);
    ILocator GetByRole(string role, PageGetByRoleOptions? options = null);
    ILocator GetByText(TextMatch text, PageGetByTextOptions? options = null);
    ILocator GetByLabel(TextMatch text, PageGetByLabelOptions? options = null);
    ILocator GetByPlaceholder(TextMatch text, PageGetByPlaceholderOptions? options = null);
    ILocator GetByAltText(TextMatch text, PageGetByAltTextOptions? options = null);
    ILocator GetByTitle(TextMatch text, PageGetByTitleOptions? options = null);
    ILocator GetByTestId(TextMatch testId);
}

/// <summary>One frame of a page: the main frame or an iframe.</summary>
public interface IFrame
{
    IPage Page { get; }
    string Url { get; }
    string Name { get; }
    bool IsMain { get; }
    IFrame? ParentFrame { get; }
    IReadOnlyList<IFrame> ChildFrames { get; }
    ILocator Locator(string selector, PageLocatorOptions? options = null);
    Task<T> EvaluateAsync<T>(string expression, object? arg = null);
}

/// <summary>A request a page made (any kind: documents, scripts, images, fetch, XHR).</summary>
public interface IRequest
{
    string Url { get; }
    string Method { get; }

    /// <summary>The headers, lowercase names (repeated names joined by <c>, </c>).</summary>
    Dictionary<string, string> Headers { get; }
    string? PostData { get; }
    byte[]? PostDataBuffer { get; }

    /// <summary><c>document</c>, <c>script</c>, <c>stylesheet</c>, <c>image</c>, <c>font</c>, <c>fetch</c>, ...</summary>
    string ResourceType { get; }
    bool IsNavigationRequest { get; }

    /// <summary>Why the request failed (<c>net::ERR_...</c> or the route's abort reason).</summary>
    string? Failure { get; }
    IRequest? RedirectedFrom { get; }
    IRequest? RedirectedTo { get; }
    Task<string?> HeaderValueAsync(string name);

    /// <summary>The response, once it arrived.</summary>
    Task<IResponse?> ResponseAsync();
}

/// <summary>A response to a request.</summary>
public interface IResponse
{
    string Url { get; }
    int Status { get; }
    string StatusText { get; }
    bool Ok { get; }
    Dictionary<string, string> Headers { get; }

    /// <summary>A service worker built or took the response.</summary>
    bool FromServiceWorker { get; }
    IRequest Request { get; }
    Task<string?> HeaderValueAsync(string name);
    Task<byte[]> BodyAsync();
    Task<string> TextAsync();
    Task<JsonElement?> JsonAsync();
    Task<T?> JsonAsync<T>();
}

/// <summary>A held request a route handler decides: fulfill, continue, abort, or fall back.</summary>
public interface IRoute
{
    IRequest Request { get; }
    Task FulfillAsync(RouteFulfillOptions? options = null);
    Task ContinueAsync(RouteContinueOptions? options = null);
    Task AbortAsync(string? errorCode = null);
    Task FallbackAsync(RouteFallbackOptions? options = null);

    /// <summary>Perform the request and return its response without delivering it.</summary>
    Task<IResponse> FetchAsync(RouteFetchOptions? options = null);
}

/// <summary>An <c>alert</c>, <c>confirm</c> or <c>prompt</c> the page opened.</summary>
public interface IDialog
{
    /// <summary><c>alert</c>, <c>confirm</c>, <c>prompt</c> or <c>beforeunload</c>.</summary>
    string Type { get; }
    string Message { get; }
    string DefaultValue { get; }
    IPage? Page { get; }
    Task AcceptAsync(string? promptText = null);
    Task DismissAsync();
}

/// <summary>A file the page saved.</summary>
public interface IDownload
{
    IPage Page { get; }
    string Url { get; }
    string SuggestedFilename { get; }

    /// <summary>The MIME type the response gave it.</summary>
    string Mime { get; }

    /// <summary>Its size in bytes, as the daemon captured it.</summary>
    long Size { get; }
    Task<string?> FailureAsync();
    Task<string> PathAsync();
    Task SaveAsAsync(string path);
    Task DeleteAsync();
}

/// <summary>A console message from the page.</summary>
public interface IConsoleMessage
{
    /// <summary><c>log</c>, <c>info</c>, <c>warning</c>, <c>error</c> or <c>debug</c>.</summary>
    string Type { get; }
    string Text { get; }

    /// <summary>The arguments as JSON (null for what JSON cannot hold).</summary>
    IReadOnlyList<JsonNode?> Args { get; }

    /// <summary>The worker that logged it, when a worker did.</summary>
    IWorker? Worker { get; }
}

/// <summary>A page value held by the test. Pass the handle as an <c>EvaluateAsync</c> argument to hand the value back in.</summary>
public interface IJSHandle
{
    Task<T> EvaluateAsync<T>(string expression, object? arg = null);
    Task<JsonElement?> EvaluateAsync(string expression, object? arg = null);
    Task<IJSHandle> EvaluateHandleAsync(string expression, object? arg = null);
    Task<T> JsonValueAsync<T>();
    Task<IJSHandle> GetPropertyAsync(string propertyName);
    Task DisposeAsync();
}

/// <summary>The keyboard of a page. Keys go to the focused element.</summary>
public interface IKeyboard
{
    Task PressAsync(string key);
    Task DownAsync(string key);
    Task UpAsync(string key);

    /// <summary>Type text with trusted per-character key events.</summary>
    Task TypeAsync(string text);

    /// <summary>Insert text as an input event, without key events.</summary>
    Task InsertTextAsync(string text);
}

/// <summary>The mouse of a page. Coordinates are CSS pixels in the viewport; input is native and trusted.</summary>
public interface IMouse
{
    Task MoveAsync(float x, float y);
    Task ClickAsync(float x, float y, MouseClickOptions? options = null);
    Task DblClickAsync(float x, float y, MouseClickOptions? options = null);
    Task DownAsync();
    Task UpAsync();
    Task WheelAsync(float deltaX, float deltaY);
}

/// <summary>Playwright's Clock: fake time in a page or every page of a context.</summary>
public interface IClock
{
    Task InstallAsync(ClockInstallOptions? options = null);
    Task FastForwardAsync(long ticks);
    Task FastForwardAsync(string ticks);
    Task RunForAsync(long ticks);
    Task RunForAsync(string ticks);
    Task PauseAtAsync(ClockTime time);
    Task ResumeAsync();
    Task SetFixedTimeAsync(ClockTime time);
    Task SetSystemTimeAsync(ClockTime time);
}

/// <summary>A context's tracing.</summary>
public interface ITracing
{
    Task StartAsync(TracingStartOptions? options = null);
    Task StopAsync(TracingStopOptions? options = null);
    Task StopChunkAsync(TracingStopOptions? options = null);
    Task GroupAsync(string name, TracingGroupOptions? options = null);
    Task GroupEndAsync();
}

/// <summary>A page's recorded video; its file is there once the page closes.</summary>
public interface IVideo
{
    Task<string> PathAsync();
    Task SaveAsAsync(string path);
    Task DeleteAsync();
}

/// <summary>A WebSocket the page opened.</summary>
public interface IWebSocket
{
    string Url { get; }
    bool IsClosed { get; }
    event EventHandler<WebSocketFrame>? FrameSent;
    event EventHandler<WebSocketFrame>? FrameReceived;
    event EventHandler<IWebSocket>? Close;
    event EventHandler<string>? SocketError;

    /// <summary>The first frame the page sent (events nobody waited for are kept, so none is missed).</summary>
    Task<WebSocketFrame> WaitForFrameSentAsync(WaitForEventOptions<WebSocketFrame>? options = null);
    Task<WebSocketFrame> WaitForFrameReceivedAsync(WaitForEventOptions<WebSocketFrame>? options = null);
    Task WaitForCloseAsync(WaitForEventOptions<WebSocketFrame>? options = null);
}

/// <summary>A socket a <c>RouteWebSocketAsync</c> handler answers.</summary>
public interface IWebSocketRoute
{
    string Url { get; }
    Task SendAsync(string message);
    Task SendAsync(byte[] message);
    Task SendAsync(WebSocketFrame message);
    Task CloseAsync(WebSocketRouteCloseOptions? options = null);
    void OnMessage(Func<WebSocketFrame, Task> handler);
    void OnMessage(Action<WebSocketFrame> handler);
    void OnClose(Func<int?, string?, Task> handler);
    void OnClose(Action<int?, string?> handler);

    /// <summary>Connect to the real server; messages flow through unless a handler takes them.</summary>
    IWebSocketRoute ConnectToServer();
}

/// <summary>A dedicated worker the page started.</summary>
public interface IWorker
{
    string Url { get; }
    Task<T> EvaluateAsync<T>(string expression, object? arg = null);
}

/// <summary>A file input the page tried to open.</summary>
public interface IFileChooser
{
    IPage Page { get; }
    bool IsMultiple { get; }
    Task SetFilesAsync(string files);
    Task SetFilesAsync(IEnumerable<string> files);
    Task SetFilesAsync(FilePayload files);
    Task SetFilesAsync(IEnumerable<FilePayload> files);
}

/// <summary>Sends API requests from the daemon.</summary>
public interface IAPIRequestContext
{
    Task<IAPIResponse> FetchAsync(string url, APIRequestContextOptions? options = null);
    Task<IAPIResponse> GetAsync(string url, APIRequestContextOptions? options = null);
    Task<IAPIResponse> HeadAsync(string url, APIRequestContextOptions? options = null);
    Task<IAPIResponse> PostAsync(string url, APIRequestContextOptions? options = null);
    Task<IAPIResponse> PutAsync(string url, APIRequestContextOptions? options = null);
    Task<IAPIResponse> PatchAsync(string url, APIRequestContextOptions? options = null);
    Task<IAPIResponse> DeleteAsync(string url, APIRequestContextOptions? options = null);
    Task<string> StorageStateAsync(BrowserContextStorageStateOptions? options = null);
    Task DisposeAsync();
}

/// <summary>A response to an API request, body included.</summary>
public interface IAPIResponse
{
    int Status { get; }
    string StatusText { get; }
    bool Ok { get; }
    string Url { get; }
    Dictionary<string, string> Headers { get; }
    Task<byte[]> BodyAsync();
    Task<string> TextAsync();
    Task<JsonElement?> JsonAsync();
    Task<T?> JsonAsync<T>();
    Task DisposeAsync();
}

/// <summary>A page's localStorage or sessionStorage, for its current origin.</summary>
public interface IWebStorage
{
    Task<string?> GetItemAsync(string name);
    Task SetItemAsync(string name, string value);
    Task RemoveItemAsync(string name);
    Task ClearAsync();
    Task<IReadOnlyList<NameValue>> ItemsAsync();
}

/// <summary>A page's screencast: frames, video and annotations.</summary>
public interface IScreencast
{
    /// <summary>Start sending frames and/or recording a video. Dispose the result to stop.</summary>
    Task<IAsyncDisposable> StartAsync(ScreencastStartOptions? options = null);
    Task StopAsync();

    /// <summary>A full-page title card for a while (2 s by default).</summary>
    Task ShowChapterAsync(string title, ScreencastShowChapterOptions? options = null);

    /// <summary>Show HTML over the page until disposed.</summary>
    Task<IAsyncDisposable> ShowOverlayAsync(string html);
}
