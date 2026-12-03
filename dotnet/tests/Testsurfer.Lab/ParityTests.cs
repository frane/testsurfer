// lab/tests/parity.spec.ts (the worker-fixture cases test Playwright's runner, not the browser API)

using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;
using Testsurfer.Lab.Support;
using static Testsurfer.Assertions;

namespace Testsurfer.Lab;

public class ParityTests : LabTest
{
    [Test]
    public async Task RouteAnImageOnALoopbackHost()
    {
        var pixel = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");
        await Page.RouteAsync("**/parity/missing.png", route => route.FulfillAsync(new() { BodyBytes = pixel, ContentType = "image/gif" }));
        var seen = Page.WaitForRequestAsync("**/parity/missing.png");
        await Page.GotoAsync("/parity/image.html");
        await seen;
        await Expect(Page.Locator("#state")).ToHaveTextAsync("loaded 1");
    }

    [Test]
    public async Task MouseWheelIsATrustedWheelThatScrollsTheBox()
    {
        await Page.GotoAsync("/parity/wheel.html");
        await Page.Mouse.MoveAsync(150, 100);
        await Page.Mouse.WheelAsync(0, 300);
        await Expect(Page.Locator("#log")).ToHaveTextAsync("trusted down");
        await ExpectPoll(async () => await Page.Locator("#box").EvaluateAsync<double>("(b) => b.scrollTop") > 0).ToEqualAsync(true);
        Assert.That(await Page.EvaluateAsync<double>("window.scrollY"), Is.EqualTo(0));
    }

    [Test]
    public async Task PageRequestSharesTheContextCookiesBothWays()
    {
        await Page.GotoAsync("/network/cookie.html");
        await Context.AddCookiesAsync(new[] { new Cookie { Name = "from_test", Value = "1", Url = $"{FixtureServer.Origin}/" } });
        var echoed = await (await Page.APIRequest.GetAsync("/cookies")).JsonAsync();
        Assert.That(echoed!.Value.GetProperty("cookie").GetString(), Does.Contain("from_test=1"), echoed.ToString());
        await Page.APIRequest.GetAsync("/set-cookie");
        var names = (await Context.CookiesAsync()).Select(c => c.Name).ToList();
        Assert.That(names, Does.Contain("lab"));
        Assert.That(await Page.EvaluateAsync<string>("document.cookie"), Does.Contain("lab=1"));
    }

    [Test]
    public async Task CookiesClearCookiesAndAnHttpOnlyCookie()
    {
        await Page.GotoAsync("/network/cookie.html");
        var url = Page.Url;
        await Context.AddCookiesAsync(new[]
        {
            new Cookie { Name = "ho", Value = "x", Url = url, HttpOnly = true },
            new Cookie { Name = "js", Value = "y", Url = url },
        });
        var jar = await Context.CookiesAsync(url);
        Assert.That(jar.FirstOrDefault(c => c.Name == "ho")?.HttpOnly, Is.True);
        Assert.That(await Page.EvaluateAsync<string>("document.cookie"), Does.Not.Contain("ho="));
        await Context.ClearCookiesAsync(new() { Name = "js" });
        Assert.That((await Context.CookiesAsync()).Select(c => c.Name), Is.EqualTo(new[] { "ho" }));
        await Context.ClearCookiesAsync();
        Assert.That(await Context.CookiesAsync(), Is.Empty);
    }

    [Test]
    public async Task StorageStateCarriesCookiesAndLocalStorageToANewContext()
    {
        await Page.GotoAsync("/page/storage.html");
        await Page.EvaluateAsync("localStorage.setItem('kept', 'yes')");
        await Context.AddCookiesAsync(new[] { new Cookie { Name = "kept", Value = "yes", Url = Page.Url } });
        var state = await Context.StorageStateAsync();
        var next = await Browser.NewContextAsync(new() { StorageState = state });
        var p2 = await next.NewPageAsync();
        await p2.GotoAsync(Page.Url);
        Assert.That(await p2.EvaluateAsync<string?>("localStorage.getItem('kept')"), Is.EqualTo("yes"));
        Assert.That(await p2.EvaluateAsync<string>("document.cookie"), Does.Contain("kept=yes"));
        await next.CloseAsync();
    }

    [Test]
    public async Task EmulateMediaReachesACrossOriginStylesheet()
    {
        await Page.GotoAsync("/parity/media.html");
        Task<string> Bg() => Page.EvaluateAsync<string>("getComputedStyle(document.body).backgroundColor");
        await Page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
        await ExpectPoll(Bg).ToEqualAsync("rgb(255, 255, 255)");
        await Page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });
        await ExpectPoll(Bg).ToEqualAsync("rgb(0, 0, 0)");
    }

    [Test]
    public async Task EmulateMediaContrast()
    {
        await Page.GotoAsync("/parity/media.html");
        const string more = "matchMedia('(prefers-contrast: more)').matches";
        await Page.EmulateMediaAsync(new() { Contrast = Contrast.More });
        Assert.That(await Page.EvaluateAsync<bool>(more), Is.True);
        await Page.EmulateMediaAsync(new() { Contrast = Contrast.NoPreference });
        Assert.That(await Page.EvaluateAsync<bool>(more), Is.False);
    }

    [Test]
    public async Task AResponseTheServiceWorkerBuildsIsReported()
    {
        // A non-loopback name: WebKit on macOS gives loopback pages no service workers under interception.
        var port = FixtureServer.Origin.Split(':').Last();
        await Page.GotoAsync($"http://sw.localhost:{port}/parity/sw.html");
        await Expect(Page.Locator("#state")).ToHaveTextAsync("ready");
        var res = Page.WaitForResponseAsync("**/parity/built");
        Assert.That(await Page.EvaluateAsync<string>("window.ask()"), Is.EqualTo("from the worker"));
        var r = await res;
        Assert.That(r.FromServiceWorker, Is.True);
        Assert.That(await r.TextAsync(), Is.EqualTo("from the worker"));
    }
}
