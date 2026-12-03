# testsurfer for .NET

## How it runs

Tests drive a [vibesurfer](https://github.com/frane/vibesurfer) daemon. The package uses the `vs` binary that `TESTSURFER_VS` names, else `vs` on the PATH, else the release it pins, which it fetches on first use into `~/.vibesurfer/bin/<version>` and checks against the release's checksums. `vs status` starts the daemon when none runs. The client talks to it over a Unix socket, or a named pipe on Windows. Locators resolve, wait and assert inside the daemon, in the same code testsurfer for Node and Rust use. That is why the three behave alike.

The package targets .NET 8 and has no dependencies beyond the base class library.

## Install

```sh
dotnet add package Testsurfer          # the library
dotnet add package Testsurfer.NUnit    # NUnit base classes (BrowserTest, ContextTest, PageTest)
```

## Write a test

`PageTest` gives each test a fresh context and page, and the fixture one browser, as `Microsoft.Playwright.NUnit` does. Override `LaunchOptions()` or `ContextOptions()` to change them.

```csharp
using System.Text.RegularExpressions;
using NUnit.Framework;
using Testsurfer;
using Testsurfer.NUnit;

public class Checkout : PageTest
{
    public override BrowserLaunchOptions LaunchOptions() => new() { BaseURL = "http://localhost:3000" };

    [Test]
    public async Task AddsToTheCart()
    {
        await Page.GotoAsync("/shop");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Add to cart" }).First.ClickAsync();
        await Expect(Page.GetByTestId("cart-count")).ToHaveTextAsync("1");
        await Expect(Page).ToHaveURLAsync(new Regex("/shop$"));
    }
}
```

Without the base classes:

```csharp
await using var browser = await BrowserType.LaunchAsync();
var page = await browser.NewPageAsync();
await page.GotoAsync("https://example.com");
await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Example Domain");
```

## Names

The API follows Playwright for .NET: the same interfaces (`IPage`, `ILocator`, `IBrowserContext`, `IResponse`, ...), the same async methods, events and option classes. Where it differs:

- `BrowserType.LaunchAsync()` starts a browser; there is no `Playwright.CreateAsync()` step.
- Arguments that take a string or a regular expression take a `TextMatch`, which converts from both, so `GetByText("Save")` and `GetByText(new Regex("^Save"))` call the same method. A `Regex` runs in the page as a JavaScript regular expression with the same source; `IgnoreCase`, `Multiline` and `Singleline` become the `i`, `m` and `s` flags.
- `page.FramesAsync()` is a call, since listing frames asks the page.
- `Assertions.ExpectPoll(read).ToEqualAsync(value)` is `expect.poll`.
- `EvaluateAsync` arguments map .NET values to JavaScript ones: `DateTime` to a Date, `BigInteger` to a BigInt, `Regex` to a RegExp, `double.NaN` to NaN, a handle to its value. `Js.Undefined`, `Js.Date`, `Js.BigInt` and `Js.RegExp` cover the rest.
- Errors are `TestsurferException`, whose `Kind` says what failed (`Timeout`, `StrictMode`, `Assertion`, ...). Timeouts are `Testsurfer.TimeoutException`.

## What it covers

Contexts, routes, HAR, WebSockets, workers, dialogs, downloads, popups, the clock, emulation, API requests, cookies and storage state, persistent contexts, aria snapshots, `$eval`, traces, videos and screencasts. Beyond Playwright: `page.LocalStorage` and `page.SessionStorage`, `locator.NormalizeAsync()` and `locator.DropAsync()`.

A dialog with no `page.Dialog` handler is dismissed, as in Playwright.

## Screenshot assertions

`Expect(locator).ToHaveScreenshotAsync("name.png")` and `Expect(page).ToHaveScreenshotAsync(...)` compare against a baseline. `Assertions.MatchSnapshot(bytes, name)` does the same for bytes. Images compare pixel by pixel (`Threshold`, `MaxDiffPixels`, `MaxDiffPixelRatio`); anything else compares byte for byte.

Baselines live in `snapshots/<name>-<platform>.png` next to the test project file; set `TESTSURFER_SNAPSHOT_DIR` to keep them elsewhere. A missing baseline is written and the test fails, so you check it in. `TESTSURFER_UPDATE_SNAPSHOTS=1` rewrites every baseline. A failing comparison leaves `-actual.png` and `-diff.png` in `testsurfer-results` in the test output directory, or in `TESTSURFER_OUTPUT_DIR` if set.

## Evidence

The package runs the same [lab](../lab) as the Node package: small pages, each with a Playwright test, run on Playwright's WebKit and on testsurfer. The .NET port of it has 123 cases and its own fixture server. To run it yourself:

```sh
cd dotnet && dotnet test tests/Testsurfer.Lab
```
