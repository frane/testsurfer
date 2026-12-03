# testsurfer for .NET

**Playwright-style end-to-end tests in .NET, with no browser to download.**

Your tests drive the web view the OS already ships (Safari's engine on macOS, WebKitGTK on Linux, WebView2 on Windows) with real native input.

```sh
dotnet add package Testsurfer.NUnit
```

```csharp
using NUnit.Framework;
using Testsurfer;
using Testsurfer.NUnit;

public class SignIn : PageTest
{
    [Test]
    public async Task SignsIn()
    {
        await Page.GotoAsync("https://example.com/login");
        await Page.GetByLabel("Email").FillAsync("ada@example.com");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Dashboard" })).ToBeVisibleAsync();
    }
}
```

Locators wait and assertions retry, as in Playwright for .NET. Without NUnit, `dotnet add package Testsurfer` and start with `await BrowserType.LaunchAsync()`.

[How it works and what it covers](https://github.com/frane/testsurfer/blob/main/docs/dotnet.md) · Apache-2.0
