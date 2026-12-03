// lab/tests/har.spec.ts (recordVideo) and screencast.spec.ts

using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Testsurfer.Lab.Support;

namespace Testsurfer.Lab;

public class MediaTests : LabTest
{
    static bool IsWebm(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }
        var b = File.ReadAllBytes(path);
        return b.Length > 1000 && b[0] == 0x1a && b[1] == 0x45 && b[2] == 0xdf && b[3] == 0xa3;
    }

    [Test]
    public async Task RecordHarWritesTheExchangesRouteFromHarAnswersFromThem()
    {
        var file = Path.Combine(TempDir("lab-har"), "items.har");
        var origin = FixtureServer.Origin;
        var rec = await Browser.NewContextAsync(new() { RecordHarPath = file, RecordHarUrlFilter = "**/api/**" });
        var p1 = await rec.NewPageAsync();
        await p1.GotoAsync($"{origin}/network/fetcher.html");
        await p1.GetByRole(AriaRole.Button, new() { Name = "Load" }).ClickAsync();
        await Expect(p1.GetByRole(AriaRole.Listitem)).ToHaveCountAsync(3);
        await rec.CloseAsync();

        var har = JsonNode.Parse(File.ReadAllText(file))!;
        var entry = har["log"]!["entries"]!.AsArray().First(e => e!["request"]!["url"]!.GetValue<string>().EndsWith("/api/items"))!;
        Assert.That(entry["response"]!["content"]!["text"]!.GetValue<string>(), Does.Contain("alpha"));
        entry["response"]!["content"]!["text"] = new JsonObject { ["items"] = new JsonArray("from", "the", "har", "file") }.ToJsonString();
        File.WriteAllText(file, har.ToJsonString());

        var ctx = await Browser.NewContextAsync();
        var p2 = await ctx.NewPageAsync();
        await p2.RouteFromHARAsync(file, new() { Url = "**/api/**", NotFound = HarNotFound.Abort });
        await p2.GotoAsync($"{origin}/network/fetcher.html");
        await p2.GetByRole(AriaRole.Button, new() { Name = "Load" }).ClickAsync();
        await Expect(p2.GetByRole(AriaRole.Listitem)).ToHaveCountAsync(4);
        await ctx.CloseAsync();
    }

    [Test]
    public async Task RecordVideoWritesAVideoWhenThePageCloses()
    {
        var dir = TempDir("lab-video");
        var ctx = await Browser.NewContextAsync(new() { RecordVideoDir = dir });
        var page = await ctx.NewPageAsync();
        await page.GotoAsync($"{FixtureServer.Origin}/page/nav-a.html");
        await page.WaitForTimeoutAsync(500);
        await page.CloseAsync();
        Assert.That(page.Video, Is.Not.Null, "a video");
        var file = await page.Video!.PathAsync();
        Assert.That(IsWebm(file), Is.True, file);
        Assert.That(Path.GetDirectoryName(file), Is.EqualTo(dir));
        Assert.That(Path.GetExtension(file), Is.EqualTo(".webm"));
        await ctx.CloseAsync();
    }

    [Test]
    public async Task ScreencastFramesAVideoAndAnnotations()
    {
        var file = Path.Combine(TempDir("lab-cast"), "cast.webm");
        var frames = 0;
        await Page.GotoAsync("/actions/click.html");
        var cast = await Page.Screencast.StartAsync(new() { Path = file, OnFrame = _ => Interlocked.Increment(ref frames) });
        await Page.Screencast.ShowChapterAsync("Clicking", new() { Description = "one button", Duration = 300 });
        var overlay = await Page.Screencast.ShowOverlayAsync("<b id=\"note\">note</b>");
        await Page.WaitForTimeoutAsync(600);
        await overlay.DisposeAsync();
        await cast.DisposeAsync();
        Assert.That(Volatile.Read(ref frames), Is.GreaterThan(0));
        Assert.That(IsWebm(file), Is.True, file);
    }
}
