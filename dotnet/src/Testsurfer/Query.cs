using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Testsurfer;

/// <summary>
/// A text to match: a string, or a regular expression. A <see cref="Regex"/>
/// runs in the page as a JavaScript regular expression with the same source,
/// and the flags <c>i</c>, <c>m</c> and <c>s</c> from its options, as in
/// Playwright for .NET. Strings and regexes convert to it implicitly.
/// </summary>
public sealed class TextMatch
{
    internal string? Text { get; }
    internal string Source { get; } = "";
    internal string Flags { get; } = "";
    internal Regex? DotNet { get; }

    TextMatch(string text)
    {
        Text = text;
    }

    TextMatch(string source, string flags, Regex? dotNet)
    {
        Source = source;
        Flags = flags;
        DotNet = dotNet;
    }

    public static implicit operator TextMatch(string text) =>
        new(text ?? throw new ArgumentNullException(nameof(text)));

    public static implicit operator TextMatch(Regex regex)
    {
        ArgumentNullException.ThrowIfNull(regex);
        var flags = new StringBuilder();
        if (regex.Options.HasFlag(RegexOptions.IgnoreCase))
        {
            flags.Append('i');
        }
        if (regex.Options.HasFlag(RegexOptions.Multiline))
        {
            flags.Append('m');
        }
        if (regex.Options.HasFlag(RegexOptions.Singleline))
        {
            flags.Append('s');
        }
        return new TextMatch(regex.ToString(), flags.ToString(), regex);
    }

    /// <summary>A JavaScript regular expression by source and flags.</summary>
    public static TextMatch RegExp(string source, string flags = "") => new(source, flags, null);

    internal bool IsRegex => Text is null;

    /// <summary>As a literal in Playwright's notation: <c>'text'</c> or <c>/source/flags</c>.</summary>
    internal string Literal() => Text is { } t ? Query.QuoteLiteral(t) : $"/{Source}/{Flags}";

    /// <summary>The engine's matcher form; <paramref name="exact"/> applies to strings only.</summary>
    internal JsonNode Wire(bool exact) => Text is { } t
        ? new JsonObject { ["s"] = t, ["exact"] = exact }
        : new JsonObject { ["re"] = new JsonArray(Source, Flags) };

    /// <summary>The assertion engine's form (no <c>exact</c>).</summary>
    internal JsonNode WirePlain() => Text is { } t
        ? new JsonObject { ["s"] = t }
        : new JsonObject { ["re"] = new JsonArray(Source, Flags) };

    /// <summary>A .NET regex for matching here (URLs): the given one, or one built from the JavaScript source.</summary>
    internal Regex ToRegex() => DotNet ?? new Regex(Source, Flags.Contains('i') ? RegexOptions.IgnoreCase : RegexOptions.None);

    public override string ToString() => Literal();
}

/// <summary><c>Checked</c> / <c>Pressed</c> of a role query: on, off, or mixed. Converts from a bool.</summary>
public readonly struct Tristate : IEquatable<Tristate>
{
    readonly int _v;

    Tristate(int v)
    {
        _v = v;
    }

    public static readonly Tristate True = new(1);
    public static readonly Tristate False = new(0);
    public static readonly Tristate Mixed = new(2);

    public static implicit operator Tristate(bool b) => b ? True : False;

    internal JsonNode Json() => _v switch
    {
        1 => JsonValue.Create(true),
        0 => JsonValue.Create(false),
        _ => JsonValue.Create("mixed"),
    };

    internal string Text() => _v switch
    {
        1 => "true",
        0 => "false",
        _ => "'mixed'",
    };

    public bool Equals(Tristate other) => _v == other._v;

    public override bool Equals(object? obj) => obj is Tristate t && Equals(t);

    public override int GetHashCode() => _v;

    public static bool operator ==(Tristate a, Tristate b) => a.Equals(b);

    public static bool operator !=(Tristate a, Tristate b) => !a.Equals(b);
}

/// <summary>Role query options in wire form (what <c>GetByRole</c> and <c>role=</c> selectors build).</summary>
internal sealed class RoleOptions
{
    public TextMatch? Name;
    public bool? Exact;
    public Tristate? Checked;
    public bool? Disabled;
    public bool? Expanded;
    public bool? IncludeHidden;
    public int? Level;
    public Tristate? Pressed;
    public bool? Selected;
    /// <summary>role= selector <c>[name="x"]</c>: whole string, case-insensitive.</summary>
    public bool NameFull;

    /// <summary><c>, { name: 'x', exact: true }</c> as Playwright prints the options.</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (Name != null)
        {
            parts.Add($"name: {Name.Literal()}");
        }
        if (Exact is { } e)
        {
            parts.Add($"exact: {B(e)}");
        }
        if (Checked is { } c)
        {
            parts.Add($"checked: {c.Text()}");
        }
        if (Disabled is { } d)
        {
            parts.Add($"disabled: {B(d)}");
        }
        if (Expanded is { } x)
        {
            parts.Add($"expanded: {B(x)}");
        }
        if (IncludeHidden is { } h)
        {
            parts.Add($"includeHidden: {B(h)}");
        }
        if (Level is { } l)
        {
            parts.Add($"level: {l}");
        }
        if (Pressed is { } p)
        {
            parts.Add($"pressed: {p.Text()}");
        }
        if (Selected is { } s)
        {
            parts.Add($"selected: {B(s)}");
        }
        return parts.Count == 0 ? "" : $", {{ {string.Join(", ", parts)} }}";
    }

    public JsonObject Wire()
    {
        var o = new JsonObject();
        if (Checked is { } c)
        {
            o["checked"] = c.Json();
        }
        if (Disabled is { } d)
        {
            o["disabled"] = d;
        }
        if (Expanded is { } x)
        {
            o["expanded"] = x;
        }
        if (IncludeHidden is { } h)
        {
            o["includeHidden"] = h;
        }
        if (Level is { } l)
        {
            o["level"] = l;
        }
        if (Pressed is { } p)
        {
            o["pressed"] = p.Json();
        }
        if (Selected is { } s)
        {
            o["selected"] = s;
        }
        if (Name != null)
        {
            o["name"] = Name.Text is { } t && NameFull
                ? new JsonObject { ["s"] = t, ["full"] = true }
                : Name.Wire(Exact ?? false);
        }
        return o;
    }

    internal static string B(bool b) => b ? "true" : "false";
}

/// <summary>Filters on a locator's matches: Playwright's <c>filter()</c> options, in wire form.</summary>
internal sealed class FilterSpec
{
    public TextMatch? HasText;
    public TextMatch? HasNotText;
    public Chain? Has;
    public Chain? HasNot;
    public bool? Visible;

    public bool IsEmpty => HasText == null && HasNotText == null && Has == null && HasNot == null && Visible == null;

    public string Describe()
    {
        var parts = new List<string>();
        if (HasText != null)
        {
            parts.Add($"hasText: {HasText.Literal()}");
        }
        if (HasNotText != null)
        {
            parts.Add($"hasNotText: {HasNotText.Literal()}");
        }
        if (Has != null)
        {
            parts.Add($"has: {Has.Describe()}");
        }
        if (HasNot != null)
        {
            parts.Add($"hasNot: {HasNot.Describe()}");
        }
        if (Visible is { } v)
        {
            parts.Add($"visible: {RoleOptions.B(v)}");
        }
        return $"filter({{ {string.Join(", ", parts)} }})";
    }

    public JsonObject Wire()
    {
        var o = new JsonObject();
        if (HasText != null)
        {
            o["hasText"] = HasText.Wire(false);
        }
        if (HasNotText != null)
        {
            o["hasNotText"] = HasNotText.Wire(false);
        }
        if (Has != null)
        {
            o["has"] = Has.Wire();
        }
        if (HasNot != null)
        {
            o["hasNot"] = HasNot.Wire();
        }
        if (Visible is { } v)
        {
            o["visible"] = v;
        }
        return o;
    }
}

/// <summary>One kind of query a step runs.</summary>
internal abstract record Query
{
    public sealed record Role(string RoleName, RoleOptions Options) : Query;
    public sealed record Text(TextMatch Match, bool Exact, bool Light, bool Legacy) : Query;
    public sealed record Label(TextMatch Match, bool Exact) : Query;
    public sealed record Css(string Selector, bool Light) : Query;
    public sealed record Xpath(string Path) : Query;
    /// <summary><c>GetByTestId</c> / placeholder / alt / title, and <c>id=</c>-style engines.</summary>
    public sealed record Attr(string Method, string AttrName, TextMatch Value, bool Exact) : Query;
    public sealed record And(Chain Left, Chain Right) : Query;
    public sealed record Or(Chain Left, Chain Right) : Query;
    /// <summary>Into an iframe's document.</summary>
    public sealed record Frame : Query;
    /// <summary>The previous step's matches, so a filter or index can follow an index.</summary>
    public sealed record Self : Query;
    /// <summary>A held element.</summary>
    public sealed record Handle(long Id) : Query;
    /// <summary>A selector that did not parse; using it fails with this message.</summary>
    public sealed record Invalid(string Selector, string Message) : Query;

    /// <summary>A string in Playwright's locator notation: single quotes, escaped.</summary>
    internal static string QuoteLiteral(string s) => $"'{s.Replace("\\", "\\\\").Replace("'", "\\'")}'";

    public string Describe() => this switch
    {
        Role r => $"getByRole({QuoteLiteral(r.RoleName)}{r.Options.Describe()})",
        Text t => $"getByText({t.Match.Literal()}{(t.Exact ? ", { exact: true }" : "")})",
        Label l => $"getByLabel({l.Match.Literal()}{(l.Exact ? ", { exact: true }" : "")})",
        Css c => $"locator({QuoteLiteral(c.Selector)})",
        Xpath x => $"locator({QuoteLiteral("xpath=" + x.Path)})",
        Attr a when a.Method == "locator" => $"locator({QuoteLiteral($"{a.AttrName}={(a.Value.Text ?? a.Value.Literal())}")})",
        Attr a => $"{a.Method}({a.Value.Literal()}{(a.Exact && a.Method != "getByTestId" ? ", { exact: true }" : "")})",
        And a => $"{a.Left.Describe()}.and({a.Right.Describe()})",
        Or o => $"{o.Left.Describe()}.or({o.Right.Describe()})",
        Frame => "contentFrame()",
        Self => "",
        Invalid i => i.Selector,
        Handle => "ElementHandle",
        _ => "",
    };

    /// <summary>The wire form; an unparsable selector yields its error message instead.</summary>
    public JsonNode Wire()
    {
        switch (this)
        {
            case Role r:
                return new JsonObject { ["k"] = "role", ["role"] = r.RoleName, ["o"] = r.Options.Wire() };
            case Text t:
                return new JsonObject { ["k"] = "text", ["t"] = t.Match.Wire(t.Exact), ["light"] = t.Light, ["legacy"] = t.Legacy };
            case Label l:
                return new JsonObject { ["k"] = "label", ["t"] = l.Match.Wire(l.Exact) };
            case Css c:
                return new JsonObject { ["k"] = "css", ["sel"] = c.Selector, ["light"] = c.Light };
            case Xpath x:
                return new JsonObject { ["k"] = "xpath", ["xp"] = x.Path };
            case Attr a:
                return new JsonObject
                {
                    ["k"] = "attr",
                    ["a"] = a.AttrName,
                    ["t"] = a.Value.Wire(a.Exact),
                    ["testid"] = a.Method == "getByTestId" || a.Method == "locator",
                };
            case And a:
                return new JsonObject { ["k"] = "and", ["l"] = a.Left.WireChecked(), ["r"] = a.Right.WireChecked() };
            case Or o:
                return new JsonObject { ["k"] = "or", ["l"] = o.Left.WireChecked(), ["r"] = o.Right.WireChecked() };
            case Frame:
                return new JsonObject { ["k"] = "frame" };
            case Self:
                return new JsonObject { ["k"] = "self" };
            case Handle h:
                return new JsonObject { ["k"] = "handle", ["id"] = h.Id };
            case Invalid i:
                throw new SelectorException($"Error: {i.Message}");
            default:
                throw new InvalidOperationException("unknown query");
        }
    }
}

/// <summary>A selector that does not parse, raised when its chain goes to the wire.</summary>
internal sealed class SelectorException : Exception
{
    public SelectorException(string message) : base(message)
    {
    }
}

/// <summary>One link of a chain: a query, its filters, and an optional index.</summary>
internal sealed record Step(Query Query, IReadOnlyList<FilterSpec> Filters, long? Index, bool Capture)
{
    public static Step Of(Query q) => new(q, Array.Empty<FilterSpec>(), null, false);

    public Step WithIndex(long i) => this with { Index = i };

    public Step WithFilter(FilterSpec f) => this with { Filters = Filters.Append(f).ToArray() };
}

/// <summary>A locator's chain of steps.</summary>
internal sealed class Chain
{
    public IReadOnlyList<Step> Steps { get; }

    public Chain(IEnumerable<Step> steps)
    {
        Steps = steps.ToArray();
    }

    public static Chain Of(Query q) => new(new[] { Step.Of(q) });

    /// <summary>The chain in Playwright's notation: <c>getByRole('button', { name: 'Go' }).first()</c>.</summary>
    public string Describe()
    {
        var outText = "";
        foreach (var s in Steps)
        {
            var part = s.Query.Describe();
            foreach (var f in s.Filters)
            {
                part += "." + f.Describe();
            }
            part += s.Index switch
            {
                null => "",
                0 => ".first()",
                -1 => ".last()",
                var i => $".nth({i})",
            };
            if (outText.Length == 0)
            {
                outText = part.TrimStart('.');
            }
            else if (part.StartsWith('.'))
            {
                outText += part;
            }
            else
            {
                outText += "." + part;
            }
        }
        return outText;
    }

    /// <summary>The chain in the engine's wire form; an unparsable selector throws <see cref="SelectorException"/>.</summary>
    public JsonArray WireChecked()
    {
        var steps = new JsonArray();
        for (var i = 0; i < Steps.Count; i++)
        {
            var s = Steps[i];
            if (s.Capture && s.Index != null)
            {
                throw new SelectorException("Error: Can't query n-th element in a request with the capture.");
            }
            var q = s.Query.Wire();
            // A frame hop names its <iframe> locator in errors.
            if (s.Query is Query.Frame)
            {
                q["d"] = new Chain(Steps.Take(i)).Describe();
            }
            steps.Add(new JsonObject
            {
                ["q"] = q,
                ["f"] = new JsonArray(s.Filters.Select(f => (JsonNode?)f.Wire()).ToArray()),
                ["i"] = s.Index is { } idx ? JsonValue.Create(idx) : null,
            });
        }
        return steps;
    }

    /// <summary>The wire form, for nested chains where an error surfaces later.</summary>
    public JsonArray Wire()
    {
        try
        {
            return WireChecked();
        }
        catch (SelectorException)
        {
            return new JsonArray();
        }
    }

    public Chain Then(Step step) => new(Steps.Append(step));

    public Chain ThenAll(Chain more) => new(Steps.Concat(more.Steps));

    /// <summary>
    /// The same chain with <paramref name="f"/> applied to its last step (an
    /// index, a filter), or a self step added when that step already has an index.
    /// </summary>
    public Chain WithLast(Func<Step, Step> f)
    {
        var steps = Steps.ToList();
        if (steps.Count == 0 || steps[^1].Index != null)
        {
            steps.Add(Step.Of(new Query.Self()));
        }
        steps[^1] = f(steps[^1]);
        return new Chain(steps);
    }
}

internal static class Fmt
{
    /// <summary>A number as Rust and JavaScript print it: shortest round trip, no exponent for ordinary values.</summary>
    public static string Num(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>A coordinate rounded to two decimals.</summary>
    public static string Coord(double v) => Num(Math.Round(v * 100.0, MidpointRounding.AwayFromZero) / 100.0);
}
