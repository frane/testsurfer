package dev.testsurfer;

import dev.testsurfer.options.InputMode;
import dev.testsurfer.options.ViewportSize;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.atomic.AtomicBoolean;

/**
 * A connection to the vibesurfer daemon with a session of its own. Its
 * contexts and pages share the daemon; each context has its own cookies and
 * storage.
 *
 * <pre>{@code
 * try (Browser browser = Browser.launch()) {
 *   Page page = browser.newPage();
 *   page.navigate("https://example.com");
 * }
 * }</pre>
 */
public final class Browser implements AutoCloseable {
  /** How to launch: the options every page of the browser starts with. */
  public static class LaunchOptions {
    /** Actions (click, fill, ...) wait this long for their element. Default 10 s. */
    public double timeout = 10_000;
    /** Web-first assertions poll this long. Default 5 s. */
    public double expectTimeout = 5_000;
    /** Navigations wait this long. Default 30 s. */
    public double navigationTimeout = 30_000;
    public InputMode inputMode = InputMode.ROBOTIC;
    public String baseURL;
    public String testIdAttribute;
    public ViewportSize viewportSize = new ViewportSize(1280, 720);
    public double deviceScaleFactor = 1;

    /** The default action timeout in milliseconds. */
    public LaunchOptions setTimeout(double ms) {
      this.timeout = ms;
      return this;
    }

    /** The default assertion timeout in milliseconds. */
    public LaunchOptions setExpectTimeout(double ms) {
      this.expectTimeout = ms;
      return this;
    }

    public LaunchOptions setNavigationTimeout(double ms) {
      this.navigationTimeout = ms;
      return this;
    }

    /** Cursor and keyboard cadence. {@code ROBOTIC} suits tests; {@code HUMAN} suits flows behind bot detection. */
    public LaunchOptions setInputMode(InputMode inputMode) {
      this.inputMode = inputMode;
      return this;
    }

    /** Relative {@code navigate} URLs resolve against this, e.g. {@code http://localhost:3000}. */
    public LaunchOptions setBaseURL(String baseURL) {
      this.baseURL = baseURL;
      return this;
    }

    /** The attribute {@code getByTestId} matches. Default {@code data-testid}. */
    public LaunchOptions setTestIdAttribute(String attribute) {
      this.testIdAttribute = attribute;
      return this;
    }

    /** Page size in CSS pixels. Default 1280x720. */
    public LaunchOptions setViewportSize(int width, int height) {
      this.viewportSize = new ViewportSize(width, height);
      return this;
    }

    /** Page size in CSS pixels; null keeps the engine's own. */
    public LaunchOptions setViewportSize(ViewportSize size) {
      this.viewportSize = size;
      return this;
    }

    /** Device pixel ratio for screenshots. Default 1. */
    public LaunchOptions setDeviceScaleFactor(double dpr) {
      this.deviceScaleFactor = dpr;
      return this;
    }

    LaunchOptions copy() {
      LaunchOptions o = new LaunchOptions();
      o.timeout = timeout;
      o.expectTimeout = expectTimeout;
      o.navigationTimeout = navigationTimeout;
      o.inputMode = inputMode;
      o.baseURL = baseURL;
      o.testIdAttribute = testIdAttribute;
      o.viewportSize = viewportSize;
      o.deviceScaleFactor = deviceScaleFactor;
      return o;
    }
  }

  /** How to open a context; each option mirrors Playwright's {@code browser.newContext} option of the same name. */
  public static class NewContextOptions {
    /** Its own in-memory cookie and storage jar, discarded on close (default); false shares the engine's persistent jar. */
    public boolean isolated = true;
    /** Every request goes through vibesurfer's proxy, which routes, network and page events need (default; isolated contexts only). */
    public boolean intercept = true;
    public boolean ignoreHTTPSErrors;
    public String userAgent;
    public String locale;
    public String timezoneId;
    public boolean hasTouch;
    public boolean isMobile;
    public boolean javaScriptEnabled = true;
    public boolean bypassCSP;
    public dev.testsurfer.options.Geolocation geolocation;
    public List<String> permissions = new ArrayList<>();
    public boolean offline;
    public java.util.Map<String, String> extraHTTPHeaders = new java.util.LinkedHashMap<>();
    public dev.testsurfer.options.HttpCredentials httpCredentials;
    public dev.testsurfer.options.Media media;
    public dev.testsurfer.options.ColorScheme colorScheme;
    public dev.testsurfer.options.ReducedMotion reducedMotion;
    public dev.testsurfer.options.ForcedColors forcedColors;
    public dev.testsurfer.options.Contrast contrast;
    /** Cookies and localStorage to start with, as {@code storageState()} wrote them. */
    public String storageState;
    public Path storageStatePath;
    public Path recordVideoDir;
    public Integer recordVideoWidth;
    public Path recordHarPath;
    public String recordHarUrlFilter;
    public dev.testsurfer.options.HarContentPolicy recordHarContent;
    /** Overrides the launch option for this context's pages. */
    public String baseURL;
    /** Overrides the launch option for this context's pages. */
    public ViewportSize viewportSize;

    public NewContextOptions setIsolated(boolean isolated) {
      this.isolated = isolated;
      return this;
    }

    public NewContextOptions setIntercept(boolean intercept) {
      this.intercept = intercept;
      return this;
    }

    public NewContextOptions setIgnoreHTTPSErrors(boolean v) {
      this.ignoreHTTPSErrors = v;
      return this;
    }

    public NewContextOptions setUserAgent(String userAgent) {
      this.userAgent = userAgent;
      return this;
    }

    /** {@code navigator.language}, Intl defaults and Accept-Language, e.g. {@code de-DE}. */
    public NewContextOptions setLocale(String locale) {
      this.locale = locale;
      return this;
    }

    /** Local time, an IANA zone such as {@code Asia/Tokyo}. */
    public NewContextOptions setTimezoneId(String timezoneId) {
      this.timezoneId = timezoneId;
      return this;
    }

    public NewContextOptions setHasTouch(boolean hasTouch) {
      this.hasTouch = hasTouch;
      return this;
    }

    /** Lay pages out as a phone does (implies touch). */
    public NewContextOptions setIsMobile(boolean isMobile) {
      this.isMobile = isMobile;
      return this;
    }

    public NewContextOptions setJavaScriptEnabled(boolean enabled) {
      this.javaScriptEnabled = enabled;
      return this;
    }

    public NewContextOptions setBypassCSP(boolean bypassCSP) {
      this.bypassCSP = bypassCSP;
      return this;
    }

    public NewContextOptions setGeolocation(double latitude, double longitude) {
      this.geolocation = new dev.testsurfer.options.Geolocation(latitude, longitude);
      return this;
    }

    public NewContextOptions setGeolocation(dev.testsurfer.options.Geolocation geolocation) {
      this.geolocation = geolocation;
      return this;
    }

    public NewContextOptions setPermissions(List<String> permissions) {
      this.permissions = new ArrayList<>(permissions);
      return this;
    }

    public NewContextOptions setOffline(boolean offline) {
      this.offline = offline;
      return this;
    }

    public NewContextOptions setExtraHTTPHeaders(java.util.Map<String, String> headers) {
      this.extraHTTPHeaders = new java.util.LinkedHashMap<>(headers);
      return this;
    }

    public NewContextOptions setHttpCredentials(String username, String password) {
      this.httpCredentials = new dev.testsurfer.options.HttpCredentials(username, password);
      return this;
    }

    public NewContextOptions setHttpCredentials(dev.testsurfer.options.HttpCredentials credentials) {
      this.httpCredentials = credentials;
      return this;
    }

    public NewContextOptions setMedia(dev.testsurfer.options.Media media) {
      this.media = media;
      return this;
    }

    public NewContextOptions setColorScheme(dev.testsurfer.options.ColorScheme colorScheme) {
      this.colorScheme = colorScheme;
      return this;
    }

    public NewContextOptions setReducedMotion(dev.testsurfer.options.ReducedMotion reducedMotion) {
      this.reducedMotion = reducedMotion;
      return this;
    }

    public NewContextOptions setForcedColors(dev.testsurfer.options.ForcedColors forcedColors) {
      this.forcedColors = forcedColors;
      return this;
    }

    public NewContextOptions setContrast(dev.testsurfer.options.Contrast contrast) {
      this.contrast = contrast;
      return this;
    }

    /** Start with this storage state (the JSON {@code storageState()} returns). */
    public NewContextOptions setStorageState(String json) {
      this.storageState = json;
      return this;
    }

    /** Start with the storage state saved at {@code path}. */
    public NewContextOptions setStorageStatePath(Path path) {
      this.storageStatePath = path;
      return this;
    }

    /** Record every page to a WebM in {@code dir}. */
    public NewContextOptions setRecordVideoDir(Path dir) {
      this.recordVideoDir = dir;
      return this;
    }

    /** Frame width of recorded videos in pixels (default: the page's). */
    public NewContextOptions setRecordVideoSize(int width, int height) {
      this.recordVideoWidth = width;
      return this;
    }

    /** Write the context's exchanges to a HAR (or a .zip with the bodies) when it closes. */
    public NewContextOptions setRecordHarPath(Path path) {
      this.recordHarPath = path;
      return this;
    }

    /** Only URLs matching this glob go into the HAR. */
    public NewContextOptions setRecordHarUrlFilter(String glob) {
      this.recordHarUrlFilter = glob;
      return this;
    }

    public NewContextOptions setRecordHarContent(dev.testsurfer.options.HarContentPolicy content) {
      this.recordHarContent = content;
      return this;
    }

    public NewContextOptions setBaseURL(String baseURL) {
      this.baseURL = baseURL;
      return this;
    }

    public NewContextOptions setViewportSize(int width, int height) {
      this.viewportSize = new ViewportSize(width, height);
      return this;
    }
  }

  final Wire wire;
  final String sessionId;
  final LaunchOptions options;
  private final String version;
  private final List<BrowserContext> contexts = new ArrayList<>();
  private BrowserContext defaultContext;
  private final AtomicBoolean closed = new AtomicBoolean();

  private Browser(Wire wire, String sessionId, LaunchOptions options, String version) {
    this.wire = wire;
    this.sessionId = sessionId;
    this.options = options;
    this.version = version;
  }

  /** Connect to the daemon (fetching and starting it if needed) and open a session. */
  public static Browser launch() {
    return launch(new LaunchOptions());
  }

  /** Connect to the daemon (fetching and starting it if needed) and open a session. */
  public static Browser launch(LaunchOptions options) {
    return connect(Daemon.address(), options);
  }

  /** Connect to a daemon at {@code address} (its socket path, or pipe on Windows). */
  public static Browser connect(String address, LaunchOptions options) {
    Wire wire = new Wire(address);
    Wire.Response status = wire.call(new WireRequest("vs_status"));
    String[] vf = daemonLine(status.body);
    String version = vf[0];
    boolean locate = false;
    for (String f : vf[1].split(",")) {
      locate |= f.trim().equals("locate");
    }
    if (!locate) {
      throw TestsurferException.connection(
          "vibesurfer " + version + " is too old for testsurfer: it needs " + Daemon.PINNED_VIBESURFER + " or newer (the `locate` capability)");
    }
    Wire.Response open = wire.call(new WireRequest("vs_session_open"));
    if (open.body.isEmpty()) {
      throw TestsurferException.connection("vs_session_open returned no session id");
    }
    return new Browser(wire, open.body.get(0), (options == null ? new LaunchOptions() : options).copy(), version);
  }

  /** The version and capability flags from {@code vs_status}'s {@code daemon} line. */
  static String[] daemonLine(List<String> body) {
    String version = "";
    String flags = "";
    for (String line : body) {
      if (!line.startsWith("daemon")) {
        continue;
      }
      String[] fields = line.split("\t");
      for (int i = 1; i < fields.length; i++) {
        int eq = fields[i].indexOf('=');
        if (eq < 0) {
          continue;
        }
        String k = fields[i].substring(0, eq);
        String v = fields[i].substring(eq + 1);
        if (k.equals("version")) {
          version = v;
        } else if (k.equals("flags")) {
          flags = v;
        }
      }
      break;
    }
    return new String[] {version, flags};
  }

  /**
   * Launch with a context whose cookies and localStorage live in
   * {@code userDataDir}: loaded on launch, written back on {@code close}, so a
   * later launch with the same directory starts where this one ended. Session
   * cookies end with it. Closing the context closes the browser.
   */
  public static BrowserContext launchPersistentContext(Path userDataDir, LaunchOptions launch, NewContextOptions options) {
    return BrowserContext.launchPersistent(userDataDir, launch, options);
  }

  public static BrowserContext launchPersistentContext(Path userDataDir) {
    return launchPersistentContext(userDataDir, new LaunchOptions(), new NewContextOptions());
  }

  /** The vibesurfer daemon's version. */
  public String version() {
    return version;
  }

  /** A new context: its own session, with its own cookie and storage jar, discarded on close. */
  public BrowserContext newContext() {
    return newContext(new NewContextOptions());
  }

  public BrowserContext newContext(NewContextOptions options) {
    BrowserContext ctx = BrowserContext.open(this, options == null ? new NewContextOptions() : options);
    synchronized (contexts) {
      contexts.add(ctx);
    }
    return ctx;
  }

  /** The context the browser's own session forms. */
  public synchronized BrowserContext defaultContext() {
    if (defaultContext == null) {
      defaultContext = BrowserContext.shared(this);
    }
    return defaultContext;
  }

  /** A new page in a new context of its own, as Playwright's {@code browser.newPage}. */
  public Page newPage() {
    return newPage(new NewContextOptions());
  }

  public Page newPage(NewContextOptions options) {
    BrowserContext ctx = newContext(options);
    Page p = ctx.newPage();
    ctx.ownedBy(p);
    return p;
  }

  /** Whether the browser is open ({@code close} not called yet). */
  public boolean isConnected() {
    return !closed.get();
  }

  /** The contexts this browser opened, the default one first. */
  public List<BrowserContext> contexts() {
    List<BrowserContext> out = new ArrayList<>();
    synchronized (this) {
      if (defaultContext != null) {
        out.add(defaultContext);
      }
    }
    synchronized (contexts) {
      out.addAll(contexts);
    }
    return out;
  }

  /** Close every context and the session. */
  @Override
  public void close() {
    if (closed.getAndSet(true)) {
      return;
    }
    List<BrowserContext> all;
    synchronized (contexts) {
      all = new ArrayList<>(contexts);
      contexts.clear();
    }
    for (BrowserContext c : all) {
      try {
        c.close();
      } catch (RuntimeException ignored) {
        // Closing is best effort.
      }
    }
    BrowserContext d;
    synchronized (this) {
      d = defaultContext;
      defaultContext = null;
    }
    if (d != null) {
      try {
        d.close();
      } catch (RuntimeException ignored) {
        // Closing is best effort.
      }
    }
    try {
      wire.call(new WireRequest("vs_session_close").arg(sessionId));
    } catch (RuntimeException ignored) {
      // The daemon may be gone already.
    }
    wire.closeIdle();
  }

  void forget(BrowserContext ctx) {
    synchronized (contexts) {
      contexts.remove(ctx);
    }
  }

  @Override
  public String toString() {
    return "Browser(vibesurfer " + version + ")";
  }
}
