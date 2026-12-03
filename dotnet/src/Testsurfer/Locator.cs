using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>
/// A set of elements a chain of queries finds. A locator holds a chain, never
/// an element: each action and read resolves it again in the page, so locators
/// survive re-renders and navigations. One-element operations are strict: more
/// than one match fails unless <c>First</c>, <c>Last</c> or <c>Nth</c> picks one.
/// Actions wait, in the daemon, until the element is attached, visible, enabled
/// and not covered, then act with trusted native input.
/// </summary>
internal sealed partial class Locator : ILocator
{
    readonly string? _description;

    internal Locator(Page page, Chain chain, string? description = null)
    {
        Page = page;
        Chain = chain;
        _description = description;
    }

    /// <summary>The page this locator belongs to.</summary>
    public Page Page { get; }

    IPage ILocator.Page => Page;

    internal Chain Chain { get; }

    /// <summary>The locator in Playwright's notation, as error messages print it.</summary>
    public override string ToString() => _description ?? Chain.Describe();

    Locator With(Chain chain) => new(Page, chain);

    TimeSpan Budget(float? timeout) => timeout is { } t ? TimeSpan.FromMilliseconds(t) : Page.CurrentTimeouts.Action;

    /// <summary>The same locator, printed as <paramref name="description"/> in messages.</summary>
    public ILocator Describe(string description) => new Locator(Page, Chain, description);

    // --- narrowing ----------------------------------------------------

    public ILocator First => NthConcrete(0);

    public ILocator Last => NthConcrete(-1);

    /// <summary>The match at <paramref name="index"/>; negative counts from the end.</summary>
    public ILocator Nth(int index) => NthConcrete(index);

    internal Locator NthConcrete(int index) => With(Chain.WithLast(s => s.WithIndex(index)));

    /// <summary>Only the matches that pass the filter.</summary>
    public ILocator Filter(LocatorFilterOptions? options = null) => WithFilter(options);

    internal Locator WithFilter(LocatorFilterOptions? options)
    {
        var spec = options?.ToSpec() ?? new FilterSpec();
        return With(Chain.WithLast(s => s.WithFilter(spec)));
    }

    /// <summary>Matches of both this and <paramref name="locator"/>.</summary>
    public ILocator And(ILocator locator) => With(Chain.Of(new Query.And(Chain, Of(locator).Chain)));

    /// <summary>Matches of this or <paramref name="locator"/>.</summary>
    public ILocator Or(ILocator locator) => With(Chain.Of(new Query.Or(Chain, Of(locator).Chain)));

    internal static Locator Of(ILocator l) => l as Locator ?? throw TestsurferException.Usage("a locator from another library cannot be used here");

    /// <summary>Elements inside this one's matches that <paramref name="selector"/> finds.</summary>
    internal Locator Sub(string selector, LocatorFilterOptions? options = null)
    {
        var l = With(Chain.ThenAll(Selector.Steps(selector)));
        return options == null ? l : l.WithFilter(options);
    }

    /// <summary>Elements inside this one's matches that <paramref name="inner"/> finds.</summary>
    internal Locator In(Locator inner) => With(Chain.ThenAll(inner.Chain));

    ILocator ILocator.Locator(string selector, PageLocatorOptions? options) => Sub(selector, options);

    ILocator ILocator.Locator(ILocator inner) => In(Of(inner));

    /// <summary>The document of the iframe this locator matches.</summary>
    public IFrameLocator ContentFrame => new FrameLocator(this);

    internal Locator Inside() => With(Chain.Then(Step.Of(new Query.Frame())));

    /// <summary>Locators inside the iframe <paramref name="selector"/> matches, inside this one's matches.</summary>
    public IFrameLocator FrameLocator(string selector) => new FrameLocator(Sub(selector));

    public ILocator GetByRole(AriaRole role, PageGetByRoleOptions? options = null) => GetByRole(EnumWire.Role(role), options);

    public ILocator GetByRole(string role, PageGetByRoleOptions? options = null) =>
        With(Chain.Then(Step.Of(new Query.Role(role, options?.ToRole() ?? new RoleOptions()))));

    public ILocator GetByText(TextMatch text, PageGetByTextOptions? options = null) =>
        With(Chain.Then(Step.Of(new Query.Text(text, options?.Exact ?? false, false, false))));

    public ILocator GetByLabel(TextMatch text, PageGetByLabelOptions? options = null) =>
        With(Chain.Then(Step.Of(new Query.Label(text, options?.Exact ?? false))));

    public ILocator GetByPlaceholder(TextMatch text, PageGetByPlaceholderOptions? options = null) =>
        With(Chain.Then(Step.Of(new Query.Attr("getByPlaceholder", "placeholder", text, options?.Exact ?? false))));

    public ILocator GetByAltText(TextMatch text, PageGetByAltTextOptions? options = null) =>
        With(Chain.Then(Step.Of(new Query.Attr("getByAltText", "alt", text, options?.Exact ?? false))));

    public ILocator GetByTitle(TextMatch text, PageGetByTitleOptions? options = null) =>
        With(Chain.Then(Step.Of(new Query.Attr("getByTitle", "title", text, options?.Exact ?? false))));

    public ILocator GetByTestId(TextMatch testId) =>
        With(Chain.Then(Step.Of(new Query.Attr("getByTestId", Page.TestIdAttribute, testId, true))));

    // --- engine calls -------------------------------------------------

    JsonArray Steps()
    {
        try
        {
            return Chain.WireChecked();
        }
        catch (SelectorException e)
        {
            throw new TestsurferException(ErrorKind.Page, e.Message);
        }
    }

    internal LocateRequest Request(string op, JsonNode args) => new() { Steps = Steps(), Op = op, Args = args };

    internal TestsurferException StrictError(string api, LocateReply r)
    {
        var list = r.Strict.Select((p, i) => $"    {i + 1}) {p}");
        return new TestsurferException(ErrorKind.StrictMode,
            $"{api}: Error: strict mode violation: {this} resolved to {r.N ?? 0} elements:\n{string.Join("\n", list)}\n");
    }

    /// <summary>The value of a waited-on reply, or the error Playwright gives for it.</summary>
    JsonNode? Settled(string api, TimeSpan budget, LocateReply r)
    {
        if (r.Is("strict"))
        {
            throw StrictError(api, r);
        }
        if (r.Is("ok"))
        {
            return r.V;
        }
        var why = r.Why != null ? $"\n  - {r.Why}" : "";
        throw TestsurferException.Timeout($"{api}: Timeout {(long)budget.TotalMilliseconds}ms exceeded.\nCall log:\n  - waiting for {this}{why}");
    }

    /// <summary>Wait for one element and run <paramref name="op"/> on it, as the daemon judges it ready.</summary>
    async Task<JsonNode?> WaitOneAsync(string api, string op, JsonNode args, float? timeout = null, string? func = null)
    {
        var budget = Budget(timeout);
        var req = Request(op, args);
        var r = await Page.LocateWaitingAsync(req, budget, func, null).ConfigureAwait(false);
        return Settled(api, budget, r);
    }

    /// <summary>One-element op, no waiting: <c>(false, null)</c> when nothing matches.</summary>
    async Task<(bool Found, JsonNode? Value)> PeekAsync(string api, string op, JsonNode args)
    {
        var r = await Page.LocateAsync(Request(op, args), new LocateOptions()).ConfigureAwait(false);
        if (r.Is("strict"))
        {
            throw StrictError(api, r);
        }
        return r.Is("none") ? (false, null) : (true, r.V);
    }

    /// <summary>An op over all current matches.</summary>
    async Task<JsonNode?> ManyAsync(string op, JsonNode args, string? func = null)
    {
        var req = Request(op, args);
        req.Many = true;
        var r = await Page.LocateAsync(req, new LocateOptions { Func = func }).ConfigureAwait(false);
        return r.V;
    }

    static string ModifierWire(KeyboardModifier m) => m switch
    {
        KeyboardModifier.ControlOrMeta when OperatingSystem.IsMacOS() => "meta",
        KeyboardModifier.ControlOrMeta or KeyboardModifier.Control => "ctrl",
        _ => m.ToString().ToLowerInvariant(),
    };

    // --- actions ------------------------------------------------------

    /// <summary>
    /// Click the element with trusted native input: vibesurfer waits for it,
    /// clicks, lets focus settle, and clicks again if a re-render swallowed the click.
    /// </summary>
    public async Task ClickAsync(LocatorClickOptions? options = null)
    {
        options ??= new LocatorClickOptions();
        var point = new JsonObject
        {
            ["position"] = options.Position is { } p ? new JsonObject { ["x"] = p.X, ["y"] = p.Y } : null,
            ["force"] = options.Force ?? false,
        };
        var budget = Budget(options.Timeout);
        if (options.Trial == true)
        {
            await WaitOneAsync("locator.click", "clickPoint", point, options.Timeout).ConfigureAwait(false);
            return;
        }
        var click = new JsonObject { ["mode"] = EnumWire.Mode(Page.InputModeValue) };
        switch (options.Button)
        {
            case MouseButton.Right:
                click["button"] = "right";
                break;
            case MouseButton.Middle:
                click["button"] = "middle";
                break;
        }
        if (options.ClickCount is > 1)
        {
            click["count"] = Math.Min(options.ClickCount.Value, 3);
        }
        if (options.Modifiers != null && options.Modifiers.Any())
        {
            click["modifiers"] = string.Join(",", options.Modifiers.Select(ModifierWire));
        }
        var req = Request("clickPoint", point);
        LocateReply r;
        try
        {
            r = await Page.LocateWaitingAsync(req, budget, null, click).ConfigureAwait(false);
        }
        catch (TestsurferException e)
        {
            // A popup's own Close button: the click closed the page under it.
            if (await Page.ClosedByItselfAsync(e).ConfigureAwait(false))
            {
                return;
            }
            throw;
        }
        Settled("locator.click", budget, r);
    }

    public Task DblClickAsync(LocatorClickOptions? options = null)
    {
        options ??= new LocatorClickOptions();
        return ClickAsync(new LocatorClickOptions
        {
            Button = options.Button,
            ClickCount = 2,
            Modifiers = options.Modifiers,
            Position = options.Position,
            Force = options.Force,
            Trial = options.Trial,
            Timeout = options.Timeout,
        });
    }

    /// <summary>Move the pointer over the element with trusted input.</summary>
    public async Task HoverAsync(LocatorActionOptions? options = null)
    {
        var pt = await WaitOneAsync("locator.hover", "clickPoint", new JsonObject { ["enabled"] = false }, options?.Timeout).ConfigureAwait(false);
        await Page.MouseMoveAsync(Serialize.Double(pt?["x"]) ?? 0, Serialize.Double(pt?["y"]) ?? 0).ConfigureAwait(false);
    }

    /// <summary>Replace the field's value (inputs, textareas, contenteditable).</summary>
    public async Task FillAsync(string value, LocatorActionOptions? options = null) =>
        await WaitOneAsync("locator.fill", "fill", new JsonObject { ["value"] = value }, options?.Timeout).ConfigureAwait(false);

    public Task ClearAsync(LocatorActionOptions? options = null) => FillAsync("", options);

    /// <summary>Focus the element, then type with trusted per-character key events, for editors that ignore <c>FillAsync</c>.</summary>
    public async Task PressSequentiallyAsync(string text, LocatorActionOptions? options = null)
    {
        await WaitOneAsync("locator.pressSequentially", "focus", new JsonObject(), options?.Timeout).ConfigureAwait(false);
        await Page.TypeTrustedAsync(text).ConfigureAwait(false);
    }

    /// <summary>Focus the element and press a key or chord: <c>Enter</c>, <c>Control+A</c>.</summary>
    public async Task PressAsync(string key, LocatorActionOptions? options = null) =>
        await WaitOneAsync("locator.press", "press", new JsonObject { ["key"] = key }, options?.Timeout).ConfigureAwait(false);

    public async Task FocusAsync(LocatorActionOptions? options = null) =>
        await WaitOneAsync("locator.focus", "focus", new JsonObject(), options?.Timeout).ConfigureAwait(false);

    public async Task BlurAsync(LocatorActionOptions? options = null) =>
        await WaitOneAsync("locator.blur", "blur", new JsonObject(), options?.Timeout).ConfigureAwait(false);

    /// <summary>Check or uncheck a checkbox or radio by clicking it.</summary>
    public async Task SetCheckedAsync(bool checkedState, LocatorActionOptions? options = null)
    {
        var state = await WaitOneAsync("locator.setChecked", "checked", new JsonObject(), options?.Timeout).ConfigureAwait(false);
        if (state is JsonValue sv && sv.TryGetValue<bool>(out var now) && now == checkedState)
        {
            return;
        }
        await ClickAsync(new LocatorClickOptions { Timeout = options?.Timeout }).ConfigureAwait(false);
        // The click's events may still be on their way to the page (WebKitGTK
        // sends each once the last is acknowledged), so give the state a moment
        // to change before calling the click a failure.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(1);
        while (true)
        {
            var (found, v) = await PeekAsync("locator.setChecked", "checked", new JsonObject()).ConfigureAwait(false);
            if (!found)
            {
                return;
            }
            if (v is JsonValue jv && jv.TryGetValue<bool>(out var b) && b == checkedState)
            {
                return;
            }
            if (DateTime.UtcNow >= deadline)
            {
                throw new TestsurferException(ErrorKind.Page, "Clicking the checkbox did not change its state");
            }
            await Task.Delay(10).ConfigureAwait(false);
        }
    }

    public Task CheckAsync(LocatorActionOptions? options = null) => SetCheckedAsync(true, options);

    public Task UncheckAsync(LocatorActionOptions? options = null) => SetCheckedAsync(false, options);

    /// <summary>Select options by value or label. Returns the selected values. An empty list deselects all.</summary>
    public Task<IReadOnlyList<string>> SelectOptionAsync(string values, LocatorActionOptions? options = null) =>
        SelectOptionsAsync(new JsonNode?[] { new JsonObject { ["valueOrLabel"] = values } }, options);

    public Task<IReadOnlyList<string>> SelectOptionAsync(IEnumerable<string> values, LocatorActionOptions? options = null) =>
        SelectOptionsAsync(values.Select(v => (JsonNode?)new JsonObject { ["valueOrLabel"] = v }).ToArray(), options);

    public Task<IReadOnlyList<string>> SelectOptionAsync(SelectOptionValue values, LocatorActionOptions? options = null) =>
        SelectOptionsAsync(new[] { OptionWire(values) }, options);

    public Task<IReadOnlyList<string>> SelectOptionAsync(IEnumerable<SelectOptionValue> values, LocatorActionOptions? options = null) =>
        SelectOptionsAsync(values.Select(OptionWire).ToArray(), options);

    static JsonNode? OptionWire(SelectOptionValue v)
    {
        if (v.Value != null)
        {
            return new JsonObject { ["value"] = v.Value };
        }
        if (v.Label != null)
        {
            return new JsonObject { ["label"] = v.Label };
        }
        return new JsonObject { ["index"] = v.Index ?? 0 };
    }

    async Task<IReadOnlyList<string>> SelectOptionsAsync(JsonNode?[] wanted, LocatorActionOptions? options)
    {
        var r = await WaitOneAsync("locator.selectOption", "selectOption", new JsonObject { ["values"] = new JsonArray(wanted) }, options?.Timeout).ConfigureAwait(false);
        return (r?["values"] as JsonArray)?.Select(x => Serialize.Str(x) ?? "").ToList() ?? new List<string>();
    }

    /// <summary>Set the files of an <c>&lt;input type=file&gt;</c> from disk.</summary>
    public Task SetInputFilesAsync(string files, LocatorActionOptions? options = null) => SetInputFilesAsync(new[] { files }, options);

    public async Task SetInputFilesAsync(IEnumerable<string> files, LocatorActionOptions? options = null)
    {
        var payloads = new List<FilePayload>();
        foreach (var f in files)
        {
            payloads.Add(await ReadFileAsync("locator.setInputFiles", f).ConfigureAwait(false));
        }
        await SetInputFilesAsync(payloads, options).ConfigureAwait(false);
    }

    public Task SetInputFilesAsync(FilePayload files, LocatorActionOptions? options = null) => SetInputFilesAsync(new[] { files }, options);

    public async Task SetInputFilesAsync(IEnumerable<FilePayload> files, LocatorActionOptions? options = null)
    {
        var payload = new JsonArray(files.Select(f => (JsonNode?)new JsonObject
        {
            ["name"] = f.Name,
            ["mimeType"] = f.MimeType,
            ["b64"] = Convert.ToBase64String(f.Buffer),
        }).ToArray());
        await WaitOneAsync("locator.setInputFiles", "setFiles", new JsonObject { ["files"] = payload }, options?.Timeout).ConfigureAwait(false);
    }

    internal static async Task<FilePayload> ReadFileAsync(string api, string path)
    {
        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw TestsurferException.Usage($"{api}: {path}: {e.Message}");
        }
        return new FilePayload { Name = Path.GetFileName(path), MimeType = MimeOf(path), Buffer = bytes };
    }

    /// <summary>Select the element's text (inputs and contenteditable).</summary>
    public async Task SelectTextAsync(LocatorActionOptions? options = null) =>
        await WaitOneAsync("locator.selectText", "selectText", new JsonObject(), options?.Timeout).ConfigureAwait(false);

    /// <summary>Fire a DOM event on the element, e.g. <c>click</c> or <c>input</c>.</summary>
    public async Task DispatchEventAsync(string type, object? eventInit = null, LocatorActionOptions? options = null) =>
        await WaitOneAsync("locator.dispatchEvent", "dispatch", new JsonObject { ["type"] = type, ["init"] = Serialize.Plain(eventInit) }, options?.Timeout)
            .ConfigureAwait(false);

    public async Task ScrollIntoViewIfNeededAsync(LocatorActionOptions? options = null) =>
        await WaitOneAsync("locator.scrollIntoViewIfNeeded", "scroll", new JsonObject(), options?.Timeout).ConfigureAwait(false);

    /// <summary>Drag this element onto <paramref name="target"/> with trusted pointer input.</summary>
    public async Task DragToAsync(ILocator target)
    {
        var from = await BoundingBoxAsync().ConfigureAwait(false) ?? throw TestsurferException.Timeout($"locator.dragTo: {this} is not rendered");
        var to = await target.BoundingBoxAsync().ConfigureAwait(false) ?? throw TestsurferException.Timeout($"locator.dragTo: {target} is not rendered");
        await Page.MouseDragAsync((from.X + from.Width / 2.0, from.Y + from.Height / 2.0), (to.X + to.Width / 2.0, to.Y + to.Height / 2.0)).ConfigureAwait(false);
    }

    /// <summary>Wait until the matches are attached, detached, visible (default) or hidden.</summary>
    public async Task WaitForAsync(LocatorWaitForOptions? options = null)
    {
        var state = (options?.State ?? WaitForSelectorState.Visible).ToString().ToLowerInvariant();
        var budget = Budget(options?.Timeout);
        var req = Request("waitState", new JsonObject { ["state"] = state });
        req.Many = true;
        var r = await Page.LocateWaitingAsync(req, budget, null, null).ConfigureAwait(false);
        if (r.Is("strict"))
        {
            throw StrictError("locator.waitFor", r);
        }
        if (r.Is("ok"))
        {
            return;
        }
        throw TestsurferException.Timeout($"locator.waitFor: Timeout {(long)budget.TotalMilliseconds}ms exceeded.\nCall log:\n  - waiting for {this} to be {state}");
    }

    // --- reading ------------------------------------------------------

    internal async Task<JsonNode?> ReadAsync(string api, string op, JsonNode args) =>
        await WaitOneAsync(api, op, args).ConfigureAwait(false);

    static string? AsString(JsonNode? v) => Serialize.Str(v);

    static bool AsBool(string api, JsonNode? v) =>
        v is JsonValue j && j.TryGetValue<bool>(out var b) ? b : throw new TestsurferException(ErrorKind.Daemon, $"{api}: unexpected value: {Serialize.ToJson(v)}");

    public async Task<string?> TextContentAsync() => AsString(await ReadAsync("locator.textContent", "text", new JsonObject()).ConfigureAwait(false));

    public async Task<string> InnerTextAsync() => AsString(await ReadAsync("locator.innerText", "innerText", new JsonObject()).ConfigureAwait(false)) ?? "";

    public async Task<string> InnerHTMLAsync() => AsString(await ReadAsync("locator.innerHTML", "innerHTML", new JsonObject()).ConfigureAwait(false)) ?? "";

    public async Task<string?> GetAttributeAsync(string name) =>
        AsString(await ReadAsync("locator.getAttribute", "attr", new JsonObject { ["name"] = name }).ConfigureAwait(false));

    public async Task<string> InputValueAsync() => AsString(await ReadAsync("locator.inputValue", "value", new JsonObject()).ConfigureAwait(false)) ?? "";

    public async Task<bool> IsCheckedAsync() => AsBool("locator.isChecked", await ReadAsync("locator.isChecked", "checked", new JsonObject()).ConfigureAwait(false));

    public async Task<bool> IsDisabledAsync() => AsBool("locator.isDisabled", await ReadAsync("locator.isDisabled", "disabled", new JsonObject()).ConfigureAwait(false));

    public async Task<bool> IsEnabledAsync() => !await IsDisabledAsync().ConfigureAwait(false);

    public async Task<bool> IsEditableAsync() => AsBool("locator.isEditable", await ReadAsync("locator.isEditable", "editable", new JsonObject()).ConfigureAwait(false));

    public async Task<bool> IsFocusedAsync() => AsBool("locator.isFocused", await ReadAsync("locator.isFocused", "focused", new JsonObject()).ConfigureAwait(false));

    /// <summary>Whether the element is visible right now (no waiting).</summary>
    public async Task<bool> IsVisibleAsync()
    {
        var (found, v) = await PeekAsync("locator.isVisible", "visible", new JsonObject()).ConfigureAwait(false);
        return found && v is JsonValue j && j.TryGetValue<bool>(out var b) && b;
    }

    public async Task<bool> IsHiddenAsync() => !await IsVisibleAsync().ConfigureAwait(false);

    /// <summary>The number of current matches (no waiting).</summary>
    public async Task<int> CountAsync()
    {
        var req = Request("count", new JsonObject());
        req.Many = true;
        try
        {
            var r = await Page.LocateAsync(req, new LocateOptions()).ConfigureAwait(false);
            return (int)(r.N ?? 0);
        }
        catch (TestsurferException e) when (e.Kind == ErrorKind.ContextDestroyed)
        {
            // A navigation under the query: nothing matched in that document.
            return 0;
        }
    }

    /// <summary>One locator per current match, in document order (no waiting).</summary>
    public async Task<IReadOnlyList<ILocator>> AllAsync()
    {
        var n = await CountAsync().ConfigureAwait(false);
        return Enumerable.Range(0, n).Select(Nth).ToList();
    }

    public async Task<IReadOnlyList<string>> AllTextContentsAsync() => Strings(await ManyAsync("texts", new JsonObject()).ConfigureAwait(false));

    public async Task<IReadOnlyList<string>> AllInnerTextsAsync() => Strings(await ManyAsync("innerTexts", new JsonObject()).ConfigureAwait(false));

    static List<string> Strings(JsonNode? v) => (v as JsonArray)?.Select(x => Serialize.Str(x) ?? "").ToList() ?? new List<string>();

    /// <summary>The element's box, or null when it is not rendered.</summary>
    public async Task<BoundingBox?> BoundingBoxAsync()
    {
        var v = await ReadAsync("locator.boundingBox", "box", new JsonObject()).ConfigureAwait(false);
        if (v is not JsonObject o)
        {
            return null;
        }
        return new BoundingBox
        {
            X = (float)(Serialize.Double(o["x"]) ?? 0),
            Y = (float)(Serialize.Double(o["y"]) ?? 0),
            Width = (float)(Serialize.Double(o["width"]) ?? 0),
            Height = (float)(Serialize.Double(o["height"]) ?? 0),
        };
    }

    /// <summary>Call <c>function(element, arg)</c> in the page and return its result.</summary>
    public async Task<T> EvaluateAsync<T>(string expression, object? arg = null)
    {
        var v = await WaitOneAsync("locator.evaluate", "eval", new JsonObject { ["arg"] = Serialize.EncodeArg(arg) }, null, expression).ConfigureAwait(false);
        return Serialize.As<T>(v, "locator.evaluate");
    }

    public Task<JsonElement?> EvaluateAsync(string expression, object? arg = null) => EvaluateAsync<JsonElement?>(expression, arg);

    /// <summary>Call <c>function(elements, arg)</c> with every match and return its result.</summary>
    public async Task<T> EvaluateAllAsync<T>(string expression, object? arg = null)
    {
        var v = await ManyAsync("evalAll", new JsonObject { ["arg"] = Serialize.EncodeArg(arg) }, expression).ConfigureAwait(false);
        return Serialize.As<T>(v, "locator.evaluateAll");
    }

    /// <summary>A PNG of the element, scrolled into view first.</summary>
    public async Task<byte[]> ScreenshotAsync(LocatorScreenshotOptions? options = null)
    {
        await ScrollIntoViewIfNeededAsync().ConfigureAwait(false);
        var b = await BoundingBoxAsync().ConfigureAwait(false) ?? throw TestsurferException.Timeout($"locator.screenshot: {this} is not rendered");
        var bytes = await Page.CaptureAsync(false, b).ConfigureAwait(false);
        if (options?.Path is { } path)
        {
            Page.WriteFile(path, bytes);
        }
        return bytes;
    }

    /// <summary>The element's accessibility subtree as template text, ready to paste into <c>ToMatchAriaSnapshotAsync</c>.</summary>
    public async Task<string> AriaSnapshotAsync()
    {
        var got = await Aria.CallAsync(Page, this, null, TimeSpan.Zero).ConfigureAwait(false);
        if (!got.Found)
        {
            throw TestsurferException.Timeout($"locator.ariaSnapshot: {this} not found");
        }
        return got.Text;
    }

    /// <summary>MIME type by file extension, as Playwright guesses it for a path.</summary>
    internal static string MimeOf(string path) => Path.GetExtension(path).TrimStart('.').ToLowerInvariant() switch
    {
        "txt" => "text/plain",
        "html" or "htm" => "text/html",
        "css" => "text/css",
        "js" => "text/javascript",
        "json" => "application/json",
        "png" => "image/png",
        "jpg" or "jpeg" => "image/jpeg",
        "gif" => "image/gif",
        "svg" => "image/svg+xml",
        "pdf" => "application/pdf",
        "webp" => "image/webp",
        "csv" => "text/csv",
        "zip" => "application/zip",
        _ => "application/octet-stream",
    };
}
