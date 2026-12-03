using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>Locators inside the document of the iframe a locator matches (Playwright's <c>FrameLocator</c>).</summary>
internal sealed class FrameLocator : IFrameLocator
{
    readonly Locator _frame;

    internal FrameLocator(Locator frame)
    {
        _frame = frame;
    }

    public ILocator Owner => _frame;

    Locator Inside() => _frame.Inside();

    public IFrameLocator First => new FrameLocator(_frame.NthConcrete(0));

    public IFrameLocator Last => new FrameLocator(_frame.NthConcrete(-1));

    public IFrameLocator Nth(int index) => new FrameLocator(_frame.NthConcrete(index));

    public ILocator Locator(string selector, PageLocatorOptions? options = null) => Inside().Sub(selector, options);

    public ILocator Locator(ILocator inner) => Inside().In((Testsurfer.Locator)inner);

    IFrameLocator IFrameLocator.FrameLocator(string selector) => new FrameLocator(Inside().Sub(selector));

    public ILocator GetByRole(AriaRole role, PageGetByRoleOptions? options = null) => Inside().GetByRole(role, options);

    public ILocator GetByRole(string role, PageGetByRoleOptions? options = null) => Inside().GetByRole(role, options);

    public ILocator GetByText(TextMatch text, PageGetByTextOptions? options = null) => Inside().GetByText(text, options);

    public ILocator GetByLabel(TextMatch text, PageGetByLabelOptions? options = null) => Inside().GetByLabel(text, options);

    public ILocator GetByPlaceholder(TextMatch text, PageGetByPlaceholderOptions? options = null) => Inside().GetByPlaceholder(text, options);

    public ILocator GetByAltText(TextMatch text, PageGetByAltTextOptions? options = null) => Inside().GetByAltText(text, options);

    public ILocator GetByTitle(TextMatch text, PageGetByTitleOptions? options = null) => Inside().GetByTitle(text, options);

    public ILocator GetByTestId(TextMatch testId) => Inside().GetByTestId(testId);

    public override string ToString() => _frame.ToString();
}

/// <summary>One frame of a page: the main frame or an iframe.</summary>
internal sealed class Frame : IFrame
{
    readonly Page _page;
    /// <summary>The iframe element's handle; null for the main frame.</summary>
    readonly long? _element;
    readonly bool _crossOrigin;

    internal Frame(Page page, long? element, string name, string url, bool crossOrigin)
    {
        _page = page;
        _element = element;
        Name = name;
        Url = url;
        _crossOrigin = crossOrigin;
    }

    public IPage Page => _page;

    public string Url { get; }

    public string Name { get; }

    public bool IsMain => _element == null;

    internal long? Element => _element;

    /// <summary>The frame this one sits in; null for the main frame.</summary>
    public IFrame? ParentFrame { get; internal set; }

    /// <summary>The frames directly inside this one.</summary>
    public IReadOnlyList<IFrame> ChildFrames { get; internal set; } = new List<IFrame>();

    /// <summary>Locators in this frame.</summary>
    public ILocator Locator(string selector, PageLocatorOptions? options = null) => _element switch
    {
        null => _page.Sel(selector, options),
        long id => new Locator(_page, new Chain(new[] { Step.Of(new Query.Handle(id)), Step.Of(new Query.Frame()) })).Sub(selector, options),
    };

    /// <summary>Run <paramref name="expression"/> (or a function source called with <paramref name="arg"/>) in this frame.</summary>
    public async Task<T> EvaluateAsync<T>(string expression, object? arg = null)
    {
        if (_element is not { } id)
        {
            return await _page.EvaluateAsync<T>(expression, arg).ConfigureAwait(false);
        }
        JsonNode? v;
        var encoded = Serialize.ToJson(Serialize.EncodeArg(arg));
        if (_crossOrigin)
        {
            var body = $"(function(){{var v=({expression});return typeof v==='function'?v(E.des({encoded})):v;}})()";
            v = await _page.EngineCallAsync(body, Url).ConfigureAwait(false);
        }
        else
        {
            var body = $"(function(){{var w=E.h({id}).contentWindow;var v=w.eval({Serialize.Quote($"({expression})")});return typeof v==='function'?v(E.des({encoded})):v;}})()";
            v = await _page.EngineCallAsync(body).ConfigureAwait(false);
        }
        return Serialize.As<T>(v, "frame.evaluate");
    }

    public override string ToString() => $"Frame({Url})";
}

internal sealed partial class Page
{
    /// <summary>The main frame and every iframe, depth first.</summary>
    public async Task<IReadOnlyList<IFrame>> FramesAsync()
    {
        var main = new Frame(this, null, "", Url, false);
        var outList = new List<Frame> { main };
        var parents = new List<(Frame Frame, long? Parent)>();
        var rows = await EngineCallAsync("E.frames()").ConfigureAwait(false);
        if (rows is JsonArray arr)
        {
            foreach (var row in arr)
            {
                if (Serialize.Long(row?[0]) is not { } id)
                {
                    continue;
                }
                var f = new Frame(this, id, Serialize.Str(row?[2]) ?? "", Serialize.Str(row?[3]) ?? "", Serialize.Long(row?[4]) == 1);
                outList.Add(f);
                parents.Add((f, Serialize.Long(row?[1])));
            }
        }
        foreach (var (f, parent) in parents)
        {
            f.ParentFrame = parent is { } p ? outList.FirstOrDefault(x => x.Element == p) ?? main : main;
        }
        foreach (var f in outList)
        {
            f.ChildFrames = outList.Where(x => x.ParentFrame == f).ToList();
        }
        return outList;
    }

    /// <summary>The main frame.</summary>
    public IFrame MainFrame => new Frame(this, null, "", Url, false);

    /// <summary>Wait until the page has loaded. <c>GotoAsync</c> already waits; this is for a page that navigated by itself.</summary>
    public Task WaitForLoadStateAsync() => WaitForFunctionCoreAsync("document.readyState === 'complete'", CurrentTimeouts.Navigation);
}
