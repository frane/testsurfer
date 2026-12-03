// lab/tests/network.spec.ts

using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NUnit.Framework;
using Testsurfer.Lab.Support;

namespace Testsurfer.Lab;

public class NetworkTests : LabTest
{
    [Test]
    public async Task RouteFulfillWithJson()
    {
        await Page.RouteAsync("**/api/items", route => route.FulfillAsync(new() { Json = new { items = new[] { "mocked" } } }));
        await Page.GotoAsync("/network/fetcher.html");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Load" }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Listitem)).ToHaveTextAsync(new[] { "mocked" });
    }

    [Test]
    public async Task RouteFetchAndModifyTheResponse()
    {
        await Page.RouteAsync("**/api/items", async route =>
        {
            var res = await route.FetchAsync();
            var body = JsonNode.Parse(await res.TextAsync())!;
            body["items"]!.AsArray().Add("extra");
            await route.FulfillAsync(new() { Response = res, Json = body });
        });
        await Page.GotoAsync("/network/fetcher.html");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Load" }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Listitem)).ToHaveCountAsync(4);
    }

    [Test]
    public async Task RouteAbort()
    {
        await Page.RouteAsync("**/api/items", route => route.AbortAsync());
        await Page.GotoAsync("/network/fetcher.html");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Load" }).ClickAsync();
        await Expect(Page.Locator("#err")).ToHaveTextAsync("failed");
    }

    [Test]
    public async Task RouteContinueWithAnAddedHeader()
    {
        await Page.RouteAsync("**/api/echo-headers", route =>
        {
            var headers = route.Request.Headers;
            headers["x-lab"] = "yes";
            return route.ContinueAsync(new() { Headers = headers });
        });
        await Page.GotoAsync("/network/headers.html");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Send" }).ClickAsync();
        await Expect(Page.Locator("#o")).ToHaveTextAsync("yes");
    }

    [Test]
    public async Task SetExtraHttpHeaders()
    {
        await Page.SetExtraHTTPHeadersAsync(new Dictionary<string, string> { ["x-lab"] = "extra" });
        await Page.GotoAsync("/network/headers.html");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Send" }).ClickAsync();
        await Expect(Page.Locator("#o")).ToHaveTextAsync("extra");
    }

    [Test]
    public async Task WaitForResponseAndRequestEvents()
    {
        await Page.GotoAsync("/network/fetcher.html");
        var seen = new List<string>();
        Page.Request += (_, r) => { lock (seen) { seen.Add(r.Url); } };
        var res = Page.WaitForResponseAsync("**/api/items");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Load" }).ClickAsync();
        var response = await res;
        Assert.That(response.Status, Is.EqualTo(200));
        var json = await response.JsonAsync();
        Assert.That(json!.Value.GetRawText(), Is.EqualTo("{\"items\":[\"alpha\",\"bravo\",\"charlie\"]}"));
        lock (seen)
        {
            Assert.That(seen.Any(u => u.EndsWith("/api/items")), Is.True);
        }
    }

    [Test]
    public async Task ARoutedDocument()
    {
        await Page.RouteAsync("**/network/virtual.html", route => route.FulfillAsync(new() { Body = "<h1>Made up</h1>", ContentType = "text/html" }));
        await Page.GotoAsync("/network/virtual.html");
        await Expect(Page.GetByRole(AriaRole.Heading)).ToHaveTextAsync("Made up");
    }

    [Test]
    public async Task AnAbortedImage()
    {
        await Page.RouteAsync("**/*.png", route => route.AbortAsync());
        await Page.GotoAsync("/network/image.html");
        await Expect(Page.Locator("#o")).ToHaveTextAsync("error");
    }

    [Test]
    public async Task GotoFollowsRedirectsAndReturnsTheFinalResponse()
    {
        var res = await Page.GotoAsync("/redirect");
        Assert.That(res, Is.Not.Null, "a response");
        Assert.That(res!.Url, Does.EndWith("/network/landed.html"));
        var from = res.Request.RedirectedFrom;
        Assert.That(from, Is.Not.Null, "a redirect led here");
        Assert.That(from!.Url, Does.EndWith("/redirect-2"));
        await Expect(Page.GetByRole(AriaRole.Heading)).ToHaveTextAsync("Landed");
    }

    [Test]
    public async Task CookiesSetByTheServerAndAddCookies()
    {
        await Context.AddCookiesAsync(new[] { new Cookie { Name = "pre", Value = "set", Url = $"{FixtureServer.Origin}/" } });
        await Page.GotoAsync("/network/cookie.html");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Cookie" }).ClickAsync();
        await Expect(Page.Locator("#o")).ToContainTextAsync("lab=1");
        await Expect(Page.Locator("#o")).ToContainTextAsync("pre=set");
    }
}
