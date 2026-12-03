package lab

// lab/tests/page.spec.ts

import (
	"bytes"
	"encoding/binary"
	"testing"
	"time"

	ts "github.com/frane/testsurfer/go"
)

// --- keyboard -----------------------------------------------------------

// Fields only: on macOS, WebKit's Tab skips buttons and links (Safari's default).
func TestTabAndShiftTabMoveFocusBetweenFields(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/keyboard/tab-order.html")
	ok(t, page.GetByLabel("First").Focus())
	ok(t, page.Keyboard().Press("Tab"))
	ok(t, expect(page.GetByLabel("Second")).ToBeFocused())
	ok(t, page.Keyboard().Press("Shift+Tab"))
	ok(t, expect(page.GetByLabel("First")).ToBeFocused())
}

func TestShortcutsWithModifiersEscape(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/keyboard/shortcut.html")
	ok(t, page.Keyboard().Press("ControlOrMeta+k"))
	ok(t, expect(page.Locator("#o")).ToHaveText("palette"))
	ok(t, page.Keyboard().Press("Escape"))
	ok(t, expect(page.Locator("#o")).ToHaveText("closed"))
}

func TestBackspaceAndSelectAllEditing(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/keyboard/editing.html")
	field := page.GetByLabel("Text")
	ok(t, field.Fill("abcdef"))
	ok(t, field.Press("Backspace"))
	ok(t, expect(field).ToHaveValue("abcde"))
	ok(t, page.Keyboard().Press("ControlOrMeta+a"))
	ok(t, page.Keyboard().Type("new"))
	ok(t, expect(field).ToHaveValue("new"))
}

func TestArrowKeysInAListbox(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/keyboard/arrows.html")
	ok(t, page.GetByRole("listbox").Focus())
	ok(t, page.Keyboard().Press("ArrowDown"))
	ok(t, page.Keyboard().Press("ArrowDown"))
	ok(t, expect(page.GetByRole("option", role("Three"))).ToHaveAttribute("aria-selected", "true"))
}

// --- page ---------------------------------------------------------------

func TestEvaluateWithArgumentsOfManyTypes(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/page/nav-b.html")
	r := must[any](t)(page.Evaluate(
		"({ d, n, re, nested }) => ({ year: d.getUTCFullYear(), big: n + 1n, flags: re.flags, deep: nested.a[1].b, back: new Date(0) })",
		map[string]any{"d": ts.JSDate("2024-01-01T00:00:00.000Z"), "n": ts.JSBigInt("41"), "re": ts.JSRegExp("x", "gi"),
			"nested": map[string]any{"a": []any{0, map[string]any{"b": "ok"}}}},
	))
	// A BigInt comes back as its digits, a Date as its ISO string.
	equal(t, r, any(map[string]any{"year": 2024.0, "big": "42", "flags": "gi", "deep": "ok", "back": "1970-01-01T00:00:00.000Z"}))
}

func TestExposeFunctionAndAddInitScript(t *testing.T) {
	_, page := start(t)
	ok(t, page.ExposeFunction("double", func(args []any) (any, error) {
		f, _ := args[0].(float64)
		return f * 2, nil
	}))
	ok(t, page.AddInitScript("window.early = 'before page scripts';"))
	nav(t, page, "/page/nav-b.html")
	equal(t, eval[string](t, page, "window.early"), "before page scripts")
	equal(t, eval[int](t, page, "window.double(21)"), 42)
}

func TestDialogsConfirmAndPrompt(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/page/dialogs.html")
	page.OnceDialog(func(d *ts.Dialog) error { return d.Accept() })
	ok(t, page.GetByRole("button", role("Confirm")).Click())
	ok(t, expect(page.Locator("#o")).ToHaveText("yes"))
	page.OnceDialog(func(d *ts.Dialog) error { return d.Accept("Ada") })
	ok(t, page.GetByRole("button", role("Prompt")).Click())
	ok(t, expect(page.Locator("#o")).ToHaveText("Ada"))
}

func TestEvaluateHandleAndJSHandle(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/page/nav-b.html")
	h := must[*ts.JSHandle](t)(page.EvaluateHandle("() => document.querySelector('h1')"))
	equal(t, must[any](t)(h.Evaluate("(el) => el.textContent")), any("B"))
}

func TestSetContentAndContent(t *testing.T) {
	_, page := start(t)
	ok(t, page.SetContent("<main><p>Set from the test</p></main>"))
	ok(t, expect(page.GetByText("Set from the test")).ToBeVisible())
	if !bytes.Contains([]byte(must[string](t)(page.Content())), []byte("<main>")) {
		t.Fatal("no <main> in the content")
	}
}

func TestBackForwardReloadWaitForURL(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/page/nav-a.html")
	ok(t, page.GetByRole("link", role("To B")).Click())
	ok(t, page.WaitForURL("**/nav-b.html"))
	ok(t, page.GoBack())
	ok(t, ts.ExpectPage(page).ToHaveURL(ts.Re(`nav-a\.html$`)))
	ok(t, page.GoForward())
	ok(t, ts.ExpectPage(page).ToHaveURL(ts.Re(`nav-b\.html$`)))
	ok(t, page.Reload())
	ok(t, expect(page.GetByRole("heading")).ToHaveText("B"))
}

func TestWaitForFunction(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/page/timer.html")
	ok(t, page.WaitForFunction("window.ready === true", 10*time.Second))
	ok(t, expect(page.Locator("#o")).ToHaveText("ready"))
}

func TestScreenshotsElementAndPage(t *testing.T) {
	_, page := start(t)
	ok(t, page.SetViewportSize(400, 300))
	nav(t, page, "/page/visual.html")
	dpr := eval[float64](t, page, "devicePixelRatio")
	width := func(png []byte) float64 { return float64(binary.BigEndian.Uint32(png[16:20])) }
	shot := must[[]byte](t)(page.Locator("#box").Screenshot())
	equal(t, string(shot[1:4]), "PNG")
	equal(t, width(shot), 120*dpr)
	full := must[[]byte](t)(page.Screenshot())
	equal(t, width(full), 400*dpr)
	b := must[*ts.BoundingBox](t)(page.Locator("#box").BoundingBox())
	if b == nil {
		t.Fatal("not rendered")
	}
	equal(t, [2]float64{b.Width, b.Height}, [2]float64{120, 80})
}

func TestEachTestStartsWithItsOwnStorage(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/page/storage.html")
	ok(t, expect(page.Locator("#o")).ToHaveText("empty"))
	ok(t, page.GetByRole("button", role("Save")).Click())
	ok(t, page.Reload())
	ok(t, expect(page.Locator("#o")).ToHaveText("had v"))
}

func TestASecondTestSeesNoneOfTheFirstOnesStorage(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/page/storage.html")
	ok(t, expect(page.Locator("#o")).ToHaveText("empty"))
}

func TestASecondPageInTheSameContextSharesStorage(t *testing.T) {
	l, page := start(t)
	nav(t, page, "/page/storage.html")
	ok(t, page.GetByRole("button", role("Save")).Click())
	other := must[*ts.Page](t)(l.context.NewPage())
	nav(t, other, "/page/storage.html")
	ok(t, expect(other.Locator("#o")).ToHaveText("had v"))
}

// --- pointer ------------------------------------------------------------

func TestMouseClickAtCoordinatesOnACanvas(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/canvas/draw.html")
	b := must[*ts.BoundingBox](t)(page.Locator("#c").BoundingBox())
	ok(t, page.Mouse().Click(b.X+50, b.Y+40))
	ok(t, expect(page.Locator("#o")).ToHaveAttribute("data-click", ts.Re("^(49|50|51),(39|40|41)$")))
}

func TestMouseDragDrawsAStroke(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/canvas/draw.html")
	b := must[*ts.BoundingBox](t)(page.Locator("#c").BoundingBox())
	mouse := page.Mouse()
	ok(t, mouse.Move(b.X+20, b.Y+20))
	ok(t, mouse.Down())
	ok(t, mouse.Move(b.X+200, b.Y+150))
	ok(t, mouse.Up())
	ok(t, expect(page.Locator("#o")).ToHaveText(ts.Re(`stroke \d+`)))
}

func TestARangeSliderByKeyboard(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/canvas/slider.html")
	ok(t, page.GetByLabel("Volume").Focus())
	for i := 0; i < 5; i++ {
		ok(t, page.Keyboard().Press("ArrowRight"))
	}
	ok(t, expect(page.Locator("#o")).ToHaveText("5"))
}
