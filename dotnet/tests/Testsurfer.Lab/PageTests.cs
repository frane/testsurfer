// lab/tests/page.spec.ts

using System;
using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using Testsurfer.Lab.Support;

namespace Testsurfer.Lab;

public class PageTests : LabTest
{
    // --- keyboard -----------------------------------------------------------

    // Fields only: on macOS, WebKit's Tab skips buttons and links (Safari's default).
    [Test]
    public async Task TabAndShiftTabMoveFocusBetweenFields()
    {
        await Page.GotoAsync("/keyboard/tab-order.html");
        await Page.GetByLabel("First").FocusAsync();
        await Page.Keyboard.PressAsync("Tab");
        await Expect(Page.GetByLabel("Second")).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("Shift+Tab");
        await Expect(Page.GetByLabel("First")).ToBeFocusedAsync();
    }

    [Test]
    public async Task ShortcutsWithModifiersEscape()
    {
        await Page.GotoAsync("/keyboard/shortcut.html");
        await Page.Keyboard.PressAsync("ControlOrMeta+k");
        await Expect(Page.Locator("#o")).ToHaveTextAsync("palette");
        await Page.Keyboard.PressAsync("Escape");
        await Expect(Page.Locator("#o")).ToHaveTextAsync("closed");
    }

    [Test]
    public async Task BackspaceAndSelectAllEditing()
    {
        await Page.GotoAsync("/keyboard/editing.html");
        var field = Page.GetByLabel("Text");
        await field.FillAsync("abcdef");
        await field.PressAsync("Backspace");
        await Expect(field).ToHaveValueAsync("abcde");
        await Page.Keyboard.PressAsync("ControlOrMeta+a");
        await Page.Keyboard.TypeAsync("new");
        await Expect(field).ToHaveValueAsync("new");
    }

    [Test]
    public async Task ArrowKeysInAListbox()
    {
        await Page.GotoAsync("/keyboard/arrows.html");
        await Page.GetByRole(AriaRole.Listbox).FocusAsync();
        await Page.Keyboard.PressAsync("ArrowDown");
        await Page.Keyboard.PressAsync("ArrowDown");
        await Expect(Page.GetByRole(AriaRole.Option, new() { Name = "Three" })).ToHaveAttributeAsync("aria-selected", "true");
    }

    // --- page ---------------------------------------------------------------

    [Test]
    public async Task EvaluateWithArgumentsOfManyTypes()
    {
        await Page.GotoAsync("/page/nav-b.html");
        var r = await Page.EvaluateAsync<JsonElement>(
            "({ d, n, re, nested }) => ({ year: d.getUTCFullYear(), big: n + 1n, flags: re.flags, deep: nested.a[1].b, back: new Date(0) })",
            new
            {
                d = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                n = new BigInteger(41),
                re = new Regex("x", RegexOptions.IgnoreCase),
                nested = new { a = new object[] { 0, new { b = "ok" } } },
            });
        // A BigInt comes back as its digits, a Date as its ISO string.
        Assert.That(r.GetProperty("year").GetInt32(), Is.EqualTo(2024));
        Assert.That(r.GetProperty("big").GetString(), Is.EqualTo("42"));
        Assert.That(r.GetProperty("flags").GetString(), Is.EqualTo("i"));
        Assert.That(r.GetProperty("deep").GetString(), Is.EqualTo("ok"));
        Assert.That(r.GetProperty("back").GetString(), Is.EqualTo("1970-01-01T00:00:00.000Z"));
        var flags = await Page.EvaluateAsync<string>("(re) => re.flags", Js.RegExp("x", "gi"));
        Assert.That(flags, Is.EqualTo("gi"));
    }

    [Test]
    public async Task ExposeFunctionAndAddInitScript()
    {
        await Page.ExposeFunctionAsync("double", (long x) => x * 2);
        await Page.AddInitScriptAsync("window.early = 'before page scripts';");
        await Page.GotoAsync("/page/nav-b.html");
        Assert.That(await Page.EvaluateAsync<string>("window.early"), Is.EqualTo("before page scripts"));
        Assert.That(await Page.EvaluateAsync<long>("window.double(21)"), Is.EqualTo(42));
    }

    [Test]
    public async Task DialogsConfirmAndPrompt()
    {
        await Page.GotoAsync("/page/dialogs.html");
        void Once(Func<IDialog, Task> answer)
        {
            void Handler(object? sender, IDialog d)
            {
                Page.Dialog -= Handler;
                _ = answer(d);
            }
            Page.Dialog += Handler;
        }
        Once(d => d.AcceptAsync());
        await Page.GetByRole(AriaRole.Button, new() { Name = "Confirm" }).ClickAsync();
        await Expect(Page.Locator("#o")).ToHaveTextAsync("yes");
        Once(d => d.AcceptAsync("Ada"));
        await Page.GetByRole(AriaRole.Button, new() { Name = "Prompt" }).ClickAsync();
        await Expect(Page.Locator("#o")).ToHaveTextAsync("Ada");
    }

    [Test]
    public async Task EvaluateHandleAndJsHandle()
    {
        await Page.GotoAsync("/page/nav-b.html");
        var h = await Page.EvaluateHandleAsync("() => document.querySelector('h1')");
        Assert.That(await h.EvaluateAsync<string>("(el) => el.textContent"), Is.EqualTo("B"));
    }

    [Test]
    public async Task SetContentAndContent()
    {
        await Page.SetContentAsync("<main><p>Set from the test</p></main>");
        await Expect(Page.GetByText("Set from the test")).ToBeVisibleAsync();
        Assert.That(await Page.ContentAsync(), Does.Contain("<main>"));
    }

    [Test]
    public async Task BackForwardReloadWaitForUrl()
    {
        await Page.GotoAsync("/page/nav-a.html");
        await Page.GetByRole(AriaRole.Link, new() { Name = "To B" }).ClickAsync();
        await Page.WaitForURLAsync("**/nav-b.html");
        await Page.GoBackAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("nav-a\\.html$"));
        await Page.GoForwardAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("nav-b\\.html$"));
        await Page.ReloadAsync();
        await Expect(Page.GetByRole(AriaRole.Heading)).ToHaveTextAsync("B");
    }

    [Test]
    public async Task WaitForFunction()
    {
        await Page.GotoAsync("/page/timer.html");
        await Page.WaitForFunctionAsync("window.ready === true", new() { Timeout = 10_000 });
        await Expect(Page.Locator("#o")).ToHaveTextAsync("ready");
    }

    [Test]
    public async Task ScreenshotsElementAndPage()
    {
        await Page.SetViewportSizeAsync(400, 300);
        await Page.GotoAsync("/page/visual.html");
        var dpr = await Page.EvaluateAsync<double>("devicePixelRatio");
        static double Width(byte[] png) => (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
        var shot = await Page.Locator("#box").ScreenshotAsync();
        Assert.That(shot[1..4], Is.EqualTo(new[] { (byte)'P', (byte)'N', (byte)'G' }));
        Assert.That(Width(shot), Is.EqualTo(120.0 * dpr));
        var full = await Page.ScreenshotAsync();
        Assert.That(Width(full), Is.EqualTo(400.0 * dpr));
        var b = await Page.Locator("#box").BoundingBoxAsync();
        Assert.That(b, Is.Not.Null, "rendered");
        Assert.That((b!.Width, b.Height), Is.EqualTo((120f, 80f)));
    }

    [Test]
    public async Task EachTestStartsWithItsOwnStorage()
    {
        await Page.GotoAsync("/page/storage.html");
        await Expect(Page.Locator("#o")).ToHaveTextAsync("empty");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Page.ReloadAsync();
        await Expect(Page.Locator("#o")).ToHaveTextAsync("had v");
    }

    [Test]
    public async Task ASecondTestSeesNoneOfTheFirstOnesStorage()
    {
        await Page.GotoAsync("/page/storage.html");
        await Expect(Page.Locator("#o")).ToHaveTextAsync("empty");
    }

    [Test]
    public async Task ASecondPageInTheSameContextSharesStorage()
    {
        await Page.GotoAsync("/page/storage.html");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        var other = await Context.NewPageAsync();
        await other.GotoAsync("/page/storage.html");
        await Expect(other.Locator("#o")).ToHaveTextAsync("had v");
    }

    // --- pointer ------------------------------------------------------------

    [Test]
    public async Task MouseClickAtCoordinatesOnACanvas()
    {
        await Page.GotoAsync("/canvas/draw.html");
        var b = await Page.Locator("#c").BoundingBoxAsync();
        Assert.That(b, Is.Not.Null, "the canvas is rendered");
        await Page.Mouse.ClickAsync(b!.X + 50, b.Y + 40);
        await Expect(Page.Locator("#o")).ToHaveAttributeAsync("data-click", new Regex("^(49|50|51),(39|40|41)$"));
    }

    [Test]
    public async Task MouseDragDrawsAStroke()
    {
        await Page.GotoAsync("/canvas/draw.html");
        var b = await Page.Locator("#c").BoundingBoxAsync();
        Assert.That(b, Is.Not.Null, "the canvas is rendered");
        await Page.Mouse.MoveAsync(b!.X + 20, b.Y + 20);
        await Page.Mouse.DownAsync();
        await Page.Mouse.MoveAsync(b.X + 200, b.Y + 150);
        await Page.Mouse.UpAsync();
        await Expect(Page.Locator("#o")).ToHaveTextAsync(new Regex("stroke \\d+"));
    }

    [Test]
    public async Task ARangeSliderByKeyboard()
    {
        await Page.GotoAsync("/canvas/slider.html");
        await Page.GetByLabel("Volume").FocusAsync();
        for (var i = 0; i < 5; i++)
        {
            await Page.Keyboard.PressAsync("ArrowRight");
        }
        await Expect(Page.Locator("#o")).ToHaveTextAsync("5");
    }
}
