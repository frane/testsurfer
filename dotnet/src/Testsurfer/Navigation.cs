using System;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>History moves and URL waits.</summary>
internal static class Navigation
{
    /// <summary>
    /// A Playwright URL glob as a regular expression source (the same in .NET
    /// and JavaScript): <c>**</c> any characters, <c>*</c> any but <c>/</c>,
    /// <c>{a,b}</c> alternatives.
    /// </summary>
    public static string GlobToRegex(string glob)
    {
        var o = new StringBuilder("^");
        var inGroup = false;
        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];
            if (c == '\\' && i + 1 < glob.Length)
            {
                // A backslash makes the next character literal.
                i++;
                var next = glob[i];
                if ("\\^$.|?+()[]{}*".Contains(next))
                {
                    o.Append('\\');
                }
                o.Append(next);
            }
            else if (c == '*' && i + 1 < glob.Length && glob[i + 1] == '*')
            {
                o.Append(".*");
                i++;
                // `**/` also matches nothing, so `**/api` matches `/api`.
                if (i + 1 < glob.Length && glob[i + 1] == '/')
                {
                    o.Append("/?");
                    i++;
                }
            }
            else if (c == '*')
            {
                o.Append("[^/]*");
            }
            else if (c == '{')
            {
                inGroup = true;
                o.Append('(');
            }
            else if (c == '}' && inGroup)
            {
                inGroup = false;
                o.Append(')');
            }
            else if (c == ',' && inGroup)
            {
                o.Append('|');
            }
            else if ("\\^$.|?+()[]".Contains(c))
            {
                o.Append('\\').Append(c);
            }
            else
            {
                o.Append(c);
            }
        }
        o.Append('$');
        return o.ToString();
    }

    /// <summary>A URL matcher as a JavaScript test of <c>u</c>: an exact URL, a glob (resolved against the base URL when relative), or a pattern.</summary>
    public static string UrlTestJs(Page page, TextMatch matcher)
    {
        if (matcher.IsRegex)
        {
            return $"new RegExp({Serialize.Quote(matcher.Source)}, {Serialize.Quote(matcher.Flags)}).test(u)";
        }
        var s = matcher.Text!;
        var pattern = s.StartsWith('*') || s.Contains("://", StringComparison.Ordinal) ? s : page.ResolveUrl(s);
        return pattern.IndexOfAny(new[] { '*', '{' }) >= 0
            ? $"new RegExp({Serialize.Quote(GlobToRegex(pattern))}).test(u)"
            : $"u === {Serialize.Quote(pattern)}";
    }
}

internal sealed partial class Page
{
    /// <summary>How long history moves wait for the URL to change before taking the move for a no-op (nothing in history).</summary>
    static readonly TimeSpan HistorySettle = TimeSpan.FromSeconds(2);
    static readonly TimeSpan UrlPoll = TimeSpan.FromMilliseconds(50);

    /// <summary>Wait until the URL matches (an exact URL, a <c>**</c> glob, or a regex).</summary>
    public async Task WaitForURLAsync(TextMatch url, PageWaitForURLOptions? options = null)
    {
        var budget = options?.Timeout is { } t ? TimeSpan.FromMilliseconds(t) : CurrentTimeouts.Navigation;
        var deadline = DateTime.UtcNow + budget;
        var script = $"(function(){{var u=location.href;return [u, {Navigation.UrlTestJs(this, url)}];}})()";
        var now = "";
        while (true)
        {
            try
            {
                var r = await EvaluateAsync<JsonNode?>(script).ConfigureAwait(false);
                if (r is JsonArray a && a.Count == 2)
                {
                    if (Serialize.Bool(a[1]))
                    {
                        return;
                    }
                    now = Serialize.Str(a[0]) ?? now;
                }
            }
            catch (TestsurferException)
            {
            }
            if (DateTime.UtcNow >= deadline)
            {
                throw TestsurferException.Timeout($"page.waitForURL: Timeout {(long)budget.TotalMilliseconds}ms exceeded; URL is {now}");
            }
            await Task.Delay(UrlPoll).ConfigureAwait(false);
        }
    }

    /// <summary>History back; returns once the URL changed (or at once when there is no history).</summary>
    public Task GoBackAsync() => HistoryMoveAsync(-1);

    public Task GoForwardAsync() => HistoryMoveAsync(1);

    async Task HistoryMoveAsync(int delta)
    {
        var before = await EvaluateAsync<string>("location.href").ConfigureAwait(false);
        await EvaluateAsync<JsonNode?>($"(history.go({delta}), 'ok')").ConfigureAwait(false);
        var deadline = DateTime.UtcNow + HistorySettle;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(UrlPoll).ConfigureAwait(false);
            try
            {
                if (await EvaluateAsync<string>("location.href").ConfigureAwait(false) != before)
                {
                    break;
                }
            }
            catch (TestsurferException)
            {
            }
        }
    }

    /// <summary>Load the current URL again.</summary>
    public async Task ReloadAsync()
    {
        var here = await EvaluateAsync<string>("location.href").ConfigureAwait(false);
        await GotoAsync(here).ConfigureAwait(false);
    }
}
