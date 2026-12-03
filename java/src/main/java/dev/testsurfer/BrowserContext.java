package dev.testsurfer;

import dev.testsurfer.options.Cookie;
import dev.testsurfer.options.Geolocation;
import dev.testsurfer.options.HarNotFound;
import dev.testsurfer.options.HttpCredentials;
import dev.testsurfer.options.SameSiteAttribute;
import dev.testsurfer.options.ViewportSize;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Base64;
import java.util.IdentityHashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.function.Consumer;
import java.util.function.Predicate;
import java.util.regex.Pattern;

/** A set of pages sharing cookies and storage: a vibesurfer session of its own. */
public final class BrowserContext implements AutoCloseable {
  final Browser browser;
  final String sessionId;
  /** Opened for this context, so closing it closes the session. */
  private final boolean own;
  /** Events and routes work (an intercepting session with page events). */
  final boolean events;
  private final List<Page> pages = new ArrayList<>();
  final Hub hub = new Hub();
  final AtomicBoolean closed = new AtomicBoolean();
  /** Document-start scripts every page of the context gets. */
  final List<String> initScripts = new ArrayList<>();
  /** Permissions granted so far ({@code grantPermissions} adds to them). */
  private final List<String> granted = new ArrayList<>();
  final Path recordVideoDir;
  final Integer recordVideoWidth;
  /** A HAR is recording; {@code close} writes it. */
  private boolean recordingHar;
  final String baseUrl;
  final ViewportSize viewport;
  private final Map<Object, Long> listenerIds = new IdentityHashMap<>();
  /** The page {@code browser.newPage} opened this context for; closing it closes the context. */
  private Page ownerPage;
  /** A persistent context: where its state is saved, and the browser it closes. */
  private Path persistentFile;
  private Browser persistentBrowser;

  private BrowserContext(Browser browser, String sessionId, boolean own, boolean events, Browser.NewContextOptions o) {
    this.browser = browser;
    this.sessionId = sessionId;
    this.own = own;
    this.events = events;
    this.recordVideoDir = o == null ? null : o.recordVideoDir;
    this.recordVideoWidth = o == null ? null : o.recordVideoWidth;
    this.baseUrl = o != null && o.baseURL != null ? o.baseURL : browser.options.baseURL;
    this.viewport = o != null && o.viewportSize != null ? o.viewportSize : browser.options.viewportSize;
  }

  Wire wire() {
    return browser.wire;
  }

  static BrowserContext open(Browser browser, Browser.NewContextOptions o) {
    WireRequest req = new WireRequest("vs_session_open");
    boolean intercept = o.intercept && o.isolated;
    if (o.isolated) {
      req.flag("isolated");
    }
    if (intercept) {
      // Popups open as their own pages, and page events reach the same stream as the network's.
      req.flag("intercept").flag("popups").flag("events");
      if (o.ignoreHTTPSErrors) {
        req.flag("ignore-https-errors");
      }
    }
    Wire.Response resp = browser.wire.call(req);
    if (resp.body.isEmpty()) {
      throw TestsurferException.connection("vs_session_open returned no session id");
    }
    BrowserContext ctx = new BrowserContext(browser, resp.body.get(0), true, intercept, o);
    synchronized (ctx.granted) {
      ctx.granted.addAll(o.permissions);
    }
    if (intercept) {
      Hub.start(ctx);
    }
    ctx.emulate(initialEmulation(o));
    String state = o.storageState;
    if (state == null && o.storageStatePath != null) {
      try {
        state = Files.readString(o.storageStatePath);
      } catch (IOException e) {
        throw TestsurferException.usage("storageState " + o.storageStatePath + ": " + e.getMessage());
      }
    }
    if (state != null) {
      ctx.applyStorageState(StorageState.parse(state));
    }
    if (o.recordHarPath != null) {
      WireRequest har = new WireRequest("vs_net_har").arg("record").arg(o.recordHarPath.toString());
      if (o.recordHarUrlFilter != null) {
        har.flag("url-filter", o.recordHarUrlFilter);
      }
      if (o.recordHarContent != null) {
        har.flag("content", o.recordHarContent.name().toLowerCase(Locale.ROOT));
      }
      ctx.har(har);
      ctx.recordingHar = true;
    }
    return ctx;
  }

  /** The browser's own session as a context. */
  static BrowserContext shared(Browser browser) {
    return new BrowserContext(browser, browser.sessionId, false, false, null);
  }

  static BrowserContext launchPersistent(Path dir, Browser.LaunchOptions launch, Browser.NewContextOptions options) {
    try {
      Files.createDirectories(dir);
    } catch (IOException e) {
      throw TestsurferException.usage("launchPersistentContext " + dir + ": " + e.getMessage());
    }
    Path file = dir.resolve("testsurfer-state.json");
    Browser.NewContextOptions o = options == null ? new Browser.NewContextOptions() : options;
    if (Files.exists(file)) {
      o.storageStatePath = file;
      o.storageState = null;
    }
    Browser browser = Browser.launch(launch);
    BrowserContext ctx;
    try {
      ctx = browser.newContext(o);
    } catch (RuntimeException e) {
      browser.close();
      throw e;
    }
    ctx.persistentFile = file;
    ctx.persistentBrowser = browser;
    return ctx;
  }

  void ownedBy(Page page) {
    this.ownerPage = page;
  }

  boolean isOwner(Page page) {
    return ownerPage == page;
  }

  private void needEvents(String what) {
    if (!events) {
      throw TestsurferException.usage(what + " needs an intercepting context (the default NewContextOptions)");
    }
  }

  /** Keep a page the context did not open itself (a popup). */
  void remember(Page page) {
    synchronized (pages) {
      pages.add(page);
    }
  }

  /** The browser this context belongs to. */
  public Browser browser() {
    return browser;
  }

  /** A new page; {@code navigate} loads a URL. */
  public Page newPage() {
    if (closed.get()) {
      throw TestsurferException.usage("browserContext.newPage: Target page, context or browser has been closed");
    }
    Page page = new Page(this);
    synchronized (pages) {
      pages.add(page);
    }
    return page;
  }

  /** The pages open in this context, popups included. */
  public List<Page> pages() {
    synchronized (pages) {
      pages.removeIf(Page::isClosed);
      return new ArrayList<>(pages);
    }
  }

  /** A script every page of the context runs at the start of each document, before the page's own. */
  public void addInitScript(String script) {
    synchronized (initScripts) {
      initScripts.add(script);
    }
    for (Page p : pages()) {
      p.installInitScript(script);
    }
  }

  /** A script file every page of the context runs at the start of each document. */
  public void addInitScript(Path script) {
    try {
      addInitScript(Files.readString(script));
    } catch (IOException e) {
      throw TestsurferException.usage("browserContext.addInitScript: " + script + ": " + e.getMessage());
    }
  }

  /** Make {@code name(...args)} in every page call {@code callback} here, as Playwright's {@code exposeFunction}. */
  public void exposeFunction(String name, FunctionCallback callback) {
    needEvents("browserContext.exposeFunction");
    hub.state.addBinding(name, args -> callback.call(args.toArray()));
    String script = Page.bindingScript(name);
    addInitScript(script);
    for (Page p : pages()) {
      try {
        p.evaluate("(" + script + ", 0)");
      } catch (RuntimeException ignored) {
        // A page without a document gets it from the init script.
      }
    }
  }

  /** Options of {@code route}. */
  public static class RouteOptions {
    public Integer times;

    /** Handle only the first {@code times} matching requests. */
    public RouteOptions setTimes(int times) {
      this.times = times;
      return this;
    }
  }

  /** Answer every request of the context's pages whose URL matches with {@code handler}. */
  public void route(String url, Consumer<Route> handler) {
    route((Object) url, handler, null);
  }

  public void route(Pattern url, Consumer<Route> handler) {
    route((Object) url, handler, null);
  }

  public void route(Predicate<String> url, Consumer<Route> handler) {
    route((Object) url, handler, null);
  }

  public void route(String url, Consumer<Route> handler, RouteOptions options) {
    route((Object) url, handler, options);
  }

  private void route(Object url, Consumer<Route> handler, RouteOptions options) {
    needEvents("browserContext.route");
    UrlMatcher m = UrlMatcher.of(url, s -> Page.resolveAgainst(baseUrl, s));
    hub.state.addRoute(m, handler, options == null ? null : options.times);
    hub.syncRouting(wire(), sessionId);
  }

  /** Remove every route of the context. */
  public void unrouteAll() {
    synchronized (hub.state) {
      hub.state.routes.clear();
    }
    hub.syncRouting(wire(), sessionId);
  }

  /** Remove the routes {@code handler} was registered with. */
  public void unroute(String url, Consumer<Route> handler) {
    synchronized (hub.state) {
      hub.state.routes.removeIf(r -> r.handler == handler);
    }
    hub.syncRouting(wire(), sessionId);
  }

  /** Answer the context's requests from a HAR file, before any route. */
  public void routeFromHAR(Path har) {
    routeFromHAR(har, new RouteFromHAROptions());
  }

  public void routeFromHAR(Path har, RouteFromHAROptions options) {
    WireRequest req = new WireRequest("vs_net_har").arg("replay").arg(har.toString());
    if (options.url != null) {
      req.flag("url", options.url);
    }
    if (options.notFound == HarNotFound.FALLBACK) {
      req.flag("not-found", "fallback");
    }
    har(req);
  }

  /** Options of {@code routeFromHAR}. */
  public static class RouteFromHAROptions {
    public String url;
    public HarNotFound notFound = HarNotFound.ABORT;

    /** Only requests whose URL matches this glob are answered from the HAR. */
    public RouteFromHAROptions setUrl(String glob) {
      this.url = glob;
      return this;
    }

    public RouteFromHAROptions setNotFound(HarNotFound notFound) {
      this.notFound = notFound;
      return this;
    }
  }

  private void har(WireRequest req) {
    wire().call(req.flag("session", sessionId));
  }

  // --- events -------------------------------------------------------------

  @SuppressWarnings("unchecked")
  private <T> void on(String name, Consumer<T> handler) {
    long id = hub.state.addListener(e -> {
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
      hub.state.removeListener(id);
    }
  }

  /**
   * Run {@code handler} for every event the context's pages reports, of any kind,
   * including shim rows that have no event of their own ({@code other}).
   */
  public void onEvent(Consumer<Event> handler) {
    long id = hub.state.addListener(handler);
    synchronized (listenerIds) {
      listenerIds.put(handler, id);
    }
  }

  public void offEvent(Consumer<Event> handler) {
    off(handler);
  }

  /** A page opened in the context (a popup, or a target=_blank link). */
  public void onPage(Consumer<Page> handler) {
    on("page", handler);
  }

  public void offPage(Consumer<Page> handler) {
    off(handler);
  }

  public void onRequest(Consumer<Request> handler) {
    on("request", handler);
  }

  public void offRequest(Consumer<Request> handler) {
    off(handler);
  }

  public void onResponse(Consumer<Response> handler) {
    on("response", handler);
  }

  public void offResponse(Consumer<Response> handler) {
    off(handler);
  }

  public void onRequestFinished(Consumer<Request> handler) {
    on("requestfinished", handler);
  }

  public void offRequestFinished(Consumer<Request> handler) {
    off(handler);
  }

  public void onRequestFailed(Consumer<Request> handler) {
    on("requestfailed", handler);
  }

  public void offRequestFailed(Consumer<Request> handler) {
    off(handler);
  }

  /** Options of {@code waitForPage}. */
  public static class WaitForPageOptions {
    public Predicate<Page> predicate;
    public Double timeout;

    public WaitForPageOptions setPredicate(Predicate<Page> predicate) {
      this.predicate = predicate;
      return this;
    }

    public WaitForPageOptions setTimeout(double ms) {
      this.timeout = ms;
      return this;
    }
  }

  /** The next page opened in the context while {@code callback} runs. */
  public Page waitForPage(Runnable callback) {
    return waitForPage(new WaitForPageOptions(), callback);
  }

  public Page waitForPage(WaitForPageOptions options, Runnable callback) {
    needEvents("browserContext.waitForPage");
    Predicate<Page> test = options.predicate == null ? p -> true : options.predicate;
    EventState.Waiter w = hub.state.waiter(e -> e.name.equals("page") && test.test((Page) e.value));
    callback.run();
    double timeout = options.timeout != null ? options.timeout : browser.options.timeout;
    return (Page) EventState.await(hub.state, w, timeout, "browserContext.waitForEvent").value;
  }

  // --- emulation ----------------------------------------------------------

  static String wireName(Enum<?> e) {
    return e.name().toLowerCase(Locale.ROOT).replace('_', '-');
  }

  private static Map<String, Object> geolocationJson(Geolocation g) {
    return Json.obj("latitude", g.latitude, "longitude", g.longitude, "accuracy", g.accuracy == null ? 0.0 : g.accuracy);
  }

  private static Map<String, Object> credentialsJson(HttpCredentials c) {
    return Json.obj("username", c.username, "password", c.password, "origin", c.origin);
  }

  private static Map<String, Object> headersJson(Map<String, String> h) {
    Map<String, Object> out = new LinkedHashMap<>();
    for (Map.Entry<String, String> e : h.entrySet()) {
      out.put(e.getKey().toLowerCase(Locale.ROOT), e.getValue());
    }
    return out;
  }

  /** The {@code vs_emulate} options a new context starts with. */
  static Map<String, Object> initialEmulation(Browser.NewContextOptions o) {
    Map<String, Object> m = new LinkedHashMap<>();
    if (o.userAgent != null) {
      m.put("userAgent", o.userAgent);
    }
    if (o.locale != null) {
      m.put("locale", o.locale);
    }
    if (o.timezoneId != null) {
      m.put("timezoneId", o.timezoneId);
    }
    if (o.hasTouch || o.isMobile) {
      m.put("hasTouch", true);
    }
    if (o.isMobile) {
      m.put("isMobile", true);
    }
    if (!o.javaScriptEnabled) {
      m.put("javaScriptEnabled", false);
    }
    if (o.bypassCSP) {
      m.put("bypassCSP", true);
    }
    if (o.geolocation != null) {
      m.put("geolocation", geolocationJson(o.geolocation));
    }
    if (!o.permissions.isEmpty()) {
      m.put("permissions", new ArrayList<>(o.permissions));
    }
    if (o.offline) {
      m.put("offline", true);
    }
    if (!o.extraHTTPHeaders.isEmpty()) {
      m.put("extraHTTPHeaders", headersJson(o.extraHTTPHeaders));
    }
    if (o.httpCredentials != null) {
      m.put("httpCredentials", credentialsJson(o.httpCredentials));
    }
    mediaFields(m, o.media, o.colorScheme, o.reducedMotion, o.forcedColors, o.contrast);
    return m;
  }

  static void mediaFields(Map<String, Object> m, Enum<?> media, Enum<?> colorScheme, Enum<?> reducedMotion, Enum<?> forcedColors, Enum<?> contrast) {
    if (media != null) {
      m.put("media", wireName(media));
    }
    if (colorScheme != null) {
      m.put("colorScheme", wireName(colorScheme));
    }
    if (reducedMotion != null) {
      m.put("reducedMotion", wireName(reducedMotion));
    }
    if (forcedColors != null) {
      m.put("forcedColors", wireName(forcedColors));
    }
    if (contrast != null) {
      m.put("contrast", wireName(contrast));
    }
  }

  void emulate(Map<String, Object> cfg) {
    if (cfg.isEmpty()) {
      return;
    }
    String arg = Base64.getEncoder().encodeToString(Json.stringify(cfg).getBytes(StandardCharsets.UTF_8));
    wire().call(new WireRequest("vs_emulate").arg(arg).flag("session", sessionId));
  }

  /** Fail every request, and report {@code navigator.onLine} false, while {@code offline}. */
  public void setOffline(boolean offline) {
    emulate(Json.obj("offline", offline));
  }

  /** The position {@code navigator.geolocation} reports; null makes it unavailable. */
  public void setGeolocation(Geolocation geolocation) {
    emulate(Json.obj("geolocation", geolocation == null ? null : geolocationJson(geolocation)));
  }

  /** Grant permissions ({@code geolocation}, {@code notifications}, ...), as {@code navigator.permissions} reports them. */
  public void grantPermissions(List<String> permissions) {
    List<String> all;
    synchronized (granted) {
      for (String p : permissions) {
        if (!granted.contains(p)) {
          granted.add(p);
        }
      }
      all = new ArrayList<>(granted);
    }
    emulate(Json.obj("permissions", all));
  }

  public void clearPermissions() {
    synchronized (granted) {
      granted.clear();
    }
    emulate(Json.obj("permissions", new ArrayList<>()));
  }

  /** Headers every request of the context carries. */
  public void setExtraHTTPHeaders(Map<String, String> headers) {
    emulate(Json.obj("extraHTTPHeaders", headersJson(headers)));
  }

  /** Credentials for HTTP authentication; null stops sending them. */
  public void setHTTPCredentials(HttpCredentials credentials) {
    emulate(Json.obj("httpCredentials", credentials == null ? null : credentialsJson(credentials)));
  }

  /** Fake time for every page of the context. */
  public Clock clock() {
    return new Clock(null, this);
  }

  /** Trace the context's actions, screenshots and network. */
  public Tracing tracing() {
    return new Tracing(this);
  }

  /** API requests that share this context's cookies, both ways. */
  public APIRequestContext request() {
    return APIRequestContext.forContext(this);
  }

  // --- cookies ------------------------------------------------------------

  /** A page whose jar the cookie calls go through. */
  String jarPage() {
    for (Page p : pages()) {
      String id = p.pageIdOrNull();
      if (id != null) {
        return id;
      }
    }
    return newPage().ensureOpen();
  }

  private List<Cookie> jar(String op, List<Map<String, Object>> list) {
    String page = jarPage();
    WireRequest req = new WireRequest("vs_cookies").arg(page).arg(op).flag("session", sessionId);
    if (list != null) {
      req.arg(Base64.getEncoder().encodeToString(Json.stringify(list).getBytes(StandardCharsets.UTF_8)));
    }
    Wire.Response resp = wire().call(req);
    return Cookies.fromJar(resp.body.isEmpty() ? "[]" : resp.body.get(0));
  }

  /** Add cookies to the context's jar. Each needs a {@code url}, or a {@code domain} and {@code path}. */
  public void addCookies(List<Cookie> cookies) {
    List<Map<String, Object>> list = new ArrayList<>();
    for (Cookie c : cookies) {
      list.add(Cookies.toWire(c));
    }
    jar("set", list);
  }

  /** Every cookie of the context, HttpOnly ones included. */
  public List<Cookie> cookies() {
    return jar("list", null);
  }

  /** The cookies that go with a request to {@code url}. */
  public List<Cookie> cookies(String url) {
    return cookies(List.of(url));
  }

  /** The cookies that go with a request to one of {@code urls}; all of them when empty. */
  public List<Cookie> cookies(List<String> urls) {
    List<Cookie> all = jar("list", null);
    if (urls.isEmpty()) {
      return all;
    }
    List<Cookie> out = new ArrayList<>();
    for (Cookie c : all) {
      for (String u : urls) {
        if (Cookies.goesWith(c, u)) {
          out.add(c);
          break;
        }
      }
    }
    return out;
  }

  /** Which cookies {@code clearCookies} removes; empty clears all. */
  public static class ClearCookiesOptions {
    public String name;
    public String domain;
    public String path;

    public ClearCookiesOptions setName(String name) {
      this.name = name;
      return this;
    }

    public ClearCookiesOptions setDomain(String domain) {
      this.domain = domain;
      return this;
    }

    public ClearCookiesOptions setPath(String path) {
      this.path = path;
      return this;
    }
  }

  public void clearCookies() {
    clearCookies(new ClearCookiesOptions());
  }

  /** Remove the cookies {@code options} match (all, when it sets nothing). */
  public void clearCookies(ClearCookiesOptions options) {
    List<Cookie> keep = new ArrayList<>();
    if (options.name != null || options.domain != null || options.path != null) {
      for (Cookie c : jar("list", null)) {
        boolean hit =
            (options.name == null || options.name.equals(c.name))
                && (options.domain == null || options.domain.equals(c.domain))
                && (options.path == null || options.path.equals(c.path));
        if (!hit) {
          keep.add(c);
        }
      }
    }
    jar("clear", null);
    if (!keep.isEmpty()) {
      List<Map<String, Object>> list = new ArrayList<>();
      for (Cookie c : keep) {
        list.add(Cookies.toWire(c));
      }
      jar("set", list);
    }
  }

  // --- storage ------------------------------------------------------------

  /** Options of {@code storageState}. */
  public static class StorageStateOptions {
    public Path path;

    /** Also write the state there as JSON. */
    public StorageStateOptions setPath(Path path) {
      this.path = path;
      return this;
    }
  }

  /** The context's cookies and the localStorage of its pages' origins, as JSON. */
  public String storageState() {
    return storageState(new StorageStateOptions());
  }

  public String storageState(StorageStateOptions options) {
    StorageState s = collectStorageState();
    String json = s.toJson();
    if (options.path != null) {
      StorageState.save(options.path, json);
    }
    return json;
  }

  StorageState collectStorageState() {
    StorageState s = new StorageState();
    s.cookies.addAll(cookies());
    for (Page p : pages()) {
      if (p.pageIdOrNull() == null) {
        continue;
      }
      try {
        Object o = p.evaluate(StorageState.READ_ORIGIN);
        String origin = Json.getString(o, "origin");
        List<Object> items = Json.asList(Json.get(o, "localStorage"));
        if (origin == null || items == null || items.isEmpty()) {
          continue;
        }
        boolean seen = false;
        for (StorageState.Origin x : s.origins) {
          seen |= x.origin.equals(origin);
        }
        if (!seen) {
          StorageState.Origin or = new StorageState.Origin(origin);
          for (Object i : items) {
            or.localStorage.add(new String[] {Json.getString(i, "name"), Json.getString(i, "value")});
          }
          s.origins.add(or);
        }
      } catch (RuntimeException ignored) {
        // A page that cannot be read adds nothing.
      }
    }
    return s;
  }

  /** Put {@code state}'s cookies in the jar and its localStorage in each origin. */
  void applyStorageState(StorageState state) {
    if (!state.cookies.isEmpty()) {
      List<Cookie> list = new ArrayList<>();
      for (Cookie c : state.cookies) {
        Cookie n = new Cookie(c.name, c.value).setDomain(c.domain).setPath(c.path);
        if (c.expires != null && c.expires > 0) {
          n.setExpires(c.expires);
        }
        n.httpOnly = c.httpOnly;
        n.secure = c.secure;
        n.sameSite = c.sameSite;
        list.add(n);
      }
      addCookies(list);
    }
    List<StorageState.Origin> origins = new ArrayList<>();
    for (StorageState.Origin o : state.origins) {
      if (!o.localStorage.isEmpty()) {
        origins.add(o);
      }
    }
    if (origins.isEmpty()) {
      return;
    }
    // A page at each origin, its document made up by a route, sets the items.
    Page page = newPage();
    for (StorageState.Origin o : origins) {
      String url = o.origin + "/__testsurfer_storage_state__";
      page.route(url, r -> r.fulfill(new Route.FulfillOptions().setBody("<!doctype html><title>storage</title>").setContentType("text/html")));
      page.navigate(url);
      List<Object> items = new ArrayList<>();
      for (String[] kv : o.localStorage) {
        items.add(Json.obj("name", kv[0], "value", kv[1]));
      }
      page.evaluate("(items) => { for (const i of items) localStorage.setItem(i.name, i.value); }", items);
      page.unrouteAll();
    }
    page.close();
  }

  // --- closing ------------------------------------------------------------

  /** Close every page, and the context's session with its cookies and storage. */
  @Override
  public void close() {
    if (persistentFile != null && !closed.get()) {
      try {
        StorageState s = collectStorageState();
        s.cookies.removeIf(c -> c.expires == null || c.expires <= 0);
        StorageState.save(persistentFile, s.toJson());
      } catch (RuntimeException ignored) {
        // The state is lost, as when a browser crashes.
      }
    }
    if (closed.getAndSet(true)) {
      return;
    }
    List<Page> all;
    synchronized (pages) {
      all = new ArrayList<>(pages);
      pages.clear();
    }
    for (Page p : all) {
      try {
        p.close();
      } catch (RuntimeException ignored) {
        // Closing is best effort.
      }
    }
    if (recordingHar) {
      har(new WireRequest("vs_net_har").arg("stop"));
    }
    if (own) {
      try {
        wire().call(new WireRequest("vs_session_close").arg(sessionId));
      } catch (RuntimeException ignored) {
        // The daemon may be gone already.
      }
      browser.forget(this);
    }
    if (persistentBrowser != null) {
      persistentBrowser.close();
    }
  }

  @Override
  public String toString() {
    return "BrowserContext(" + sessionId + ")";
  }

  /** Cookie conversions between the API, the daemon's jar and URLs. */
  static final class Cookies {
    private Cookies() {}

    static List<Cookie> fromJar(String json) {
      List<Cookie> out = new ArrayList<>();
      List<Object> list;
      try {
        list = Json.asList(Json.parse(json));
      } catch (IllegalArgumentException e) {
        return out;
      }
      if (list == null) {
        return out;
      }
      for (Object o : list) {
        Cookie c = new Cookie(Json.getString(o, "name"), Json.getString(o, "value"));
        c.domain = Json.getString(o, "domain");
        String path = Json.getString(o, "path");
        c.path = path == null || path.isEmpty() ? "/" : path;
        Long exp = Json.getLong(o, "expires_unix");
        c.expires = exp == null ? -1.0 : exp.doubleValue();
        c.httpOnly = Json.getBool(o, "http_only");
        c.secure = Json.getBool(o, "secure");
        String ss = Json.getString(o, "same_site");
        ss = ss == null ? "" : ss.toLowerCase(Locale.ROOT);
        c.sameSite = ss.equals("strict") ? SameSiteAttribute.STRICT : ss.equals("lax") ? SameSiteAttribute.LAX : SameSiteAttribute.NONE;
        out.add(c);
      }
      return out;
    }

    static String sameSiteName(SameSiteAttribute s) {
      switch (s) {
        case STRICT:
          return "Strict";
        case LAX:
          return "Lax";
        default:
          return "None";
      }
    }

    /** The scheme, lowercase host and path of a URL, or null. */
    static String[] urlParts(String url) {
      int sep = url.indexOf("://");
      if (sep < 0) {
        return null;
      }
      String scheme = url.substring(0, sep).toLowerCase(Locale.ROOT);
      String rest = url.substring(sep + 3);
      int end = rest.length();
      for (int i = 0; i < rest.length(); i++) {
        char c = rest.charAt(i);
        if (c == '/' || c == '?' || c == '#') {
          end = i;
          break;
        }
      }
      String authority = rest.substring(0, end);
      int at = authority.lastIndexOf('@');
      String host = at >= 0 ? authority.substring(at + 1) : authority;
      if (host.startsWith("[")) {
        int close = host.indexOf(']');
        host = close >= 0 ? host.substring(0, close + 1) : host;
      } else {
        int colon = host.indexOf(':');
        host = colon >= 0 ? host.substring(0, colon) : host;
      }
      int pathEnd = rest.length();
      for (int i = end; i < rest.length(); i++) {
        char c = rest.charAt(i);
        if (c == '?' || c == '#') {
          pathEnd = i;
          break;
        }
      }
      String path = end == pathEnd ? "/" : rest.substring(end, pathEnd);
      return new String[] {scheme, host.toLowerCase(Locale.ROOT), path};
    }

    static Map<String, Object> toWire(Cookie c) {
      String[] parts = c.url == null ? null : urlParts(c.url);
      String domain = c.domain != null ? c.domain : parts != null ? parts[1] : null;
      if (domain == null) {
        throw TestsurferException.usage("browserContext.addCookies: a cookie needs url or domain");
      }
      String path = c.path;
      if (path == null) {
        if (parts != null) {
          int slash = parts[2].lastIndexOf('/');
          path = slash < 0 ? "/" : parts[2].substring(0, slash + 1);
        } else {
          path = "/";
        }
      }
      Map<String, Object> w = new LinkedHashMap<>();
      w.put("name", c.name);
      w.put("value", c.value);
      w.put("domain", domain);
      w.put("path", path);
      if (c.expires != null && c.expires > 0) {
        w.put("expires_unix", (long) c.expires.doubleValue());
      }
      w.put("secure", c.secure != null ? c.secure : parts != null && parts[0].equals("https"));
      w.put("http_only", c.httpOnly != null && c.httpOnly);
      if (c.sameSite != null) {
        w.put("same_site", sameSiteName(c.sameSite));
      }
      return w;
    }

    /** Whether {@code c} goes with a request to {@code url} (RFC 6265 domain, path and secure rules). */
    static boolean goesWith(Cookie c, String url) {
      String[] parts = urlParts(url);
      if (parts == null) {
        return false;
      }
      String scheme = parts[0];
      String host = parts[1];
      String path = parts[2];
      String d = c.domain == null ? "" : c.domain.toLowerCase(Locale.ROOT);
      boolean domainOk = d.startsWith(".") ? host.equals(d.substring(1)) || host.endsWith(d) : host.equals(d);
      String cp = c.path == null ? "/" : c.path;
      boolean pathOk = path.equals(cp) || (path.startsWith(cp) && (cp.endsWith("/") || path.substring(cp.length()).startsWith("/")));
      boolean loopback = host.equals("localhost") || host.equals("127.0.0.1") || host.equals("[::1]");
      long now = System.currentTimeMillis() / 1000;
      boolean secureOk = !(Boolean.TRUE.equals(c.secure) && !scheme.equals("https") && !loopback);
      boolean live = !(c.expires != null && c.expires > 0 && c.expires < now);
      return domainOk && pathOk && secureOk && live;
    }
  }
}
