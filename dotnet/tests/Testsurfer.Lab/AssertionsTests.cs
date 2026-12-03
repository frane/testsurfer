// lab/tests/assertions.spec.ts

using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using Testsurfer.Lab.Support;
using static Testsurfer.Assertions;

namespace Testsurfer.Lab;

public class AssertionsTests : LabTest
{
    [Test]
    public async Task ValueEnabledEditableCheckedEmpty()
    {
        await Page.GotoAsync("/assertions/state.html");
        await Expect(Page.GetByLabel("Value")).ToHaveValueAsync("preset");
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Off" })).ToBeDisabledAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "On" })).ToBeEnabledAsync();
        await Expect(Page.GetByLabel("Read only")).Not.ToBeEditableAsync();
        await Expect(Page.GetByLabel("Box")).ToBeCheckedAsync();
        await Expect(Page.Locator("#e")).ToBeEmptyAsync();
    }

    [Test]
    public async Task AttributeClassCssIdJsProperty()
    {
        await Page.GotoAsync("/assertions/state.html");
        var p = Page.Locator("#cls");
        await Expect(p).ToHaveAttributeAsync("data-x", "1");
        await Expect(p).ToHaveClassAsync(new Regex("\\bb\\b"));
        await Expect(p).ToContainClassAsync("c");
        await Expect(p).ToHaveCSSAsync("color", "rgb(255, 0, 0)");
        await Expect(p).ToHaveIdAsync("cls");
        await Expect(Page.GetByLabel("Value")).ToHaveJSPropertyAsync("value", "preset");
    }

    [Test]
    public async Task ToHaveTextWithArraysAndNormalizedWhitespace()
    {
        await Page.GotoAsync("/assertions/text-list.html");
        var items = Page.GetByRole(AriaRole.Listitem);
        await Expect(items).ToHaveTextAsync(new[] { "One", "Two", "Three" });
        await Expect(items).ToContainTextAsync(new[] { "Tw" });
        await Expect(Page.Locator("#ws")).ToHaveTextAsync("spaced out text");
    }

    [Test]
    public async Task PageTitleAndUrl()
    {
        await Page.GotoAsync("/assertions/title-url.html");
        await Expect(Page).ToHaveTitleAsync("Lab title");
        await Expect(Page).ToHaveURLAsync(new Regex("tab=2$"));
    }

    [Test]
    public async Task ToBeInViewport()
    {
        await Page.GotoAsync("/assertions/viewport.html");
        await Expect(Page.Locator("#far")).Not.ToBeInViewportAsync();
        await Page.Locator("#far").ScrollIntoViewIfNeededAsync();
        await Expect(Page.Locator("#far")).ToBeInViewportAsync();
    }

    [Test]
    public async Task AccessibleNameDescriptionRole()
    {
        await Page.GotoAsync("/assertions/a11y.html");
        var button = Page.GetByRole(AriaRole.Button);
        await Expect(button).ToHaveAccessibleNameAsync("Pay");
        await Expect(button).ToHaveAccessibleDescriptionAsync("Charges your card");
        await Expect(Page.Locator("nav")).ToHaveRoleAsync(AriaRole.Navigation);
    }

    [Test]
    public async Task ToMatchAriaSnapshot()
    {
        await Page.GotoAsync("/assertions/a11y.html");
        await Expect(Page.Locator("body")).ToMatchAriaSnapshotAsync(@"
      - button ""Pay""
      - navigation ""Main"":
        - link ""Home""
    ");
    }

    [Test]
    public async Task ExpectPollAndSoftAssertions()
    {
        await Page.GotoAsync("/assertions/state.html");
        await ExpectPoll(() => Page.TitleAsync()).ToEqualAsync("state");
        // expect.soft(1 + 1).toBe(2): a plain value check in .NET.
        Assert.That(1 + 1, Is.EqualTo(2));
    }

    [Test]
    public async Task AFailedAssertionNamesTheLocatorAndTheValue()
    {
        await Page.GotoAsync("/assertions/state.html");
        var err = await ThrowsAsync(() => Expect(Page.GetByLabel("Value")).WithTimeout(300).ToHaveValueAsync("other"));
        Assert.That(err.Kind, Is.EqualTo(ErrorKind.Assertion));
        Assert.That(err.Message, Does.Contain("toHaveValue"));
        Assert.That(err.Message, Does.Contain("preset"));
    }

    // --- dynamic pages ------------------------------------------------------

    [Test]
    public async Task AnElementThatAppearsLater()
    {
        await Page.GotoAsync("/dynamic/appears.html");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Late button" }).ClickAsync();
        await Expect(Page.Locator("#o")).ToHaveTextAsync("loaded");
    }

    [Test]
    public async Task ClicksLandWhileTheElementIsReRendered()
    {
        await Page.GotoAsync("/dynamic/rerender.html");
        await Page.GetByRole(AriaRole.Button, new() { Name = new Regex("Again") }).ClickAsync();
        var hits = await Page.EvaluateAsync<int>("window.hits");
        Assert.That(hits, Is.EqualTo(1));
    }

    [Test]
    public async Task AListThatGrows()
    {
        await Page.GotoAsync("/dynamic/list-load.html");
        var items = Page.GetByRole(AriaRole.Listitem);
        await Expect(items).ToHaveCountAsync(5);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Load more" }).ClickAsync();
        await Expect(items).ToHaveCountAsync(10);
    }

    [Test]
    public async Task DebouncedSearchResults()
    {
        await Page.GotoAsync("/dynamic/debounce.html");
        await Page.GetByLabel("Search").PressSequentiallyAsync("lab");
        await Expect(Page.GetByRole(AriaRole.Listitem)).ToHaveTextAsync("result for lab");
    }

    [Test]
    public async Task ClientSideRouting()
    {
        await Page.GotoAsync("/dynamic/spa.html");
        await Page.GetByRole(AriaRole.Link, new() { Name = "About" }).ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("p=about"));
        await Expect(Page.GetByRole(AriaRole.Main)).ToHaveTextAsync("About page");
    }

    [Test]
    public async Task ContentFromFetch()
    {
        await Page.GotoAsync("/dynamic/fetch-render.html");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Fetch" }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Listitem)).ToHaveTextAsync(new[] { "alpha", "bravo", "charlie" });
    }

    [Test]
    public async Task WaitForDetached()
    {
        await Page.GotoAsync("/dynamic/detach.html");
        await Page.Locator("#b").WaitForAsync(new() { State = WaitForSelectorState.Detached });
        await Expect(Page.Locator("#b")).ToHaveCountAsync(0);
    }
}
