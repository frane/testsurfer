using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>
/// A page value held by the test (Playwright's <c>JSHandle</c>). Pass the
/// handle itself as an <c>EvaluateAsync</c> argument to hand the value back in.
/// </summary>
internal sealed class JSHandle : IJSHandle
{
    readonly Page _page;
    readonly string _preview;

    JSHandle(Page page, long id, string preview)
    {
        _page = page;
        Id = id;
        _preview = preview;
    }

    internal long Id { get; }

    /// <summary>The handle the expression's value (awaited) gets.</summary>
    internal static async Task<JSHandle> AdoptAsync(Page page, string expr)
    {
        var v = await page.EngineCallAsync($"E.adoptValue({expr})").ConfigureAwait(false);
        var id = Serialize.Long(v?["id"]) ?? throw TestsurferException.Usage($"evaluateHandle: the page sent no handle: {Serialize.ToJson(v)}");
        return new JSHandle(page, id, Serialize.Str(v?["p"]) ?? "");
    }

    string Call(string function, object? arg) => $"({function})(E.h({Id}),E.des({Serialize.ToJson(Serialize.EncodeArg(arg))}))";

    /// <summary>Call <c>function(value, arg)</c> in the page and return its result.</summary>
    public async Task<T> EvaluateAsync<T>(string expression, object? arg = null)
    {
        var v = await _page.EngineCallAsync(Call(expression, arg)).ConfigureAwait(false);
        return Serialize.As<T>(v, "jsHandle.evaluate");
    }

    public Task<JsonElement?> EvaluateAsync(string expression, object? arg = null) => EvaluateAsync<JsonElement?>(expression, arg);

    /// <summary>Like <c>EvaluateAsync</c>, keeping the result in the page.</summary>
    public async Task<IJSHandle> EvaluateHandleAsync(string expression, object? arg = null) => await AdoptAsync(_page, Call(expression, arg)).ConfigureAwait(false);

    /// <summary>The value, serialized back.</summary>
    public async Task<T> JsonValueAsync<T>()
    {
        var v = await _page.EngineCallAsync($"E.h({Id})").ConfigureAwait(false);
        return Serialize.As<T>(v, "jsHandle.jsonValue");
    }

    /// <summary>A handle to one property of the value.</summary>
    public async Task<IJSHandle> GetPropertyAsync(string propertyName) =>
        await AdoptAsync(_page, $"(function(v){{return v==null?undefined:v[{Serialize.Quote(propertyName)}];}})(E.h({Id}))").ConfigureAwait(false);

    /// <summary>Let the page forget the value.</summary>
    public async Task DisposeAsync()
    {
        try
        {
            await _page.EngineCallAsync($"E.drop({Id})").ConfigureAwait(false);
        }
        catch (TestsurferException)
        {
        }
    }

    public override string ToString() => $"JSHandle@{_preview}";
}

internal sealed partial class Page
{
    /// <summary>Like <c>EvaluateAsync</c>, but keeps the result in the page and returns a handle to it.</summary>
    public async Task<IJSHandle> EvaluateHandleAsync(string expression, object? arg = null) =>
        await JSHandle.AdoptAsync(this, EvalBody(expression, arg)).ConfigureAwait(false);
}
