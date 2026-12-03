// lab/tests/events.spec.ts

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Testsurfer.Lab.Support;
using static Testsurfer.Assertions;

namespace Testsurfer.Lab;

public class EventsTests : LabTest
{
    [Test]
    public async Task DownloadFromALinkAndFromABlob()
    {
        await Page.GotoAsync("/page/download.html");
        var d1 = await Page.RunAndWaitForDownloadAsync(() => Page.GetByText("Download the report").ClickAsync());
        Assert.That(d1.SuggestedFilename, Is.EqualTo("report.txt"));
        Assert.That(File.ReadAllText(await d1.PathAsync()), Is.EqualTo("lab report"));
        var d2 = Page.WaitForDownloadAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save a blob" }).ClickAsync();
        var download = await d2;
        Assert.That(download.SuggestedFilename, Is.EqualTo("made.txt"));
        Assert.That(File.ReadAllText(await download.PathAsync()), Is.EqualTo("made here"));
    }

    [Test]
    public async Task LoadDomContentLoadedAndFrameNavigated()
    {
        var seen = new List<string>();
        Page.DOMContentLoaded += (_, _) => { lock (seen) { seen.Add("dom"); } };
        Page.Load += (_, _) => { lock (seen) { seen.Add("load"); } };
        Page.FrameNavigated += (_, url) =>
        {
            var rest = url.Substring(url.IndexOf("://") + 3);
            lock (seen)
            {
                seen.Add("nav " + rest.Substring(rest.IndexOf('/')));
            }
        };
        await Page.GotoAsync("/page/nav-a.html");
        await ExpectPoll(() =>
        {
            lock (seen)
            {
                return Task.FromResult(seen.Contains("load") && seen.Contains("dom"));
            }
        }).WithTimeout(5000).ToEqualAsync(true);
        lock (seen)
        {
            Assert.That(seen, Does.Contain("nav /page/nav-a.html"), string.Join(", ", seen));
        }
    }
}
