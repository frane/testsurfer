using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Testsurfer;

/// <summary>
/// Playwright's string selector syntax, compiled to locator steps: <c>&gt;&gt;</c>
/// chains, the <c>css=</c>, <c>text=</c>, <c>xpath=</c>, <c>id=</c>,
/// <c>data-testid=</c>, <c>role=</c>, <c>nth=</c> and <c>visible=</c> engines,
/// and <c>*</c> capture parts. CSS goes to the engine whole: it handles
/// Playwright's pseudo-classes.
/// </summary>
internal static class Selector
{
    /// <summary>A selector string as chain steps. One that does not parse fails when the locator is used, as in Playwright.</summary>
    public static Chain Steps(string selector)
    {
        try
        {
            return ParseSteps(selector);
        }
        catch (SelectorParseException e)
        {
            return Chain.Of(new Query.Invalid(selector, e.Message));
        }
    }

    sealed class SelectorParseException : Exception
    {
        public SelectorParseException(string message) : base(message)
        {
        }
    }

    abstract record Part
    {
        public sealed record Q(Query Query) : Part;
        public sealed record Nth(long Index) : Part;
        public sealed record Visible(bool Value) : Part;
    }

    static Chain ParseSteps(string selector)
    {
        var parts = SplitTop(selector, ">>").Select(OnePart).ToList();
        var capture = parts.FindIndex(p => p.Capture);
        if (capture >= 0 && capture + 1 < parts.Count)
        {
            // A capture: keep the marked part's matches that contain the rest.
            var head = StepsOf(parts.Take(capture + 1).ToList()).Steps.ToList();
            var rest = StepsOf(parts.Skip(capture + 1).ToList());
            if (head.Count == 0)
            {
                throw new SelectorParseException("empty selector");
            }
            head[^1] = head[^1].WithFilter(new FilterSpec { Has = rest }) with { Capture = true };
            return new Chain(head);
        }
        return StepsOf(parts);
    }

    static Chain StepsOf(List<(Part Part, bool Capture)> parts)
    {
        var steps = new List<Step>();
        foreach (var (p, _) in parts)
        {
            switch (p)
            {
                case Part.Nth n:
                    if (steps.Count == 0)
                    {
                        throw new SelectorParseException("\"nth=\" cannot start a selector");
                    }
                    steps[^1] = steps[^1].WithIndex(n.Index);
                    break;
                case Part.Visible v:
                    if (steps.Count == 0)
                    {
                        throw new SelectorParseException("\"visible=\" cannot start a selector");
                    }
                    steps[^1] = steps[^1].WithFilter(new FilterSpec { Visible = v.Value });
                    break;
                case Part.Q q:
                    steps.Add(Step.Of(q.Query));
                    break;
            }
        }
        if (steps.Count == 0)
        {
            throw new SelectorParseException("empty selector");
        }
        return new Chain(steps);
    }

    /// <summary>Split on a top-level separator, ignoring it inside quotes, brackets and parentheses.</summary>
    internal static List<string> SplitTop(string s, string sep)
    {
        var outList = new List<string>();
        var depth = 0;
        char? quote = null;
        var start = 0;
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (quote is { } q)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == q)
                {
                    quote = null;
                }
                i++;
                continue;
            }
            // A quote opens a string only where one can start: a part's
            // start, or after `=`, `(` or `,`. Elsewhere it is a literal.
            var before = s.Substring(start, i - start).TrimEnd();
            var opens = before.Length == 0 || before.EndsWith('=') || before.EndsWith('(') || before.EndsWith(',');
            if ((c == '"' || c == '\'' || c == '`') && opens)
            {
                quote = c;
            }
            else if (c == '(' || c == '[')
            {
                depth++;
            }
            else if (c == ')' || c == ']')
            {
                depth--;
            }
            else if (depth == 0 && string.CompareOrdinal(s, i, sep, 0, sep.Length) == 0)
            {
                outList.Add(s.Substring(start, i - start));
                start = i + sep.Length;
                i += sep.Length;
                continue;
            }
            i++;
        }
        outList.Add(s.Substring(start));
        return outList;
    }

    static bool IsQuote(char c) => c == '"' || c == '\'' || c == '`';

    /// <summary>A quoted body: (value, quoted, trailing flag <c>i</c>/<c>s</c>).</summary>
    static (string Value, bool Quoted, char? Flag) Unquote(string v)
    {
        var t = v.Trim();
        if (t.Length == 0 || !IsQuote(t[0]))
        {
            return (t, false, null);
        }
        var q = t[0];
        var body = t.Substring(1);
        int end;
        char? flag;
        if (body.Length >= 2 && (body[^1] == 'i' || body[^1] == 's') && body[^2] == q)
        {
            end = body.Length - 2;
            flag = body[^1];
        }
        else if (body.Length >= 1 && body[^1] == q)
        {
            end = body.Length - 1;
            flag = null;
        }
        else
        {
            return (t, false, null);
        }
        var value = new StringBuilder();
        for (var i = 0; i < end; i++)
        {
            if (body[i] == '\\')
            {
                if (i + 1 < end)
                {
                    value.Append(body[i + 1]);
                    i++;
                }
            }
            else
            {
                value.Append(body[i]);
            }
        }
        return (value.ToString(), true, flag);
    }

    /// <summary><c>/source/flags</c> as a pattern.</summary>
    static TextMatch? ParseRegex(string v)
    {
        var t = v.Trim();
        if (!t.StartsWith('/'))
        {
            return null;
        }
        var rest = t.Substring(1);
        var end = rest.LastIndexOf('/');
        if (end < 0)
        {
            return null;
        }
        var flags = rest.Substring(end + 1);
        return flags.All(c => c >= 'a' && c <= 'z') ? TextMatch.RegExp(rest.Substring(0, end), flags) : null;
    }

    static Query.Text TextPart(string body)
    {
        if (ParseRegex(body) is { } re)
        {
            return new Query.Text(re, false, false, false);
        }
        // Only a quote right at the start makes a quoted body.
        if (body.Length == 0 || !IsQuote(body[0]))
        {
            return new Query.Text(body.Trim(), false, false, false);
        }
        var (value, quoted, flag) = Unquote(body);
        // "quoted" matches the element's own text, case-sensitively; a trailing i relaxes that.
        return new Query.Text(value, quoted && flag != 'i', false, true);
    }

    static readonly string[] RoleAttrs = { "checked", "disabled", "expanded", "include-hidden", "level", "name", "pressed", "selected" };

    static string[]? RoleSupport(string key) => key switch
    {
        "checked" => new[] { "checkbox", "menuitemcheckbox", "option", "radio", "switch", "menuitemradio", "treeitem" },
        "pressed" => new[] { "button" },
        "selected" => new[] { "row", "gridcell", "tab", "option", "columnheader", "rowheader", "treeitem" },
        "level" => new[] { "heading", "listitem", "row", "treeitem" },
        _ => null,
    };

    /// <summary>One <c>[key op value flag]</c> of a role selector, and the rest after it.</summary>
    sealed record RoleAttr(string Key, string? Op, string? Raw, char? Flag, string Rest);

    static RoleAttr? ParseRoleAttr(string s)
    {
        if (!s.StartsWith('['))
        {
            return null;
        }
        var inner = s.Substring(1);
        // The value may be quoted or a /regex/, which can hold `]`.
        var keyEnd = 0;
        for (var i = 0; i < inner.Length; i++)
        {
            var c = inner[i];
            if (c == ']' || c == '=' || "*~^$|".Contains(c))
            {
                keyEnd = i;
                break;
            }
            keyEnd = i + 1;
        }
        var key = new string(inner.Substring(0, keyEnd).Where(c => !char.IsWhiteSpace(c)).ToArray());
        var rest = inner.Substring(keyEnd).TrimStart();
        if (rest.StartsWith(']'))
        {
            return new RoleAttr(key, null, null, null, rest.Substring(1));
        }
        var op = new[] { "*=", "~=", "^=", "$=", "|=", "=" }.FirstOrDefault(o => rest.StartsWith(o, StringComparison.Ordinal));
        if (op == null)
        {
            return null;
        }
        rest = rest.Substring(op.Length).TrimStart();
        if (rest.Length == 0)
        {
            return null;
        }
        var first = rest[0];
        string raw;
        string after;
        if (first == '"' || first == '\'' || first == '/')
        {
            var esc = false;
            int? end = null;
            for (var i = 1; i < rest.Length; i++)
            {
                var c = rest[i];
                if (esc)
                {
                    esc = false;
                }
                else if (c == '\\')
                {
                    esc = true;
                }
                else if (c == first)
                {
                    end = i;
                    break;
                }
            }
            if (end == null)
            {
                return null;
            }
            var stop = end.Value + 1;
            if (first == '/')
            {
                while (stop < rest.Length && rest[stop] >= 'a' && rest[stop] <= 'z')
                {
                    stop++;
                }
            }
            raw = rest.Substring(0, stop);
            after = rest.Substring(stop);
        }
        else
        {
            var len = 0;
            while (len < rest.Length && rest[len] != ']' && !char.IsWhiteSpace(rest[len]))
            {
                len++;
            }
            raw = rest.Substring(0, len);
            after = rest.Substring(len);
        }
        after = after.TrimStart();
        char? flag = null;
        if (after.Length > 0 && (after[0] == 'i' || after[0] == 's'))
        {
            flag = after[0];
            after = after.Substring(1).TrimStart();
        }
        if (!after.StartsWith(']'))
        {
            return null;
        }
        return new RoleAttr(key, op, raw, flag, after.Substring(1));
    }

    /// <summary><c>role=button[name="OK"i][pressed]</c>, with Playwright's attribute grammar and errors.</summary>
    static Query RolePart(string body)
    {
        var src = body.Trim();
        var roleLen = 0;
        while (roleLen < src.Length && ((src[roleLen] >= 'a' && src[roleLen] <= 'z') || (src[roleLen] >= 'A' && src[roleLen] <= 'Z')))
        {
            roleLen++;
        }
        var role = src.Substring(0, roleLen).ToLowerInvariant();
        if (role.Length == 0)
        {
            throw new SelectorParseException("Error: Role must not be empty");
        }
        var options = new RoleOptions();
        var rest = src.Substring(roleLen).Trim();
        while (rest.Length > 0)
        {
            var a = ParseRoleAttr(rest) ?? throw new SelectorParseException($"Error: Unexpected token while parsing role selector \"role={src}\"");
            rest = a.Rest.Trim();
            if (!RoleAttrs.Contains(a.Key))
            {
                throw new SelectorParseException($"Error: Unknown attribute \"{a.Key}\", must be one of {string.Join(", ", RoleAttrs.Select(x => $"\"{x}\""))}.");
            }
            if (RoleSupport(a.Key) is { } roles && !roles.Contains(role))
            {
                throw new SelectorParseException($"Error: \"{a.Key}\" attribute is only supported for roles: {string.Join(", ", roles.Select(x => $"\"{x}\""))}");
            }
            var quoted = a.Raw != null && (a.Raw.StartsWith('"') || a.Raw.StartsWith('\''));
            var value = a.Raw == null ? null : quoted ? Unquote(a.Raw).Value : a.Raw;
            if (a.Op != null && a.Op != "=" && !(a.Key == "name" && a.Op == "*="))
            {
                // As testsurfer for Node: `=` everywhere, and `*=` on `name`.
                throw new SelectorParseException($"Error: cannot use {a.Op} in attribute with non-string matching value");
            }
            switch (a.Key)
            {
                case "name":
                {
                    if (value == null)
                    {
                        throw new SelectorParseException("Error: \"name\" attribute must have a value");
                    }
                    var re = quoted || a.Raw == null ? null : ParseRegex(a.Raw);
                    if (re != null)
                    {
                        options.Name = re;
                    }
                    else if (a.Op == "*=")
                    {
                        options.Name = value;
                    }
                    else
                    {
                        options.Name = value;
                        if (a.Flag == 's')
                        {
                            options.Exact = true;
                        }
                        else
                        {
                            options.NameFull = true;
                        }
                    }
                    break;
                }
                case "level":
                {
                    if (quoted || value == null || !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                    {
                        throw new SelectorParseException("Error: \"level\" attribute must be compared to a number");
                    }
                    options.Level = n;
                    break;
                }
                default:
                {
                    var tri = a.Key == "checked" || a.Key == "pressed";
                    Tristate v;
                    if (value == null)
                    {
                        v = Tristate.True;
                    }
                    else if (value == "true" && !quoted)
                    {
                        v = Tristate.True;
                    }
                    else if (value == "false" && !quoted)
                    {
                        v = Tristate.False;
                    }
                    else if (value == "mixed" && tri)
                    {
                        v = Tristate.Mixed;
                    }
                    else if (tri)
                    {
                        throw new SelectorParseException($"Error: \"{a.Key}\" must be one of true, false, \"mixed\"");
                    }
                    else
                    {
                        throw new SelectorParseException($"Error: \"{a.Key}\" must be one of true, false");
                    }
                    var b = v == Tristate.True;
                    switch (a.Key)
                    {
                        case "checked": options.Checked = v; break;
                        case "pressed": options.Pressed = v; break;
                        case "disabled": options.Disabled = b; break;
                        case "expanded": options.Expanded = b; break;
                        case "selected": options.Selected = b; break;
                        default: options.IncludeHidden = b; break;
                    }
                    break;
                }
            }
        }
        return new Query.Role(role, options);
    }

    /// <summary>One part of a chain, and whether it is the capture (<c>*</c>) part.</summary>
    static (Part Part, bool Capture) OnePart(string raw)
    {
        var part = raw.Trim();
        // `*css=div >> span`: the result is the marked part, among those the rest matches inside.
        if (part.StartsWith('*') && EngineName(part.Substring(1)) != null)
        {
            return (BasePart(part.Substring(1)), true);
        }
        return (BasePart(part), false);
    }

    /// <summary><c>name=</c> at the start of a part: the engine name and the body after <c>=</c>.</summary>
    static (string Name, string Body)? EngineName(string part)
    {
        if (part.Length == 0)
        {
            return null;
        }
        var first = part[0];
        if (!(char.IsAsciiLetter(first) || first == '_'))
        {
            return null;
        }
        var len = 0;
        while (len < part.Length && (char.IsAsciiLetterOrDigit(part[len]) || part[len] == '_' || part[len] == '-' || part[len] == ':'))
        {
            len++;
        }
        var name = part.Substring(0, len);
        var after = part.Substring(len).TrimStart();
        if (!after.StartsWith('='))
        {
            return null;
        }
        var body = after.Substring(1);
        var colon = name.IndexOf(':');
        var valid = colon < 0 || name.Substring(colon + 1) == "light";
        return valid ? (name, body) : null;
    }

    static Part BasePart(string part)
    {
        if (EngineName(part) is var (name, body))
        {
            switch (name)
            {
                case "css":
                    return new Part.Q(new Query.Css(body.Trim(), false));
                case "css:light":
                    return new Part.Q(new Query.Css(body.Trim(), true));
                case "text":
                    return new Part.Q(TextPart(body));
                case "text:light":
                    return new Part.Q(TextPart(body) with { Light = true });
                case "xpath":
                    return new Part.Q(new Query.Xpath(body.Trim()));
                case "id":
                case "data-testid":
                case "data-test-id":
                case "data-test":
                    return new Part.Q(new Query.Attr("locator", name, Unquote(body).Value, true));
                case "role":
                    return new Part.Q(RolePart(body));
                case "nth":
                    if (!long.TryParse(body.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n))
                    {
                        throw new SelectorParseException($"Error: bad nth= index \"{body}\"");
                    }
                    return new Part.Nth(n);
                case "visible":
                    return new Part.Visible(body.Trim() != "false");
                default:
                    throw new SelectorParseException($"Unknown engine \"{name}\" while parsing selector {part}");
            }
        }
        if (part.StartsWith("//", StringComparison.Ordinal) || part.StartsWith("..", StringComparison.Ordinal) || part.StartsWith("(//", StringComparison.Ordinal))
        {
            return new Part.Q(new Query.Xpath(part));
        }
        // A quoted string alone is a text selector.
        if (part.Length > 0 && IsQuote(part[0]) && Unquote(part).Quoted)
        {
            return new Part.Q(TextPart(part));
        }
        return new Part.Q(new Query.Css(part, false));
    }
}
