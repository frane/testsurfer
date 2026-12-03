package lab

// lab/tests/actions.spec.ts

import (
	"testing"

	ts "github.com/frane/testsurfer/go"
)

var expect = ts.Expect

func TestClickIsATrustedEvent(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/actions/click.html")
	ok(t, page.Locator("#b").Click())
	ok(t, page.Locator("#b").Click())
	ok(t, expect(page.Locator("#b")).ToHaveText("2"))
	ok(t, expect(page.Locator("#trust")).ToHaveText("trusted"))
}

func TestDblclick(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/actions/dblclick.html")
	ok(t, page.Locator("#d").Dblclick())
	ok(t, expect(page.Locator("#d")).ToHaveText("double"))
}

func TestRightClickOpensAContextMenuHandler(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/actions/right-click.html")
	ok(t, page.Locator("#t").Click(ts.ClickOptions{Button: ts.MouseRight}))
	ok(t, expect(page.Locator("#t")).ToHaveText("menu 2"))
}

func TestClickWithModifiers(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/actions/modifiers.html")
	ok(t, page.Locator("#a").Click(ts.ClickOptions{Modifiers: []string{"Shift", "Alt"}}))
	ok(t, expect(page.Locator("#o")).ToHaveText("shift+alt"))
}

func TestHoverRevealsACSSHoverMenu(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/actions/hover-menu.html")
	signOut := page.GetByRole("link", role("Sign out"))
	ok(t, expect(signOut).ToBeHidden())
	ok(t, page.GetByText("Account").Hover())
	ok(t, expect(signOut).ToBeVisible())
}

func TestFillFiresInputEvents(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/actions/fill.html")
	ok(t, page.Locator("#i").Fill("hello"))
	ok(t, page.Locator("#t").Fill("line one\nline two"))
	ok(t, expect(page.Locator("#out")).ToHaveText("input:hello"))
	ok(t, expect(page.Locator("#t")).ToHaveValue("line one\nline two"))
}

func TestFillAndTypeIntoContenteditable(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/actions/contenteditable.html")
	ok(t, page.GetByLabel("Editor").Fill("Rich "))
	ok(t, page.GetByLabel("Editor").PressSequentially("text"))
	ok(t, expect(page.GetByLabel("Editor")).ToHaveText("Rich text"))
}

func TestEnterSubmitsAForm(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/actions/press-enter.html")
	ok(t, page.GetByLabel("Query").Fill("lab"))
	ok(t, page.GetByLabel("Query").Press("Enter"))
	ok(t, expect(page.Locator("#o")).ToHaveText("submitted lab"))
}

func TestCheckUncheckRadioSwitch(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/actions/check.html")
	ok(t, page.GetByLabel("Agree").Check())
	ok(t, expect(page.GetByLabel("Agree")).ToBeChecked())
	ok(t, page.GetByLabel("Agree").Uncheck())
	ok(t, expect(page.GetByLabel("Agree")).Not().ToBeChecked())
	ok(t, page.GetByRole("radio", role("Large")).Check())
	ok(t, expect(page.GetByRole("radio", role("Small"))).Not().ToBeChecked())
	ok(t, page.GetByRole("switch", role("Dark mode")).SetChecked(true))
	ok(t, expect(page.GetByRole("switch")).ToBeChecked())
}

func TestSelectOptionByLabelValueSeveral(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/actions/select.html")
	must[[]string](t)(page.GetByLabel("Color").SelectOption("Blue"))
	ok(t, expect(page.GetByLabel("Color")).ToHaveValue("Blue"))
	g := "g"
	must[[]string](t)(page.GetByLabel("Color").SelectOption(ts.SelectOption{Value: &g}))
	ok(t, expect(page.GetByLabel("Color")).ToHaveValue("g"))
	must[[]string](t)(page.GetByLabel("Tags").SelectOption("a", "c"))
	ok(t, expect(page.GetByLabel("Tags")).ToHaveValues([]string{"a", "c"}))
}

func TestSetInputFilesFromDiskAndFromABuffer(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/actions/upload.html")
	file := tempFile(t, "note.txt", []byte("hello"))
	ok(t, page.GetByLabel("Files").SetInputFiles(ts.FilePath(file)))
	ok(t, expect(page.Locator("#o")).ToHaveText("note.txt:5"))
	ok(t, page.GetByLabel("Files").SetInputFiles(
		ts.InputFile{Name: "a.json", MimeType: "application/json", Buffer: []byte(`{"a":1}`)},
		ts.InputFile{Name: "b.txt", MimeType: "text/plain", Buffer: []byte("hi")},
	))
	ok(t, expect(page.Locator("#o")).ToHaveText("a.json:7,b.txt:2"))
}

func TestDragToFiresTheHTML5DragEvents(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/actions/drag.html")
	ok(t, page.GetByText("second").DragTo(page.Locator("#drop")))
	ok(t, expect(page.Locator("#drop")).ToHaveText("dropped y"))
}

func TestClickWaitsUntilAnOverlayIsGone(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/actions/covered.html")
	ok(t, page.GetByRole("button", role("Under")).Click())
	ok(t, expect(page.GetByRole("button")).ToHaveText("clicked"))
}

func TestClickScrollsInsideAScrollContainer(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/actions/scroll-container.html")
	ok(t, page.GetByRole("button", role("Far away")).Click())
	ok(t, expect(page.GetByRole("button")).ToHaveText("reached"))
}

func TestFocusAndBlur(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/actions/focus-blur.html")
	ok(t, page.GetByLabel("A").Focus())
	ok(t, expect(page.Locator("#o")).ToHaveText("a focused"))
	ok(t, expect(page.GetByLabel("A")).ToBeFocused())
	ok(t, page.GetByLabel("A").Blur())
	ok(t, expect(page.Locator("#o")).ToHaveText("a blurred"))
}

func TestClickWaitsForADisabledButtonToEnable(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/actions/disabled-waits.html")
	ok(t, page.GetByRole("button", role("Go")).Click())
	ok(t, expect(page.GetByRole("button")).ToHaveText("ran"))
}
