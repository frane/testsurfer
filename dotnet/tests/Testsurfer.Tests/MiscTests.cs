using System;
using System.Linq;
using NUnit.Framework;

namespace Testsurfer.Tests;

public class StreamTests
{
    [Test]
    public void StreamLinesParseIntoEvents()
    {
        var ev = Net.ParseStream(new[]
        {
            "req 3 GET http://h/a.png type=image nav=0",
            "h Accept: image/*",
            "res 3 200 http://h/a.png OK",
            "h Content-Type: image/png",
            "h Set-Cookie: a=1",
            "h Set-Cookie: b=2",
            "fin 3 size=10",
            "page p_1 p_2 http://h/child.html",
            "dialog p_1 7 confirm aGk= ",
        });
        var req = (StreamEvent.Req)ev[0];
        Assert.That((req.Id, req.Kind, req.Nav, req.Headers["accept"]), Is.EqualTo((3L, "image", false, "image/*")));
        var res = (StreamEvent.Res)ev[1];
        Assert.That((res.Status, res.Headers["set-cookie"]), Is.EqualTo((200, "a=1, b=2")));
        Assert.That(ev[2], Is.EqualTo(new StreamEvent.Fin(3)));
        Assert.That(ev[3], Is.EqualTo(new StreamEvent.PageOpened("p_1", "p_2", "http://h/child.html")));
        var d = (StreamEvent.Dialog)ev[4];
        Assert.That((d.Id, d.Kind, d.Message), Is.EqualTo((7L, "confirm", "hi")));
    }

    [Test]
    public void ResponseBlocksParse()
    {
        var p = Net.ParseResponseBlock(new[] { "res 9 404 http://h/x Not Found", "h X-A: 1", "body aGk=" });
        Assert.That((p.Id, p.Status, p.Url, p.StatusText, p.Headers["x-a"]), Is.EqualTo((9L, 404, "http://h/x", "Not Found", "1")));
    }
}

public class CookieTests
{
    [Test]
    public void UrlsSplitIntoWhatCookiesCheck()
    {
        Assert.That(Cookies.UrlParts("http://127.0.0.1:4173/a/b.html?x"), Is.EqualTo(("http", "127.0.0.1", "/a/b.html")));
        Assert.That(Cookies.UrlParts("https://Ex.com"), Is.EqualTo(("https", "ex.com", "/")));
    }

    [Test]
    public void ACookieGoesWithItsDomainAndPath()
    {
        var c = new BrowserContextCookiesResult { Name = "a", Value = "1", Domain = "h.test", Path = "/app", Expires = -1, SameSite = SameSiteAttribute.Lax };
        Assert.That(Cookies.GoesWith(c, "http://h.test/app/x"), Is.True);
        Assert.That(Cookies.GoesWith(c, "http://h.test/apple"), Is.False);
        Assert.That(Cookies.GoesWith(c, "http://other.test/app"), Is.False);
        var w = Cookies.ToWire(new Cookie { Name = "n", Value = "v", Url = "http://h.test/a/b.html" });
        Assert.That((w.Domain, w.Path, w.Secure), Is.EqualTo(("h.test", "/a/", false)));
    }
}

public class ExpectTests
{
    [Test]
    public void ATextFailureReadsAsPlaywrightPrintsIt()
    {
        var spec = new Spec("toHaveText", "expected", "\"Saved\"");
        var last = new Sample { Found = true, Received = "\"Saving\"" };
        var msg = Render.Message("locator", "locator('#s')", spec, false, TimeSpan.FromMilliseconds(5000), last, null, null);
        Assert.That(msg, Is.EqualTo(
            "expect(locator).toHaveText(expected) failed\n\nLocator:  locator('#s')\nExpected: \"Saved\"\nReceived: \"Saving\"\nTimeout:  5000ms\n\nCall log:\n  - Expect \"toHaveText\" with timeout 5000ms\n  - waiting for locator('#s')\n    - unexpected value \"Saving\"\n"));
    }

    [Test]
    public void AMissingElementSaysNotFound()
    {
        var spec = new Spec("toBeVisible", "", "visible");
        var msg = Render.Message("locator", "locator('#x')", spec, false, TimeSpan.FromMilliseconds(100), new Sample(), null, null);
        Assert.That(msg, Does.Contain("Expected: visible\nTimeout: 100ms\nError: element(s) not found"));
    }

    [Test]
    public void ListDiffsMarkWhatDidNotMatch()
    {
        var d = Render.ArrayDiff(new TextMatch[] { "a", "b" }, new[] { "a", "c" }, new[] { true, false });
        Assert.That(d, Is.EqualTo("- Expected  - 1\n+ Received  + 1\n\n  Array [\n    \"a\",\n-   \"b\",\n+   \"c\",\n  ]"));
    }

    [Test]
    public void ErrorsPrintAsOneErrorLine()
    {
        Assert.That(Render.ErrorLine(new TestsurferException(ErrorKind.Page, "locator.x: Error: bad selector")), Is.EqualTo(("Error: bad selector", false)));
        Assert.That(Render.ErrorLine(new TestsurferException(ErrorKind.Page, "Error: bad selector")), Is.EqualTo(("Error: bad selector", true)));
        Assert.That(Render.ErrorLine(new TestsurferException(ErrorKind.ContextDestroyed, "Execution context was destroyed")),
            Is.EqualTo(("Error: Execution context was destroyed", false)));
    }

    [Test]
    public void PageTestsAreJavaScriptExpressions()
    {
        Assert.That(PageAssertions.PageTest("location.href", "http://h/", false), Is.EqualTo("(function(){var v=location.href;return [v, v === \"http://h/\"];})()"));
    }
}

public class SnapshotTests
{
    static Png.Image Solid(int w, int h, byte[] px) => new() { Width = w, Height = h, Rgba = Enumerable.Range(0, w * h).SelectMany(_ => px).ToArray() };

    [Test]
    public void PngRoundTripAndDiff()
    {
        var a = Solid(4, 2, new byte[] { 10, 20, 30, 255 });
        var back = Png.Decode(Png.Encode(a));
        Assert.That((back.Width, back.Height), Is.EqualTo((4, 2)));
        Assert.That(back.Rgba, Is.EqualTo(a.Rgba));
        var b = Solid(4, 2, new byte[] { 10, 20, 30, 255 });
        b.Rgba[0] = 200;
        Assert.That(Png.Diff(a, b, 0.2).Changed, Is.EqualTo(1));
        // Within the threshold: 0.2 * 255 = 51.
        b.Rgba[0] = 50;
        Assert.That(Png.Diff(a, b, 0.2).Changed, Is.EqualTo(0));
    }

    [Test]
    public void TheCrcIsPngs() => Assert.That(Png.Crc32(System.Text.Encoding.ASCII.GetBytes("IEND")), Is.EqualTo(0xAE426082u));

    [Test]
    public void BaselinesAreNamedPerPlatform()
    {
        var platform = OperatingSystem.IsMacOS() ? "darwin" : OperatingSystem.IsWindows() ? "win32" : "linux";
        Assert.That(Snapshot.SnapshotPath("Home Page.png"), Does.EndWith($"Home-Page-{platform}.png"));
    }
}
