package testsurfer

// Unit tests that need no daemon: the wire format, checksums, values,
// selectors, URL matching, cookies, clock times, assertion messages and
// image diffs. They mirror the Rust crate's unit tests.

import (
	"bufio"
	"errors"
	"io"
	"math"
	"net"
	"os"
	"reflect"
	"runtime"
	"strings"
	"testing"
	"time"
)

var errorsIs = errors.Is

// shortTempDir is a temporary directory with a path short enough for a
// unix socket (macOS's TMPDIR is too long).
func shortTempDir() (string, error) { return os.MkdirTemp("/tmp", "tsw") }

var removeAll = os.RemoveAll

func eq[T any](t *testing.T, got, want T) {
	t.Helper()
	if !reflect.DeepEqual(got, want) {
		t.Fatalf("got  %#v\nwant %#v", got, want)
	}
}

// --- wire ------------------------------------------------------------------

func TestRequestsEncodeAsOneLineWithSortedFlags(t *testing.T) {
	r := newRequest("vs_open", "about:blank").flagValue("session", "s_1").flag("full-page").flagValue("dpr", "2")
	eq(t, r.encode(), "vs_open about:blank --dpr=2 --full-page --session=s_1\n")
}

func TestArgumentsWithSpacesQuotesAndNewlinesSurviveTheLine(t *testing.T) {
	r := newRequest("vs_engine", "p_1", "a \"b\"\nc\\d\te", "").flagValue("frame", "x y")
	eq(t, r.encode(), `vs_engine p_1 "a \"b\"\nc\\d\te" "" --frame="x y"`+"\n")
	eq(t, escapeWire("plain"), "plain")
	eq(t, escapeWire("a\rb"), `a\rb`)
}

func TestErrorArgumentsSplitLikeTheReferenceTokenizer(t *testing.T) {
	eq(t, tokenize(` NOT_FOUND page=p_3 "two words" x`), []string{"NOT_FOUND", "page=p_3", "two words", "x"})
	eq(t, tokenize(""), []string(nil))
}

// fakeDaemon answers each request line with the given response text.
func fakeDaemon(t *testing.T, answers ...string) string {
	t.Helper()
	if runtime.GOOS == "windows" {
		t.Skip("unix sockets")
	}
	dir, err := shortTempDir()
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = removeAll(dir) })
	addr := dir + "/d.sock"
	l, err := net.Listen("unix", addr)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { l.Close() })
	go func() {
		c, err := l.Accept()
		if err != nil {
			return
		}
		defer c.Close()
		r := bufio.NewReader(c)
		for _, a := range answers {
			if _, err := r.ReadString('\n'); err != nil {
				return
			}
			_, _ = io.WriteString(c, a)
		}
	}()
	return addr
}

func TestResponsesFrameWarningsEnvelopesAndBodies(t *testing.T) {
	addr := fakeDaemon(t,
		"? SLOW took a while\n@tok1\nresult={\"k\":\"ok\"}\n+3@1 btn \"Go\"\n\n",
		"! NOT_FOUND page=p_9 \"no such page\"\n\n",
		"@tok2\n\n",
	)
	w := newWire(addr)
	defer w.close()
	r, err := w.call(newRequest("vs_status"))
	if err != nil {
		t.Fatal(err)
	}
	eq(t, r.token, "tok1")
	eq(t, r.warnings, []string{"SLOW took a while"})
	line, ok := r.resultLine()
	eq(t, ok, true)
	eq(t, line, `{"k":"ok"}`)
	eq(t, r.afterResult(), []string{`+3@1 btn "Go"`})

	_, err = w.call(newRequest("vs_close", "p_9"))
	if !IsKind(err, KindDaemon) {
		t.Fatalf("want a daemon error, got %v", err)
	}
	e := err.(*Error)
	eq(t, e.DaemonCode(), "NOT_FOUND")
	eq(t, e.Message, "vibesurfer error: NOT_FOUND page=p_9 no such page")

	// An error envelope leaves the connection usable.
	r, err = w.call(newRequest("vs_status"))
	if err != nil {
		t.Fatal(err)
	}
	eq(t, r.token, "tok2")
}

func TestErrorsMatchByKind(t *testing.T) {
	err := error(newError(KindTimeout, "locator.click: Timeout 10ms exceeded."))
	eq(t, IsKind(err, KindTimeout), true)
	eq(t, errorsIs(err, ErrTimeout), true)
	eq(t, (&Error{Kind: KindPage, Message: "x"}).DaemonCode(), "")
}

// --- daemon ----------------------------------------------------------------

func TestChecksumsAreReadByAssetName(t *testing.T) {
	sums := strings.Repeat("a", 64) + "  vs-v1-x.tar.gz\n" + strings.Repeat("B", 64) + "  vs-v1-y.zip\n"
	eq(t, checksumFor(sums, "vs-v1-y.zip"), strings.Repeat("b", 64))
	eq(t, checksumFor(sums, "vs-v1-z.zip"), "")
	eq(t, checksumFor("short  vs-v1-x.tar.gz\n", "vs-v1-x.tar.gz"), "")
	eq(t, checksumFor(strings.Repeat("c", 64)+" *vs-v1-x.tar.gz\r\n", "vs-v1-x.tar.gz"), "")
}

func TestTheDaemonLineNamesVersionAndFlags(t *testing.T) {
	v, flags := daemonLine([]string{"session\tx", "daemon\tversion=0.3.0\tproto=1\tflags=actDeltas,locate"})
	eq(t, v, "0.3.0")
	eq(t, flags, []string{"actDeltas", "locate"})
}

// --- values ----------------------------------------------------------------

func TestObjectsRoundTripThroughTheTaggedForm(t *testing.T) {
	v, _ := normalize(map[string]any{"a": []any{1, "x", map[string]any{"b": nil}}})
	tagged := encodeArg(v).(map[string]any)
	eq(t, tagged["$t"], any("o"))
	back, _ := parseJSON(jsonText(tagged))
	eq(t, decodeValue(back), any(map[string]any{"a": []any{1.0, "x", map[string]any{"b": nil}}}))
}

func TestWhatJSONCannotHoldComesBackClose(t *testing.T) {
	dec := func(s string) any { v, _ := parseJSON(s); return decodeValue(v) }
	eq(t, dec(`{"$t":"u"}`), nil)
	eq(t, dec(`{"$t":"n","v":"NaN"}`), nil)
	eq(t, math.Signbit(dec(`{"$t":"n","v":"-0"}`).(float64)), true)
	eq(t, dec(`{"$t":"d","v":"2026-01-02T03:04:05.000Z"}`), any("2026-01-02T03:04:05.000Z"))
	eq(t, dec(`{"$t":"r","v":["a+","gi"]}`), any("/a+/gi"))
	eq(t, dec(`{"$t":"node","v":"DIV"}`), any(map[string]any{}))
	eq(t, dec(`{"$t":"map","v":[["k",1]]}`), any(map[string]any{"k": 1.0}))
	eq(t, dec(`{"$t":"map","v":[[1,2]]}`), any([]any{[]any{1.0, 2.0}}))
	eq(t, dec(`{"$t":"set","v":[1,2]}`), any([]any{1.0, 2.0}))
}

func TestHandlesAndRawValuesPassAsTagged(t *testing.T) {
	h := &JSHandle{id: 7}
	v, _ := normalize(h.AsArg())
	eq(t, jsonText(encodeArg(v)), `{"$t":"h","v":7}`)
	v, _ = normalize(JSBigInt("41"))
	eq(t, jsonText(encodeArg(v)), `{"$t":"b","v":"41"}`)
	v, _ = normalize(JSNumber(math.Inf(-1)))
	eq(t, jsonText(encodeArg(v)), `{"$t":"n","v":"-Infinity"}`)
}

func TestDatesPrintAsJavaScriptDoes(t *testing.T) {
	eq(t, isoFromMillis(0), "1970-01-01T00:00:00.000Z")
	eq(t, isoFromMillis(1_704_067_200_000), "2024-01-01T00:00:00.000Z")
	eq(t, isoFromMillis(-1), "1969-12-31T23:59:59.999Z")
}

func TestAsConvertsThroughJSON(t *testing.T) {
	n, err := As[int](2.0, nil)
	eq(t, n, 2)
	eq(t, err, nil)
	_, err = As[int]("x", nil)
	eq(t, IsKind(err, KindUsage), true)
}

// --- queries and selectors -------------------------------------------------

func TestChainsReadAsPlaywrightPrintsThem(t *testing.T) {
	zero := 0
	c := chain{
		stepOf(roleQuery("button", ByRole{Name: "Go"})),
		{query: &query{kind: qCSS, sel: "span"}, index: &zero},
	}
	eq(t, c.describe(), "getByRole('button', { name: 'Go' }).locator('span').first()")
	eq(t, chain{stepOf(textQuery(qText, "", "", ReFlags("a'b", "i"), false))}.describe(), "getByText(/a'b/i)")
	eq(t, quote("it's"), `'it\'s'`)
}

func TestTheWireFormIsWhatTheEngineReads(t *testing.T) {
	c := chain{stepOf(&query{kind: qCSS, sel: "#b"})}
	eq(t, jsonText(c.wire()), `[{"f":[],"i":null,"q":{"k":"css","light":false,"sel":"#b"}}]`)
	name := Text("OK")
	o := roleOpts{name: &name, nameFull: true}
	eq(t, jsonText(o.wire()), `{"name":{"full":true,"s":"OK"}}`)
	_, err := chain{stepOf(invalidQuery("x", "nope"))}.wireChecked()
	eq(t, err.Error(), "Error: nope")
}

func TestAnIndexAfterAnIndexNeedsASelfStep(t *testing.T) {
	one := 1
	c := chain{{query: &query{kind: qCSS, sel: "li"}, index: &one}}
	again := c.withLast(func(s *step) { z := 0; s.index = &z })
	eq(t, len(again), 2)
	eq(t, again.describe(), "locator('li').nth(1).first()")
	// The original chain is untouched.
	eq(t, *c[0].index, 1)
}

func describe(s string) string { return selectorSteps(s).describe() }

func TestEnginesAndChains(t *testing.T) {
	eq(t, describe("#a >> .b"), "locator('#a').locator('.b')")
	eq(t, describe("text=Sign in"), "getByText('Sign in')")
	eq(t, describe(`text="Sign in"`), "getByText('Sign in', { exact: true })")
	eq(t, describe("'Sign in'i"), "getByText('Sign in')")
	eq(t, describe("text=/sign in/i"), "getByText(/sign in/i)")
	eq(t, describe("//div[@id='x']"), `locator('xpath=//div[@id=\'x\']')`)
	eq(t, describe("data-testid=save"), "locator('data-testid=save')")
	eq(t, describe("li >> nth=1"), "locator('li').nth(1)")
	eq(t, describe("button >> visible=true"), "locator('button').filter({ visible: true })")
}

func TestSeparatorsInsideQuotesAndBracketsDoNotSplit(t *testing.T) {
	eq(t, splitTop(`a[title="x >> y"] >> b`, ">>"), []string{`a[title="x >> y"] `, " b"})
	eq(t, splitTop("text=/let's/ >> span", ">>"), []string{"text=/let's/ ", " span"})
}

func invalidMessage(t *testing.T, s string) string {
	t.Helper()
	c := selectorSteps(s)
	if c[0].query.kind != qInvalid {
		t.Fatalf("%s parsed", s)
	}
	return c[0].query.message
}

func TestRoleSelectorsTakePlaywrightAttributes(t *testing.T) {
	eq(t, describe(`role=button[name="OK"i]`), "getByRole('button', { name: 'OK' })")
	eq(t, describe(`role=button[name="OK"s]`), "getByRole('button', { name: 'OK', exact: true })")
	eq(t, describe("role=checkbox[checked=mixed]"), "getByRole('checkbox', { checked: 'mixed' })")
	eq(t, describe("role=heading[level=2]"), "getByRole('heading', { level: 2 })")
	eq(t, describe("role=button[name=/o+k/]"), "getByRole('button', { name: /o+k/ })")
	eq(t, strings.Contains(invalidMessage(t, "role=button[checked]"), "only supported for roles"), true)
	eq(t, strings.Contains(invalidMessage(t, "role=button[foo=1]"), `Unknown attribute "foo"`), true)
	// *= is the one other operator name takes; ^= is refused, as in Node.
	eq(t, describe(`role=button[name*="O"]`), "getByRole('button', { name: 'O' })")
	eq(t, strings.Contains(invalidMessage(t, `role=button[name^="O"]`), "cannot use ^="), true)
}

func TestACaptureKeepsTheMarkedPart(t *testing.T) {
	c := selectorSteps("*css=article >> text=Read")
	eq(t, len(c), 1)
	eq(t, c[0].capture, true)
	eq(t, c[0].filters[0].has != nil, true)
}

func TestARegexpMatcherReadsGoPatterns(t *testing.T) {
	m, err := toTextMatch(Re("x"))
	eq(t, err, nil)
	eq(t, m.literal(), "/x/")
	_, err = toTextMatch(42)
	eq(t, err != nil, true)
}

// --- URLs ------------------------------------------------------------------

func TestRelativeURLsResolveAgainstTheBase(t *testing.T) {
	eq(t, joinURL("http://h:1", "/a"), "http://h:1/a")
	eq(t, joinURL("http://h:1/app/x.html", "y.html"), "http://h:1/app/y.html")
	eq(t, joinURL("http://h:1/app/", "?q=1"), "http://h:1/app/?q=1")
	eq(t, resolveAgainst("", "/a"), "/a")
	eq(t, resolveAgainst("http://h", "data:text/html,x"), "data:text/html,x")
}

func TestDataURLsRoundTrip(t *testing.T) {
	html := "<p>a & b</p>"
	eq(t, percentDecode(percentEncode(html)), html)
}

func TestGlobsBecomePatterns(t *testing.T) {
	eq(t, globToRegex("**/nav-b.html"), `^.*/?nav-b\.html$`)
	eq(t, globToRegex("http://h/*.{png,jpg}"), `^http://h/[^/]*\.(png|jpg)$`)
	eq(t, globToRegex(`index\?hello`), `^index\?hello$`)
}

func TestURLMatchersTakeGlobsPatternsAndURLs(t *testing.T) {
	resolve := func(s string) string { return "http://h" + s }
	m := func(v any) *urlMatcher {
		u, err := newURLMatcher(v, resolve)
		if err != nil {
			t.Fatal(err)
		}
		return u
	}
	eq(t, m("**/api/*").matches("http://h/api/items"), true)
	eq(t, m("**/api/*").matches("http://h/api/a/b"), false)
	eq(t, m("/x").matches("http://h/x"), true)
	eq(t, m(ReFlags("ITEMS$", "i")).matches("http://h/api/items"), true)
}

func TestStreamLinesParseIntoEvents(t *testing.T) {
	ev := parseStream([]string{
		"req 3 GET http://h/a.png type=image nav=0",
		"h Accept: image/*",
		"res 3 200 http://h/a.png OK",
		"h Content-Type: image/png",
		"h Set-Cookie: a=1",
		"h Set-Cookie: b=2",
		"fin 3 size=10",
		"page p_1 p_2 http://h/child.html",
		"dialog p_1 7 confirm aGk= ",
	})
	eq(t, ev[0].kind, evReq)
	eq(t, ev[0].id, uint64(3))
	eq(t, ev[0].reqType, "image")
	eq(t, ev[0].nav, false)
	eq(t, ev[0].headers["accept"], "image/*")
	eq(t, ev[1].status, 200)
	eq(t, ev[1].headers["set-cookie"], "a=1, b=2")
	eq(t, ev[2].kind, evFin)
	eq(t, [2]string{ev[3].opener, ev[3].page}, [2]string{"p_1", "p_2"})
	eq(t, [3]string{ev[4].dialog, ev[4].message, ev[4].def}, [3]string{"confirm", "hi", ""})
}

func TestResponseBlocksParse(t *testing.T) {
	p := parseResponseBlock([]string{"res 9 404 http://h/x Not Found", "h X-A: 1", "body aGk="})
	eq(t, [3]any{p.id, p.status, p.statusText}, [3]any{uint64(9), 404, "Not Found"})
	eq(t, p.headers, Headers{"x-a": "1"})
	eq(t, headerLines(Headers{"b": "2", "a": "1"}), "a: 1\nb: 2")
}

// --- cookies and clock -----------------------------------------------------

func TestURLsSplitIntoWhatCookiesCheck(t *testing.T) {
	s, h, p, ok := urlParts("http://127.0.0.1:4173/a/b.html?x")
	eq(t, [4]any{s, h, p, ok}, [4]any{"http", "127.0.0.1", "/a/b.html", true})
	s, h, p, ok = urlParts("https://Ex.com")
	eq(t, [4]any{s, h, p, ok}, [4]any{"https", "ex.com", "/", true})
}

func TestACookieGoesWithItsDomainAndPath(t *testing.T) {
	c := Cookie{Name: "a", Value: "1", Domain: "h.test", Path: "/app", Expires: -1, SameSite: "Lax"}
	eq(t, goesWith(c, "http://h.test/app/x"), true)
	eq(t, goesWith(c, "http://h.test/apple"), false)
	eq(t, goesWith(c, "http://other.test/app"), false)
	w, err := toWire(CookieFor("n", "v", "http://h.test/a/b.html"))
	eq(t, err, nil)
	eq(t, [2]string{w.Domain, w.Path}, [2]string{"h.test", "/a/"})
}

func TestISOTimesAndSpans(t *testing.T) {
	ms := func(v any) int64 { n, err := clockMillis(v); eq(t, err, nil); return n }
	eq(t, ms("2024-02-02T08:00:00Z"), int64(1_706_860_800_000))
	eq(t, ms("2030-01-01T00:00:00Z"), int64(1_893_456_000_000))
	eq(t, ms("2024-02-02T09:00:00+01:00"), int64(1_706_860_800_000))
	eq(t, ms(time.UnixMilli(5)), int64(5))
	n, _ := spanMillis("01:00:00")
	eq(t, n, int64(3_600_000))
	n, _ = spanMillis("30")
	eq(t, n, int64(30_000))
}

// --- assertions ------------------------------------------------------------

func TestATextFailureReadsAsPlaywrightPrintsIt(t *testing.T) {
	s := newSpec("toHaveText", "expected", `"Saved"`)
	last := &sample{found: true, received: strp(`"Saving"`)}
	eq(t, render("locator", "locator('#s')", s, false, 5000*time.Millisecond, last, "", ""),
		"expect(locator).toHaveText(expected) failed\n\nLocator:  locator('#s')\nExpected: \"Saved\"\nReceived: \"Saving\"\nTimeout:  5000ms\n\nCall log:\n  - Expect \"toHaveText\" with timeout 5000ms\n  - waiting for locator('#s')\n    - unexpected value \"Saving\"\n")
}

func TestAMissingElementSaysNotFound(t *testing.T) {
	msg := render("locator", "locator('#x')", newSpec("toBeVisible", "", "visible"), false, 100*time.Millisecond, &sample{}, "", "")
	eq(t, strings.Contains(msg, "Expected: visible\nTimeout: 100ms\nError: element(s) not found"), true)
}

func TestListDiffsMarkWhatDidNotMatch(t *testing.T) {
	d := arrayDiff([]TextMatch{Text("a"), Text("b")}, []string{"a", "c"}, []bool{true, false})
	eq(t, d, "- Expected  - 1\n+ Received  + 1\n\n  Array [\n    \"a\",\n-   \"b\",\n+   \"c\",\n  ]")
}

func TestErrorsPrintAsOneErrorLine(t *testing.T) {
	line, fatal := errorLine(&Error{Kind: KindPage, Message: "locator.x: Error: bad selector"})
	eq(t, [2]any{line, fatal}, [2]any{"Error: bad selector", false})
	line, fatal = errorLine(&Error{Kind: KindPage, Message: "Error: bad selector"})
	eq(t, [2]any{line, fatal}, [2]any{"Error: bad selector", true})
	line, fatal = errorLine(&Error{Kind: KindContextDestroyed, Message: "Execution context was destroyed"})
	eq(t, [2]any{line, fatal}, [2]any{"Error: Execution context was destroyed", false})
}

// --- images ----------------------------------------------------------------

func solid(w, h int, px [4]uint8) *rgba {
	img := &rgba{width: w, height: h}
	for i := 0; i < w*h; i++ {
		img.pix = append(img.pix, px[:]...)
	}
	return img
}

func TestPNGRoundTripAndDiff(t *testing.T) {
	a := solid(4, 2, [4]uint8{10, 20, 30, 255})
	back, err := decodePNG(encodePNG(a))
	eq(t, err, nil)
	eq(t, [2]int{back.width, back.height}, [2]int{4, 2})
	eq(t, back.pix, a.pix)
	b := solid(4, 2, [4]uint8{10, 20, 30, 255})
	b.pix[0] = 200
	n, _ := diffImages(a, b, 0.2)
	eq(t, n, 1)
	// Within the threshold: 0.2 * 255 = 51.
	b.pix[0] = 50
	n, _ = diffImages(a, b, 0.2)
	eq(t, n, 0)
}

func TestBaselinesAreNamedPerPlatform(t *testing.T) {
	eq(t, strings.HasSuffix(SnapshotPath("Home Page.png"), "Home-Page-"+platform()+".png"), true)
}
