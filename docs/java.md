# testsurfer for Java

## How it runs

Tests drive a [vibesurfer](https://github.com/frane/vibesurfer) daemon over its line protocol, on a Unix socket (a named pipe on Windows). The library uses the `vs` binary that `TESTSURFER_VS` names, else `vs` on the PATH, else the release it pins (`Daemon.PINNED_VIBESURFER`), which it fetches into `~/.vibesurfer/bin/<version>/` on first use and checks against the release's `checksums.txt`. `vs status` starts the daemon when none runs. Locators resolve, wait and assert inside the daemon, in the same code testsurfer for Node and Rust use. That is why the three behave alike.

The API is synchronous and named as in Playwright for Java: `Browser`, `BrowserContext`, `Page`, `Locator`, `FrameLocator`, options objects with setters, and `assertThat` from `PlaywrightAssertions`. It needs Java 17 or newer and has no runtime dependencies. JUnit 5 is optional: it is only needed for the `@UseTestsurfer` extension.

## Writing tests

With the extension, each test method gets a fresh context and page; the browser is shared by the class.

```java
@UseTestsurfer(MyOptions.class)
class CheckoutTest {
  public static class MyOptions extends TestsurferOptions {
    @Override
    public Browser.LaunchOptions launchOptions() {
      return new Browser.LaunchOptions().setBaseURL("http://localhost:3000");
    }
  }

  @Test
  void paysWithACard(Page page) {
    page.navigate("/cart");
    page.getByRole(AriaRole.BUTTON, new Page.GetByRoleOptions().setName("Pay")).click();
    assertThat(page.locator("#status")).hasText("Paid");
  }
}
```

Without it, open what you need and close it when done. `Browser`, `BrowserContext` and `Page` are `AutoCloseable`.

```java
try (Browser browser = Browser.launch(new Browser.LaunchOptions().setBaseURL("http://localhost:3000"))) {
  Page page = browser.newContext().newPage();
  page.navigate("/");
  assertThat(page).hasTitle("Home");
}
```

Events follow Playwright for Java: `page.onRequest(...)`, `page.onDialog(...)`, and `waitForX(callback)` for what an action causes, such as `Page popup = page.waitForPopup(() -> button.click())`. A dialog with no handler is dismissed. Routes take a glob, a `Pattern` or a predicate: `page.route("**/api/*", route -> route.fulfill(new Route.FulfillOptions().setJson(data)))`. Patterns are sent to the page as JavaScript regular expressions with their `CASE_INSENSITIVE`, `MULTILINE` and `DOTALL` flags.

`evaluate` returns plain Java values: `Integer`, `Long` or `Double`, `String`, `Boolean`, `List` and `Map`. A date comes back as its ISO string and a `BigInt` as its digits. Arguments can be the same, plus `Date`, `Instant`, `BigInteger`, `Pattern`, a `JSHandle`, or a `Js` value such as `Js.undefined()`.

## What it covers

Contexts and their options, routes, HAR recording and replay, WebSockets and WebSocket routes, workers, file choosers, dialogs, downloads, popups, the clock, emulation, cookies and storage state, persistent contexts, API requests, aria snapshots, `$eval`, traces, videos and screencasts. `page.pdf()` fails as it does on Playwright's WebKit.

## Screenshot assertions

`assertThat(locator).hasScreenshot("name.png", options)` and `assertThat(page).hasScreenshot(...)` compare against a baseline. `Snapshots.matchSnapshot(bytes, name)` does the same for bytes. Images compare pixel by pixel (`threshold`, `maxDiffPixels`, `maxDiffPixelRatio`); anything else compares byte for byte.

Baselines live in `src/test/snapshots/<name>-<platform>.png`; set `TESTSURFER_SNAPSHOT_DIR` (or the `testsurfer.snapshotDir` system property) to keep them elsewhere. A missing baseline is written and the test fails, so you check it in. `TESTSURFER_UPDATE_SNAPSHOTS=1` rewrites every baseline. A failing comparison leaves `-actual.png` and `-diff.png` in `target/testsurfer-results`, or in `TESTSURFER_OUTPUT_DIR` if set.

## Evidence

The library runs the same [lab](../lab) as the Node and Rust packages: 123 small pages, each with a Playwright test, run on Playwright's WebKit and on testsurfer. The lab needs a daemon, so it runs in a Maven profile:

```sh
cd java && mvn -Plab test
```

`mvn verify` alone runs the unit tests.
