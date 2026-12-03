// lab/tests/locators.spec.ts

using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using Testsurfer.Lab.Support;

namespace Testsurfer.Lab;

public class LocatorsTests : LabTest
{
    [Test]
    public async Task GetByRoleWithNameExactAndSubstring()
    {
        await Page.GotoAsync("/locators/role-name.html");
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Save" })).ToHaveCountAsync(2);
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true })).ToHaveTextAsync("Save");
        await Expect(Page.GetByRole(AriaRole.Link, new() { Name = "Save link" })).ToBeVisibleAsync();
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Settings", Level = 2 })).ToBeVisibleAsync();
    }

    [Test]
    public async Task GetByLabelForWrappingAriaLabelledby()
    {
        await Page.GotoAsync("/locators/label-for.html");
        await Expect(Page.GetByLabel("Email")).ToHaveAttributeAsync("id", "e");
        await Expect(Page.GetByLabel("Name")).ToHaveAttributeAsync("id", "n");
        await Expect(Page.GetByLabel("Phone")).ToHaveAttributeAsync("id", "p");
    }

    [Test]
    public async Task AriaLabelNames()
    {
        await Page.GotoAsync("/locators/aria-label.html");
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Close dialog" })).ToHaveTextAsync("×");
        await Expect(Page.GetByLabel("Search the site")).ToBeVisibleAsync();
    }

    [Test]
    public async Task GetByPlaceholder()
    {
        await Page.GotoAsync("/locators/placeholder.html");
        await Page.GetByPlaceholder("Your email").FillAsync("a@b.co");
        await Expect(Page.GetByPlaceholder("Your email")).ToHaveValueAsync("a@b.co");
        await Expect(Page.GetByPlaceholder("Comment")).ToBeEditableAsync();
    }

    [Test]
    public async Task GetByAltTextAndGetByTitle()
    {
        await Page.GotoAsync("/locators/alt-title.html");
        await Expect(Page.GetByAltText("Company logo")).ToBeAttachedAsync();
        await Expect(Page.GetByTitle("Due date")).ToHaveTextAsync("Fri");
    }

    [Test]
    public async Task GetByTestIdScopesAChain()
    {
        await Page.GotoAsync("/locators/test-id.html");
        await Expect(Page.GetByTestId("cart").GetByRole(AriaRole.Button, new() { Name = "Remove" })).ToHaveCountAsync(1);
    }

    [Test]
    public async Task GetByTextSubstringExactRegexp()
    {
        await Page.GotoAsync("/locators/text.html");
        await Expect(Page.GetByText("hello world")).ToHaveCountAsync(2);
        await Expect(Page.GetByText("Hello World", new() { Exact = true })).ToHaveCountAsync(1);
        await Expect(Page.GetByText(new Regex("total: \\d+ items", RegexOptions.IgnoreCase))).ToBeVisibleAsync();
    }

    [Test]
    public async Task CssPiercesOpenShadowRoots()
    {
        await Page.GotoAsync("/locators/css-shadow.html");
        await Expect(Page.Locator("button.inner")).ToHaveTextAsync("Inside shadow");
        await Expect(Page.Locator(".deep")).ToHaveTextAsync("Deep text");
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Inside shadow" })).ToBeVisibleAsync();
    }

    [Test]
    public async Task Xpath()
    {
        await Page.GotoAsync("/locators/xpath.html");
        await Expect(Page.Locator("xpath=//li[@class=\"pick\"]")).ToHaveTextAsync("two");
        await Expect(Page.Locator("//li")).ToHaveCountAsync(3);
    }

    [Test]
    public async Task FirstLastNth()
    {
        await Page.GotoAsync("/locators/nth.html");
        var items = Page.GetByRole(AriaRole.Listitem);
        await Expect(items.First).ToHaveTextAsync("a");
        await Expect(items.Last).ToHaveTextAsync("d");
        await Expect(items.Nth(2)).ToHaveTextAsync("c");
    }

    [Test]
    public async Task FilterByTextByChildVisible()
    {
        await Page.GotoAsync("/locators/filter.html");
        var rows = Page.GetByRole(AriaRole.Listitem);
        await Expect(rows.Filter(new() { HasText = "Banana" }).GetByRole(AriaRole.Button)).ToHaveTextAsync("Buy");
        var soldOut = Page.GetByRole(AriaRole.Button, new() { Name = "Sold out" });
        await Expect(rows.Filter(new() { Has = soldOut })).ToContainTextAsync("Cherry");
        await Expect(rows.Filter(new() { HasNotText = "Apple" })).ToHaveCountAsync(2);
    }

    [Test]
    public async Task AndOr()
    {
        await Page.GotoAsync("/locators/and-or.html");
        await Expect(Page.GetByRole(AriaRole.Button).And(Page.Locator(".primary"))).ToHaveTextAsync("Go");
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Go too" }).Or(Page.GetByRole(AriaRole.Link))).ToHaveCountAsync(2);
    }

    [Test]
    public async Task StrictModeReportsEveryMatch()
    {
        await Page.GotoAsync("/locators/strict.html");
        var err = await ThrowsAsync(() => Page.GetByRole(AriaRole.Button, new() { Name = "Delete" }).ClickAsync(new() { Timeout = 1000 }));
        Assert.That(err.Kind, Is.EqualTo(ErrorKind.StrictMode));
        Assert.That(err.Message, Does.Contain("strict mode violation"));
    }

    [Test]
    public async Task HiddenElementsAreSkippedByRoleCountedByCss()
    {
        await Page.GotoAsync("/locators/hidden.html");
        await Expect(Page.GetByRole(AriaRole.Button)).ToHaveCountAsync(1);
        await Expect(Page.Locator("button")).ToHaveCountAsync(3);
        await Expect(Page.Locator("button:visible")).ToHaveTextAsync("Visible");
    }
}
