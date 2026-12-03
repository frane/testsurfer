// lab/tests/frames-shadow-popups.spec.ts (frames, popups and shadow DOM)

using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using Testsurfer.Lab.Support;

namespace Testsurfer.Lab;

public class FramesTests : LabTest
{
    [Test]
    public async Task FrameLocatorIntoASameOriginIframe()
    {
        await Page.GotoAsync("/frames/same-origin.html");
        var f = Page.FrameLocator("iframe[title=\"Inner\"]");
        await f.GetByLabel("Frame input").FillAsync("lab");
        await f.GetByRole(AriaRole.Button, new() { Name = "Greet" }).ClickAsync();
        await Expect(f.Locator("#o")).ToHaveTextAsync("hi lab");
    }

    [Test]
    public async Task NestedIframes()
    {
        await Page.GotoAsync("/frames/nested.html");
        var deep = Page.FrameLocator("iframe[title=\"Middle\"]").FrameLocator("iframe[title=\"Deepest\"]");
        await deep.GetByRole(AriaRole.Button, new() { Name = "Greet" }).ClickAsync();
        await Expect(deep.Locator("#o")).ToHaveTextAsync("hi ");
    }

    [Test]
    public async Task SrcdocIframe()
    {
        await Page.GotoAsync("/frames/srcdoc.html");
        var f = Page.FrameLocator("iframe[title=\"Srcdoc\"]");
        await f.GetByRole(AriaRole.Button).ClickAsync();
        await Expect(f.GetByRole(AriaRole.Button)).ToHaveTextAsync("pressed");
    }

    [Test]
    public async Task FramesAndFrameEvaluate()
    {
        await Page.GotoAsync("/frames/same-origin.html");
        await Page.WaitForLoadStateAsync();
        var frames = await Page.FramesAsync();
        var frame = frames.FirstOrDefault(f => f.Url.EndsWith("/frames/inner.html"));
        Assert.That(frame, Is.Not.Null, "the inner frame is listed");
        Assert.That(await frame!.EvaluateAsync<string>("document.title"), Is.EqualTo("inner"));
    }

    [Test]
    public async Task ACrossOriginIframe()
    {
        await Page.GotoAsync("/frames/cross-origin.html");
        var f = Page.FrameLocator("iframe[title=\"Other origin\"]");
        await f.GetByLabel("Frame input").FillAsync("x");
        await f.GetByRole(AriaRole.Button, new() { Name = "Greet" }).ClickAsync();
        await Expect(f.Locator("#o")).ToHaveTextAsync("hi x");
    }

    // --- popups --------------------------------------------------------------

    [Test]
    public async Task WindowOpenGivesAPopupWithAnOpener()
    {
        await Page.GotoAsync("/popups/opener.html");
        var popup = await Page.RunAndWaitForPopupAsync(() => Page.GetByRole(AriaRole.Button, new() { Name = "Open window" }).ClickAsync());
        await popup.WaitForLoadStateAsync();
        await Expect(popup.GetByRole(AriaRole.Heading)).ToHaveTextAsync("Child window");
        await Expect(popup.Locator("#o")).ToHaveTextAsync("has opener");
        Assert.That(await popup.OpenerAsync(), Is.SameAs(Page), "the opener is the page");
    }

    [Test]
    public async Task TargetBlankOpensANewPageInTheContext()
    {
        await Page.GotoAsync("/popups/opener.html");
        var child = Context.WaitForPageAsync();
        await Page.GetByRole(AriaRole.Link, new() { Name = "New tab link" }).ClickAsync();
        var page = await child;
        await page.WaitForLoadStateAsync();
        await Expect(page).ToHaveURLAsync(new Regex("child\\.html$"));
        await Expect(Page).ToHaveURLAsync(new Regex("opener\\.html$"));
    }

    [Test]
    public async Task APopupThatClosesItself()
    {
        await Page.GotoAsync("/popups/opener.html");
        var popup = await Page.RunAndWaitForPopupAsync(() => Page.GetByRole(AriaRole.Button, new() { Name = "Open window" }).ClickAsync());
        await popup.WaitForLoadStateAsync();
        var closed = popup.WaitForCloseAsync();
        await popup.GetByRole(AriaRole.Button, new() { Name = "Close me" }).ClickAsync();
        await closed;
        Assert.That(popup.IsClosed, Is.True);
    }

    [Test]
    public async Task SlottedContentAndShadowButtons()
    {
        await Page.GotoAsync("/shadow/slots.html");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Slotted title" })).ToBeVisibleAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Card action" })).ToBeVisibleAsync();
    }

    [Test]
    public async Task AFormInsideACustomElement()
    {
        await Page.GotoAsync("/shadow/form.html");
        await Page.GetByLabel("User").FillAsync("ada");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        await Expect(Page.GetByText("hi ada")).ToBeVisibleAsync();
    }
}
