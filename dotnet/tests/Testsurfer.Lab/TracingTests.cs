// lab/tests/tracing.spec.ts

using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NUnit.Framework;
using Testsurfer.Lab.Support;

namespace Testsurfer.Lab;

public class TracingTests : LabTest
{
    [Test]
    public async Task TracingWritesATraceWithActionsScreenshotsAndNetwork()
    {
        var file = Environment.GetEnvironmentVariable("KEEP_TRACE") ?? Path.Combine(Path.GetTempPath(), $"lab-trace-{Environment.ProcessId}.zip");
        await Context.Tracing.StartAsync(new() { Screenshots = true });
        await Page.GotoAsync("/network/fetcher.html");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Load" }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Listitem)).ToHaveCountAsync(3);
        await Context.Tracing.StopAsync(new() { Path = file });
        using var zip = ZipFile.OpenRead(file);
        string Get(string suffix)
        {
            var e = zip.Entries.FirstOrDefault(x => x.FullName.EndsWith(suffix));
            if (e == null)
            {
                return "";
            }
            using var r = new StreamReader(e.Open());
            return r.ReadToEnd();
        }
        var events = Get(".trace").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonNode.Parse(l)!).ToList();
        Assert.That(events[0]["type"]!.GetValue<string>(), Is.EqualTo("context-options"));
        Assert.That(events.Any(e => e["type"]?.GetValue<string>() == "before" && e["method"]?.GetValue<string>() == "click"), Is.True);
        Assert.That(events.Any(e => e["type"]?.GetValue<string>() == "screencast-frame"), Is.True);
        Assert.That(Get(".network"), Does.Contain("/api/items"));
    }
}
