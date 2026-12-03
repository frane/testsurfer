package lab

// lab/tests/clock.spec.ts

import (
	"strings"
	"testing"
	"time"

	ts "github.com/frane/testsurfer/go"
)

func iso(t *testing.T, page *ts.Page) string {
	t.Helper()
	return eval[string](t, page, "new Date().toISOString()")
}

func TestInstallFastForwardAndRunForDriveTimersAndDate(t *testing.T) {
	_, page := start(t)
	ok(t, page.Clock().Install("2024-02-02T08:00:00Z"))
	nav(t, page, "/page/timer5.html")
	if s := iso(t, page); !strings.HasPrefix(s, "2024-02-02T08:00:0") {
		t.Fatal(s)
	}
	ok(t, expect(page.Locator("#o")).ToHaveText("wait"))
	ok(t, page.Clock().RunFor(5100*time.Millisecond))
	ok(t, expect(page.Locator("#o")).ToHaveText("ready"))
	ok(t, page.Clock().FastForwardSpan("01:00:00"))
	if s := iso(t, page); !strings.HasPrefix(s, "2024-02-02T09:00:") {
		t.Fatal(s)
	}
}

func TestPauseAtHoldsTimeResumeLetsItRun(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/page/timer.html")
	ok(t, page.Clock().PauseAt("2030-01-01T00:00:00Z"))
	a := eval[float64](t, page, "Date.now()")
	page.WaitForTimeout(200 * time.Millisecond)
	if b := eval[float64](t, page, "Date.now()"); b != a {
		t.Fatalf("paused clock moved: %v then %v", a, b)
	}
	ok(t, page.Clock().Resume())
	page.WaitForTimeout(200 * time.Millisecond)
	if b := eval[float64](t, page, "Date.now()"); b <= a {
		t.Fatalf("resumed clock did not move: %v then %v", a, b)
	}
}

func TestSetFixedTimeAndSetSystemTime(t *testing.T) {
	_, page := start(t)
	ok(t, page.Clock().SetFixedTime("2020-05-05T00:00:00Z"))
	nav(t, page, "/page/timer.html")
	if s := iso(t, page); s != "2020-05-05T00:00:00.000Z" {
		t.Fatal(s)
	}
	ok(t, expect(page.Locator("#o")).ToHaveText("ready"))
}
