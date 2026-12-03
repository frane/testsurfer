package dev.testsurfer;

import dev.testsurfer.options.AriaRole;
import dev.testsurfer.options.BoundingBox;
import dev.testsurfer.options.ColorScheme;
import dev.testsurfer.options.Contrast;
import dev.testsurfer.options.ForcedColors;
import dev.testsurfer.options.InputMode;
import dev.testsurfer.options.Media;
import dev.testsurfer.options.MouseButton;
import dev.testsurfer.options.ReducedMotion;
import dev.testsurfer.options.ViewportSize;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Base64;
import java.util.IdentityHashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.TreeMap;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.function.Consumer;
import java.util.function.Predicate;
import java.util.regex.Pattern;

/** One page: a web view in a context. */
public final class Page implements AutoCloseable {
  /** How long {@code navigate} waits for the stream reader to hand over the document's response. */
  private static final long NAV_RESPONSE_GRACE_MS = 1000;
  /** How long {@code goBack} / {@code goForward} wait for the URL to change before taking the move for a no-op. */
  private static final long HISTORY_SETTLE_MS = 2000;

  private static final long URL_POLL_MS = 50;

  final Wire wire;
  final String sessionId;
  final BrowserContext context;
  volatile double actionTimeout;
  volatile double expectTimeout;
  volatile double navigationTimeout;
  final InputMode inputMode;
  final String baseUrl;
  volatile String testIdAttribute;
  private volatile ViewportSize viewport;
  private final double dpr;
  private final Object openLock = new Object();
  /** The web view, once opened ({@code navigate}, or first use). */
  private volatile String pageId;
  /** The last state token the daemon handed out for this page. */
  volatile String token = "";
  /** location.href as of the last call into the page. */
  private volatile String lastHref;
  private final AtomicBoolean closed = new AtomicBoolean();
  /** The mouse's position, and where its button went down (null when up). */
  final double[] pointer = {0, 0};

  double[] pressedAt;
  /** Listeners, waiters, logs, routes and bindings (see {@link Hub}). */
  final EventState events = new EventState();
  /** The page that opened this one (a popup). */
  volatile Page opener;
  /** Document-start scripts of this page (the context's come first). */
  private final List<String> initScripts = new ArrayList<>();
  /** Sockets, socket routes and workers (see {@link Hooks}). */
  final Hooks.State hooks = new Hooks.State();
  /** Its video, when the context records them. */
  final Recording.Recorder recorder = new Recording.Recorder();

  private final Map<Object, Long> listenerIds = new IdentityHashMap<>();

  Page(BrowserContext context) {
    this(context, null, "about:blank");
  }

  private Page(BrowserContext context, String pageId, String url) {
    Browser.LaunchOptions o = context.browser.options;
    this.wire = context.browser.wire;
    this.sessionId = context.sessionId;
    this.context = context;
    this.actionTimeout = o.timeout;
    this.expectTimeout = o.expectTimeout;
    this.navigationTimeout = o.navigationTimeout;
    this.inputMode = o.inputMode;
    this.baseUrl = context.baseUrl;
    this.testIdAttribute = o.testIdAttribute == null ? "data-testid" : o.testIdAttribute;
    this.viewport = context.viewport;
    this.dpr = o.deviceScaleFactor;
    this.pageId = pageId;
    this.lastHref = url;
  }

  /** A page the daemon opened on its own (a popup), already at {@code url}. */
  static Page adopt(BrowserContext context, String pageId, String url) {
    Page p = new Page(context, pageId, url);
    p.register(pageId);
    return p;
  }

  // --- internals ----------------------------------------------------------

  void noteLocation(String href) {
    lastHref = href;
  }

  String pageIdOrNull() {
    return pageId;
  }

  /** The page id, opening a blank web view if the page has none yet. */
  String ensureOpen() {
    synchronized (openLock) {
      if (pageId != null) {
        return pageId;
      }
      if (closed.get()) {
        throw TestsurferException.usage("Target page, context or browser has been closed");
      }
      pageId = openView("about:blank");
      return pageId;
    }
  }

  /** The context's init scripts, then this page's. */
  private List<String> allInitScripts() {
    List<String> out;
    synchronized (context.initScripts) {
      out = new ArrayList<>(context.initScripts);
    }
    synchronized (initScripts) {
      out.addAll(initScripts);
    }
    return out;
  }

  /**
   * Open a web view at {@code url}, sized to the page's viewport. Init scripts
   * must be in place before the first document, so a page with any opens
   * blank, installs them, then loads.
   */
  private String openView(String url) {
    List<String> scripts = allInitScripts();
    String first = scripts.isEmpty() ? url : "about:blank";
    Wire.Response resp = wire.call(new WireRequest("vs_open").arg(first).flag("session", sessionId));
    if (resp.body.isEmpty()) {
      throw new TestsurferException(ErrorKind.DAEMON, "vs_open returned no page id for " + url);
    }
    String id = resp.body.get(0);
    token = resp.token;
    register(id);
    applyViewport(id);
    if (context.recordVideoDir != null) {
      Recording.beginVideo(this, id, context.recordVideoDir, context.recordVideoWidth);
    }
    for (String s : scripts) {
      wire.call(new WireRequest("vs_init_script").arg(id).arg(s).flag("session", sessionId));
    }
    if (!first.equals(url)) {
      Wire.Response nav = wire.call(new WireRequest("vs_goto").arg(id).arg(url).flag("session", sessionId));
      token = nav.token;
    }
    noteLocation(url);
    return id;
  }

  /** Let the context's event hub route this page's events here. */
  private void register(String id) {
    context.hub.register(id, this);
  }

  private void applyViewport(String id) {
    ViewportSize size = viewport;
    if (size != null) {
      wire.call(
          new WireRequest("vs_viewport").arg(id).arg(size.width + "x" + size.height).flag("session", sessionId).flag("dpr", fmtNum(dpr)));
    }
  }

  /** The page closed itself ({@code window.close()}). */
  void markClosed() {
    closed.set(true);
  }

  /**
   * Whether {@code e} came from a popup closing itself under the call: the
   * daemon no longer knows the page, and its close event arrives within a second.
   */
  boolean closedByItself(TestsurferException e) {
    if (!"NOT_FOUND".equals(e.daemonCode()) || !e.getMessage().contains("page=") || opener == null) {
      return false;
    }
    long deadline = System.nanoTime() + 1_000_000_000L;
    while (!isClosed() && System.nanoTime() < deadline) {
      Tasks.sleep(20);
    }
    return isClosed();
  }

  /** Install {@code source} as a document-start script, if the page has a web view. */
  void installInitScript(String source) {
    String id = pageId;
    if (id != null) {
      wire.call(new WireRequest("vs_init_script").arg(id).arg(source).flag("session", sessionId));
    }
  }

  Object engineCall(String body, String frame) {
    return Engine.engineCall(this, body, frame);
  }

  Engine.LocateReply locate(Engine.LocateRequest req, Engine.LocateOptions opts) {
    return Engine.locate(this, req, opts);
  }

  /** A locator request the daemon waits on until the element is ready, more than one matches, or the time runs out. */
  Engine.LocateReply locateWaiting(Engine.LocateRequest req, double timeoutMs, String func, Object click) {
    Engine.LocateOptions opts = new Engine.LocateOptions();
    opts.func = func;
    opts.wait = true;
    opts.timeoutMs = timeoutMs;
    opts.click = click;
    Engine.LocateReply r = locate(req, opts);
    if (r.clicks != null && !r.token.isEmpty()) {
      token = r.token;
    }
    return r;
  }

  static String fmtNum(double v) {
    return Json.stringify(v);
  }

  static String fmtCoord(double v) {
    return fmtNum(Math.round(v * 100.0) / 100.0);
  }

  /** Move the pointer to (x, y) in CSS pixels with trusted input. */
  void mouseMove(double x, double y) {
    String id = ensureOpen();
    wire.call(
        new WireRequest("vs_move_to").arg(id).arg(fmtCoord(x)).arg(fmtCoord(y)).flag("css").flag("session", sessionId).flag("mode", modeName()));
  }

  /** Press at {@code from}, move along a path, release at {@code to}. */
  void mouseDrag(double fx, double fy, double tx, double ty) {
    String id = ensureOpen();
    String t = token;
    Wire.Response resp =
        wire.call(
            new WireRequest("vs_drag")
                .arg(id)
                .arg(fmtCoord(fx))
                .arg(fmtCoord(fy))
                .arg(fmtCoord(tx))
                .arg(fmtCoord(ty))
                .flag("css")
                .flag("session", sessionId)
                .flag("token", t.isEmpty() ? "0" : t)
                .flag("mode", modeName()));
    token = resp.token;
  }

  /** Type {@code text} into the focused element with trusted key events. */
  void typeTrusted(String text) {
    String id = ensureOpen();
    wire.call(new WireRequest("vs_type").arg(id).arg(text).flag("session", sessionId).flag("mode", modeName()));
  }

  /** A trusted native click at (x, y) in CSS pixels. */
  void clickAt(double x, double y, MouseButton button, int count) {
    String id = ensureOpen();
    String t = token;
    WireRequest req =
        new WireRequest("vs_click_at")
            .arg(id)
            .arg(fmtCoord(x))
            .arg(fmtCoord(y))
            .flag("css")
            .flag("session", sessionId)
            .flag("token", t.isEmpty() ? "0" : t)
            .flag("mode", modeName());
    if (button == MouseButton.RIGHT) {
      req.flag("button", "right");
    } else if (button == MouseButton.MIDDLE) {
      req.flag("button", "middle");
    }
    if (count > 1) {
      req.flag("count", Math.min(count, 3));
    }
    token = wire.call(req).token;
  }

  String modeName() {
    return inputMode.name().toLowerCase(java.util.Locale.ROOT);
  }

  // --- navigation and content --------------------------------------------

  /** Options of {@code navigate}. */
  public static class NavigateOptions {
    public Double timeout;

    public NavigateOptions setTimeout(double ms) {
      this.timeout = ms;
      return this;
    }
  }

  /**
   * Navigate to {@code url} (relative to the base URL when one is set) and wait
   * for it to load. Returns the main document's response, after redirects, in
   * a context with events; null otherwise.
   */
  public Response navigate(String url) {
    return navigate(url, new NavigateOptions());
  }

  public Response navigate(String url, NavigateOptions options) {
    String target = resolveUrl(url);
    boolean withEvents = context.events;
    Hub hub = context.hub;
    String id;
    synchronized (openLock) {
      if (closed.get()) {
        throw TestsurferException.usage("page.goto: Target page, context or browser has been closed");
      }
      // With events, the page joins the hub before its document's request, so open blank first.
      if (pageId == null && withEvents) {
        pageId = openView("about:blank");
        // Routes and extra headers set before the page existed hold requests now.
        hub.syncRouting(wire, sessionId);
      }
      if (pageId != null) {
        id = pageId;
        hub.forgetNav(id);
        try {
          Wire.Response resp = wire.call(new WireRequest("vs_goto").arg(id).arg(target).flag("session", sessionId));
          token = resp.token;
        } catch (TestsurferException e) {
          throw navigationError(target, e);
        }
        noteLocation(target);
      } else {
        try {
          id = openView(target);
        } catch (TestsurferException e) {
          throw navigationError(target, e);
        }
        pageId = id;
      }
    }
    // The engine reports the URL as loaded, which a redirect changes.
    try {
      Object href = engineCall("location.href", null);
      if (href instanceof String) {
        noteLocation((String) href);
      }
    } catch (TestsurferException ignored) {
      // The URL stays as asked.
    }
    if (!withEvents || target.startsWith("about:") || target.startsWith("data:")) {
      return null;
    }
    // The response line is on the stream before the load ends; the reader may not have handed it over yet.
    long deadline = System.nanoTime() + NAV_RESPONSE_GRACE_MS * 1_000_000;
    while (true) {
      Response r = hub.lastNav(id);
      if (r != null) {
        return r;
      }
      if (System.nanoTime() >= deadline) {
        return null;
      }
      Tasks.sleep(5);
    }
  }

  /** A navigation failure as Playwright reports one. */
  private static TestsurferException navigationError(String url, TestsurferException e) {
    if (e.kind() == ErrorKind.DAEMON && "TIMEOUT".equals(e.daemonCode())) {
      return TestsurferException.timeout("page.goto: Timeout exceeded navigating to \"" + url + "\"");
    }
    return TestsurferException.of(e.kind(), "page.goto: " + e.getMessage() + " navigating to \"" + url + "\"");
  }

  /** Headers every later request of the page carries. */
  public void setExtraHTTPHeaders(Map<String, String> headers) {
    synchronized (events) {
      events.extraHeaders.clear();
      for (Map.Entry<String, String> e : headers.entrySet()) {
        events.extraHeaders.put(e.getKey().toLowerCase(java.util.Locale.ROOT), e.getValue());
      }
    }
    context.hub.syncRouting(wire, sessionId);
  }

  /**
   * The page's URL as of the last call into it (actions, reads and
   * navigations all refresh it), as Playwright's {@code page.url()}.
   */
  public String url() {
    String href = lastHref;
    // WebKit percent-encodes data: URLs; show them as written.
    return href.startsWith("data:") ? percentDecode(href) : href;
  }

  /** The document's title. */
  public String title() {
    return (String) evaluate("document.title");
  }

  /** The document's HTML, doctype included. */
  public String content() {
    return (String)
        evaluate("(() => { const d = document.doctype; return (d ? '<!DOCTYPE ' + d.name + '>' : '') + document.documentElement.outerHTML; })()");
  }

  /**
   * Replace the document with {@code html}; its scripts run. On an http(s)
   * page the document is rewritten in place, keeping its origin; otherwise the
   * page loads the HTML as a data: URL.
   */
  public void setContent(String html) {
    String here = pageId != null ? url() : "";
    if (here.startsWith("http:") || here.startsWith("https:")) {
      evaluate("(document.open(), document.write(" + Serialize.jsString(html) + "), document.close(), 'ok')");
      waitForFunction("document.readyState === 'complete'", new WaitForFunctionOptions().setTimeout(navigationTimeout));
      return;
    }
    navigate("data:text/html;charset=utf-8," + percentEncode(html));
  }

  /**
   * Run {@code expression} in the page: an expression, or a function source.
   * Promises are awaited. The result comes back as JSON values.
   */
  public Object evaluate(String expression) {
    return evaluate(expression, null);
  }

  /** Run {@code expression} in the page; a function source is called with {@code arg}. */
  public Object evaluate(String expression, Object arg) {
    String body =
        "(function(){var v=(" + expression + ");return typeof v==='function'?v(E.des(" + Json.stringify(Serialize.encode(arg)) + ")):v;})()";
    return engineCall(body, null);
  }

  /** Like {@code evaluate}, but keeps the result in the page and returns a handle to it. */
  public JSHandle evaluateHandle(String expression) {
    return evaluateHandle(expression, null);
  }

  public JSHandle evaluateHandle(String expression, Object arg) {
    String body =
        "(function(){var v=(" + expression + ");return typeof v==='function'?v(E.des(" + Json.stringify(Serialize.encode(arg)) + ")):v;})()";
    return JSHandle.adopt(this, body);
  }

  static boolean truthy(Object v) {
    if (v == null) {
      return false;
    }
    if (v instanceof Boolean) {
      return (Boolean) v;
    }
    if (v instanceof Number) {
      double d = ((Number) v).doubleValue();
      return d != 0 && !Double.isNaN(d);
    }
    if (v instanceof String) {
      return !((String) v).isEmpty();
    }
    return true;
  }

  /** Options of {@code waitForFunction}. */
  public static class WaitForFunctionOptions {
    public Double timeout;

    public WaitForFunctionOptions setTimeout(double ms) {
      this.timeout = ms;
      return this;
    }
  }

  /** Poll {@code expression} until it is truthy. */
  public void waitForFunction(String expression) {
    waitForFunction(expression, new WaitForFunctionOptions());
  }

  public void waitForFunction(String expression, WaitForFunctionOptions options) {
    double timeout = options.timeout != null ? options.timeout : actionTimeout;
    long deadline = System.nanoTime() + (long) (timeout * 1e6);
    while (true) {
      if (truthy(evaluate(expression))) {
        return;
      }
      if (System.nanoTime() >= deadline) {
        throw TestsurferException.timeout("page.waitForFunction: Timeout " + (long) timeout + "ms exceeded.");
      }
      Tasks.sleep(16);
    }
  }

  /** Wait for {@code ms} milliseconds. Prefer a web-first assertion: it waits only as long as it must. */
  public void waitForTimeout(double ms) {
    Tasks.sleep((long) ms);
  }

  /** Wait until the page has loaded. {@code navigate} already waits; this is for a page that navigated by itself. */
  public void waitForLoadState() {
    waitForFunction("document.readyState === 'complete'", new WaitForFunctionOptions().setTimeout(navigationTimeout));
  }

  /** Options of {@code waitForURL}. */
  public static class WaitForURLOptions {
    public Double timeout;

    public WaitForURLOptions setTimeout(double ms) {
      this.timeout = ms;
      return this;
    }
  }

  /** Wait until the URL matches (an exact URL, a {@code **} glob, a pattern, or a predicate). */
  public void waitForURL(String url) {
    waitForURL((Object) url, new WaitForURLOptions());
  }

  public void waitForURL(Pattern url) {
    waitForURL((Object) url, new WaitForURLOptions());
  }

  public void waitForURL(Predicate<String> url) {
    waitForURL((Object) url, new WaitForURLOptions());
  }

  public void waitForURL(String url, WaitForURLOptions options) {
    waitForURL((Object) url, options);
  }

  public void waitForURL(Pattern url, WaitForURLOptions options) {
    waitForURL((Object) url, options);
  }

  @SuppressWarnings("unchecked")
  private void waitForURL(Object url, WaitForURLOptions options) {
    double budget = options.timeout != null ? options.timeout : navigationTimeout;
    long deadline = System.nanoTime() + (long) (budget * 1e6);
    String now = "";
    while (true) {
      try {
        if (url instanceof Predicate) {
          Object u = evaluate("location.href");
          now = String.valueOf(u);
          if (((Predicate<String>) url).test(now)) {
            return;
          }
        } else {
          String script = "(function(){var u=location.href;return [u, " + urlTestJs(TextMatch.of(url)) + "];})()";
          List<Object> r = Json.asList(evaluate(script));
          if (r != null && r.size() == 2) {
            now = String.valueOf(r.get(0));
            if (Boolean.TRUE.equals(r.get(1))) {
              return;
            }
          }
        }
      } catch (TestsurferException ignored) {
        // A navigation under the read: try again.
      }
      if (System.nanoTime() >= deadline) {
        throw TestsurferException.timeout("page.waitForURL: Timeout " + (long) budget + "ms exceeded; URL is " + now);
      }
      Tasks.sleep(URL_POLL_MS);
    }
  }

  /** A URL matcher as a JavaScript test of {@code u}: an exact URL, a glob (resolved when relative), or a pattern. */
  String urlTestJs(TextMatch m) {
    if (m.isRegex()) {
      return "new RegExp(" + Json.quote(m.source) + ", " + Json.quote(m.flags) + ").test(u)";
    }
    String s = m.text;
    String pattern = s.startsWith("*") || s.contains("://") ? s : resolveUrl(s);
    if (pattern.contains("*") || pattern.contains("{")) {
      return "new RegExp(" + Json.quote(UrlMatcher.globToRegex(pattern)) + ").test(u)";
    }
    return "u === " + Json.quote(pattern);
  }

  /** History back; returns once the URL changed (or at once when there is no history). */
  public void goBack() {
    historyMove(-1);
  }

  public void goForward() {
    historyMove(1);
  }

  private void historyMove(int delta) {
    Object before = evaluate("location.href");
    evaluate("(history.go(" + delta + "), 'ok')");
    long deadline = System.nanoTime() + HISTORY_SETTLE_MS * 1_000_000;
    while (System.nanoTime() < deadline) {
      Tasks.sleep(URL_POLL_MS);
      try {
        Object now = evaluate("location.href");
        if (now != null && !now.equals(before)) {
          break;
        }
      } catch (TestsurferException ignored) {
        // Mid-navigation: read again.
      }
    }
  }

  /** Load the current URL again. */
  public Response reload() {
    String here = (String) evaluate("location.href");
    return navigate(here);
  }

  /** Resize the page. */
  public void setViewportSize(int width, int height) {
    viewport = new ViewportSize(width, height);
    String id = pageId;
    if (id != null) {
      applyViewport(id);
    }
  }

  /** The page size in CSS pixels, or null when the engine's own. */
  public ViewportSize viewportSize() {
    return viewport;
  }

  /** The default time actions wait, in milliseconds. */
  public void setDefaultTimeout(double ms) {
    actionTimeout = ms;
  }

  public void setDefaultNavigationTimeout(double ms) {
    navigationTimeout = ms;
  }

  /** Options of {@code screenshot}. */
  public static class ScreenshotOptions {
    public boolean fullPage;
    public BoundingBox clip;
    public Path path;

    /** The whole scrollable page instead of the viewport. */
    public ScreenshotOptions setFullPage(boolean fullPage) {
      this.fullPage = fullPage;
      return this;
    }

    /** Only this part of the viewport (CSS pixels). */
    public ScreenshotOptions setClip(double x, double y, double width, double height) {
      this.clip = new BoundingBox(x, y, width, height);
      return this;
    }

    public ScreenshotOptions setClip(BoundingBox clip) {
      this.clip = clip;
      return this;
    }

    /** Also write the PNG there. */
    public ScreenshotOptions setPath(Path path) {
      this.path = path;
      return this;
    }
  }

  /** A PNG of the viewport, at the page's device scale factor. */
  public byte[] screenshot() {
    return screenshot(new ScreenshotOptions());
  }

  public byte[] screenshot(ScreenshotOptions options) {
    String id = ensureOpen();
    WireRequest req =
        new WireRequest("vs_capture")
            .arg(id)
            .flag("session", sessionId)
            // At the page's own devicePixelRatio, which the screen may fix.
            .flag("scale", "device");
    if (options.fullPage) {
      req.flag("full-page");
    }
    if (options.clip != null) {
      BoundingBox c = options.clip;
      req.flag("clip", fmtNum(c.x) + "," + fmtNum(c.y) + "," + fmtNum(c.width) + "," + fmtNum(c.height));
    }
    byte[] png = readCapture(wire.call(req).body);
    if (options.path != null) {
      writeFile(options.path, png, "page.screenshot");
    }
    return png;
  }

  static void writeFile(Path path, byte[] bytes, String api) {
    try {
      Path dir = path.toAbsolutePath().getParent();
      if (dir != null) {
        Files.createDirectories(dir);
      }
      Files.write(path, bytes);
    } catch (IOException e) {
      throw TestsurferException.usage(api + ": " + path + ": " + e.getMessage());
    }
  }

  /** The PNG a {@code vs_capture} wrote: its body's first line is the file. */
  static byte[] readCapture(List<String> body) {
    String path = body.isEmpty() ? "" : body.get(0).trim();
    if (path.isEmpty()) {
      throw new TestsurferException(ErrorKind.DAEMON, "vs_capture returned no path");
    }
    try {
      return Files.readAllBytes(Path.of(path));
    } catch (IOException e) {
      throw TestsurferException.connection("vibesurfer daemon: " + e.getMessage());
    }
  }

  /** PDF generation needs Chromium, as in Playwright on WebKit. */
  public byte[] pdf() {
    throw TestsurferException.usage("page.pdf: PDF generation is only supported for Headless Chromium");
  }

  /** Close the page's web view. */
  @Override
  public void close() {
    closed.set(true);
    String id;
    synchronized (openLock) {
      id = pageId;
      pageId = null;
    }
    if (id != null) {
      Recording.finishVideo(this, id);
      try {
        wire.call(new WireRequest("vs_close").arg(id).flag("session", sessionId));
      } catch (RuntimeException ignored) {
        // Already gone.
      }
    }
    if (context.isOwner(this)) {
      context.close();
    }
  }

  public boolean isClosed() {
    return closed.get();
  }

  /** The page that opened this one, for a popup; null otherwise. */
  public Page opener() {
    return opener;
  }

  /** The context this page belongs to. */
  public BrowserContext context() {
    return context;
  }

  // --- script, init and bindings -----------------------------------------

  /** A script the page runs at the start of each later document, before its own scripts. */
  public void addInitScript(String script) {
    synchronized (initScripts) {
      initScripts.add(script);
    }
    installInitScript(script);
  }

  public void addInitScript(Path script) {
    try {
      addInitScript(Files.readString(script));
    } catch (IOException e) {
      throw TestsurferException.usage("page.addInitScript: " + script + ": " + e.getMessage());
    }
  }

  private void needEvents(String what) {
    if (!context.events) {
      throw TestsurferException.usage(what + " needs an intercepting context (the default NewContextOptions)");
    }
  }

  /**
   * Make {@code name(...args)} in the page call {@code callback} here and
   * resolve with its result, as Playwright's {@code exposeFunction}. Survives navigations.
   */
  public void exposeFunction(String name, FunctionCallback callback) {
    needEvents("page.exposeFunction");
    events.addBinding(name, args -> callback.call(args.toArray()));
    String script = bindingScript(name);
    addInitScript(script);
    if (pageId != null) {
      try {
        evaluate("(" + script + ", 0)");
      } catch (RuntimeException ignored) {
        // The init script defines it on the next document.
      }
    }
  }

  /** The page script that defines binding {@code name} (calls go through the shims' queue). */
  static String bindingScript(String name) {
    String n = Json.quote(name);
    return "(function(){if(window.top!==window)return;var ts=window.__ts;if(!ts)return;"
        + "window["
        + n
        + "]=function(){var args=[].slice.call(arguments);return new Promise(function(res,rej){"
        + "var id='b'+(++ts.seq);ts.wait[id]=function(d){if(d.ok)res(d.v);else rej(new Error(d.e));};"
        + "var enc;try{enc=JSON.parse(JSON.stringify(args));}catch(e){enc=[];}"
        + "ts.ev.push({t:'call',id:id,name:"
        + n
        + ",args:enc});});};})();";
  }

  // --- routes -------------------------------------------------------------

  /** Options of {@code route}. */
  public static class RouteOptions {
    public Integer times;

    /** Handle only the first {@code times} matching requests. */
    public RouteOptions setTimes(int times) {
      this.times = times;
      return this;
    }
  }

  /**
   * Answer every request of this page whose URL matches with {@code handler}
   * (a {@code **} glob, an exact URL, a pattern, or a predicate). Later routes go first.
   */
  public void route(String url, Consumer<Route> handler) {
    route((Object) url, handler, new RouteOptions());
  }

  public void route(Pattern url, Consumer<Route> handler) {
    route((Object) url, handler, new RouteOptions());
  }

  public void route(Predicate<String> url, Consumer<Route> handler) {
    route((Object) url, handler, new RouteOptions());
  }

  public void route(String url, Consumer<Route> handler, RouteOptions options) {
    route((Object) url, handler, options);
  }

  public void route(Pattern url, Consumer<Route> handler, RouteOptions options) {
    route((Object) url, handler, options);
  }

  private void route(Object url, Consumer<Route> handler, RouteOptions options) {
    needEvents("page.route");
    UrlMatcher m = UrlMatcher.of(url, this::resolveUrl);
    events.addRoute(m, handler, options.times);
    context.hub.syncRouting(wire, sessionId);
  }

  /** Remove the routes {@code handler} was registered with. */
  public void unroute(String url, Consumer<Route> handler) {
    synchronized (events) {
      events.routes.removeIf(r -> r.handler == handler);
    }
    context.hub.syncRouting(wire, sessionId);
  }

  /** Remove every route of this page. */
  public void unrouteAll() {
    synchronized (events) {
      events.routes.clear();
    }
    context.hub.syncRouting(wire, sessionId);
  }

  /** Answer requests from a HAR file, before any route. The daemon replays per session, so the page's context answers from it too. */
  public void routeFromHAR(Path har) {
    context.routeFromHAR(har);
  }

  public void routeFromHAR(Path har, BrowserContext.RouteFromHAROptions options) {
    context.routeFromHAR(har, options);
  }

  // --- events -------------------------------------------------------------

  @SuppressWarnings("unchecked")
  private <T> void on(String name, Consumer<T> handler) {
    long id =
        events.addListener(
            e -> {
              if (e.name.equals(name)) {
                handler.accept((T) e.value);
              }
            });
    synchronized (listenerIds) {
      listenerIds.put(handler, id);
    }
  }

  private void off(Consumer<?> handler) {
    Long id;
    synchronized (listenerIds) {
      id = listenerIds.remove(handler);
    }
    if (id != null) {
      events.removeListener(id);
    }
  }

  /**
   * Run {@code handler} for every event this page reports, of any kind,
   * including shim rows that have no event of their own ({@code other}).
   */
  public void onEvent(Consumer<Event> handler) {
    long id = events.addListener(handler);
    synchronized (listenerIds) {
      listenerIds.put(handler, id);
    }
  }

  public void offEvent(Consumer<Event> handler) {
    off(handler);
  }

  public void onClose(Consumer<Page> handler) {
    on("close", handler);
  }

  public void offClose(Consumer<Page> handler) {
    off(handler);
  }

  public void onConsoleMessage(Consumer<ConsoleMessage> handler) {
    on("console", handler);
  }

  public void offConsoleMessage(Consumer<ConsoleMessage> handler) {
    off(handler);
  }

  public void onCrash(Consumer<Page> handler) {
    on("crash", handler);
  }

  public void offCrash(Consumer<Page> handler) {
    off(handler);
  }

  /**
   * Answer every dialog with {@code handler} (accept or dismiss it there). A
   * dialog with no handler is dismissed, as in Playwright.
   */
  public void onDialog(Consumer<Dialog> handler) {
    events.addDialogHandler(handler, false);
  }

  /** Answer the next dialog with {@code handler}. */
  public void onceDialog(Consumer<Dialog> handler) {
    events.addDialogHandler(handler, true);
  }

  public void offDialog(Consumer<Dialog> handler) {
    events.removeDialogHandler(handler);
  }

  public void onDOMContentLoaded(Consumer<Page> handler) {
    on("domcontentloaded", handler);
  }

  public void offDOMContentLoaded(Consumer<Page> handler) {
    off(handler);
  }

  public void onDownload(Consumer<Download> handler) {
    on("download", handler);
  }

  public void offDownload(Consumer<Download> handler) {
    off(handler);
  }

  public void onFileChooser(Consumer<FileChooser> handler) {
    on("filechooser", handler);
  }

  public void offFileChooser(Consumer<FileChooser> handler) {
    off(handler);
  }

  /** The main document navigated; the frame carries the new URL. */
  public void onFrameNavigated(Consumer<Frame> handler) {
    on("framenavigated", handler);
  }

  public void offFrameNavigated(Consumer<Frame> handler) {
    off(handler);
  }

  public void onLoad(Consumer<Page> handler) {
    on("load", handler);
  }

  public void offLoad(Consumer<Page> handler) {
    off(handler);
  }

  public void onPageError(Consumer<PageError> handler) {
    on("pageerror", handler);
  }

  public void offPageError(Consumer<PageError> handler) {
    off(handler);
  }

  public void onPopup(Consumer<Page> handler) {
    on("popup", handler);
  }

  public void offPopup(Consumer<Page> handler) {
    off(handler);
  }

  public void onRequest(Consumer<Request> handler) {
    on("request", handler);
  }

  public void offRequest(Consumer<Request> handler) {
    off(handler);
  }

  public void onRequestFailed(Consumer<Request> handler) {
    on("requestfailed", handler);
  }

  public void offRequestFailed(Consumer<Request> handler) {
    off(handler);
  }

  public void onRequestFinished(Consumer<Request> handler) {
    on("requestfinished", handler);
  }

  public void offRequestFinished(Consumer<Request> handler) {
    off(handler);
  }

  public void onResponse(Consumer<Response> handler) {
    on("response", handler);
  }

  public void offResponse(Consumer<Response> handler) {
    off(handler);
  }

  public void onWebSocket(Consumer<WebSocket> handler) {
    on("websocket", handler);
  }

  public void offWebSocket(Consumer<WebSocket> handler) {
    off(handler);
  }

  public void onWorker(Consumer<Worker> handler) {
    on("worker", handler);
  }

  public void offWorker(Consumer<Worker> handler) {
    off(handler);
  }

  /** The time to wait for and a test on the awaited event's value. */
  public static class WaitOptions<T, S extends WaitOptions<T, S>> {
    public Predicate<T> predicate;
    public Double timeout;

    @SuppressWarnings("unchecked")
    public S setPredicate(Predicate<T> predicate) {
      this.predicate = predicate;
      return (S) this;
    }

    /** Milliseconds; the default is the action timeout. */
    @SuppressWarnings("unchecked")
    public S setTimeout(double ms) {
      this.timeout = ms;
      return (S) this;
    }
  }

  public static class WaitForPopupOptions extends WaitOptions<Page, WaitForPopupOptions> {}

  public static class WaitForCloseOptions extends WaitOptions<Page, WaitForCloseOptions> {}

  public static class WaitForConsoleMessageOptions extends WaitOptions<ConsoleMessage, WaitForConsoleMessageOptions> {}

  public static class WaitForDownloadOptions extends WaitOptions<Download, WaitForDownloadOptions> {}

  public static class WaitForFileChooserOptions extends WaitOptions<FileChooser, WaitForFileChooserOptions> {}

  public static class WaitForWebSocketOptions extends WaitOptions<WebSocket, WaitForWebSocketOptions> {}

  public static class WaitForWorkerOptions extends WaitOptions<Worker, WaitForWorkerOptions> {}

  public static class WaitForRequestOptions extends WaitOptions<Request, WaitForRequestOptions> {}

  public static class WaitForResponseOptions extends WaitOptions<Response, WaitForResponseOptions> {}

  @SuppressWarnings("unchecked")
  private <T> T waitFor(String name, Predicate<T> test, Double timeout, Runnable callback) {
    EventState.Waiter w = events.waiter(e -> e.name.equals(name) && (test == null || test.test((T) e.value)));
    callback.run();
    double t = timeout != null ? timeout : actionTimeout;
    return (T) EventState.await(events, w, t, "page.waitForEvent").value;
  }

  /** The popup this page opens while {@code callback} runs. */
  public Page waitForPopup(Runnable callback) {
    return waitForPopup(new WaitForPopupOptions(), callback);
  }

  public Page waitForPopup(WaitForPopupOptions options, Runnable callback) {
    return waitFor("popup", options.predicate, options.timeout, callback);
  }

  /** Runs {@code callback}, then waits until the page closes. */
  public Page waitForClose(Runnable callback) {
    return waitForClose(new WaitForCloseOptions(), callback);
  }

  public Page waitForClose(WaitForCloseOptions options, Runnable callback) {
    return waitFor("close", options.predicate, options.timeout, callback);
  }

  /** The next console message while {@code callback} runs. */
  public ConsoleMessage waitForConsoleMessage(Runnable callback) {
    return waitForConsoleMessage(new WaitForConsoleMessageOptions(), callback);
  }

  public ConsoleMessage waitForConsoleMessage(WaitForConsoleMessageOptions options, Runnable callback) {
    return waitFor("console", options.predicate, options.timeout, callback);
  }

  /** The download {@code callback} starts. */
  public Download waitForDownload(Runnable callback) {
    return waitForDownload(new WaitForDownloadOptions(), callback);
  }

  public Download waitForDownload(WaitForDownloadOptions options, Runnable callback) {
    return waitFor("download", options.predicate, options.timeout, callback);
  }

  /** The file chooser {@code callback} opens. */
  public FileChooser waitForFileChooser(Runnable callback) {
    return waitForFileChooser(new WaitForFileChooserOptions(), callback);
  }

  public FileChooser waitForFileChooser(WaitForFileChooserOptions options, Runnable callback) {
    return waitFor("filechooser", options.predicate, options.timeout, callback);
  }

  /** The WebSocket {@code callback} opens. */
  public WebSocket waitForWebSocket(Runnable callback) {
    return waitForWebSocket(new WaitForWebSocketOptions(), callback);
  }

  public WebSocket waitForWebSocket(WaitForWebSocketOptions options, Runnable callback) {
    return waitFor("websocket", options.predicate, options.timeout, callback);
  }

  /** The worker {@code callback} starts. */
  public Worker waitForWorker(Runnable callback) {
    return waitForWorker(new WaitForWorkerOptions(), callback);
  }

  public Worker waitForWorker(WaitForWorkerOptions options, Runnable callback) {
    return waitFor("worker", options.predicate, options.timeout, callback);
  }

  /** The next request whose URL matches (a glob, an exact URL) while {@code callback} runs. */
  public Request waitForRequest(String url, Runnable callback) {
    return waitForRequest((Object) url, new WaitForRequestOptions(), callback);
  }

  public Request waitForRequest(Pattern url, Runnable callback) {
    return waitForRequest((Object) url, new WaitForRequestOptions(), callback);
  }

  public Request waitForRequest(Predicate<Request> test, Runnable callback) {
    return waitFor("request", test, null, callback);
  }

  public Request waitForRequest(String url, WaitForRequestOptions options, Runnable callback) {
    return waitForRequest((Object) url, options, callback);
  }

  private Request waitForRequest(Object url, WaitForRequestOptions options, Runnable callback) {
    UrlMatcher m = UrlMatcher.of(url, this::resolveUrl);
    Predicate<Request> extra = options.predicate;
    return waitFor("request", (Request r) -> m.matches(r.url()) && (extra == null || extra.test(r)), options.timeout, callback);
  }

  /** The next response whose URL matches while {@code callback} runs. */
  public Response waitForResponse(String url, Runnable callback) {
    return waitForResponse((Object) url, new WaitForResponseOptions(), callback);
  }

  public Response waitForResponse(Pattern url, Runnable callback) {
    return waitForResponse((Object) url, new WaitForResponseOptions(), callback);
  }

  public Response waitForResponse(Predicate<Response> test, Runnable callback) {
    return waitFor("response", test, null, callback);
  }

  public Response waitForResponse(String url, WaitForResponseOptions options, Runnable callback) {
    return waitForResponse((Object) url, options, callback);
  }

  private Response waitForResponse(Object url, WaitForResponseOptions options, Runnable callback) {
    UrlMatcher m = UrlMatcher.of(url, this::resolveUrl);
    Predicate<Response> extra = options.predicate;
    return waitFor("response", (Response r) -> m.matches(r.url()) && (extra == null || extra.test(r)), options.timeout, callback);
  }

  /** Up to 200 recent console messages. */
  public List<ConsoleMessage> consoleMessages() {
    synchronized (events) {
      return new ArrayList<>(events.console);
    }
  }

  /** Up to 200 recent uncaught errors. */
  public List<PageError> pageErrors() {
    synchronized (events) {
      return new ArrayList<>(events.errors);
    }
  }

  /** Up to 100 recent requests. */
  public List<Request> requests() {
    synchronized (events) {
      return new ArrayList<>(events.requests);
    }
  }

  // --- sockets, workers ---------------------------------------------------

  /** The page's running workers. */
  public List<Worker> workers() {
    return hooks.workers();
  }

  Worker worker(long id) {
    return hooks.worker(id);
  }

  /** Answer the page's WebSockets whose URL matches with {@code handler} instead of the server (later routes go first). */
  public void routeWebSocket(String url, Consumer<WebSocketRoute> handler) {
    Hooks.routeWebSocket(this, url, handler);
  }

  public void routeWebSocket(Pattern url, Consumer<WebSocketRoute> handler) {
    Hooks.routeWebSocket(this, url, handler);
  }

  public void routeWebSocket(Predicate<String> url, Consumer<WebSocketRoute> handler) {
    Hooks.routeWebSocket(this, url, handler);
  }

  // --- locators -----------------------------------------------------------

  private Locator root(Query q) {
    return new Locator(this, Chain.of(q));
  }

  /** Options of {@code locator}: filters on its matches. */
  public static class LocatorOptions {
    public Object hasText;
    public Object hasNotText;
    public Locator has;
    public Locator hasNot;

    public LocatorOptions setHasText(String text) {
      this.hasText = text;
      return this;
    }

    public LocatorOptions setHasText(Pattern text) {
      this.hasText = text;
      return this;
    }

    public LocatorOptions setHasNotText(String text) {
      this.hasNotText = text;
      return this;
    }

    public LocatorOptions setHasNotText(Pattern text) {
      this.hasNotText = text;
      return this;
    }

    public LocatorOptions setHas(Locator has) {
      this.has = has;
      return this;
    }

    public LocatorOptions setHasNot(Locator hasNot) {
      this.hasNot = hasNot;
      return this;
    }

    Locator.FilterOptions filter() {
      Locator.FilterOptions f = new Locator.FilterOptions();
      f.hasText = hasText;
      f.hasNotText = hasNotText;
      f.has = has;
      f.hasNot = hasNot;
      return f;
    }

    boolean isEmpty() {
      return hasText == null && hasNotText == null && has == null && hasNot == null;
    }
  }

  /** Elements matching a Playwright selector (CSS, {@code text=}, {@code role=}, {@code >>} chains, ...). */
  public Locator locator(String selector) {
    return new Locator(this, Selector.steps(selector));
  }

  public Locator locator(String selector, LocatorOptions options) {
    Locator l = locator(selector);
    return options == null || options.isEmpty() ? l : l.filter(options.filter());
  }

  /** Options of {@code getByRole}, as Playwright's {@code getByRole} takes them. */
  public static class GetByRoleOptions {
    public Boolean checked;
    public Boolean disabled;
    public Boolean exact;
    public Boolean expanded;
    public Boolean includeHidden;
    public Integer level;
    /** A String or a Pattern. */
    public Object name;
    public Boolean pressed;
    public Boolean selected;

    public GetByRoleOptions setChecked(boolean checked) {
      this.checked = checked;
      return this;
    }

    public GetByRoleOptions setDisabled(boolean disabled) {
      this.disabled = disabled;
      return this;
    }

    /** Match the name whole and case-sensitively. */
    public GetByRoleOptions setExact(boolean exact) {
      this.exact = exact;
      return this;
    }

    public GetByRoleOptions setExpanded(boolean expanded) {
      this.expanded = expanded;
      return this;
    }

    public GetByRoleOptions setIncludeHidden(boolean includeHidden) {
      this.includeHidden = includeHidden;
      return this;
    }

    /** Heading level, from h1-h6 or aria-level. */
    public GetByRoleOptions setLevel(int level) {
      this.level = level;
      return this;
    }

    /** Accessible name: a case-insensitive substring (whole and case-sensitive with exact). */
    public GetByRoleOptions setName(String name) {
      this.name = name;
      return this;
    }

    public GetByRoleOptions setName(Pattern name) {
      this.name = name;
      return this;
    }

    public GetByRoleOptions setPressed(boolean pressed) {
      this.pressed = pressed;
      return this;
    }

    public GetByRoleOptions setSelected(boolean selected) {
      this.selected = selected;
      return this;
    }

    RoleSpec spec() {
      RoleSpec s = new RoleSpec();
      s.name = name == null ? null : TextMatch.of(name);
      s.exact = exact;
      s.checked = checked;
      s.disabled = disabled;
      s.expanded = expanded;
      s.includeHidden = includeHidden;
      s.level = level;
      s.pressed = pressed;
      s.selected = selected;
      return s;
    }
  }

  /** Options of {@code getByText}. */
  public static class GetByTextOptions {
    public Boolean exact;

    /** The whole text, case-sensitively. */
    public GetByTextOptions setExact(boolean exact) {
      this.exact = exact;
      return this;
    }
  }

  /** Options of {@code getByLabel}. */
  public static class GetByLabelOptions {
    public Boolean exact;

    public GetByLabelOptions setExact(boolean exact) {
      this.exact = exact;
      return this;
    }
  }

  /** Options of {@code getByPlaceholder}. */
  public static class GetByPlaceholderOptions {
    public Boolean exact;

    public GetByPlaceholderOptions setExact(boolean exact) {
      this.exact = exact;
      return this;
    }
  }

  /** Options of {@code getByAltText}. */
  public static class GetByAltTextOptions {
    public Boolean exact;

    public GetByAltTextOptions setExact(boolean exact) {
      this.exact = exact;
      return this;
    }
  }

  /** Options of {@code getByTitle}. */
  public static class GetByTitleOptions {
    public Boolean exact;

    public GetByTitleOptions setExact(boolean exact) {
      this.exact = exact;
      return this;
    }
  }

  static boolean isOn(Boolean b) {
    return b != null && b;
  }

  static Query roleQuery(AriaRole role, GetByRoleOptions o) {
    return Query.role(role.value(), (o == null ? new GetByRoleOptions() : o).spec());
  }

  static Query textQuery(Object text, Boolean exact) {
    return Query.text(TextMatch.of(text), isOn(exact), false, false);
  }

  static Query labelQuery(Object text, Boolean exact) {
    return Query.label(TextMatch.of(text), isOn(exact));
  }

  static Query attrQuery(String method, String attr, Object value, Boolean exact) {
    return Query.attr(method, attr, TextMatch.of(value), isOn(exact));
  }

  /** Elements by ARIA role, as {@code getByRole}. */
  public Locator getByRole(AriaRole role) {
    return root(roleQuery(role, null));
  }

  public Locator getByRole(AriaRole role, GetByRoleOptions options) {
    return root(roleQuery(role, options));
  }

  /** Elements containing {@code text} (case-insensitive substring). */
  public Locator getByText(String text) {
    return root(textQuery(text, null));
  }

  public Locator getByText(Pattern text) {
    return root(textQuery(text, null));
  }

  public Locator getByText(String text, GetByTextOptions options) {
    return root(textQuery(text, options.exact));
  }

  public Locator getByText(Pattern text, GetByTextOptions options) {
    return root(textQuery(text, options.exact));
  }

  /** Form controls by their label (or aria-label, aria-labelledby). */
  public Locator getByLabel(String text) {
    return root(labelQuery(text, null));
  }

  public Locator getByLabel(Pattern text) {
    return root(labelQuery(text, null));
  }

  public Locator getByLabel(String text, GetByLabelOptions options) {
    return root(labelQuery(text, options.exact));
  }

  public Locator getByLabel(Pattern text, GetByLabelOptions options) {
    return root(labelQuery(text, options.exact));
  }

  public Locator getByPlaceholder(String text) {
    return root(attrQuery("getByPlaceholder", "placeholder", text, null));
  }

  public Locator getByPlaceholder(Pattern text) {
    return root(attrQuery("getByPlaceholder", "placeholder", text, null));
  }

  public Locator getByPlaceholder(String text, GetByPlaceholderOptions options) {
    return root(attrQuery("getByPlaceholder", "placeholder", text, options.exact));
  }

  public Locator getByAltText(String text) {
    return root(attrQuery("getByAltText", "alt", text, null));
  }

  public Locator getByAltText(Pattern text) {
    return root(attrQuery("getByAltText", "alt", text, null));
  }

  public Locator getByAltText(String text, GetByAltTextOptions options) {
    return root(attrQuery("getByAltText", "alt", text, options.exact));
  }

  public Locator getByTitle(String text) {
    return root(attrQuery("getByTitle", "title", text, null));
  }

  public Locator getByTitle(Pattern text) {
    return root(attrQuery("getByTitle", "title", text, null));
  }

  public Locator getByTitle(String text, GetByTitleOptions options) {
    return root(attrQuery("getByTitle", "title", text, options.exact));
  }

  /** Elements by test id ({@code data-testid}, or the launch option's attribute). */
  public Locator getByTestId(String testId) {
    return root(Query.attr("getByTestId", testIdAttribute, TextMatch.of(testId), true));
  }

  public Locator getByTestId(Pattern testId) {
    return root(Query.attr("getByTestId", testIdAttribute, TextMatch.of(testId), true));
  }

  /** Locators inside the iframe {@code selector} matches. */
  public FrameLocator frameLocator(String selector) {
    return new FrameLocator(locator(selector));
  }

  /** The main frame and every iframe, depth first. */
  public List<Frame> frames() {
    List<Frame> out = new ArrayList<>();
    out.add(mainFrame());
    List<Object> rows = Json.asList(engineCall("E.frames()", null));
    if (rows != null) {
      for (Object row : rows) {
        List<Object> r = Json.asList(row);
        if (r == null || r.isEmpty() || !(r.get(0) instanceof Number)) {
          continue;
        }
        Long parent = r.size() > 1 && r.get(1) instanceof Number ? ((Number) r.get(1)).longValue() : null;
        String name = r.size() > 2 && r.get(2) instanceof String ? (String) r.get(2) : "";
        String url = r.size() > 3 && r.get(3) instanceof String ? (String) r.get(3) : "";
        boolean cross = r.size() > 4 && r.get(4) instanceof Number && ((Number) r.get(4)).intValue() == 1;
        out.add(new Frame(this, ((Number) r.get(0)).longValue(), parent, name, url, cross, out));
      }
    }
    return out;
  }

  /** The main frame. */
  public Frame mainFrame() {
    return new Frame(this, null, null, "", url(), false, null);
  }

  /**
   * Call {@code expression(element, arg)} on the first element matching
   * {@code selector}, without waiting and without strict mode (Playwright's
   * {@code page.$eval}); an error when nothing matches.
   */
  public Object evalOnSelector(String selector, String expression) {
    return evalOnSelector(selector, expression, null);
  }

  public Object evalOnSelector(String selector, String expression, Object arg) {
    Engine.LocateRequest req = locator(selector).request("eval", Json.obj("arg", Serialize.encode(arg)));
    req.first = true;
    Engine.LocateOptions opts = new Engine.LocateOptions();
    opts.func = expression;
    Engine.LocateReply r = locate(req, opts);
    if (r.is("none")) {
      throw TestsurferException.usage("page.$eval: Failed to find element matching selector \"" + selector + "\"");
    }
    return r.v;
  }

  /** Call {@code expression(elements, arg)} with every element matching {@code selector} (Playwright's {@code page.$$eval}). */
  public Object evalOnSelectorAll(String selector, String expression) {
    return locator(selector).evaluateAll(expression, null);
  }

  public Object evalOnSelectorAll(String selector, String expression, Object arg) {
    return locator(selector).evaluateAll(expression, arg);
  }

  /** The whole page's accessibility tree as template text (see {@code matchesAriaSnapshot}). */
  public String ariaSnapshot() {
    return Aria.call(this, null, null, 0).text;
  }

  // --- input, media, storage, time ----------------------------------------

  /** The page's keyboard. */
  public Keyboard keyboard() {
    return new Keyboard(this);
  }

  /** The page's mouse. */
  public Mouse mouse() {
    return new Mouse(this);
  }

  /** Fake time for this page. */
  public Clock clock() {
    return new Clock(this, null);
  }

  /** The page's video, when its context records them; null otherwise. */
  public Video video() {
    return recorder.video();
  }

  /** Screencast frames, video and annotations for this page. */
  public Screencast screencast() {
    return new Screencast(this);
  }

  /** API requests that share the page's context cookies. */
  public APIRequestContext request() {
    return context.request();
  }

  /** The page's localStorage, for its current origin. */
  public WebStorage localStorage() {
    return new WebStorage(this, "localStorage");
  }

  /** The page's sessionStorage, for its current origin. */
  public WebStorage sessionStorage() {
    return new WebStorage(this, "sessionStorage");
  }

  /** Media features, as {@code page.emulateMedia} takes them. A null one stays as it is. */
  public static class EmulateMediaOptions {
    public Media media;
    public ColorScheme colorScheme;
    public ReducedMotion reducedMotion;
    public ForcedColors forcedColors;
    public Contrast contrast;

    public EmulateMediaOptions setMedia(Media media) {
      this.media = media;
      return this;
    }

    public EmulateMediaOptions setColorScheme(ColorScheme colorScheme) {
      this.colorScheme = colorScheme;
      return this;
    }

    public EmulateMediaOptions setReducedMotion(ReducedMotion reducedMotion) {
      this.reducedMotion = reducedMotion;
      return this;
    }

    public EmulateMediaOptions setForcedColors(ForcedColors forcedColors) {
      this.forcedColors = forcedColors;
      return this;
    }

    public EmulateMediaOptions setContrast(Contrast contrast) {
      this.contrast = contrast;
      return this;
    }
  }

  /** Emulate media features for this page. */
  public void emulateMedia(EmulateMediaOptions options) {
    Map<String, Object> cfg = new LinkedHashMap<>();
    BrowserContext.mediaFields(cfg, options.media, options.colorScheme, options.reducedMotion, options.forcedColors, options.contrast);
    if (cfg.isEmpty()) {
      return;
    }
    String id = ensureOpen();
    String arg = Base64.getEncoder().encodeToString(Json.stringify(cfg).getBytes(StandardCharsets.UTF_8));
    wire.call(new WireRequest("vs_emulate").arg(arg).flag("session", sessionId).flag("page", id));
  }

  // --- URLs ---------------------------------------------------------------

  /** {@code url} against the base URL, when there is one and it is relative. */
  String resolveUrl(String url) {
    return resolveAgainst(baseUrl, url);
  }

  static String resolveAgainst(String base, String url) {
    if (base != null && !url.contains("://") && !url.startsWith("data:") && !url.startsWith("about:")) {
      return joinUrl(base, url);
    }
    return url;
  }

  /** {@code path} against {@code base}, as a browser resolves a link. */
  static String joinUrl(String base, String path) {
    int s = base.indexOf("://");
    if (s < 0) {
      return path;
    }
    int start = s + 3;
    int slash = base.indexOf('/', start);
    String schemeHost = slash < 0 ? base : base.substring(0, slash);
    String basePath = slash < 0 ? "/" : base.substring(slash);
    if (path.startsWith("/")) {
      return schemeHost + path;
    }
    if (path.startsWith("?") || path.startsWith("#")) {
      int cut = basePath.indexOf(path.charAt(0));
      return schemeHost + (cut < 0 ? basePath : basePath.substring(0, cut)) + path;
    }
    String dir = basePath.substring(0, basePath.lastIndexOf('/') + 1);
    return schemeHost + dir + path;
  }

  static String percentEncode(String s) {
    StringBuilder out = new StringBuilder(s.length());
    for (byte b : s.getBytes(StandardCharsets.UTF_8)) {
      int c = b & 0xff;
      if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || "-_.!~*'()".indexOf(c) >= 0) {
        out.append((char) c);
      } else {
        out.append('%').append(String.format("%02X", c));
      }
    }
    return out.toString();
  }

  static String percentDecode(String s) {
    ByteArrayOutputStream out = new ByteArrayOutputStream();
    byte[] bytes = s.getBytes(StandardCharsets.UTF_8);
    int i = 0;
    while (i < bytes.length) {
      if (bytes[i] == '%' && i + 2 < bytes.length) {
        try {
          out.write(Integer.parseInt(new String(bytes, i + 1, 2, StandardCharsets.US_ASCII), 16));
          i += 3;
          continue;
        } catch (NumberFormatException ignored) {
          // A lone percent sign.
        }
      }
      out.write(bytes[i]);
      i++;
    }
    return out.toString(StandardCharsets.UTF_8);
  }

  static Map<String, String> sorted(Map<String, String> m) {
    return new TreeMap<>(m);
  }

  @Override
  public String toString() {
    return "Page(" + url() + ")";
  }
}
