using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Testsurfer.Tests;

public class QueryTests
{
    static string Describe(string s) => Selector.Steps(s).Describe();

    [Test]
    public void ChainsReadAsPlaywrightPrintsThem()
    {
        var c = new Chain(new[]
        {
            Step.Of(new Query.Role("button", new RoleOptions { Name = "Go" })),
            Step.Of(new Query.Css("span", false)).WithIndex(0),
        });
        Assert.That(c.Describe(), Is.EqualTo("getByRole('button', { name: 'Go' }).locator('span').first()"));
        var t = Chain.Of(new Query.Text(TextMatch.RegExp("a'b", "i"), false, false, false));
        Assert.That(t.Describe(), Is.EqualTo("getByText(/a'b/i)"));
        Assert.That(Query.QuoteLiteral("it's"), Is.EqualTo("'it\\'s'"));
    }

    [Test]
    public void TheWireFormIsWhatTheEngineReads()
    {
        var c = Chain.Of(new Query.Css("#b", false));
        Assert.That(c.Wire().ToJsonString(), Is.EqualTo("[{\"q\":{\"k\":\"css\",\"sel\":\"#b\",\"light\":false},\"f\":[],\"i\":null}]"));
        var role = new RoleOptions { Name = "OK", NameFull = true };
        Assert.That(role.Wire().ToJsonString(), Is.EqualTo("{\"name\":{\"s\":\"OK\",\"full\":true}}"));
        var bad = Chain.Of(new Query.Invalid("x", "nope"));
        var e = Assert.Throws<SelectorException>(new System.Action(() => bad.WireChecked()));
        Assert.That(e!.Message, Is.EqualTo("Error: nope"));
    }

    [Test]
    public void AnIndexAfterAnIndexNeedsASelfStep()
    {
        var c = new Chain(new[] { Step.Of(new Query.Css("li", false)).WithIndex(1) });
        var again = c.WithLast(s => s.WithIndex(0));
        Assert.That(again.Steps, Has.Count.EqualTo(2));
        Assert.That(again.Describe(), Is.EqualTo("locator('li').nth(1).first()"));
    }

    [Test]
    public void DotNetRegexesBecomeJavaScriptOnes()
    {
        TextMatch m = new Regex("^Sign (in|up)$", RegexOptions.IgnoreCase | RegexOptions.Multiline);
        Assert.That(m.Literal(), Is.EqualTo("/^Sign (in|up)$/im"));
        Assert.That(m.Wire(true).ToJsonString(), Is.EqualTo("{\"re\":[\"^Sign (in|up)$\",\"im\"]}"));
        TextMatch s = "Go";
        Assert.That(s.Wire(true).ToJsonString(), Is.EqualTo("{\"s\":\"Go\",\"exact\":true}"));
    }

    [Test]
    public void EnginesAndChains()
    {
        Assert.That(Describe("#a >> .b"), Is.EqualTo("locator('#a').locator('.b')"));
        Assert.That(Describe("text=Sign in"), Is.EqualTo("getByText('Sign in')"));
        Assert.That(Describe("text=\"Sign in\""), Is.EqualTo("getByText('Sign in', { exact: true })"));
        Assert.That(Describe("'Sign in'i"), Is.EqualTo("getByText('Sign in')"));
        Assert.That(Describe("text=/sign in/i"), Is.EqualTo("getByText(/sign in/i)"));
        Assert.That(Describe("//div[@id='x']"), Is.EqualTo("locator('xpath=//div[@id=\\'x\\']')"));
        Assert.That(Describe("data-testid=save"), Is.EqualTo("locator('data-testid=save')"));
        Assert.That(Describe("li >> nth=1"), Is.EqualTo("locator('li').nth(1)"));
        Assert.That(Describe("button >> visible=true"), Is.EqualTo("locator('button').filter({ visible: true })"));
    }

    [Test]
    public void SeparatorsInsideQuotesAndBracketsDoNotSplit()
    {
        Assert.That(Selector.SplitTop("a[title=\"x >> y\"] >> b", ">>"), Is.EqualTo(new[] { "a[title=\"x >> y\"] ", " b" }));
        Assert.That(Selector.SplitTop("text=/let's/ >> span", ">>"), Is.EqualTo(new[] { "text=/let's/ ", " span" }));
    }

    [Test]
    public void RoleSelectorsTakePlaywrightAttributes()
    {
        Assert.That(Describe("role=button[name=\"OK\"i]"), Is.EqualTo("getByRole('button', { name: 'OK' })"));
        Assert.That(Describe("role=button[name=\"OK\"s]"), Is.EqualTo("getByRole('button', { name: 'OK', exact: true })"));
        Assert.That(Describe("role=checkbox[checked=mixed]"), Is.EqualTo("getByRole('checkbox', { checked: 'mixed' })"));
        Assert.That(Describe("role=heading[level=2]"), Is.EqualTo("getByRole('heading', { level: 2 })"));
        Assert.That(Describe("role=button[name=/o+k/]"), Is.EqualTo("getByRole('button', { name: /o+k/ })"));
        Assert.That(((Query.Invalid)Selector.Steps("role=button[checked]").Steps[0].Query).Message, Does.Contain("only supported for roles"));
        Assert.That(((Query.Invalid)Selector.Steps("role=button[foo=1]").Steps[0].Query).Message, Does.Contain("Unknown attribute \"foo\""));
        Assert.That(Describe("role=button[name*=\"O\"]"), Is.EqualTo("getByRole('button', { name: 'O' })"));
        Assert.That(((Query.Invalid)Selector.Steps("role=button[name^=\"O\"]").Steps[0].Query).Message, Does.Contain("cannot use ^="));
    }

    [Test]
    public void ACaptureKeepsTheMarkedPart()
    {
        var c = Selector.Steps("*css=article >> text=Read");
        Assert.That(c.Steps, Has.Count.EqualTo(1));
        Assert.That(c.Steps[0].Capture, Is.True);
        Assert.That(c.Steps[0].Filters[0].Has, Is.Not.Null);
    }

    [Test]
    public void GlobsBecomePatterns()
    {
        Assert.That(Navigation.GlobToRegex("**/nav-b.html"), Is.EqualTo("^.*/?nav-b\\.html$"));
        Assert.That(Navigation.GlobToRegex("http://h/*.{png,jpg}"), Is.EqualTo("^http://h/[^/]*\\.(png|jpg)$"));
        Assert.That(Navigation.GlobToRegex("index\\?hello"), Is.EqualTo("^index\\?hello$"));
    }

    [Test]
    public void UrlMatchersTakeGlobsPatternsAndUrls()
    {
        static string Resolve(string s) => "http://h" + s;
        Assert.That(UrlMatcher.Of("**/api/*", Resolve).Matches("http://h/api/items"), Is.True);
        Assert.That(UrlMatcher.Of("**/api/*", Resolve).Matches("http://h/api/a/b"), Is.False);
        Assert.That(UrlMatcher.Of("/x", Resolve).Matches("http://h/x"), Is.True);
        Assert.That(UrlMatcher.Of(new Regex("ITEMS$", RegexOptions.IgnoreCase), Resolve).Matches("http://h/api/items"), Is.True);
    }

    [Test]
    public void RelativeUrlsResolveAgainstTheBase()
    {
        Assert.That(Page.JoinUrl("http://h:1", "/a"), Is.EqualTo("http://h:1/a"));
        Assert.That(Page.JoinUrl("http://h:1/app/x.html", "y.html"), Is.EqualTo("http://h:1/app/y.html"));
        Assert.That(Page.JoinUrl("http://h:1/app/", "?q=1"), Is.EqualTo("http://h:1/app/?q=1"));
        Assert.That(Page.ResolveAgainst("http://h:1", "data:text/html,x"), Is.EqualTo("data:text/html,x"));
    }

    [Test]
    public void DataUrlsRoundTrip()
    {
        const string html = "<p>a & b × c</p>";
        Assert.That(Page.PercentDecode(Page.PercentEncode(html)), Is.EqualTo(html));
    }
}

public class SerializeTests
{
    [Test]
    public void ObjectsRoundTripThroughTheTaggedForm()
    {
        var v = JsonNode.Parse("{\"a\":[1,\"x\",{\"b\":null}]}");
        var tagged = Serialize.Encode(v)!;
        Assert.That(tagged["$t"]!.GetValue<string>(), Is.EqualTo("o"));
        Assert.That(Serialize.ToJson(Serialize.Decode(tagged)), Is.EqualTo("{\"a\":[1,\"x\",{\"b\":null}]}"));
    }

    [Test]
    public void WhatJsonCannotHoldComesBackClose()
    {
        static string D(string json) => Serialize.ToJson(Serialize.Decode(JsonNode.Parse(json)));
        Assert.That(D("{\"$t\":\"u\"}"), Is.EqualTo("null"));
        Assert.That(D("{\"$t\":\"n\",\"v\":\"NaN\"}"), Is.EqualTo("null"));
        Assert.That(D("{\"$t\":\"d\",\"v\":\"2026-01-02T03:04:05.000Z\"}"), Is.EqualTo("\"2026-01-02T03:04:05.000Z\""));
        Assert.That(D("{\"$t\":\"r\",\"v\":[\"a+\",\"gi\"]}"), Is.EqualTo("\"/a+/gi\""));
        Assert.That(D("{\"$t\":\"node\",\"v\":\"DIV\"}"), Is.EqualTo("{}"));
        Assert.That(D("{\"$t\":\"map\",\"v\":[[\"k\",1]]}"), Is.EqualTo("{\"k\":1}"));
        Assert.That(D("{\"$t\":\"map\",\"v\":[[1,2]]}"), Is.EqualTo("[[1,2]]"));
        Assert.That(D("{\"$t\":\"set\",\"v\":[1,2]}"), Is.EqualTo("[1,2]"));
    }

    [Test]
    public void DotNetValuesEncodeAsTheirJavaScriptKinds()
    {
        var v = Serialize.EncodeArg(new
        {
            d = new System.DateTime(2024, 1, 1, 0, 0, 0, System.DateTimeKind.Utc),
            n = new System.Numerics.BigInteger(41),
            re = new Regex("x", RegexOptions.IgnoreCase),
            nan = double.NaN,
            u = Js.Undefined,
            list = new[] { 1, 2 },
        });
        Assert.That(Serialize.ToJson(v), Is.EqualTo(
            "{\"$t\":\"o\",\"v\":{\"d\":{\"$t\":\"d\",\"v\":\"2024-01-01T00:00:00.000Z\"},\"n\":{\"$t\":\"b\",\"v\":\"41\"},"
            + "\"re\":{\"$t\":\"r\",\"v\":[\"x\",\"i\"]},\"nan\":{\"$t\":\"n\",\"v\":\"NaN\"},\"u\":{\"$t\":\"u\"},\"list\":[1,2]}}"));
    }

    [Test]
    public void DatesPrintAsJavaScriptDoes()
    {
        Assert.That(Serialize.IsoFromMs(0), Is.EqualTo("1970-01-01T00:00:00.000Z"));
        Assert.That(Serialize.IsoFromMs(1_704_067_200_000), Is.EqualTo("2024-01-01T00:00:00.000Z"));
        Assert.That(Serialize.IsoFromMs(-1), Is.EqualTo("1969-12-31T23:59:59.999Z"));
    }

    [Test]
    public void IsoTimesAndSpans()
    {
        Assert.That(ClockTime.IsoMillis("2024-02-02T08:00:00Z"), Is.EqualTo(1_706_860_800_000));
        Assert.That(ClockTime.IsoMillis("2030-01-01T00:00:00Z"), Is.EqualTo(1_893_456_000_000));
        Assert.That(ClockTime.IsoMillis("2024-02-02T09:00:00+01:00"), Is.EqualTo(1_706_860_800_000));
        Assert.That(ClockTime.SpanMs("01:00:00"), Is.EqualTo(3_600_000));
        Assert.That(ClockTime.SpanMs("30"), Is.EqualTo(30_000));
    }
}
