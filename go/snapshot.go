package testsurfer

// Screenshot and snapshot assertions (Playwright's toHaveScreenshot and
// toMatchSnapshot), compared as testsurfer for Node compares them: a
// pixel counts as changed when one of its channels differs by more than
// Threshold, and the test fails when more pixels changed than
// MaxDiffPixels (or the MaxDiffPixelRatio share) allows.
//
// Baselines live in testdata/snapshots of the package under test (or
// TESTSURFER_SNAPSHOT_DIR), named <name>-<platform>.png. A missing
// baseline is written and the test fails, as in Playwright;
// TESTSURFER_UPDATE_SNAPSHOTS=1 rewrites them all. A failed comparison
// leaves <name>-actual.png and <name>-diff.png in TESTSURFER_OUTPUT_DIR
// (default testsurfer-results).

import (
	"bytes"
	"fmt"
	"image"
	"image/color"
	"image/png"
	"math"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"time"
)

// ScreenshotOptions are the options of screenshot comparisons.
type ScreenshotOptions struct {
	// Threshold is the per-channel difference (0 to 1) a pixel may have and still match. Default 0.2.
	Threshold *float64
	// MaxDiffPixels is how many changed pixels are allowed. Default 0.
	MaxDiffPixels int
	// MaxDiffPixelRatio is the changed pixels allowed, as a share of all pixels (0 to 1). Default 0.
	MaxDiffPixelRatio float64
	// FullPage (page screenshots only) takes the whole scrollable page.
	FullPage bool
	// Timeout is how long ToHaveScreenshot retries. Default: the assertion timeout.
	Timeout time.Duration
}

// rgba is an RGBA image.
type rgba struct {
	width, height int
	pix           []uint8
}

func decodePNG(data []byte) (*rgba, error) {
	img, err := png.Decode(bytes.NewReader(data))
	if err != nil {
		return nil, newError(KindUsage, "snapshot: not a PNG: %v", err)
	}
	b := img.Bounds()
	out := &rgba{width: b.Dx(), height: b.Dy(), pix: make([]uint8, 0, b.Dx()*b.Dy()*4)}
	for y := b.Min.Y; y < b.Max.Y; y++ {
		for x := b.Min.X; x < b.Max.X; x++ {
			c := color.NRGBAModel.Convert(img.At(x, y)).(color.NRGBA)
			out.pix = append(out.pix, c.R, c.G, c.B, c.A)
		}
	}
	return out, nil
}

func encodePNG(img *rgba) []byte {
	n := &image.NRGBA{Pix: img.pix, Stride: img.width * 4, Rect: image.Rect(0, 0, img.width, img.height)}
	var b bytes.Buffer
	_ = png.Encode(&b, n)
	return b.Bytes()
}

// diffImages counts changed pixels between two same-size images, and
// draws the diff: red where pixels differ, the expected image faded elsewhere.
func diffImages(expected, actual *rgba, threshold float64) (int, *rgba) {
	limit := threshold * 255
	changed := 0
	out := &rgba{width: expected.width, height: expected.height, pix: make([]uint8, 0, len(expected.pix))}
	for i := 0; i+3 < len(expected.pix) && i+3 < len(actual.pix); i += 4 {
		maxd := 0
		for j := 0; j < 4; j++ {
			d := int(expected.pix[i+j]) - int(actual.pix[i+j])
			if d < 0 {
				d = -d
			}
			maxd = max(maxd, d)
		}
		if float64(maxd) > limit {
			changed++
			out.pix = append(out.pix, 255, 0, 0, 255)
		} else {
			gray := (float64(expected.pix[i]) + float64(expected.pix[i+1]) + float64(expected.pix[i+2])) / 3
			faded := uint8(255 - (255-gray)*0.3)
			out.pix = append(out.pix, faded, faded, faded, 255)
		}
	}
	return changed, out
}

func platform() string {
	if runtime.GOOS == "windows" {
		return "win32"
	}
	return runtime.GOOS
}

func safeName(name string) string {
	s := strings.Map(func(r rune) rune {
		if r < 128 && (('a' <= r && r <= 'z') || ('A' <= r && r <= 'Z') || ('0' <= r && r <= '9') || strings.ContainsRune("._-", r)) {
			return r
		}
		return '-'
	}, name)
	s = strings.Trim(s, "-")
	if s == "" {
		return "screenshot"
	}
	if r := []rune(s); len(r) > 100 {
		s = string(r[:100])
	}
	return s
}

func snapshotDir() string {
	if d := os.Getenv("TESTSURFER_SNAPSHOT_DIR"); d != "" {
		return d
	}
	return filepath.Join("testdata", "snapshots")
}

func outputDir() string {
	if d := os.Getenv("TESTSURFER_OUTPUT_DIR"); d != "" {
		return d
	}
	return "testsurfer-results"
}

// SnapshotPath is where the baseline for name lives.
func SnapshotPath(name string) string {
	ext := filepath.Ext(name)
	stem := strings.TrimSuffix(filepath.Base(name), ext)
	if ext == "" {
		ext = ".png"
	}
	return filepath.Join(snapshotDir(), safeName(stem)+"-"+platform()+ext)
}

func updateAll() bool {
	v := os.Getenv("TESTSURFER_UPDATE_SNAPSHOTS")
	return v == "1" || v == "all"
}

func writeFile(path string, data []byte) error {
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return newError(KindUsage, "snapshot: %s: %v", filepath.Dir(path), err)
	}
	if err := os.WriteFile(path, data, 0o644); err != nil {
		return newError(KindUsage, "snapshot: %s: %v", path, err)
	}
	return nil
}

// compared is what one comparison found.
type compared struct {
	match            bool
	changed, allowed int
	diff             *rgba
	sizeMismatch     bool
	ew, eh, aw, ah   int
}

func compareImages(expected *rgba, actualPNG []byte, o ScreenshotOptions) (compared, error) {
	actual, err := decodePNG(actualPNG)
	if err != nil {
		return compared{}, err
	}
	if actual.width != expected.width || actual.height != expected.height {
		return compared{sizeMismatch: true, ew: expected.width, eh: expected.height, aw: actual.width, ah: actual.height}, nil
	}
	total := float64(expected.width * expected.height)
	allowed := max(o.MaxDiffPixels, int(math.Floor(o.MaxDiffPixelRatio*total)))
	threshold := 0.2
	if o.Threshold != nil {
		threshold = *o.Threshold
	}
	changed, img := diffImages(expected, actual, threshold)
	return compared{match: changed <= allowed, changed: changed, allowed: allowed, diff: img}, nil
}

// mismatch is the failure for a comparison that did not match; it
// leaves the actual image and the diff in the output directory.
func mismatch(what, baseline, name string, actualPNG []byte, found compared) error {
	out := outputDir()
	stem := safeName(strings.TrimSuffix(filepath.Base(name), filepath.Ext(name)))
	actualFile := filepath.Join(out, stem+"-actual.png")
	_ = writeFile(actualFile, actualPNG)
	detail := ""
	if found.sizeMismatch {
		detail = fmt.Sprintf("expected an image %dpx by %dpx, received %dpx by %dpx", found.ew, found.eh, found.aw, found.ah)
	} else {
		diffFile := filepath.Join(out, stem+"-diff.png")
		_ = writeFile(diffFile, encodePNG(found.diff))
		detail = fmt.Sprintf("%d pixels differ (allowed %d); diff: %s", found.changed, found.allowed, diffFile)
	}
	return newError(KindAssertion, "%s: %s does not match %s: %s; actual: %s", what, stem, baseline, detail, actualFile)
}

// recordBaseline writes a missing baseline (or one being updated). It
// returns the error that fails the test, or nil when updating.
func recordBaseline(what, path string, data []byte) error {
	if err := writeFile(path, data); err != nil {
		return err
	}
	if updateAll() {
		return nil
	}
	return newError(KindAssertion, "%s: no baseline; wrote %s. Check it in and run again.", what, path)
}

var pngMagic = []byte{137, 80, 78, 71}

// MatchSnapshot is toMatchSnapshot for bytes: a PNG compares as an
// image, anything else byte for byte. A missing baseline is written and fails.
func MatchSnapshot(value []byte, name string, options ...ScreenshotOptions) error {
	path := SnapshotPath(name)
	if _, err := os.Stat(path); updateAll() || err != nil {
		return recordBaseline("toMatchSnapshot", path, value)
	}
	want, err := os.ReadFile(path)
	if err != nil {
		return newError(KindUsage, "toMatchSnapshot: %s: %v", path, err)
	}
	if bytes.HasPrefix(value, pngMagic) && bytes.HasPrefix(want, pngMagic) {
		expected, err := decodePNG(want)
		if err != nil {
			return err
		}
		found, err := compareImages(expected, value, firstOr(options))
		if err != nil {
			return err
		}
		if found.match {
			return nil
		}
		return mismatch("toMatchSnapshot", path, name, value, found)
	}
	if bytes.Equal(value, want) {
		return nil
	}
	return newError(KindAssertion, "toMatchSnapshot: %s differs from the received value.", path)
}

// assertScreenshot captures until the shot matches the baseline or the
// budget runs out. A missing baseline is taken once two captures in a
// row are identical (animations settled), written, and fails the test.
func assertScreenshot(target, name string, o ScreenshotOptions, budget time.Duration, capture func() ([]byte, error)) error {
	const settle = 100 * time.Millisecond
	path := SnapshotPath(name)
	deadline := time.Now().Add(budget)
	if _, err := os.Stat(path); updateAll() || err != nil {
		prev, err := capture()
		if err != nil {
			return err
		}
		for time.Now().Before(deadline) {
			time.Sleep(settle)
			next, err := capture()
			if err != nil {
				return err
			}
			if bytes.Equal(next, prev) {
				break
			}
			prev = next
		}
		return recordBaseline(target+" toHaveScreenshot", path, prev)
	}
	want, err := os.ReadFile(path)
	if err != nil {
		return newError(KindUsage, "toHaveScreenshot: %s: %v", path, err)
	}
	expected, err := decodePNG(want)
	if err != nil {
		return err
	}
	for {
		shot, err := capture()
		if err != nil {
			return err
		}
		found, err := compareImages(expected, shot, o)
		if err != nil {
			return err
		}
		if found.match {
			return nil
		}
		if !time.Now().Before(deadline) {
			return mismatch(target+" toHaveScreenshot", path, name, shot, found)
		}
		time.Sleep(settle)
	}
}

// ToHaveScreenshot asserts the element looks like its baseline name (see snapshot.go).
func (a *LocatorAssertions) ToHaveScreenshot(name string, options ...ScreenshotOptions) error {
	if a.negated {
		return newError(KindUsage, "toHaveScreenshot cannot be negated")
	}
	o := firstOr(options)
	budget := a.budget()
	if o.Timeout > 0 {
		budget = o.Timeout
	}
	return assertScreenshot(a.locator.String(), name, o, budget, a.locator.Screenshot)
}

// ToHaveScreenshot asserts the page looks like its baseline name (see snapshot.go).
func (a *PageAssertions) ToHaveScreenshot(name string, options ...ScreenshotOptions) error {
	if a.negated {
		return newError(KindUsage, "toHaveScreenshot cannot be negated")
	}
	o := firstOr(options)
	budget := a.budget()
	if o.Timeout > 0 {
		budget = o.Timeout
	}
	return assertScreenshot("page", name, o, budget, func() ([]byte, error) {
		return a.page.Screenshot(PageScreenshotOptions{FullPage: o.FullPage})
	})
}
