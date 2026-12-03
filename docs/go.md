# testsurfer for Go

## How it runs

Tests drive a [vibesurfer](https://github.com/frane/vibesurfer) daemon. The package uses the `vs` binary that `TESTSURFER_VS` names, else `vs` on the PATH, else the release it pins (`PinnedVibesurfer`), which it fetches on first use into `~/.vibesurfer/bin/<version>` and checks against the release's checksums. Locators resolve, wait and assert inside the daemon, in the same code testsurfer for Node and Rust use. That is why the three behave alike.

The module has no dependencies outside the standard library.

## The shape of the API

Names follow Playwright: `Launch`, `Browser.NewContext`, `Page.Goto`, `Page.GetByRole`, `Locator.Click`, `Expect(locator).ToHaveText`. Every call blocks and returns an `error`, always an `*testsurfer.Error`; `IsKind(err, testsurfer.KindTimeout)` or `errors.Is(err, testsurfer.ErrTimeout)` tells failures apart. Failure messages read as Playwright prints them.

Optional settings come as a trailing options struct: `Click(ts.ClickOptions{Button: ts.MouseRight})`, `GetByText("Hello", ts.TextOptions{Exact: true})`, `WaitFor(ts.WaitForOptions{State: "detached"})`. A zero field takes the default. Optional booleans and numbers that Playwright tells apart from false or 0 are pointers: `ts.ByRole{Name: "Save", Exact: ts.Bool(true), Level: ts.Int(2)}`.

A text argument takes a string, `ts.Re("^Sign (in|up)$")` or `ts.ReFlags("sign in", "i")`, or a `*regexp.Regexp`. Patterns run in the page, so they use JavaScript's syntax and flags.

`Evaluate` returns plain JSON values. `ts.As[T]` converts one: `title, err := ts.As[string](page.Evaluate("document.title"))`. Values JSON cannot hold go in as `ts.JSDate`, `ts.JSBigInt`, `ts.JSRegExp`, `ts.JSNumber` and `ts.JSUndefined`, and a `JSHandle` goes in as `handle.AsArg()`.

Waiting for an event is two steps, so the wait is in place before the action that causes it:

```go
popup := page.WaitForPopup()
page.GetByRole("button", ts.ByRole{Name: "Open"}).Click()
child, err := popup.Wait()
```

`ts.ExpectPoll(page.Title).ToEqual("Done")` polls any read until it equals a value.

## What it covers

Contexts and their options, routes, HAR record and replay, WebSockets and socket routes, workers, dialogs, downloads, file choosers, popups, the clock, emulation, cookies and storage state, persistent contexts, API requests, aria snapshots, `$eval`, traces, videos and screencasts. The public API matches the Rust crate's call for call.

## Screenshot assertions

`ts.Expect(locator).ToHaveScreenshot("name.png", opts)` and `ts.ExpectPage(page).ToHaveScreenshot(...)` compare against a baseline. `ts.MatchSnapshot(data, name, opts)` does the same for bytes. Images compare pixel by pixel (`Threshold`, `MaxDiffPixels`, `MaxDiffPixelRatio`); anything else compares byte for byte.

Baselines live in `testdata/snapshots/<name>-<platform>.png` of the package under test; set `TESTSURFER_SNAPSHOT_DIR` to keep them elsewhere. A missing baseline is written and the test fails, so you check it in. `TESTSURFER_UPDATE_SNAPSHOTS=1` rewrites every baseline. A failing comparison leaves `-actual.png` and `-diff.png` in `testsurfer-results`, or in `TESTSURFER_OUTPUT_DIR` if set.

## Evidence

The module runs the same [lab](../lab) as the Node package and the Rust crate: 123 small pages, each with a Playwright test, run on Playwright's WebKit and on testsurfer. The Go port runs them in parallel, as cargo runs the Rust ones. To run it yourself:

```sh
cd go && go test ./lab
```

`go test .` runs the unit tests, which need no daemon.
