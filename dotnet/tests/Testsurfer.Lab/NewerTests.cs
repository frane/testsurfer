// lab/tests/newer.spec.ts

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;
using Testsurfer.Lab.Support;
using static Testsurfer.Assertions;

namespace Testsurfer.Lab;

public class NewerTests : LabTest
{
    [Test]
    public async Task ConsoleMessagesPageErrorsAndRequests()
    {
        await Page.GotoAsync("/page/nav-a.html");
        await Page.EvaluateAsync("() => { console.log('one'); console.warn('two'); setTimeout(() => { throw new Error('boom'); }, 0); }");
        await ExpectPoll(async () => (await Page.PageErrorsAsync()).Any(e => e.Message == "boom")).ToEqualAsync(true);
        var msgs = await Page.ConsoleMessagesAsync();
        Assert.That(msgs.Any(m => m.Text == "one"), Is.True);
        Assert.That(msgs.FirstOrDefault(m => m.Text == "two")?.Type, Is.EqualTo("warning"));
        await Page.EvaluateAsync("fetch('/api/items').then(() => null)");
        await ExpectPoll(async () => (await Page.RequestsAsync()).Any(r => r.Url.EndsWith("/api/items"))).ToEqualAsync(true);
    }

    [Test]
    public async Task PageLocalStorageAndSessionStorage()
    {
        await Page.GotoAsync("/page/storage.html");
        await Page.LocalStorage.SetItemAsync("k", "v");
        Assert.That(await Page.LocalStorage.GetItemAsync("k"), Is.EqualTo("v"));
        Assert.That(await Page.EvaluateAsync<string>("localStorage.getItem('k')"), Is.EqualTo("v"));
        await Page.SessionStorage.SetItemAsync("s", "1");
        Assert.That((await Page.SessionStorage.ItemsAsync()).FirstOrDefault(i => i.Name == "s")?.Value, Is.EqualTo("1"));
        await Page.LocalStorage.ClearAsync();
        Assert.That(await Page.LocalStorage.ItemsAsync(), Is.Empty);
    }

    [Test]
    public async Task RequestNewContextKeepsItsOwnCookies()
    {
        var api = await APIRequest.NewContextAsync(new() { BaseURL = FixtureServer.Origin });
        await api.GetAsync("/set-cookie");
        var echoed = await (await api.GetAsync("/cookies")).JsonAsync();
        Assert.That(echoed!.Value.GetProperty("cookie").GetString(), Does.Contain("lab=1"), echoed.ToString());
        var state = JsonDocument.Parse(await api.StorageStateAsync()).RootElement;
        Assert.That(state.GetProperty("cookies").EnumerateArray().Any(c => c.GetProperty("name").GetString() == "lab"), Is.True);
        await api.DisposeAsync();
    }

    [Test]
    public async Task LocatorNormalizeAndLocatorDrop()
    {
        await Page.GotoAsync("/page/dropzone.html");
        var n = await Page.Locator("#zone").NormalizeAsync();
        await Expect(n).ToHaveTextAsync("Drop here");
        await Page.Locator("#zone").DropAsync(new()
        {
            FilePayloads = new[] { new FilePayload { Name = "n.txt", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes("hey") } },
            Data = new Dictionary<string, string> { ["text/plain"] = "plain" },
        });
        await Expect(Page.Locator("#out")).ToHaveTextAsync("n.txt:hey|plain");
    }

    [Test]
    public async Task PageEvalReadsTheFirstMatchPageEvalAllOfThem()
    {
        await Page.SetContentAsync("<ul><li>a</li><li>b</li><li>c</li></ul>");
        Assert.That(await Page.EvalOnSelectorAsync<string>("li", "(e) => e.textContent"), Is.EqualTo("a"));
        Assert.That(await Page.EvalOnSelectorAllAsync<string>("li", "(es) => es.map((e) => e.textContent).join('')"), Is.EqualTo("abc"));
        var err = await ThrowsAsync(() => Page.EvalOnSelectorAsync<string>("p", "(e) => e.textContent"));
        Assert.That(err.Message, Does.Contain("page.$eval: Failed to find element matching selector \"p\""));
    }

    [Test]
    public async Task ChromiumOnlyApisFailAsOnPlaywrightWebkit()
    {
        var err = await ThrowsAsync(() => Page.PdfAsync());
        Assert.That(err.Message.ToLowerInvariant(), Does.Contain("only supported"));
    }

    [Test]
    public async Task LaunchPersistentContextKeepsCookiesAndStorageInItsDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"lab-profile-{Environment.ProcessId}");
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, true);
        }
        var url = $"{FixtureServer.Origin}/page/storage.html";
        var a = await BrowserType.LaunchPersistentContextAsync(dir);
        var p1 = await a.NewPageAsync();
        await p1.GotoAsync(url);
        await p1.EvaluateAsync("localStorage.setItem('kept', 'yes')");
        var later = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600;
        await a.AddCookiesAsync(new[]
        {
            new Cookie { Name = "kept", Value = "yes", Url = url, Expires = later },
            new Cookie { Name = "session", Value = "gone", Url = url },
        });
        await a.CloseAsync();
        var b = await BrowserType.LaunchPersistentContextAsync(dir);
        var p2 = await b.NewPageAsync();
        await p2.GotoAsync(url);
        Assert.That(await p2.EvaluateAsync<string?>("localStorage.getItem('kept')"), Is.EqualTo("yes"));
        var cookies = await p2.EvaluateAsync<string>("document.cookie");
        Assert.That(cookies, Does.Contain("kept=yes"));
        Assert.That(cookies, Does.Not.Contain("session="));
        await b.CloseAsync();
        Directory.Delete(dir, true);
    }
}
