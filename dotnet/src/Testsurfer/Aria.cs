using System;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>Accessibility snapshots, rendered and matched by the daemon (<c>vs_aria</c>).</summary>
internal static class Aria
{
    internal sealed record Result(bool Found, bool? Matched, string Text);

    /// <summary>One <c>vs_aria</c> call: the page, or the element <paramref name="scope"/> finds (strict).</summary>
    public static async Task<Result> CallAsync(Page page, Locator? scope, string? template, TimeSpan timeout)
    {
        var pageId = await page.EnsureOpenAsync().ConfigureAwait(false);
        var req = new WireRequest("vs_aria")
            .Arg(pageId)
            .Flag("session", page.SessionId)
            .Flag("timeout", ((long)timeout.TotalMilliseconds).ToString());
        if (scope != null)
        {
            var r = scope.Request("refs", new JsonObject());
            req.Flag("locate", Serialize.ToJson(new JsonObject { ["steps"] = r.Steps, ["op"] = "refs", ["args"] = new JsonObject() }));
        }
        if (template != null)
        {
            req.Flag("expect", Convert.ToBase64String(Encoding.UTF8.GetBytes(template)));
        }
        var resp = await page.Wire.CallAsync(req).ConfigureAwait(false);
        var text = resp.Field("text ") is { } b ? Encoding.UTF8.GetString(Net.Unb64(b)) : "";
        var match = resp.Field("match ");
        return new Result(resp.Field("found ") == "1", match == null ? null : match == "1", text);
    }
}
