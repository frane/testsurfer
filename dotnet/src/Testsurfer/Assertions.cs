using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>
/// Web-first assertions: <c>await Expect(locator).ToHaveTextAsync("Saved")</c>.
/// Each matcher sends vibesurfer a read and a test; the daemon polls until the
/// assertion holds or the expect timeout passes, and a failure prints
/// Playwright's message.
/// </summary>
public static class Assertions
{
    /// <summary>Assertions on a locator.</summary>
    public static LocatorAssertions Expect(ILocator locator) => new(Locator.Of(locator), false, null, null);

    /// <summary>Assertions on a page.</summary>
    public static PageAssertions Expect(IPage page) => new(page as Page ?? throw TestsurferException.Usage("a page from another library cannot be used here"), false, null);

    /// <summary>Poll <paramref name="read"/> until its value passes, as Playwright's <c>expect.poll</c>.</summary>
    public static PollAssertions<T> ExpectPoll<T>(Func<Task<T>> read) => new(read);

    /// <summary><c>toMatchSnapshot</c> for bytes: a PNG compares as an image, anything else byte for byte. A missing baseline is written and fails.</summary>
    public static void MatchSnapshot(byte[] value, string name, ScreenshotOptions? options = null) => Snapshot.Match(value, name, options ?? new ScreenshotOptions());

    /// <summary>Where the baseline for <paramref name="name"/> lives: <c>snapshots/&lt;name&gt;-&lt;platform&gt;.png</c> in the test project, or <c>TESTSURFER_SNAPSHOT_DIR</c>.</summary>
    public static string SnapshotPath(string name) => Snapshot.SnapshotPath(name);
}

/// <summary>A value assertion that polls; see <see cref="Assertions.ExpectPoll{T}"/>.</summary>
public sealed class PollAssertions<T>
{
    readonly Func<Task<T>> _read;
    TimeSpan _timeout = TimeSpan.FromSeconds(5);
    long[] _intervals = { 100, 250, 500, 1000 };

    internal PollAssertions(Func<Task<T>> read)
    {
        _read = read;
    }

    /// <summary>Poll this long (milliseconds) instead of 5 seconds.</summary>
    public PollAssertions<T> WithTimeout(float timeout)
    {
        _timeout = TimeSpan.FromMilliseconds(timeout);
        return this;
    }

    /// <summary>Pauses between reads, in milliseconds; the last repeats.</summary>
    public PollAssertions<T> WithIntervals(params long[] intervals)
    {
        if (intervals.Length > 0)
        {
            _intervals = intervals;
        }
        return this;
    }

    /// <summary>Wait until the value equals <paramref name="expected"/>.</summary>
    public async Task ToEqualAsync(T expected)
    {
        var deadline = DateTime.UtcNow + _timeout;
        object? last = null;
        var haveLast = false;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var v = await _read().ConfigureAwait(false);
                if (EqualityComparer<T>.Default.Equals(v, expected))
                {
                    return;
                }
                last = v;
            }
            catch (TestsurferException e)
            {
                last = e;
            }
            haveLast = true;
            if (DateTime.UtcNow >= deadline)
            {
                break;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(_intervals[Math.Min(attempt, _intervals.Length - 1)])).ConfigureAwait(false);
        }
        var received = !haveLast ? "nothing" : last is TestsurferException ex ? $"error: {ex.Message}" : Show.Value(last);
        throw new TestsurferException(ErrorKind.Assertion,
            $"expect.poll: Timeout {(long)_timeout.TotalMilliseconds}ms exceeded.\n\nExpected: {Show.Value(expected)}\nReceived: {received}\n");
    }
}

internal static class Show
{
    /// <summary>A value as a failure prints it: JSON.</summary>
    public static string Value(object? v) => v switch
    {
        null => "null",
        JsonNode n => Serialize.ToJson(n),
        string s => Serialize.Quote(s),
        bool b => b ? "true" : "false",
        _ => JsonSerializer.Serialize(v, v.GetType(), Serialize.Relaxed),
    };

    /// <summary>A string as Playwright shows a value: JSON for strings, <c>/re/</c> for patterns.</summary>
    public static string Text(TextMatch t) => t.Text is { } s ? Serialize.Quote(s) : t.Literal();

    public static string Node(JsonNode? v) => v is null ? "null" : Serialize.ToJson(v);
}

/// <summary>Options of the text matchers.</summary>
public sealed class LocatorAssertionsToHaveTextOptions
{
    public bool? IgnoreCase { get; set; }
    /// <summary>Compare <c>innerText</c> instead of <c>textContent</c>.</summary>
    public bool? UseInnerText { get; set; }
    public float? Timeout { get; set; }
}

/// <summary>Options of the assertions that only take a timeout.</summary>
public sealed class LocatorAssertionsOptions
{
    public float? Timeout { get; set; }
}

public sealed class LocatorAssertionsToBeCheckedOptions
{
    /// <summary>False asserts the element is unchecked.</summary>
    public bool? Checked { get; set; }
    public float? Timeout { get; set; }
}

public sealed class LocatorAssertionsToBeVisibleOptions
{
    /// <summary>False asserts the element is hidden.</summary>
    public bool? Visible { get; set; }
    public float? Timeout { get; set; }
}

public sealed class LocatorAssertionsToBeEnabledOptions
{
    /// <summary>False asserts the element is disabled.</summary>
    public bool? Enabled { get; set; }
    public float? Timeout { get; set; }
}

public sealed class LocatorAssertionsToBeEditableOptions
{
    /// <summary>False asserts the element is read-only.</summary>
    public bool? Editable { get; set; }
    public float? Timeout { get; set; }
}

public sealed class LocatorAssertionsToBeAttachedOptions
{
    /// <summary>False asserts the element is detached.</summary>
    public bool? Attached { get; set; }
    public float? Timeout { get; set; }
}

public sealed class LocatorAssertionsToBeInViewportOptions
{
    /// <summary>The share of the element that must intersect the viewport.</summary>
    public double? Ratio { get; set; }
    public float? Timeout { get; set; }
}

/// <summary>What a matcher's header and lines print.</summary>
internal sealed class Spec
{
    public readonly string Name;
    /// <summary>What goes in the parentheses: <c>expected</c> or nothing.</summary>
    public readonly string Arg;
    public readonly string Expected;
    public string? ExpectedLabel;
    public string? ReceivedLabel;

    public Spec(string name, string arg, string expected)
    {
        Name = name;
        Arg = arg;
        Expected = expected;
    }

    public Spec Labels(string expected, string received)
    {
        ExpectedLabel = expected;
        ReceivedLabel = received;
        return this;
    }
}

/// <summary>One reading of the page, as a failure prints it.</summary>
internal sealed class Sample
{
    public bool Found;
    public string? Received;
    /// <summary>Replaces the Expected/Received lines (array matchers).</summary>
    public string? Diff;
    public List<string>? Log;
}

/// <summary>A reading as vibesurfer's engine reports it.</summary>
internal sealed class EngineSample
{
    public bool Found;
    public bool MissingOk;
    public JsonNode? R;
    public long? N;
    public string? P;
    /// <summary>Per item of a list test: whether it matched.</summary>
    public List<bool> M = new();

    public static EngineSample Parse(JsonNode? s) => new()
    {
        Found = Serialize.Bool(s?["found"]),
        MissingOk = Serialize.Bool(s?["missingOk"]),
        R = s?["r"]?.DeepClone(),
        N = Serialize.Long(s?["n"]),
        P = Serialize.Str(s?["p"]),
        M = (s?["m"] as JsonArray)?.Select(Serialize.Bool).ToList() ?? new List<bool>(),
    };
}

internal static class Render
{
    /// <summary>Playwright's text normalization: zero-width characters out, whitespace collapsed.</summary>
    public static string Normalize(string s) =>
        string.Join(" ", s.Replace("​", "").Replace("­", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>jest-style diff of two string lists, as Playwright prints array mismatches.</summary>
    public static string ArrayDiff(IReadOnlyList<TextMatch> expected, IReadOnlyList<string> received, IReadOnlyList<bool> matched)
    {
        var lines = new List<string>();
        int minus = 0, plus = 0;
        for (var i = 0; i < Math.Max(expected.Count, received.Count); i++)
        {
            var e = i < expected.Count ? Show.Text(expected[i]) : null;
            var r = i < received.Count ? Serialize.Quote(received[i]) : null;
            if (e != null && r != null && i < matched.Count && matched[i])
            {
                lines.Add($"    {r},");
                continue;
            }
            if (e != null)
            {
                lines.Add($"-   {e},");
                minus++;
            }
            if (r != null)
            {
                lines.Add($"+   {r},");
                plus++;
            }
        }
        var outLines = new List<string> { $"- Expected  - {minus}", $"+ Received  + {plus}", "", "  Array [" };
        outLines.AddRange(lines);
        outLines.Add("  ]");
        return string.Join("\n", outLines);
    }

    /// <summary>An array matcher's printed result: a diff, or plain lines when negated.</summary>
    public static Sample ArrayOut(IReadOnlyList<TextMatch> expected, IReadOnlyList<string> received, IReadOnlyList<bool> matched, bool negated) =>
        negated
            ? new Sample { Found = true, Received = Serialize.ToJson(new JsonArray(received.Select(x => (JsonNode?)x).ToArray())) }
            : new Sample { Found = true, Diff = ArrayDiff(expected, received, matched) };

    public static List<string> ResolvedLog(long n) => new() { $"locator resolved to {n} element{(n == 1 ? "" : "s")}" };

    public static string ListJson(IEnumerable<TextMatch> items) =>
        Serialize.ToJson(new JsonArray(items.Select(t => (JsonNode?)(t.Text ?? t.Literal())).ToArray()));

    /// <summary>The failure message, in Playwright's layout.</summary>
    public static string Message(string subject, string? locator, Spec spec, bool negated, TimeSpan timeout, Sample? last, string? error, string? custom)
    {
        var not = negated ? "not." : "";
        var ms = (long)timeout.TotalMilliseconds;
        var o = new List<string>();
        if (custom != null)
        {
            o.Add(custom);
            o.Add("");
        }
        o.Add($"expect({subject}).{not}{spec.Name}({spec.Arg}) failed");
        o.Add("");
        var expected = (negated && !spec.Expected.StartsWith("predicate to", StringComparison.Ordinal) ? "not " : "") + spec.Expected;
        var loc = locator != null ? new[] { ("Locator", locator) } : Array.Empty<(string, string)>();
        if (error != null)
        {
            foreach (var (k, v) in loc)
            {
                o.Add($"{k}: {v}");
            }
            o.Add($"Expected: {expected}");
            o.Add(error);
        }
        else if (last == null || !last.Found)
        {
            foreach (var (k, v) in loc)
            {
                o.Add($"{k}: {v}");
            }
            o.Add($"Expected: {expected}");
            o.Add($"Timeout: {ms}ms");
            o.Add("Error: element(s) not found");
        }
        else if (last.Diff != null)
        {
            foreach (var (k, v) in loc)
            {
                o.Add($"{k}: {v}");
            }
            o.Add($"Timeout: {ms}ms");
            o.Add(last.Diff);
        }
        else
        {
            var received = last.Received ?? "";
            var el = spec.ExpectedLabel ?? "Expected";
            var rl = spec.ReceivedLabel ?? "Received";
            if (el == "Expected" && rl == "Received")
            {
                foreach (var (k, v) in loc)
                {
                    o.Add($"{k}:  {v}");
                }
                o.Add($"Expected: {expected}");
                o.Add($"Received: {received}");
                o.Add($"Timeout:  {ms}ms");
            }
            else
            {
                // Playwright aligns the two values, except in a negated message.
                var w = negated ? 0 : Math.Max(el.Length, rl.Length) + 2;
                foreach (var (k, v) in loc)
                {
                    o.Add($"{k}: {v}");
                }
                string Label(string l) => w > 0 ? (l + ":").PadRight(w) : l + ": ";
                o.Add(Label(el) + expected);
                o.Add(Label(rl) + received);
                o.Add($"Timeout: {ms}ms");
            }
        }
        var log = new List<string> { $"Expect \"{(negated ? "not " : "")}{spec.Name}\" with timeout {ms}ms" };
        if (locator != null)
        {
            log.Add($"waiting for {locator}");
        }
        if (last?.Log != null)
        {
            log.AddRange(last.Log);
        }
        if (last != null && error == null && last.Found && last.Diff == null && last.Received is { } r)
        {
            var v = r.StartsWith('"') || r.StartsWith('[') || r.StartsWith('{') ? r : Serialize.Quote(r);
            log.Add($"  - unexpected value {v}");
        }
        o.Add("");
        o.Add("Call log:");
        foreach (var l in log)
        {
            o.Add(l.StartsWith("  ", StringComparison.Ordinal) ? $"  {l}" : $"  - {l}");
        }
        o.Add("");
        return string.Join("\n", o);
    }

    /// <summary>An error during an assertion as one "Error: ..." line; whether it is fatal.</summary>
    public static (string Line, bool Fatal) ErrorLine(TestsurferException e)
    {
        var fatal = e.Kind == ErrorKind.StrictMode || e.Message.StartsWith("Error: ", StringComparison.Ordinal);
        var msg = e.Message.TrimEnd('\n');
        // "locator.x: Error: ..." and "Error: ..." both print as one "Error: ..." line.
        var i = msg.IndexOf(": Error: ", StringComparison.Ordinal);
        var bare = i >= 0 && !msg.Substring(0, i).Contains(' ') ? msg.Substring(i + 2) : msg;
        if (bare.StartsWith("Error: ", StringComparison.Ordinal))
        {
            return (bare, fatal);
        }
        var j = bare.IndexOf(": ", StringComparison.Ordinal);
        var stripped = j >= 0 && !bare.Substring(0, j).Contains(' ') ? bare.Substring(j + 2) : bare;
        return ($"Error: {stripped}", fatal);
    }
}

/// <summary>Assertions on a locator; see <see cref="Assertions.Expect(ILocator)"/>.</summary>
public sealed class LocatorAssertions
{
    readonly Locator _locator;
    readonly bool _negated;
    readonly TimeSpan? _timeout;
    readonly string? _message;

    internal LocatorAssertions(Locator locator, bool negated, TimeSpan? timeout, string? message)
    {
        _locator = locator;
        _negated = negated;
        _timeout = timeout;
        _message = message;
    }

    /// <summary>The opposite assertion.</summary>
    public LocatorAssertions Not => new(_locator, !_negated, _timeout, _message);

    /// <summary>Poll this long (milliseconds) instead of the expect timeout.</summary>
    public LocatorAssertions WithTimeout(float timeout) => new(_locator, _negated, TimeSpan.FromMilliseconds(timeout), _message);

    /// <summary>A message printed above the failure.</summary>
    public LocatorAssertions WithMessage(string message) => new(_locator, _negated, _timeout, message);

    LocatorAssertions Opts(float? timeout) => timeout is { } t ? WithTimeout(t) : this;

    TimeSpan Budget => _timeout ?? _locator.Page.CurrentTimeouts.Expect;

    internal (Locator Locator, TimeSpan Budget, bool Negated) Parts => (_locator, Budget, _negated);

    TestsurferException Fail(Spec spec, Sample? last, string? error) =>
        new(ErrorKind.Assertion, Render.Message("locator", _locator.ToString(), spec, _negated, Budget, last, error, _message));

    /// <summary>Send the check, let the daemon poll it, and render a failure.</summary>
    async Task CheckAsync(Spec spec, JsonNode read, JsonNode test, bool missingOk, Func<EngineSample, Sample> toSample)
    {
        var budget = Budget;
        var deadline = DateTime.UtcNow + budget;
        var args = new JsonObject { ["read"] = read, ["test"] = test, ["missingOk"] = missingOk, ["not"] = _negated };
        LocateRequest req;
        try
        {
            req = _locator.Request("expect", args);
            req.Many = true;
        }
        catch (TestsurferException e)
        {
            throw Fail(spec, null, Render.ErrorLine(e).Line);
        }
        while (true)
        {
            var left = deadline - DateTime.UtcNow;
            if (left < TimeSpan.FromMilliseconds(1))
            {
                left = TimeSpan.FromMilliseconds(1);
            }
            LocateReply r;
            try
            {
                r = await _locator.Page.LocateWaitingAsync(req, left, null, null).ConfigureAwait(false);
            }
            catch (TestsurferException e)
            {
                var (line, fatal) = Render.ErrorLine(e);
                if (fatal || DateTime.UtcNow >= deadline)
                {
                    throw Fail(spec, null, line);
                }
                // Not fatal (a navigation under the call): wait on.
                await Task.Delay(50).ConfigureAwait(false);
                continue;
            }
            if (r.Is("ok"))
            {
                return;
            }
            if (r.Is("strict"))
            {
                throw Fail(spec, null, Render.ErrorLine(_locator.StrictError($"expect.{spec.Name}", r)).Line);
            }
            var s = EngineSample.Parse(r.Sample);
            if (!s.Found && !s.MissingOk)
            {
                throw Fail(spec, new Sample(), null);
            }
            var o = toSample(s);
            if (o.Log == null && s.P != null)
            {
                o.Log = new List<string> { $"locator resolved to {s.P}" };
            }
            throw Fail(spec, o, null);
        }
    }

    static JsonObject Op(string op) => new() { ["op"] = op };

    static JsonObject Op(string op, string name) => new() { ["op"] = op, ["args"] = new JsonObject { ["name"] = name } };

    /// <summary>A boolean element state: passes when <paramref name="op"/> reads <paramref name="want"/>.</summary>
    Task StateAsync(string name, string yes, string no, string op, bool want)
    {
        var spec = new Spec(name, "", want ? yes : no);
        return CheckAsync(spec, Op(op), new JsonObject { ["t"] = "eq", ["v"] = want }, false,
            s => new Sample { Found = true, Received = Serialize.Bool(s.R) ? yes : no });
    }

    public Task ToBeVisibleAsync(LocatorAssertionsToBeVisibleOptions? options = null)
    {
        if (options?.Visible == false)
        {
            return Opts(options.Timeout).ToBeHiddenAsync();
        }
        return Opts(options?.Timeout).VisibleAsync();
    }

    Task VisibleAsync()
    {
        var spec = new Spec("toBeVisible", "", "visible");
        return CheckAsync(spec, Op("visible"), new JsonObject { ["t"] = "eq", ["v"] = true }, _negated,
            s => new Sample { Found = s.Found, Received = Serialize.Bool(s.R) ? "visible" : "hidden" });
    }

    public Task ToBeHiddenAsync(LocatorAssertionsOptions? options = null)
    {
        var self = Opts(options?.Timeout);
        var spec = new Spec("toBeHidden", "", "hidden");
        return self.CheckAsync(spec, Op("visible"), new JsonObject { ["t"] = "eq", ["v"] = false }, !_negated,
            s => new Sample { Found = s.Found, Received = Serialize.Bool(s.R) ? "visible" : "hidden" });
    }

    public Task ToBeAttachedAsync(LocatorAssertionsToBeAttachedOptions? options = null)
    {
        var self = options?.Attached == false ? Not.Opts(options.Timeout) : Opts(options?.Timeout);
        var spec = new Spec("toBeAttached", "", "attached");
        return self.CheckAsync(spec, new JsonObject { ["op"] = "count", ["many"] = true }, new JsonObject { ["t"] = "attached", ["v"] = true }, false,
            s => new Sample { Found = true, Received = (s.N ?? 0) > 0 ? "attached" : "detached" });
    }

    public Task ToBeCheckedAsync(LocatorAssertionsToBeCheckedOptions? options = null) => Opts(options?.Timeout).CheckedAsync(options?.Checked ?? true);

    Task CheckedAsync(bool want)
    {
        static string Word(bool c) => c ? "checked" : "unchecked";
        var spec = new Spec("toBeChecked", want ? "" : "{ checked: false }", Word(want));
        return CheckAsync(spec, Op("checkedMixed"), new JsonObject { ["t"] = "checked", ["want"] = want }, false,
            s => s.R?["c"] is JsonValue c && c.TryGetValue<bool>(out var b) ? new Sample { Found = true, Received = Word(b) } : new Sample());
    }

    public Task ToBeDisabledAsync(LocatorAssertionsOptions? options = null) =>
        Opts(options?.Timeout).StateAsync("toBeDisabled", "disabled", "enabled", "disabled", true);

    public Task ToBeEnabledAsync(LocatorAssertionsToBeEnabledOptions? options = null) =>
        options?.Enabled == false
            ? Opts(options.Timeout).ToBeDisabledAsync()
            : Opts(options?.Timeout).StateAsync("toBeEnabled", "disabled", "enabled", "disabled", false);

    public Task ToBeEditableAsync(LocatorAssertionsToBeEditableOptions? options = null) =>
        (options?.Editable == false ? Not.Opts(options.Timeout) : Opts(options?.Timeout))
            .StateAsync("toBeEditable", "editable", "readOnly", "editable", true);

    public Task ToBeFocusedAsync(LocatorAssertionsOptions? options = null) =>
        Opts(options?.Timeout).StateAsync("toBeFocused", "focused", "inactive", "focused", true);

    public Task ToBeEmptyAsync(LocatorAssertionsOptions? options = null) =>
        Opts(options?.Timeout).StateAsync("toBeEmpty", "empty", "notEmpty", "empty", true);

    /// <summary>The element intersects the viewport (by at least <c>Ratio</c> when given).</summary>
    public Task ToBeInViewportAsync(LocatorAssertionsToBeInViewportOptions? options = null)
    {
        var self = Opts(options?.Timeout);
        var ratio = options?.Ratio;
        var spec = new Spec("toBeInViewport", ratio is { } r ? $"{{ ratio: {Fmt.Num(r)} }}" : "", "in viewport");
        return self.CheckAsync(spec, Op("inViewport"), new JsonObject { ["t"] = "ratio", ["min"] = ratio is { } m ? JsonValue.Create(m) : null }, false,
            s => new Sample { Found = true, Received = $"viewport ratio {Fmt.Num(Serialize.Double(s.R) ?? 0)}" });
    }

    /// <summary>The element's text equals <paramref name="expected"/> (whitespace-normalized) or matches the regex.</summary>
    public Task ToHaveTextAsync(TextMatch expected, LocatorAssertionsToHaveTextOptions? options = null) =>
        Opts(options?.Timeout).TextAsync("toHaveText", expected, false, options);

    /// <summary>The matches' texts, one per element, in order.</summary>
    public Task ToHaveTextAsync(IEnumerable<string> expected, LocatorAssertionsToHaveTextOptions? options = null) =>
        Opts(options?.Timeout).TextsAsync("toHaveText", expected.Select(s => (TextMatch)s).ToList(), false, options);

    public Task ToHaveTextAsync(IEnumerable<Regex> expected, LocatorAssertionsToHaveTextOptions? options = null) =>
        Opts(options?.Timeout).TextsAsync("toHaveText", expected.Select(s => (TextMatch)s).ToList(), false, options);

    public Task ToHaveTextAsync(IEnumerable<TextMatch> expected, LocatorAssertionsToHaveTextOptions? options = null) =>
        Opts(options?.Timeout).TextsAsync("toHaveText", expected.ToList(), false, options);

    /// <summary>The element's text contains <paramref name="expected"/> or matches the regex.</summary>
    public Task ToContainTextAsync(TextMatch expected, LocatorAssertionsToHaveTextOptions? options = null) =>
        Opts(options?.Timeout).TextAsync("toContainText", expected, true, options);

    /// <summary>Matches whose texts contain the expected ones, in order.</summary>
    public Task ToContainTextAsync(IEnumerable<string> expected, LocatorAssertionsToHaveTextOptions? options = null) =>
        Opts(options?.Timeout).TextsAsync("toContainText", expected.Select(s => (TextMatch)s).ToList(), true, options);

    public Task ToContainTextAsync(IEnumerable<Regex> expected, LocatorAssertionsToHaveTextOptions? options = null) =>
        Opts(options?.Timeout).TextsAsync("toContainText", expected.Select(s => (TextMatch)s).ToList(), true, options);

    public Task ToContainTextAsync(IEnumerable<TextMatch> expected, LocatorAssertionsToHaveTextOptions? options = null) =>
        Opts(options?.Timeout).TextsAsync("toContainText", expected.ToList(), true, options);

    Task TextAsync(string name, TextMatch expected, bool substring, LocatorAssertionsToHaveTextOptions? o)
    {
        var spec = new Spec(name, "expected", Show.Text(expected));
        if (expected.IsRegex)
        {
            spec.Labels("Expected pattern", "Received string");
        }
        else if (substring)
        {
            spec.Labels("Expected substring", "Received string");
        }
        var op = o?.UseInnerText == true ? "innerText" : "elText";
        var isRe = expected.IsRegex;
        var test = new JsonObject
        {
            ["t"] = "text",
            ["e"] = expected.WirePlain(),
            ["substring"] = substring,
            ["ignoreCase"] = o?.IgnoreCase is { } ic ? JsonValue.Create(ic) : null,
        };
        return CheckAsync(spec, Op(op), test, false, s =>
        {
            var t = Serialize.Str(s.R) ?? "";
            return new Sample { Found = true, Received = Serialize.Quote(isRe ? t : Render.Normalize(t)) };
        });
    }

    Task TextsAsync(string name, List<TextMatch> expected, bool substring, LocatorAssertionsToHaveTextOptions? o)
    {
        var spec = new Spec(name, "expected", Render.ListJson(expected));
        var op = o?.UseInnerText == true ? "innerTexts" : "elTexts";
        var test = new JsonObject
        {
            ["t"] = "texts",
            ["e"] = new JsonArray(expected.Select(e => (JsonNode?)e.WirePlain()).ToArray()),
            ["substring"] = substring,
            ["ignoreCase"] = o?.IgnoreCase is { } ic ? JsonValue.Create(ic) : null,
        };
        var negated = _negated;
        return CheckAsync(spec, new JsonObject { ["op"] = op, ["many"] = true }, test, false, s =>
        {
            var texts = (s.R as JsonArray)?.Select(x => Serialize.Str(x) ?? "").ToList() ?? new List<string>();
            var o2 = Render.ArrayOut(expected, texts, s.M, negated);
            o2.Log = Render.ResolvedLog(texts.Count);
            return o2;
        });
    }

    /// <summary>The field's value equals <paramref name="value"/> exactly, or matches the regex.</summary>
    public Task ToHaveValueAsync(TextMatch value, LocatorAssertionsOptions? options = null)
    {
        var spec = new Spec("toHaveValue", "expected", Show.Text(value));
        return Opts(options?.Timeout).CheckAsync(spec, Op("value"), new JsonObject { ["t"] = "text", ["e"] = value.WirePlain(), ["normalize"] = false }, false,
            s => new Sample { Found = true, Received = Show.Node(s.R) });
    }

    /// <summary>A multi-select's selected values.</summary>
    public Task ToHaveValuesAsync(IEnumerable<string> values, LocatorAssertionsOptions? options = null) =>
        ToHaveValuesAsync(values.Select(v => (TextMatch)v), options);

    public Task ToHaveValuesAsync(IEnumerable<Regex> values, LocatorAssertionsOptions? options = null) =>
        ToHaveValuesAsync(values.Select(v => (TextMatch)v), options);

    public Task ToHaveValuesAsync(IEnumerable<TextMatch> values, LocatorAssertionsOptions? options = null)
    {
        var expected = values.ToList();
        var spec = new Spec("toHaveValues", "expected", Render.ListJson(expected));
        var test = new JsonObject
        {
            ["t"] = "texts",
            ["e"] = new JsonArray(expected.Select(e => (JsonNode?)e.WirePlain()).ToArray()),
            ["normalize"] = false,
        };
        var negated = _negated;
        return Opts(options?.Timeout).CheckAsync(spec, Op("values"), test, false, s =>
        {
            var v = (s.R as JsonArray)?.Select(x => Serialize.Str(x) ?? "").ToList() ?? new List<string>();
            // A one-element read carries no per-item matches; compare as shown.
            var m = v.Zip(expected, (x, e) => e.Text is { } t && t == x).ToList();
            return Render.ArrayOut(expected, v, m, negated);
        });
    }

    /// <summary>The attribute is present.</summary>
    public Task ToHaveAttributeAsync(string name, LocatorAssertionsOptions? options = null) => AttributeAsync(name, null, options);

    /// <summary>The attribute equals <paramref name="value"/> or matches the regex.</summary>
    public Task ToHaveAttributeAsync(string name, TextMatch value, LocatorAssertionsOptions? options = null) => AttributeAsync(name, value, options);

    Task AttributeAsync(string name, TextMatch? value, LocatorAssertionsOptions? options)
    {
        Spec spec;
        if (value == null)
        {
            spec = new Spec("toHaveAttribute", "expected", "have attribute");
        }
        else if (value.IsRegex)
        {
            spec = new Spec("toHaveAttribute", "expected", Show.Text(value)).Labels("Expected pattern", "Received string");
        }
        else
        {
            spec = new Spec("toHaveAttribute", "expected", Show.Text(value));
        }
        var test = new JsonObject { ["t"] = "attr", ["normalize"] = false };
        if (value != null)
        {
            test["e"] = value.WirePlain();
        }
        return Opts(options?.Timeout).CheckAsync(spec, Op("attr", name), test, false, s =>
        {
            var str = Serialize.Str(s.R);
            string received;
            if (value == null)
            {
                received = str != null ? "have attribute" : "not have attribute";
            }
            else if (str == null)
            {
                // null and "" print alike, so say that instead of a confusing "null".
                received = value.IsRegex ? "\"\"" : value.Text == "" ? "serializes to the same string" : "null";
            }
            else
            {
                received = Serialize.Quote(str);
            }
            return new Sample { Found = true, Received = received };
        });
    }

    /// <summary>The class attribute equals <paramref name="expected"/> (whitespace-normalized) or matches the regex.</summary>
    public Task ToHaveClassAsync(TextMatch expected, LocatorAssertionsOptions? options = null)
    {
        var spec = new Spec("toHaveClass", "expected", Show.Text(expected));
        if (expected.IsRegex)
        {
            spec.Labels("Expected pattern", "Received string");
        }
        return Opts(options?.Timeout).CheckAsync(spec, Op("attr", "class"), new JsonObject { ["t"] = "text", ["e"] = expected.WirePlain() }, false,
            s => new Sample { Found = true, Received = Serialize.Quote(Serialize.Str(s.R) ?? "") });
    }

    /// <summary>Every class in <paramref name="expected"/> is present.</summary>
    public Task ToContainClassAsync(string expected, LocatorAssertionsOptions? options = null)
    {
        var spec = new Spec("toContainClass", "expected", Serialize.Quote(expected)).Labels("Expected", "Received");
        return Opts(options?.Timeout).CheckAsync(spec, Op("attr", "class"), new JsonObject { ["t"] = "classes", ["e"] = expected }, false,
            s => new Sample { Found = true, Received = Serialize.Quote(Serialize.Str(s.R) ?? "") });
    }

    public Task ToHaveIdAsync(TextMatch id, LocatorAssertionsOptions? options = null)
    {
        var spec = new Spec("toHaveId", "expected", Show.Text(id));
        return Opts(options?.Timeout).CheckAsync(spec, Op("attr", "id"), new JsonObject { ["t"] = "text", ["e"] = id.WirePlain(), ["normalize"] = false }, false,
            s => new Sample { Found = true, Received = Serialize.Quote(Serialize.Str(s.R) ?? "") });
    }

    /// <summary>A computed style property equals <paramref name="value"/> or matches the regex.</summary>
    public Task ToHaveCSSAsync(string name, TextMatch value, LocatorAssertionsOptions? options = null)
    {
        var spec = new Spec("toHaveCSS", "expected", Show.Text(value));
        return Opts(options?.Timeout).CheckAsync(spec, Op("css", name), new JsonObject { ["t"] = "text", ["e"] = value.WirePlain(), ["normalize"] = false }, false,
            s => new Sample { Found = true, Received = Show.Node(s.R) });
    }

    /// <summary>A JavaScript property of the element equals <paramref name="value"/> (deeply).</summary>
    public Task ToHaveJSPropertyAsync(string name, object? value, LocatorAssertionsOptions? options = null)
    {
        var spec = new Spec("toHaveJSProperty", "expected", Show.Node(Serialize.Plain(value)));
        return Opts(options?.Timeout).CheckAsync(spec, Op("prop", name), new JsonObject { ["t"] = "eq", ["v"] = Serialize.EncodeArg(value), ["ser"] = true }, false,
            s => new Sample { Found = true, Received = Show.Node(s.R) });
    }

    public Task ToHaveRoleAsync(AriaRole role, LocatorAssertionsOptions? options = null) => ToHaveRoleAsync(EnumWire.Role(role), options);

    public Task ToHaveRoleAsync(string role, LocatorAssertionsOptions? options = null)
    {
        var spec = new Spec("toHaveRole", "expected", Serialize.Quote(role));
        return Opts(options?.Timeout).CheckAsync(spec, Op("role"), new JsonObject { ["t"] = "eq", ["v"] = role }, false,
            s => new Sample { Found = true, Received = Show.Node(s.R) });
    }

    public Task ToHaveAccessibleNameAsync(TextMatch name, LocatorAssertionsOptions? options = null)
    {
        var spec = new Spec("toHaveAccessibleName", "expected", Show.Text(name));
        return Opts(options?.Timeout).CheckAsync(spec, Op("name"), new JsonObject { ["t"] = "text", ["e"] = name.WirePlain() }, false,
            s => new Sample { Found = true, Received = Show.Node(s.R) });
    }

    public Task ToHaveAccessibleDescriptionAsync(TextMatch description, LocatorAssertionsOptions? options = null)
    {
        var spec = new Spec("toHaveAccessibleDescription", "expected", Show.Text(description));
        return Opts(options?.Timeout).CheckAsync(spec, Op("description"), new JsonObject { ["t"] = "text", ["e"] = description.WirePlain() }, false,
            s => new Sample { Found = true, Received = Show.Node(s.R) });
    }

    /// <summary>The locator matches <paramref name="count"/> elements.</summary>
    public Task ToHaveCountAsync(int count, LocatorAssertionsOptions? options = null)
    {
        var spec = new Spec("toHaveCount", "expected", count.ToString());
        return Opts(options?.Timeout).CheckAsync(spec, new JsonObject { ["op"] = "count", ["many"] = true }, new JsonObject { ["t"] = "count", ["v"] = count }, false, s =>
        {
            var n = Serialize.Long(s.R) ?? 0;
            return new Sample { Found = true, Received = n.ToString(), Log = Render.ResolvedLog(n) };
        });
    }

    /// <summary>
    /// The element's accessibility subtree matches <paramref name="expected"/> (one
    /// <c>- role "name"</c> line per node, children indented under a colon).
    /// </summary>
    public async Task ToMatchAriaSnapshotAsync(string expected, LocatorAssertionsOptions? options = null)
    {
        var self = Opts(options?.Timeout);
        var (locator, budget, negated) = self.Parts;
        var got = await Aria.CallAsync(locator.Page, locator, expected, negated ? TimeSpan.Zero : budget).ConfigureAwait(false);
        var pass = got.Matched == true;
        if (pass != negated)
        {
            return;
        }
        var not = negated ? "not." : "";
        var received = got.Found ? $"\n{got.Text}" : "<element(s) not found>";
        throw new TestsurferException(ErrorKind.Assertion,
            $"expect(locator).{not}toMatchAriaSnapshot(expected) failed\n\nLocator: {locator}\nExpected: \n{expected.Trim()}\nReceived: {received}\nTimeout: {(long)budget.TotalMilliseconds}ms\n");
    }

    /// <summary>The element looks like its baseline <paramref name="name"/>.</summary>
    public Task ToHaveScreenshotAsync(string name, ScreenshotOptions? options = null)
    {
        options ??= new ScreenshotOptions();
        if (_negated)
        {
            throw TestsurferException.Usage("toHaveScreenshot cannot be negated");
        }
        var budget = options.Timeout is { } t ? TimeSpan.FromMilliseconds(t) : Budget;
        var locator = _locator;
        return Snapshot.AssertScreenshotAsync(locator.ToString(), name, options, budget, () => locator.ScreenshotAsync());
    }
}

/// <summary>Assertions on a page; see <see cref="Assertions.Expect(IPage)"/>.</summary>
public sealed class PageAssertions
{
    readonly Page _page;
    readonly bool _negated;
    readonly TimeSpan? _timeout;

    internal PageAssertions(Page page, bool negated, TimeSpan? timeout)
    {
        _page = page;
        _negated = negated;
        _timeout = timeout;
    }

    public PageAssertions Not => new(_page, !_negated, _timeout);

    public PageAssertions WithTimeout(float timeout) => new(_page, _negated, TimeSpan.FromMilliseconds(timeout));

    PageAssertions Opts(float? timeout) => timeout is { } t ? WithTimeout(t) : this;

    TimeSpan Budget => _timeout ?? _page.CurrentTimeouts.Expect;

    /// <summary>
    /// Poll <paramref name="expr"/> (a page expression yielding <c>[value, pass]</c>)
    /// until it passes, or fails when negated. The test runs in the page, so a
    /// pattern is a JavaScript regular expression, as everywhere else.
    /// </summary>
    async Task PollAsync(Spec spec, string expr)
    {
        long[] backoff = { 0, 20, 50, 100, 100, 250 };
        var budget = Budget;
        var deadline = DateTime.UtcNow + budget;
        string? last = null;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (await _page.EvaluateAsync<JsonNode?>(expr).ConfigureAwait(false) is JsonArray a && a.Count == 2)
                {
                    if (Serialize.Bool(a[1]) != _negated)
                    {
                        return;
                    }
                    last = Serialize.Str(a[0]) ?? "";
                }
            }
            catch (TestsurferException)
            {
            }
            if (DateTime.UtcNow >= deadline)
            {
                break;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(backoff[Math.Min(attempt, backoff.Length - 1)])).ConfigureAwait(false);
        }
        var sample = last == null ? null : new Sample { Found = true, Received = Serialize.Quote(last) };
        throw new TestsurferException(ErrorKind.Assertion, Render.Message("page", null, spec, _negated, budget, sample, null, null));
    }

    /// <summary>The page URL equals <paramref name="urlOrRegExp"/> (resolved against the base URL) or matches the regex.</summary>
    public Task ToHaveURLAsync(TextMatch urlOrRegExp, LocatorAssertionsOptions? options = null)
    {
        var expected = urlOrRegExp.Text is { } s ? (TextMatch)_page.ResolveUrl(s) : urlOrRegExp;
        var spec = new Spec("toHaveURL", "expected", Show.Text(expected));
        return Opts(options?.Timeout).PollAsync(spec, PageTest("location.href", expected, false));
    }

    /// <summary>The document title equals <paramref name="titleOrRegExp"/> (whitespace-normalized) or matches the regex.</summary>
    public Task ToHaveTitleAsync(TextMatch titleOrRegExp, LocatorAssertionsOptions? options = null)
    {
        var spec = new Spec("toHaveTitle", "expected", Show.Text(titleOrRegExp));
        return Opts(options?.Timeout).PollAsync(spec, PageTest("document.title", titleOrRegExp, true));
    }

    /// <summary>The page looks like its baseline <paramref name="name"/>.</summary>
    public Task ToHaveScreenshotAsync(string name, ScreenshotOptions? options = null)
    {
        options ??= new ScreenshotOptions();
        if (_negated)
        {
            throw TestsurferException.Usage("toHaveScreenshot cannot be negated");
        }
        var budget = options.Timeout is { } t ? TimeSpan.FromMilliseconds(t) : Budget;
        var full = options.FullPage;
        var page = _page;
        return Snapshot.AssertScreenshotAsync("page", name, options, budget, () => page.CaptureAsync(full, null));
    }

    /// <summary>
    /// A page expression yielding <c>[value, matches]</c> for <paramref name="valueExpr"/>
    /// against <paramref name="want"/>: whitespace-normalized when <paramref name="normalized"/>,
    /// a pattern tested as a JavaScript regular expression.
    /// </summary>
    internal static string PageTest(string valueExpr, TextMatch want, bool normalized)
    {
        const string norm = "(function(s){return String(s).replace(/[\\u200b\\u00ad]/g,'').trim().replace(/\\s+/g,' ');})";
        string test;
        if (want.IsRegex)
        {
            test = $"new RegExp({Serialize.Quote(want.Source)}, {Serialize.Quote(want.Flags)}).test(v)";
        }
        else if (normalized)
        {
            test = $"{norm}(v) === {norm}({Serialize.Quote(want.Text!)})";
        }
        else
        {
            test = $"v === {Serialize.Quote(want.Text!)}";
        }
        return $"(function(){{var v={valueExpr};return [v, {test}];}})()";
    }
}
