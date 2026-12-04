using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Testsurfer.Tests;

/// <summary>The request line, as vibesurfer's own protocol crate encodes it.</summary>
public class WireTests
{
    [Test]
    public void PrimitiveOnly() => Assert.That(new WireRequest("vs_view").Encode(), Is.EqualTo("vs_view\n"));

    [Test]
    public void WithArgs()
    {
        Assert.That(new WireRequest("vs_open").Arg("https://example.com").Encode(), Is.EqualTo("vs_open https://example.com\n"));
        Assert.That(new WireRequest("vs_act").Arg("2").Arg("fill").Arg("frane@example.com").Encode(), Is.EqualTo("vs_act 2 fill frane@example.com\n"));
    }

    [Test]
    public void ArgsWithSpacesAreQuotedAndEmptyOnesToo()
    {
        Assert.That(new WireRequest("vs_act").Arg("2").Arg("fill").Arg("with spaces").Encode(), Is.EqualTo("vs_act 2 fill \"with spaces\"\n"));
        Assert.That(new WireRequest("vs_type").Arg("p").Arg("").Encode(), Is.EqualTo("vs_type p \"\"\n"));
    }

    [Test]
    public void Flags()
    {
        Assert.That(new WireRequest("vs_capture").Flag("full-page").Encode(), Is.EqualTo("vs_capture --full-page\n"));
        Assert.That(new WireRequest("vs_capture").Flag("viewport", "mobile").Encode(), Is.EqualTo("vs_capture --viewport=mobile\n"));
        Assert.That(new WireRequest("vs_session_open").Flag("policy", "strict mode").Encode(), Is.EqualTo("vs_session_open --policy=\"strict mode\"\n"));
    }

    [Test]
    public void FlagsGoOutSortedAfterTheArgs()
    {
        var r = new WireRequest("vs_capture").Flag("viewport", "mobile").Arg("7").Flag("full-page");
        Assert.That(r.Encode(), Is.EqualTo("vs_capture 7 --full-page --viewport=mobile\n"));
        var l = new WireRequest("vs_locate").Arg("p").Flag("timeout", "0").Flag("session", "s1");
        Assert.That(l.Encode(), Is.EqualTo("vs_locate p --session=s1 --timeout=0\n"));
    }

    [Test]
    public void MultilineAndEscapedValuesStayOnOneLine()
    {
        var expr = "const x = 1;\nconst y = 2;\r\tx + y";
        var s = new WireRequest("vs_inspect").Arg("eval").Arg("3").Arg(expr).Encode();
        Assert.That(s.Count(c => c == '\n'), Is.EqualTo(1));
        Assert.That(s, Is.EqualTo("vs_inspect eval 3 \"const x = 1;\\nconst y = 2;\\r\\tx + y\"\n"));
    }

    [Test]
    public void QuotesAndBackslashesAreEscaped()
    {
        Assert.That(new WireRequest("e").Arg("document.querySelector(\"a\")").Encode(), Is.EqualTo("e document.querySelector(\\\"a\\\")\n"));
        Assert.That(new WireRequest("e").Arg("/\\d+/").Encode(), Is.EqualTo("e /\\\\d+/\n"));
        Assert.That(new WireRequest("e").Flag("text", "line1\nline2").Encode(), Is.EqualTo("e --text=line1\\nline2\n"));
    }

    [Test]
    public void SuccessEnvelopesCarryALowercaseToken()
    {
        Assert.That(Envelope.TryParse("@a3f9b2c1d4e6f70a", out var token, out var code, out _, out _), Is.True);
        Assert.That(token, Is.EqualTo("a3f9b2c1d4e6f70a"));
        Assert.That(code, Is.Null);
        Assert.That(Envelope.TryParse("@A3F9B2C1D4E6F70A", out _, out _, out _, out var problem), Is.False);
        Assert.That(problem, Does.Contain("token"));
        Assert.That(Envelope.TryParse("@abc", out _, out _, out _, out _), Is.False);
    }

    [Test]
    public void ErrorEnvelopesCarryACodeAndArgs()
    {
        Assert.That(Envelope.TryParse("! STALE_TOKEN abcdef0123456789 nav", out _, out var code, out var args, out _), Is.True);
        Assert.That(code, Is.EqualTo("STALE_TOKEN"));
        Assert.That(args, Is.EqualTo(new[] { "abcdef0123456789", "nav" }));
        Assert.That(Envelope.TryParse("! NOT_FOUND \"page=p_3 gone\"", out _, out code, out args, out _), Is.True);
        Assert.That(code, Is.EqualTo("NOT_FOUND"));
        Assert.That(args, Is.EqualTo(new[] { "page=p_3 gone" }));
        Assert.That(Envelope.TryParse("hello", out _, out _, out _, out _), Is.False);
    }

    [Test]
    public void DaemonErrorsNameTheirCode()
    {
        var e = TestsurferException.FromDaemon("TIMEOUT", new List<string> { "5000ms", "vs_wait" });
        Assert.That(e.Message, Is.EqualTo("vibesurfer error: TIMEOUT 5000ms vs_wait"));
        Assert.That(e.DaemonCode, Is.EqualTo("TIMEOUT"));
        Assert.That(TestsurferException.Usage("x").DaemonCode, Is.Null);
    }

    [Test]
    public void ResultLinesSplitFromWhatFollows()
    {
        var r = new WireResponse { Token = "t" };
        r.Body.Add("result={\"k\":\"ok\"}");
        r.Body.Add("+3@1 btn \"Go\"");
        Assert.That(r.ResultLine(), Is.EqualTo("{\"k\":\"ok\"}"));
        Assert.That(r.AfterResult(), Is.EqualTo(new[] { "+3@1 btn \"Go\"" }));
    }

    [Test]
    public void TheDaemonLineNamesVersionAndFlags()
    {
        var (version, flags) = Browser.DaemonLine(new[] { "daemon\tversion=0.3.0\tproto=1\tflags=actDeltas,locate" });
        Assert.That(version, Is.EqualTo("0.3.0"));
        Assert.That(flags, Is.EqualTo(new[] { "actDeltas", "locate" }));
    }
}

public class DaemonTests
{
    [Test]
    public void ChecksumsAreReadByAssetName()
    {
        var sums = $"{new string('a', 64)}  vs-v1-x.tar.gz\n{new string('B', 64)}  vs-v1-y.zip\n";
        Assert.That(Daemon.ChecksumFor(sums, "vs-v1-y.zip"), Is.EqualTo(new string('b', 64)));
        Assert.That(Daemon.ChecksumFor(sums, "vs-v1-x.tar.gz"), Is.EqualTo(new string('a', 64)));
        Assert.That(Daemon.ChecksumFor(sums, "vs-v1-z.zip"), Is.Null);
    }

    [Test]
    public void ChecksumsIgnoreShortSumsAndCarriageReturns()
    {
        var sums = $"abc  vs-v1-x.tar.gz\r\n{new string('c', 64)}  vs-v1-x.tar.gz\r\n";
        Assert.That(Daemon.ChecksumFor(sums, "vs-v1-x.tar.gz"), Is.EqualTo(new string('c', 64)));
    }

    [Test]
    public void ThePinnedVersionMatchesTheOtherPorts() => Assert.That(Daemon.PinnedVibesurfer, Is.EqualTo("0.3.7"));
}
