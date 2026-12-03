// lab/tests/context.spec.ts

using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;
using Testsurfer.Lab.Support;
using static Testsurfer.Assertions;

namespace Testsurfer.Lab;

public class ContextTests : LabTest
{
    [Test]
    public async Task ColorSchemeLocaleTimezoneAndUserAgentFromOptions()
    {
        var (ctx, page) = await WithAsync(new()
        {
            ColorScheme = ColorScheme.Dark,
            Locale = "de-DE",
            TimezoneId = "Asia/Tokyo",
            UserAgent = "LabAgent/1.0",
        });
        await page.GotoAsync("/network/headers.html");
        Assert.That(await page.EvaluateAsync<bool>("matchMedia('(prefers-color-scheme: dark)').matches"), Is.True);
        Assert.That(await page.EvaluateAsync<string>("navigator.language"), Is.EqualTo("de-DE"));
        Assert.That(await page.EvaluateAsync<string>("(1234.5).toLocaleString()"), Is.EqualTo("1.234,5"));
        Assert.That(await page.EvaluateAsync<string>("Intl.DateTimeFormat().resolvedOptions().timeZone"), Is.EqualTo("Asia/Tokyo"));
        Assert.That(await page.EvaluateAsync<long>("new Date(Date.UTC(2024, 0, 1, 0, 0)).getHours()"), Is.EqualTo(9));
        Assert.That(await page.EvaluateAsync<string>("new Date(2024, 0, 1, 9, 0).toISOString()"), Is.EqualTo("2024-01-01T00:00:00.000Z"));
        Assert.That(await page.EvaluateAsync<long>("new Date(Date.UTC(2024, 0, 1)).getTimezoneOffset()"), Is.EqualTo(-540));
        Assert.That(await page.EvaluateAsync<string>("navigator.userAgent"), Is.EqualTo("LabAgent/1.0"));
        var sent = await page.EvaluateAsync<JsonElement>("fetch('/api/echo-headers').then(r => r.json())");
        Assert.That(sent.GetProperty("user-agent").GetString(), Is.EqualTo("LabAgent/1.0"));
        Assert.That(sent.GetProperty("accept-language").GetString(), Does.Contain("de-DE"), sent.ToString());
        await ctx.CloseAsync();
    }

    [Test]
    public async Task GeolocationWithAGrantedPermission()
    {
        var (ctx, page) = await WithAsync(new()
        {
            Geolocation = new() { Latitude = 52.52, Longitude = 13.4 },
            Permissions = new[] { "geolocation" },
        });
        await page.GotoAsync("/network/headers.html");
        const string here = "new Promise((ok, err) => navigator.geolocation.getCurrentPosition((p) => ok([p.coords.latitude, p.coords.longitude]), err))";
        Assert.That(await page.EvaluateAsync<double[]>(here), Is.EqualTo(new[] { 52.52, 13.4 }));
        await ctx.SetGeolocationAsync(new() { Latitude = 1, Longitude = 2 });
        await page.ReloadAsync();
        Assert.That((await page.EvaluateAsync<double[]>(here))[0], Is.EqualTo(1.0));
        await ctx.CloseAsync();
    }

    [Test]
    public async Task SetOfflineFailsRequestsAndFlipsNavigatorOnline()
    {
        await Page.GotoAsync("/network/fetcher.html");
        await Context.SetOfflineAsync(true);
        Assert.That(await Page.EvaluateAsync<bool>("navigator.onLine"), Is.False);
        Assert.That(await Page.EvaluateAsync<string>("fetch('/api/items').then(() => 'ok', () => 'failed')"), Is.EqualTo("failed"));
        await Context.SetOfflineAsync(false);
        Assert.That(await Page.EvaluateAsync<bool>("navigator.onLine"), Is.True);
        Assert.That(await Page.EvaluateAsync<long>("fetch('/api/items').then((r) => r.status)"), Is.EqualTo(200));
    }

    [Test]
    public async Task HttpCredentialsAnswerABasicAuthChallenge()
    {
        var (ctx, page) = await WithAsync(new() { HttpCredentials = new() { Username = "lab", Password = "secret" } });
        await page.GotoAsync("/basic-auth");
        await Expect(page.Locator("#who")).ToHaveTextAsync("signed in");
        await ctx.CloseAsync();
    }

    [Test]
    public async Task JavaScriptEnabledFalseRunsNoPageScript()
    {
        var (ctx, page) = await WithAsync(new() { JavaScriptEnabled = false });
        await page.GotoAsync("/page/timer.html");
        await page.WaitForTimeoutAsync(900);
        await Expect(page.Locator("#o")).ToHaveTextAsync("wait");
        await ctx.CloseAsync();
    }

    [Test]
    public async Task ExposeFunctionOnTheContextReachesItsPages()
    {
        await Context.ExposeFunctionAsync("labAdd", (long a, long b) => a + b);
        await Page.GotoAsync("/network/headers.html");
        Assert.That(await Page.EvaluateAsync<long>("window.labAdd(2, 3)"), Is.EqualTo(5));
    }

    [Test]
    public async Task ExtraHttpHeadersAndHasTouchFromOptions()
    {
        var (ctx, page) = await WithAsync(new()
        {
            ExtraHTTPHeaders = new Dictionary<string, string> { ["x-lab"] = "ctx" },
            HasTouch = true,
        });
        await page.GotoAsync("/network/headers.html");
        var sent = await page.EvaluateAsync<JsonElement>("fetch('/api/echo-headers').then(r => r.json())");
        Assert.That(sent.GetProperty("x-lab").GetString(), Is.EqualTo("ctx"));
        Assert.That(await page.EvaluateAsync<bool>("'ontouchstart' in window"), Is.True);
        await ctx.CloseAsync();
    }

    // --- mobile ---------------------------------------------------------------

    [Test]
    public async Task IsMobileLaysAPageWithoutAViewportTagOut980PxWide()
    {
        var (ctx, page) = await WithAsync(new() { IsMobile = true, HasTouch = true });
        await page.SetViewportSizeAsync(390, 664);
        await page.GotoAsync("/actions/click.html");
        await ExpectPoll(() => page.EvaluateAsync<long>("window.innerWidth")).ToEqualAsync(980);
        await page.SetContentAsync("<meta name=\"viewport\" content=\"width=device-width\"><button onclick=\"this.textContent='hit'\" style=\"margin-left:300px\">go</button>");
        await ExpectPoll(() => page.EvaluateAsync<long>("window.innerWidth")).ToEqualAsync(390);
        var button = page.GetByRole(AriaRole.Button);
        await button.ClickAsync();
        await Expect(button).ToHaveTextAsync("hit");
        await ctx.CloseAsync();
    }

    [Test]
    public void BrowserVersionAndConnection()
    {
        Assert.That(Browser.Version, Is.Not.Empty);
        Assert.That(Browser.IsConnected, Is.True);
    }
}
