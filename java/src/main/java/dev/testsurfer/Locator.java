package dev.testsurfer;

import dev.testsurfer.options.AriaRole;
import dev.testsurfer.options.BoundingBox;
import dev.testsurfer.options.FilePayload;
import dev.testsurfer.options.KeyboardModifier;
import dev.testsurfer.options.MouseButton;
import dev.testsurfer.options.Position;
import dev.testsurfer.options.SelectOption;
import dev.testsurfer.options.WaitForSelectorState;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Base64;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.regex.Pattern;

/**
 * A set of elements a chain of queries finds.
 *
 * <p>A locator holds a chain of queries, never an element. Each action and
 * read resolves the chain again in the page, so locators survive re-renders
 * and navigations. One-element operations are strict: more than one match
 * fails unless {@code first}, {@code last} or {@code nth} picks one. Actions
 * wait, in the daemon, until the element is attached, visible, enabled and not
 * covered, then act with trusted native input.
 */
public final class Locator {
  final Page page;
  final Chain chain;
  private final String description;

  Locator(Page page, Chain chain) {
    this(page, chain, null);
  }

  private Locator(Page page, Chain chain, String description) {
    this.page = page;
    this.chain = chain;
    this.description = description;
  }

  /** The locator in Playwright's notation, as error messages print it. */
  @Override
  public String toString() {
    return description != null ? description : chain.describe();
  }

  /** The page this locator belongs to. */
  public Page page() {
    return page;
  }

  private Locator with(Chain c) {
    return new Locator(page, c);
  }

  private double timeout(Double t) {
    return t != null ? t : page.actionTimeout;
  }

  /** The same locator, printed as {@code description} in messages. */
  public Locator describe(String description) {
    return new Locator(page, chain, description);
  }

  // --- narrowing ----------------------------------------------------------

  public Locator first() {
    return nth(0);
  }

  public Locator last() {
    return nth(-1);
  }

  /** The match at {@code index}; negative counts from the end. */
  public Locator nth(int index) {
    return with(chain.withLast(s -> s.index = (long) index));
  }

  /** Filters on a locator's matches, as Playwright's {@code filter()} takes them. */
  public static class FilterOptions {
    public Object hasText;
    public Object hasNotText;
    public Locator has;
    public Locator hasNot;
    public Boolean visible;

    /** Keep matches whose text contains this (case-insensitive). */
    public FilterOptions setHasText(String text) {
      this.hasText = text;
      return this;
    }

    public FilterOptions setHasText(Pattern text) {
      this.hasText = text;
      return this;
    }

    /** Drop matches whose text contains this. */
    public FilterOptions setHasNotText(String text) {
      this.hasNotText = text;
      return this;
    }

    public FilterOptions setHasNotText(Pattern text) {
      this.hasNotText = text;
      return this;
    }

    /** Keep matches that contain an element {@code has} matches. */
    public FilterOptions setHas(Locator has) {
      this.has = has;
      return this;
    }

    /** Drop matches that contain an element {@code hasNot} matches. */
    public FilterOptions setHasNot(Locator hasNot) {
      this.hasNot = hasNot;
      return this;
    }

    /** Keep only visible (true) or only hidden (false) matches. */
    public FilterOptions setVisible(boolean visible) {
      this.visible = visible;
      return this;
    }

    FilterSpec spec() {
      FilterSpec f = new FilterSpec();
      f.hasText = hasText == null ? null : TextMatch.of(hasText);
      f.hasNotText = hasNotText == null ? null : TextMatch.of(hasNotText);
      f.has = has == null ? null : has.chain;
      f.hasNot = hasNot == null ? null : hasNot.chain;
      f.visible = visible;
      return f;
    }
  }

  /** Only the matches that pass {@code options}. */
  public Locator filter(FilterOptions options) {
    FilterSpec f = options.spec();
    return with(chain.withLast(s -> s.filters.add(f)));
  }

  /** Matches of both this and {@code other}. */
  public Locator and(Locator other) {
    return with(Chain.of(Query.and(chain, other.chain)));
  }

  /** Matches of this or {@code other}. */
  public Locator or(Locator other) {
    return with(Chain.of(Query.or(chain, other.chain)));
  }

  /** Elements inside this one's matches that {@code selector} finds. */
  public Locator locator(String selector) {
    return with(chain.thenAll(Selector.steps(selector)));
  }

  public Locator locator(String selector, Page.LocatorOptions options) {
    Locator l = locator(selector);
    return options == null || options.isEmpty() ? l : l.filter(options.filter());
  }

  /** Elements inside this one's matches that {@code inner} finds. */
  public Locator locator(Locator inner) {
    return with(chain.thenAll(inner.chain));
  }

  /** Locators in the document of the iframe this locator matches. */
  public FrameLocator contentFrame() {
    return new FrameLocator(this);
  }

  /** Locators inside the iframe {@code selector} matches inside this one. */
  public FrameLocator frameLocator(String selector) {
    return new FrameLocator(locator(selector));
  }

  /** The iframe's document as a locator chain step. */
  Locator inside() {
    return with(chain.then(new Step(Query.frame())));
  }

  private Locator then(Query q) {
    return with(chain.then(new Step(q)));
  }

  public Locator getByRole(AriaRole role) {
    return then(Page.roleQuery(role, null));
  }

  public Locator getByRole(AriaRole role, Page.GetByRoleOptions options) {
    return then(Page.roleQuery(role, options));
  }

  public Locator getByText(String text) {
    return then(Page.textQuery(text, null));
  }

  public Locator getByText(Pattern text) {
    return then(Page.textQuery(text, null));
  }

  public Locator getByText(String text, Page.GetByTextOptions options) {
    return then(Page.textQuery(text, options.exact));
  }

  public Locator getByLabel(String text) {
    return then(Page.labelQuery(text, null));
  }

  public Locator getByLabel(Pattern text) {
    return then(Page.labelQuery(text, null));
  }

  public Locator getByLabel(String text, Page.GetByLabelOptions options) {
    return then(Page.labelQuery(text, options.exact));
  }

  public Locator getByPlaceholder(String text) {
    return then(Page.attrQuery("getByPlaceholder", "placeholder", text, null));
  }

  public Locator getByPlaceholder(Pattern text) {
    return then(Page.attrQuery("getByPlaceholder", "placeholder", text, null));
  }

  public Locator getByAltText(String text) {
    return then(Page.attrQuery("getByAltText", "alt", text, null));
  }

  public Locator getByAltText(Pattern text) {
    return then(Page.attrQuery("getByAltText", "alt", text, null));
  }

  public Locator getByTitle(String text) {
    return then(Page.attrQuery("getByTitle", "title", text, null));
  }

  public Locator getByTitle(Pattern text) {
    return then(Page.attrQuery("getByTitle", "title", text, null));
  }

  public Locator getByTestId(String testId) {
    return then(Query.attr("getByTestId", page.testIdAttribute, TextMatch.of(testId), true));
  }

  public Locator getByTestId(Pattern testId) {
    return then(Query.attr("getByTestId", page.testIdAttribute, TextMatch.of(testId), true));
  }

  // --- engine calls -------------------------------------------------------

  private List<Object> steps() {
    try {
      return chain.wireChecked();
    } catch (Chain.WireError e) {
      throw new TestsurferException(ErrorKind.PAGE, e.getMessage());
    }
  }

  Engine.LocateRequest request(String op, Object args) {
    return new Engine.LocateRequest(steps(), op, args);
  }

  TestsurferException strictError(String api, Engine.LocateReply r) {
    List<String> list = new ArrayList<>();
    for (int i = 0; i < r.strict.size(); i++) {
      list.add("    " + (i + 1) + ") " + r.strict.get(i));
    }
    return new TestsurferException(
        ErrorKind.STRICT_MODE,
        api + ": Error: strict mode violation: " + this + " resolved to " + (r.n == null ? 0 : r.n) + " elements:\n" + String.join("\n", list) + "\n");
  }

  /** The value of a waited-on reply, or the error Playwright gives for it. */
  private Object settled(String api, double budget, Engine.LocateReply r) {
    if (r.is("strict")) {
      throw strictError(api, r);
    }
    if (r.is("ok")) {
      return r.v;
    }
    String why = r.why == null ? "" : "\n  - " + r.why;
    throw TestsurferException.timeout(api + ": Timeout " + (long) budget + "ms exceeded.\nCall log:\n  - waiting for " + this + why);
  }

  /** Wait for one element and run {@code op} on it, as the daemon judges it ready. */
  private Object waitOne(String api, String op, Object args, Double timeout, String func) {
    double budget = timeout(timeout);
    Engine.LocateRequest req = request(op, args);
    Engine.LocateReply r = page.locateWaiting(req, budget, func, null);
    return settled(api, budget, r);
  }

  /** One-element op, no waiting; {@code NONE} when nothing matches. */
  private Object peek(String api, String op, Object args) {
    Engine.LocateReply r = page.locate(request(op, args), new Engine.LocateOptions());
    if (r.is("strict")) {
      throw strictError(api, r);
    }
    return r.is("none") ? NONE : r.v;
  }

  private static final Object NONE = new Object();

  /** An op over all current matches. */
  private Object many(String op, Object args, String func) {
    Engine.LocateOptions opts = new Engine.LocateOptions();
    opts.func = func;
    return page.locate(request(op, args).many(), opts).v;
  }

  // --- actions ------------------------------------------------------------

  /** Options of {@code click} and {@code dblclick}. */
  public static class ClickOptions {
    public MouseButton button;
    public Integer clickCount;
    public List<KeyboardModifier> modifiers;
    public Position position;
    public boolean force;
    public boolean trial;
    public Double timeout;

    public ClickOptions setButton(MouseButton button) {
      this.button = button;
      return this;
    }

    /** 2 for a double click. */
    public ClickOptions setClickCount(int clickCount) {
      this.clickCount = clickCount;
      return this;
    }

    public ClickOptions setModifiers(List<KeyboardModifier> modifiers) {
      this.modifiers = modifiers;
      return this;
    }

    /** Where to click, relative to the element's top left corner. */
    public ClickOptions setPosition(double x, double y) {
      this.position = new Position(x, y);
      return this;
    }

    public ClickOptions setPosition(Position position) {
      this.position = position;
      return this;
    }

    /** Skip the actionability checks. */
    public ClickOptions setForce(boolean force) {
      this.force = force;
      return this;
    }

    /** Wait for the element and stop before clicking. */
    public ClickOptions setTrial(boolean trial) {
      this.trial = trial;
      return this;
    }

    public ClickOptions setTimeout(double ms) {
      this.timeout = ms;
      return this;
    }
  }

  static String modifierWire(KeyboardModifier m) {
    boolean mac = System.getProperty("os.name", "").toLowerCase(Locale.ROOT).contains("mac");
    switch (m) {
      case CONTROLORMETA:
        return mac ? "meta" : "ctrl";
      case CONTROL:
        return "ctrl";
      default:
        return m.name().toLowerCase(Locale.ROOT);
    }
  }

  /**
   * Click the element with trusted native input: vibesurfer waits for it,
   * clicks, lets focus settle, and clicks again if a re-render swallowed the click.
   */
  public void click() {
    click(new ClickOptions());
  }

  public void click(ClickOptions options) {
    Map<String, Object> point =
        Json.obj("position", options.position == null ? null : Json.obj("x", options.position.x, "y", options.position.y), "force", options.force);
    double budget = timeout(options.timeout);
    if (options.trial) {
      waitOne("locator.click", "clickPoint", point, options.timeout, null);
      return;
    }
    Map<String, Object> click = Json.obj("mode", page.modeName());
    if (options.button == MouseButton.RIGHT) {
      click.put("button", "right");
    } else if (options.button == MouseButton.MIDDLE) {
      click.put("button", "middle");
    }
    if (options.clickCount != null && options.clickCount > 1) {
      click.put("count", Math.min(options.clickCount, 3));
    }
    if (options.modifiers != null && !options.modifiers.isEmpty()) {
      List<String> mods = new ArrayList<>();
      for (KeyboardModifier m : options.modifiers) {
        mods.add(modifierWire(m));
      }
      click.put("modifiers", String.join(",", mods));
    }
    Engine.LocateRequest req = request("clickPoint", point);
    Engine.LocateReply r;
    try {
      r = page.locateWaiting(req, budget, null, click);
    } catch (TestsurferException e) {
      // A popup's own Close button: the click closed the page under it.
      if (page.closedByItself(e)) {
        return;
      }
      throw e;
    }
    settled("locator.click", budget, r);
  }

  public void dblclick() {
    click(new ClickOptions().setClickCount(2));
  }

  public void dblclick(ClickOptions options) {
    click(options.setClickCount(2));
  }

  /** Move the pointer over the element with trusted input. */
  public void hover() {
    Object pt = waitOne("locator.hover", "clickPoint", Json.obj("enabled", false), null, null);
    Object xv = Json.get(pt, "x");
    Object yv = Json.get(pt, "y");
    page.mouseMove(xv instanceof Number ? ((Number) xv).doubleValue() : 0, yv instanceof Number ? ((Number) yv).doubleValue() : 0);
  }

  /** Replace the field's value (inputs, textareas, contenteditable). */
  public void fill(String value) {
    waitOne("locator.fill", "fill", Json.obj("value", value), null, null);
  }

  public void clear() {
    fill("");
  }

  /** Focus the element, then type with trusted per-character key events, for editors that ignore {@code fill}. */
  public void pressSequentially(String text) {
    waitOne("locator.pressSequentially", "focus", Json.obj(), null, null);
    page.typeTrusted(text);
  }

  /** Focus the element and press a key or chord: {@code Enter}, {@code Control+A}. */
  public void press(String key) {
    waitOne("locator.press", "press", Json.obj("key", key), null, null);
  }

  public void focus() {
    waitOne("locator.focus", "focus", Json.obj(), null, null);
  }

  public void blur() {
    waitOne("locator.blur", "blur", Json.obj(), null, null);
  }

  /** Check or uncheck a checkbox or radio by clicking it. */
  public void setChecked(boolean checked) {
    Object state = waitOne("locator.setChecked", "checked", Json.obj(), null, null);
    if (Boolean.valueOf(checked).equals(state)) {
      return;
    }
    click();
    // The click's events may still be on their way to the page (WebKitGTK sends
    // each once the last is acknowledged), so give the state a moment to change.
    long deadline = System.nanoTime() + 1_000_000_000L;
    while (true) {
      Object v = peek("locator.setChecked", "checked", Json.obj());
      if (v == NONE || Boolean.valueOf(checked).equals(v)) {
        return;
      }
      if (System.nanoTime() >= deadline) {
        throw new TestsurferException(ErrorKind.PAGE, "Clicking the checkbox did not change its state");
      }
      Tasks.sleep(10);
    }
  }

  public void check() {
    setChecked(true);
  }

  public void uncheck() {
    setChecked(false);
  }

  /** Select the options whose value or label is {@code value}. Returns the selected values. */
  public List<String> selectOption(String value) {
    return selectOption(new String[] {value});
  }

  /** Select the options whose value or label is one of {@code values}; an empty array deselects all. */
  public List<String> selectOption(String[] values) {
    List<Object> wanted = new ArrayList<>();
    for (String v : values) {
      wanted.add(Json.obj("valueOrLabel", v));
    }
    return select(wanted);
  }

  public List<String> selectOption(SelectOption option) {
    return selectOption(new SelectOption[] {option});
  }

  public List<String> selectOption(SelectOption[] options) {
    List<Object> wanted = new ArrayList<>();
    for (SelectOption o : options) {
      if (o.value != null) {
        wanted.add(Json.obj("value", o.value));
      } else if (o.label != null) {
        wanted.add(Json.obj("label", o.label));
      } else if (o.index != null) {
        wanted.add(Json.obj("index", o.index));
      }
    }
    return select(wanted);
  }

  private List<String> select(List<Object> wanted) {
    Object r = waitOne("locator.selectOption", "selectOption", Json.obj("values", wanted), null, null);
    List<String> out = new ArrayList<>();
    List<Object> vals = Json.asList(Json.get(r, "values"));
    if (vals != null) {
      for (Object v : vals) {
        out.add(String.valueOf(v));
      }
    }
    return out;
  }

  /** MIME type by file extension, as Playwright guesses it for a path. */
  static String mimeOf(Path p) {
    String n = p.getFileName() == null ? "" : p.getFileName().toString();
    int dot = n.lastIndexOf('.');
    String ext = dot < 0 ? "" : n.substring(dot + 1).toLowerCase(Locale.ROOT);
    switch (ext) {
      case "txt":
        return "text/plain";
      case "html":
      case "htm":
        return "text/html";
      case "css":
        return "text/css";
      case "js":
        return "text/javascript";
      case "json":
        return "application/json";
      case "png":
        return "image/png";
      case "jpg":
      case "jpeg":
        return "image/jpeg";
      case "gif":
        return "image/gif";
      case "svg":
        return "image/svg+xml";
      case "pdf":
        return "application/pdf";
      case "webp":
        return "image/webp";
      case "csv":
        return "text/csv";
      case "zip":
        return "application/zip";
      default:
        return "application/octet-stream";
    }
  }

  static FilePayload payloadOf(Path p, String api, boolean guessMime) {
    try {
      return new FilePayload(p.getFileName().toString(), guessMime ? mimeOf(p) : "", Files.readAllBytes(p));
    } catch (IOException e) {
      throw TestsurferException.usage(api + ": " + p + ": " + e.getMessage());
    }
  }

  /** Set the file of an {@code <input type=file>}. */
  public void setInputFiles(Path file) {
    setInputFiles(new Path[] {file});
  }

  public void setInputFiles(Path[] files) {
    FilePayload[] list = new FilePayload[files.length];
    for (int i = 0; i < files.length; i++) {
      list[i] = payloadOf(files[i], "locator.setInputFiles", true);
    }
    setInputFiles(list);
  }

  public void setInputFiles(FilePayload file) {
    setInputFiles(new FilePayload[] {file});
  }

  /** Set the files of an {@code <input type=file>}; an empty array clears it. */
  public void setInputFiles(FilePayload[] files) {
    List<Object> payload = new ArrayList<>();
    for (FilePayload f : files) {
      payload.add(Json.obj("name", f.name, "mimeType", f.mimeType, "b64", Base64.getEncoder().encodeToString(f.buffer)));
    }
    waitOne("locator.setInputFiles", "setFiles", Json.obj("files", payload), null, null);
  }

  /** Select the element's text (inputs and contenteditable). */
  public void selectText() {
    waitOne("locator.selectText", "selectText", Json.obj(), null, null);
  }

  /** Fire a DOM event on the element, e.g. {@code click} or {@code input}. */
  public void dispatchEvent(String type) {
    dispatchEvent(type, null);
  }

  public void dispatchEvent(String type, Object eventInit) {
    waitOne("locator.dispatchEvent", "dispatch", Json.obj("type", type, "init", eventInit), null, null);
  }

  public void scrollIntoViewIfNeeded() {
    waitOne("locator.scrollIntoViewIfNeeded", "scroll", Json.obj(), null, null);
  }

  /** Drag this element onto {@code target} with trusted pointer input. */
  public void dragTo(Locator target) {
    BoundingBox from = boundingBox();
    if (from == null) {
      throw TestsurferException.timeout("locator.dragTo: " + this + " is not rendered");
    }
    BoundingBox to = target.boundingBox();
    if (to == null) {
      throw TestsurferException.timeout("locator.dragTo: " + target + " is not rendered");
    }
    page.mouseDrag(from.x + from.width / 2, from.y + from.height / 2, to.x + to.width / 2, to.y + to.height / 2);
  }

  /** Options of {@code waitFor}. */
  public static class WaitForOptions {
    public WaitForSelectorState state;
    public Double timeout;

    public WaitForOptions setState(WaitForSelectorState state) {
      this.state = state;
      return this;
    }

    public WaitForOptions setTimeout(double ms) {
      this.timeout = ms;
      return this;
    }
  }

  /** Wait until the element is visible. */
  public void waitFor() {
    waitFor(new WaitForOptions());
  }

  /** Wait until the matches are attached, detached, visible (default) or hidden. */
  public void waitFor(WaitForOptions options) {
    double budget = timeout(options.timeout);
    String state = options.state == null ? "visible" : options.state.name().toLowerCase(Locale.ROOT);
    Engine.LocateRequest req = request("waitState", Json.obj("state", state)).many();
    Engine.LocateReply r = page.locateWaiting(req, budget, null, null);
    if (r.is("strict")) {
      throw strictError("locator.waitFor", r);
    }
    if (r.is("ok")) {
      return;
    }
    throw TestsurferException.timeout(
        "locator.waitFor: Timeout " + (long) budget + "ms exceeded.\nCall log:\n  - waiting for " + this + " to be " + state);
  }

  // --- reading ------------------------------------------------------------

  Object read(String api, String op, Object args) {
    return waitOne(api, op, args, null, null);
  }

  private String readString(String api, String op, Object args) {
    Object v = read(api, op, args);
    if (v != null && !(v instanceof String)) {
      throw new TestsurferException(ErrorKind.DAEMON, api + ": unexpected value: " + Json.stringify(v));
    }
    return (String) v;
  }

  private boolean readBool(String api, String op) {
    Object v = read(api, op, Json.obj());
    if (!(v instanceof Boolean)) {
      throw new TestsurferException(ErrorKind.DAEMON, api + ": unexpected value: " + Json.stringify(v));
    }
    return (Boolean) v;
  }

  public String textContent() {
    return readString("locator.textContent", "text", Json.obj());
  }

  public String innerText() {
    return readString("locator.innerText", "innerText", Json.obj());
  }

  public String innerHTML() {
    return readString("locator.innerHTML", "innerHTML", Json.obj());
  }

  /** The attribute's value, or null when the element has none. */
  public String getAttribute(String name) {
    return readString("locator.getAttribute", "attr", Json.obj("name", name));
  }

  public String inputValue() {
    return readString("locator.inputValue", "value", Json.obj());
  }

  public boolean isChecked() {
    return readBool("locator.isChecked", "checked");
  }

  public boolean isDisabled() {
    return readBool("locator.isDisabled", "disabled");
  }

  public boolean isEnabled() {
    return !isDisabled();
  }

  public boolean isEditable() {
    return readBool("locator.isEditable", "editable");
  }

  public boolean isFocused() {
    return readBool("locator.isFocused", "focused");
  }

  /** Whether the element is visible right now (no waiting). */
  public boolean isVisible() {
    Object v = peek("locator.isVisible", "visible", Json.obj());
    return Boolean.TRUE.equals(v);
  }

  public boolean isHidden() {
    return !isVisible();
  }

  /** The number of current matches (no waiting). */
  public int count() {
    try {
      Engine.LocateReply r = page.locate(request("count", Json.obj()).many(), new Engine.LocateOptions());
      return r.n == null ? 0 : r.n.intValue();
    } catch (TestsurferException e) {
      // A navigation under the query: nothing matched in that document.
      if (e.kind() == ErrorKind.CONTEXT_DESTROYED) {
        return 0;
      }
      throw e;
    }
  }

  /** One locator per current match, in document order (no waiting). */
  public List<Locator> all() {
    int n = count();
    List<Locator> out = new ArrayList<>();
    for (int i = 0; i < n; i++) {
      out.add(nth(i));
    }
    return out;
  }

  private static List<String> strings(Object v) {
    List<String> out = new ArrayList<>();
    List<Object> l = Json.asList(v);
    if (l != null) {
      for (Object x : l) {
        out.add(x == null ? null : String.valueOf(x));
      }
    }
    return out;
  }

  public List<String> allTextContents() {
    return strings(many("texts", Json.obj(), null));
  }

  public List<String> allInnerTexts() {
    return strings(many("innerTexts", Json.obj(), null));
  }

  /** The element's box, or null when it is not rendered. */
  public BoundingBox boundingBox() {
    Object v = read("locator.boundingBox", "box", Json.obj());
    if (v == null) {
      return null;
    }
    return new BoundingBox(num(Json.get(v, "x")), num(Json.get(v, "y")), num(Json.get(v, "width")), num(Json.get(v, "height")));
  }

  private static double num(Object v) {
    return v instanceof Number ? ((Number) v).doubleValue() : 0;
  }

  /** Call {@code expression(element)} in the page and return its result. */
  public Object evaluate(String expression) {
    return evaluate(expression, null);
  }

  /** Call {@code expression(element, arg)} in the page and return its result. */
  public Object evaluate(String expression, Object arg) {
    return waitOne("locator.evaluate", "eval", Json.obj("arg", Serialize.encode(arg)), null, expression);
  }

  /** Call {@code expression(elements, arg)} with every match and return its result. */
  public Object evaluateAll(String expression) {
    return evaluateAll(expression, null);
  }

  public Object evaluateAll(String expression, Object arg) {
    return many("evalAll", Json.obj("arg", Serialize.encode(arg)), expression);
  }

  /** A PNG of the element, scrolled into view first. */
  public byte[] screenshot() {
    return screenshot(null);
  }

  /** A PNG of the element; with {@code path}, also written there. */
  public byte[] screenshot(Path path) {
    scrollIntoViewIfNeeded();
    BoundingBox b = boundingBox();
    if (b == null) {
      throw TestsurferException.timeout("locator.screenshot: " + this + " is not rendered");
    }
    Page.ScreenshotOptions o = new Page.ScreenshotOptions().setClip(b);
    if (path != null) {
      o.setPath(path);
    }
    return page.screenshot(o);
  }

  /** The element's accessibility subtree as template text, ready to paste into {@code matchesAriaSnapshot}. */
  public String ariaSnapshot() {
    Aria.Result got = Aria.call(page, this, null, 0);
    if (!got.found) {
      throw TestsurferException.timeout("locator.ariaSnapshot: " + this + " not found");
    }
    return got.text;
  }

  // --- normalize and drop ---------------------------------------------------

  private static boolean unique(Locator l) {
    try {
      return l.count() == 1;
    } catch (TestsurferException e) {
      return false;
    }
  }

  /**
   * The most readable locator that finds the same single element: by test id,
   * then by role and name, then by text; this one otherwise.
   */
  public Locator normalize() {
    try {
      String id = getAttribute(page.testIdAttribute);
      if (id != null) {
        Locator l = page.getByTestId(id);
        if (unique(l)) {
          return l;
        }
      }
    } catch (TestsurferException ignored) {
      // No test id to go by.
    }
    String role = "";
    String name = "";
    try {
      Object r = read("locator.normalize", "role", Json.obj());
      Object n = read("locator.normalize", "name", Json.obj());
      role = r instanceof String ? (String) r : "";
      name = n instanceof String ? (String) n : "";
    } catch (TestsurferException ignored) {
      // No role to go by.
    }
    if (!role.isEmpty() && !name.isEmpty() && !role.equals("text")) {
      RoleSpec s = new RoleSpec();
      s.name = TextMatch.text(name);
      s.exact = true;
      Locator l = new Locator(page, Chain.of(Query.role(role, s)));
      if (unique(l)) {
        return l;
      }
    }
    String text = "";
    try {
      String t = textContent();
      text = t == null ? "" : t.trim();
    } catch (TestsurferException ignored) {
      // No text to go by.
    }
    if (!text.isEmpty()) {
      Locator l = page.getByText(text, new Page.GetByTextOptions().setExact(true));
      if (unique(l)) {
        return l;
      }
    }
    return this;
  }

  /** Options of {@code drop}: files and strings, as a native drag from another application delivers them. */
  public static class DropOptions {
    public final List<Path> files = new ArrayList<>();
    public final List<FilePayload> payloads = new ArrayList<>();
    /** MIME type to string. */
    public final Map<String, String> data = new java.util.LinkedHashMap<>();

    public DropOptions setFiles(Path... files) {
      this.files.addAll(List.of(files));
      return this;
    }

    public DropOptions setFiles(FilePayload... files) {
      this.payloads.addAll(List.of(files));
      return this;
    }

    public DropOptions setData(String mimeType, String value) {
      this.data.put(mimeType, value);
      return this;
    }
  }

  /** Drop files and strings on the element as a native drag from another application. */
  public void drop(DropOptions options) {
    BoundingBox b = boundingBox();
    if (b == null) {
      throw TestsurferException.timeout("locator.drop: " + this + " is not rendered");
    }
    double x = b.x + b.width / 2;
    double y = b.y + b.height / 2;
    Path dir = null;
    List<String> paths = new ArrayList<>();
    for (Path p : options.files) {
      paths.add(p.toAbsolutePath().toString());
    }
    try {
      if (!options.payloads.isEmpty()) {
        dir = Files.createTempDirectory("testsurfer-drop-");
        for (FilePayload f : options.payloads) {
          Path p = dir.resolve(f.name);
          Files.write(p, f.buffer);
          paths.add(p.toString());
        }
      }
    } catch (IOException e) {
      throw TestsurferException.usage("locator.drop: " + e.getMessage());
    }
    List<Object> data = new ArrayList<>();
    for (Map.Entry<String, String> e : options.data.entrySet()) {
      data.add(List.of(e.getKey(), e.getValue()));
    }
    String payload = Json.stringify(Json.obj("files", paths, "data", data));
    String pageId = page.ensureOpen();
    WireRequest req =
        new WireRequest("vs_drop")
            .arg(pageId)
            .arg(Page.fmtNum(x))
            .arg(Page.fmtNum(y))
            .arg(Base64.getEncoder().encodeToString(payload.getBytes(StandardCharsets.UTF_8)))
            .flag("session", page.sessionId);
    Wire.Response got;
    try {
      got = page.wire.call(req);
    } finally {
      if (dir != null) {
        deleteTree(dir);
      }
    }
    if (got.body.isEmpty() || !got.body.get(0).equals("accepted")) {
      throw TestsurferException.usage("locator.drop: the page did not accept the drop");
    }
  }

  static void deleteTree(Path dir) {
    try (var walk = Files.walk(dir)) {
      walk.sorted(java.util.Comparator.reverseOrder()).forEach(p -> p.toFile().delete());
    } catch (IOException ignored) {
      // Best effort.
    }
  }
}
