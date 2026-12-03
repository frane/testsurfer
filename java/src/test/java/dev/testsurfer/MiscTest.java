package dev.testsurfer;

import static org.junit.jupiter.api.Assertions.assertArrayEquals;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import dev.testsurfer.options.Cookie;
import java.util.List;
import java.util.Map;
import java.util.regex.Pattern;
import org.junit.jupiter.api.Test;

class MiscTest {
  @Test
  void globsBecomePatterns() {
    assertEquals("^.*/?nav-b\\.html$", UrlMatcher.globToRegex("**/nav-b.html"));
    assertEquals("^http://h/[^/]*\\.(png|jpg)$", UrlMatcher.globToRegex("http://h/*.{png,jpg}"));
    assertEquals("^index\\?hello$", UrlMatcher.globToRegex("index\\?hello"));
  }

  @Test
  void urlMatchersTakeGlobsPatternsAndUrls() {
    java.util.function.Function<String, String> resolve = s -> "http://h" + s;
    assertTrue(UrlMatcher.of("**/api/*", resolve).matches("http://h/api/items"));
    assertFalse(UrlMatcher.of("**/api/*", resolve).matches("http://h/api/a/b"));
    assertTrue(UrlMatcher.of("/x", resolve).matches("http://h/x"));
    assertTrue(UrlMatcher.of(Pattern.compile("ITEMS$", Pattern.CASE_INSENSITIVE), resolve).matches("http://h/api/items"));
    assertTrue(UrlMatcher.of((java.util.function.Predicate<String>) u -> u.endsWith("s"), resolve).matches("http://h/api/items"));
  }

  @Test
  void relativeUrlsResolveAgainstTheBase() {
    assertEquals("http://h:1/a", Page.joinUrl("http://h:1", "/a"));
    assertEquals("http://h:1/app/y.html", Page.joinUrl("http://h:1/app/x.html", "y.html"));
    assertEquals("http://h:1/app/?q=1", Page.joinUrl("http://h:1/app/", "?q=1"));
    assertEquals("about:blank", Page.resolveAgainst("http://h", "about:blank"));
  }

  @Test
  void dataUrlsRoundTrip() {
    String html = "<p>a & b é</p>";
    assertEquals(html, Page.percentDecode(Page.percentEncode(html)));
  }

  @Test
  void streamLinesParseIntoEvents() {
    List<StreamEvent> ev =
        StreamEvent.parse(
            List.of(
                "req 3 GET http://h/a.png type=image nav=0",
                "h Accept: image/*",
                "res 3 200 http://h/a.png OK",
                "h Content-Type: image/png",
                "h Set-Cookie: a=1",
                "h Set-Cookie: b=2",
                "fin 3 size=10",
                "page p_1 p_2 http://h/child.html",
                "dialog p_1 7 confirm aGk= ",
                "unknown row"));
    assertEquals(5, ev.size());
    assertEquals(StreamEvent.Type.REQ, ev.get(0).type);
    assertEquals(3, ev.get(0).id);
    assertEquals("image", ev.get(0).kind);
    assertFalse(ev.get(0).nav);
    assertEquals("image/*", ev.get(0).headers.get("accept"));
    assertEquals(200, ev.get(1).status);
    assertEquals("a=1, b=2", ev.get(1).headers.get("set-cookie"));
    assertEquals(StreamEvent.Type.FIN, ev.get(2).type);
    assertEquals("p_1", ev.get(3).opener);
    assertEquals("p_2", ev.get(3).page);
    assertEquals(7, ev.get(4).id);
    assertEquals("confirm", ev.get(4).kind);
    assertEquals("hi", ev.get(4).message);
  }

  @Test
  void urlsSplitIntoWhatCookiesCheck() {
    assertArrayEquals(new String[] {"http", "127.0.0.1", "/a/b.html"}, BrowserContext.Cookies.urlParts("http://127.0.0.1:4173/a/b.html?x"));
    assertArrayEquals(new String[] {"https", "ex.com", "/"}, BrowserContext.Cookies.urlParts("https://Ex.com"));
  }

  @Test
  void aCookieGoesWithItsDomainAndPath() {
    Cookie c = new Cookie("a", "1").setDomain("h.test").setPath("/app");
    c.expires = -1.0;
    assertTrue(BrowserContext.Cookies.goesWith(c, "http://h.test/app/x"));
    assertFalse(BrowserContext.Cookies.goesWith(c, "http://h.test/apple"));
    assertFalse(BrowserContext.Cookies.goesWith(c, "http://other.test/app"));
    Map<String, Object> w = BrowserContext.Cookies.toWire(new Cookie("n", "v").setUrl("http://h.test/a/b.html"));
    assertEquals("h.test", w.get("domain"));
    assertEquals("/a/", w.get("path"));
    assertEquals(false, w.get("secure"));
  }

  @Test
  void isoTimesAndSpans() {
    assertEquals(1_706_860_800_000L, Clock.isoMillis("2024-02-02T08:00:00Z"));
    assertEquals(1_893_456_000_000L, Clock.isoMillis("2030-01-01T00:00:00Z"));
    assertEquals(1_706_860_800_000L, Clock.isoMillis("2024-02-02T09:00:00+01:00"));
    assertEquals(3_600_000L, Clock.spanMs("01:00:00"));
    assertEquals(30_000L, Clock.spanMs("30"));
  }

  @Test
  void workerSourcesAreFunctionsOrExpressions() {
    assertTrue(Worker.isFunction("() => 1"));
    assertTrue(Worker.isFunction("async (a) => a"));
    assertTrue(Worker.isFunction("x => x"));
    assertTrue(Worker.isFunction("function () {}"));
    assertFalse(Worker.isFunction("self.counter + 1"));
  }

  @Test
  void storageStateRoundTrips() {
    StorageState s = new StorageState();
    Cookie c = new Cookie("k", "v").setDomain("h").setPath("/").setHttpOnly(true).setSecure(false);
    c.expires = 123.0;
    s.cookies.add(c);
    StorageState.Origin o = new StorageState.Origin("http://h");
    o.localStorage.add(new String[] {"a", "1"});
    s.origins.add(o);
    StorageState back = StorageState.parse(s.toJson());
    assertEquals("k", back.cookies.get(0).name);
    assertEquals(123.0, back.cookies.get(0).expires);
    assertTrue(back.cookies.get(0).httpOnly);
    assertEquals("1", back.origins.get(0).localStorage.get(0)[1]);
  }

  @Test
  void pngRoundTripAndDiff() {
    int[] px = new int[8];
    java.util.Arrays.fill(px, 0xff0a141e);
    Snapshots.Image a = new Snapshots.Image(4, 2, px);
    Snapshots.Image back = Snapshots.decode(Snapshots.encode(a));
    assertEquals(4, back.width);
    assertArrayEquals(a.argb, back.argb);
    int[] other = px.clone();
    other[0] = 0xffc8141e;
    assertEquals(1L, Snapshots.diff(a, new Snapshots.Image(4, 2, other), 0.2)[0]);
    // Within the threshold: 0.2 * 255 = 51.
    other[0] = 0xff32141e;
    assertEquals(0L, Snapshots.diff(a, new Snapshots.Image(4, 2, other), 0.2)[0]);
  }

  @Test
  void baselinesAreNamedPerPlatform() {
    String p = Snapshots.snapshotPath("Home Page.png").toString();
    assertTrue(p.endsWith("Home-Page-" + Snapshots.platform() + ".png"), p);
  }
}
