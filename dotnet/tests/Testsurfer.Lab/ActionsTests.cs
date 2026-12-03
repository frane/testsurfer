// lab/tests/actions.spec.ts

using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using Testsurfer.Lab.Support;

namespace Testsurfer.Lab;

public class ActionsTests : LabTest
{
    [Test]
    public async Task ClickIsATrustedEvent()
    {
        await Page.GotoAsync("/actions/click.html");
        await Page.Locator("#b").ClickAsync();
        await Page.Locator("#b").ClickAsync();
        await Expect(Page.Locator("#b")).ToHaveTextAsync("2");
        await Expect(Page.Locator("#trust")).ToHaveTextAsync("trusted");
    }

    [Test]
    public async Task DblClick()
    {
        await Page.GotoAsync("/actions/dblclick.html");
        await Page.Locator("#d").DblClickAsync();
        await Expect(Page.Locator("#d")).ToHaveTextAsync("double");
    }

    [Test]
    public async Task RightClickOpensAContextMenuHandler()
    {
        await Page.GotoAsync("/actions/right-click.html");
        await Page.Locator("#t").ClickAsync(new() { Button = MouseButton.Right });
        await Expect(Page.Locator("#t")).ToHaveTextAsync("menu 2");
    }

    [Test]
    public async Task ClickWithModifiers()
    {
        await Page.GotoAsync("/actions/modifiers.html");
        await Page.Locator("#a").ClickAsync(new() { Modifiers = new[] { KeyboardModifier.Shift, KeyboardModifier.Alt } });
        await Expect(Page.Locator("#o")).ToHaveTextAsync("shift+alt");
    }

    [Test]
    public async Task HoverRevealsACssHoverMenu()
    {
        await Page.GotoAsync("/actions/hover-menu.html");
        var signOut = Page.GetByRole(AriaRole.Link, new() { Name = "Sign out" });
        await Expect(signOut).ToBeHiddenAsync();
        await Page.GetByText("Account").HoverAsync();
        await Expect(signOut).ToBeVisibleAsync();
    }

    [Test]
    public async Task FillFiresInputEvents()
    {
        await Page.GotoAsync("/actions/fill.html");
        await Page.Locator("#i").FillAsync("hello");
        await Page.Locator("#t").FillAsync("line one\nline two");
        await Expect(Page.Locator("#out")).ToHaveTextAsync("input:hello");
        await Expect(Page.Locator("#t")).ToHaveValueAsync("line one\nline two");
    }

    [Test]
    public async Task FillAndTypeIntoContenteditable()
    {
        await Page.GotoAsync("/actions/contenteditable.html");
        await Page.GetByLabel("Editor").FillAsync("Rich ");
        await Page.GetByLabel("Editor").PressSequentiallyAsync("text");
        await Expect(Page.GetByLabel("Editor")).ToHaveTextAsync("Rich text");
    }

    [Test]
    public async Task EnterSubmitsAForm()
    {
        await Page.GotoAsync("/actions/press-enter.html");
        await Page.GetByLabel("Query").FillAsync("lab");
        await Page.GetByLabel("Query").PressAsync("Enter");
        await Expect(Page.Locator("#o")).ToHaveTextAsync("submitted lab");
    }

    [Test]
    public async Task CheckUncheckRadioSwitch()
    {
        await Page.GotoAsync("/actions/check.html");
        await Page.GetByLabel("Agree").CheckAsync();
        await Expect(Page.GetByLabel("Agree")).ToBeCheckedAsync();
        await Page.GetByLabel("Agree").UncheckAsync();
        await Expect(Page.GetByLabel("Agree")).Not.ToBeCheckedAsync();
        await Page.GetByRole(AriaRole.Radio, new() { Name = "Large" }).CheckAsync();
        await Expect(Page.GetByRole(AriaRole.Radio, new() { Name = "Small" })).Not.ToBeCheckedAsync();
        await Page.GetByRole(AriaRole.Switch, new() { Name = "Dark mode" }).SetCheckedAsync(true);
        await Expect(Page.GetByRole(AriaRole.Switch)).ToBeCheckedAsync();
    }

    [Test]
    public async Task SelectOptionByLabelValueSeveral()
    {
        await Page.GotoAsync("/actions/select.html");
        await Page.GetByLabel("Color").SelectOptionAsync("Blue");
        await Expect(Page.GetByLabel("Color")).ToHaveValueAsync("Blue");
        await Page.GetByLabel("Color").SelectOptionAsync(new SelectOptionValue { Value = "g" });
        await Expect(Page.GetByLabel("Color")).ToHaveValueAsync("g");
        await Page.GetByLabel("Tags").SelectOptionAsync(new[] { "a", "c" });
        await Expect(Page.GetByLabel("Tags")).ToHaveValuesAsync(new[] { "a", "c" });
    }

    [Test]
    public async Task SetInputFilesFromDiskAndFromABuffer()
    {
        await Page.GotoAsync("/actions/upload.html");
        var file = TempFile("note.txt", Encoding.UTF8.GetBytes("hello"));
        await Page.GetByLabel("Files").SetInputFilesAsync(file);
        await Expect(Page.Locator("#o")).ToHaveTextAsync("note.txt:5");
        await Page.GetByLabel("Files").SetInputFilesAsync(new[]
        {
            new FilePayload { Name = "a.json", MimeType = "application/json", Buffer = Encoding.UTF8.GetBytes("{\"a\":1}") },
            new FilePayload { Name = "b.txt", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes("hi") },
        });
        await Expect(Page.Locator("#o")).ToHaveTextAsync("a.json:7,b.txt:2");
    }

    [Test]
    public async Task DragToFiresTheHtml5DragEvents()
    {
        await Page.GotoAsync("/actions/drag.html");
        await Page.GetByText("second").DragToAsync(Page.Locator("#drop"));
        await Expect(Page.Locator("#drop")).ToHaveTextAsync("dropped y");
    }

    [Test]
    public async Task ClickWaitsUntilAnOverlayIsGone()
    {
        await Page.GotoAsync("/actions/covered.html");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Under" }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Button)).ToHaveTextAsync("clicked");
    }

    [Test]
    public async Task ClickScrollsInsideAScrollContainer()
    {
        await Page.GotoAsync("/actions/scroll-container.html");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Far away" }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Button)).ToHaveTextAsync("reached");
    }

    [Test]
    public async Task FocusAndBlur()
    {
        await Page.GotoAsync("/actions/focus-blur.html");
        await Page.GetByLabel("A").FocusAsync();
        await Expect(Page.Locator("#o")).ToHaveTextAsync("a focused");
        await Expect(Page.GetByLabel("A")).ToBeFocusedAsync();
        await Page.GetByLabel("A").BlurAsync();
        await Expect(Page.Locator("#o")).ToHaveTextAsync("a blurred");
    }

    [Test]
    public async Task ClickWaitsForADisabledButtonToEnable()
    {
        await Page.GotoAsync("/actions/disabled-waits.html");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Go" }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Button)).ToHaveTextAsync("ran");
    }
}
