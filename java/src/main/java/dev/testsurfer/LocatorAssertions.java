package dev.testsurfer;

import dev.testsurfer.options.AriaRole;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.function.Function;
import java.util.regex.Pattern;

/**
 * Web-first assertions on a locator. Each matcher sends vibesurfer a read and
 * a test; the daemon polls until the assertion holds or the timeout passes,
 * and a failure prints Playwright's message.
 *
 * <pre>{@code
 * assertThat(page.locator("#status")).hasText("Saved");
 * assertThat(page.locator("li")).not().hasCount(0);
 * assertThat(page.locator("h1")).hasText(Pattern.compile("^Welcome"));
 * }</pre>
 */
public final class LocatorAssertions {
  private final Locator locator;
  private final boolean negated;
  private final String message;

  LocatorAssertions(Locator locator, boolean negated, String message) {
    this.locator = locator;
    this.negated = negated;
    this.message = message;
  }

  /** The opposite assertion. */
  public LocatorAssertions not() {
    return new LocatorAssertions(locator, !negated, message);
  }

  /** A message printed above the failure. */
  public LocatorAssertions withMessage(String message) {
    return new LocatorAssertions(locator, negated, message);
  }

  /** The time an assertion polls: {@code setTimeout} milliseconds, else the default. */
  public static class TimeoutOptions<S extends TimeoutOptions<S>> {
    public Double timeout;

    @SuppressWarnings("unchecked")
    public S setTimeout(double ms) {
      this.timeout = ms;
      return (S) this;
    }
  }

  public static class IsAttachedOptions extends TimeoutOptions<IsAttachedOptions> {
    public Boolean attached;

    public IsAttachedOptions setAttached(boolean attached) {
      this.attached = attached;
      return this;
    }
  }

  public static class IsCheckedOptions extends TimeoutOptions<IsCheckedOptions> {
    public Boolean checked;

    public IsCheckedOptions setChecked(boolean checked) {
      this.checked = checked;
      return this;
    }
  }

  public static class IsDisabledOptions extends TimeoutOptions<IsDisabledOptions> {}

  public static class IsEditableOptions extends TimeoutOptions<IsEditableOptions> {
    public Boolean editable;

    public IsEditableOptions setEditable(boolean editable) {
      this.editable = editable;
      return this;
    }
  }

  public static class IsEmptyOptions extends TimeoutOptions<IsEmptyOptions> {}

  public static class IsEnabledOptions extends TimeoutOptions<IsEnabledOptions> {
    public Boolean enabled;

    public IsEnabledOptions setEnabled(boolean enabled) {
      this.enabled = enabled;
      return this;
    }
  }

  public static class IsFocusedOptions extends TimeoutOptions<IsFocusedOptions> {}

  public static class IsHiddenOptions extends TimeoutOptions<IsHiddenOptions> {}

  public static class IsVisibleOptions extends TimeoutOptions<IsVisibleOptions> {
    public Boolean visible;

    public IsVisibleOptions setVisible(boolean visible) {
      this.visible = visible;
      return this;
    }
  }

  public static class IsInViewportOptions extends TimeoutOptions<IsInViewportOptions> {
    public Double ratio;

    /** The share of the element (0 to 1) that must be in the viewport. */
    public IsInViewportOptions setRatio(double ratio) {
      this.ratio = ratio;
      return this;
    }
  }

  public static class HasTextOptions extends TimeoutOptions<HasTextOptions> {
    public Boolean ignoreCase;
    public boolean useInnerText;

    public HasTextOptions setIgnoreCase(boolean ignoreCase) {
      this.ignoreCase = ignoreCase;
      return this;
    }

    /** Compare {@code innerText} instead of {@code textContent}. */
    public HasTextOptions setUseInnerText(boolean useInnerText) {
      this.useInnerText = useInnerText;
      return this;
    }
  }

  public static class ContainsTextOptions extends TimeoutOptions<ContainsTextOptions> {
    public Boolean ignoreCase;
    public boolean useInnerText;

    public ContainsTextOptions setIgnoreCase(boolean ignoreCase) {
      this.ignoreCase = ignoreCase;
      return this;
    }

    public ContainsTextOptions setUseInnerText(boolean useInnerText) {
      this.useInnerText = useInnerText;
      return this;
    }
  }

  public static class HasAttributeOptions extends TimeoutOptions<HasAttributeOptions> {}

  public static class HasClassOptions extends TimeoutOptions<HasClassOptions> {}

  public static class ContainsClassOptions extends TimeoutOptions<ContainsClassOptions> {}

  public static class HasCountOptions extends TimeoutOptions<HasCountOptions> {}

  public static class HasCSSOptions extends TimeoutOptions<HasCSSOptions> {}

  public static class HasIdOptions extends TimeoutOptions<HasIdOptions> {}

  public static class HasJSPropertyOptions extends TimeoutOptions<HasJSPropertyOptions> {}

  public static class HasRoleOptions extends TimeoutOptions<HasRoleOptions> {}

  public static class HasAccessibleNameOptions extends TimeoutOptions<HasAccessibleNameOptions> {}

  public static class HasAccessibleDescriptionOptions extends TimeoutOptions<HasAccessibleDescriptionOptions> {}

  public static class HasValueOptions extends TimeoutOptions<HasValueOptions> {}

  public static class HasValuesOptions extends TimeoutOptions<HasValuesOptions> {}

  public static class MatchesAriaSnapshotOptions extends TimeoutOptions<MatchesAriaSnapshotOptions> {}

  // --- machinery ----------------------------------------------------------

  private double budget(TimeoutOptions<?> o) {
    if (o != null && o.timeout != null) {
      return o.timeout;
    }
    Double d = PlaywrightAssertions.defaultTimeout;
    return d != null ? d : locator.page.expectTimeout;
  }

  Locator locator() {
    return locator;
  }

  boolean negated() {
    return negated;
  }

  double defaultBudget() {
    return budget(null);
  }

  private AssertionFailedError fail(Expect.Spec spec, double budget, Expect.Sample last, String error) {
    return new AssertionFailedError(Expect.render("locator", locator.toString(), spec, negated, budget, last, error, message));
  }

  /** Send the check, let the daemon poll it, and render a failure. */
  private void check(Expect.Spec spec, double budget, Object read, Object test, boolean missingOk, Function<Object, Expect.Sample> toSample) {
    long deadline = System.nanoTime() + (long) (budget * 1e6);
    Map<String, Object> args = Json.obj("read", read, "test", test, "missingOk", missingOk, "not", negated);
    Engine.LocateRequest req;
    try {
      req = locator.request("expect", args).many();
    } catch (TestsurferException e) {
      throw fail(spec, budget, null, (String) Expect.errorLine(e)[0]);
    }
    while (true) {
      double left = Math.max(1, (deadline - System.nanoTime()) / 1e6);
      Engine.LocateReply r;
      try {
        r = locator.page.locateWaiting(req, left, null, null);
      } catch (TestsurferException e) {
        Object[] line = Expect.errorLine(e);
        if ((Boolean) line[1] || System.nanoTime() >= deadline) {
          throw fail(spec, budget, null, (String) line[0]);
        }
        // Not fatal (a navigation under the call): wait on.
        Tasks.sleep(50);
        continue;
      }
      if (r.is("ok")) {
        return;
      }
      if (r.is("strict")) {
        throw fail(spec, budget, null, (String) Expect.errorLine(locator.strictError("expect." + spec.name, r))[0]);
      }
      Object s = r.sample;
      boolean found = Json.getBool(s, "found");
      if (!found && !Json.getBool(s, "missingOk")) {
        throw fail(spec, budget, new Expect.Sample(), null);
      }
      Expect.Sample out = toSample.apply(s);
      String p = Json.getString(s, "p");
      if (out.log == null && p != null) {
        out.log = new ArrayList<>();
        out.log.add("locator resolved to " + p);
      }
      throw fail(spec, budget, out, null);
    }
  }

  private static Object r(Object sample) {
    return Json.get(sample, "r");
  }

  private static Expect.Sample quoted(Object sample) {
    Object v = r(sample);
    return Expect.Sample.of(Json.quote(v instanceof String ? (String) v : ""));
  }

  /** A boolean element state: passes when {@code op} reads {@code want}. */
  private void state(String name, String yes, String no, String op, boolean want, TimeoutOptions<?> o) {
    Expect.Spec spec = new Expect.Spec(name, "", want ? yes : no);
    check(spec, budget(o), Json.obj("op", op), Json.obj("t", "eq", "v", want), false, s -> Expect.Sample.of(Boolean.TRUE.equals(r(s)) ? yes : no));
  }

  // --- states -------------------------------------------------------------

  public void isVisible() {
    isVisible(new IsVisibleOptions());
  }

  public void isVisible(IsVisibleOptions o) {
    if (o.visible != null && !o.visible) {
      visibility(false, o);
      return;
    }
    visibility(true, o);
  }

  public void isHidden() {
    isHidden(new IsHiddenOptions());
  }

  public void isHidden(IsHiddenOptions o) {
    visibility(false, o);
  }

  private void visibility(boolean visible, TimeoutOptions<?> o) {
    Expect.Spec spec = visible ? new Expect.Spec("toBeVisible", "", "visible") : new Expect.Spec("toBeHidden", "", "hidden");
    boolean missingOk = visible ? negated : !negated;
    check(
        spec,
        budget(o),
        Json.obj("op", "visible"),
        Json.obj("t", "eq", "v", visible),
        missingOk,
        s -> {
          Expect.Sample out = Expect.Sample.of(Boolean.TRUE.equals(r(s)) ? "visible" : "hidden");
          out.found = Json.getBool(s, "found");
          return out;
        });
  }

  public void isAttached() {
    isAttached(new IsAttachedOptions());
  }

  public void isAttached(IsAttachedOptions o) {
    if (o.attached != null && !o.attached) {
      IsAttachedOptions flip = new IsAttachedOptions();
      flip.timeout = o.timeout;
      not().isAttached(flip);
      return;
    }
    Expect.Spec spec = new Expect.Spec("toBeAttached", "", "attached");
    check(
        spec,
        budget(o),
        Json.obj("op", "count", "many", true),
        Json.obj("t", "attached", "v", true),
        false,
        s -> {
          Long n = Json.getLong(s, "n");
          return Expect.Sample.of(n != null && n > 0 ? "attached" : "detached");
        });
  }

  public void isChecked() {
    isChecked(new IsCheckedOptions());
  }

  public void isChecked(IsCheckedOptions o) {
    boolean want = o.checked == null || o.checked;
    Expect.Spec spec = new Expect.Spec("toBeChecked", want ? "" : "{ checked: false }", want ? "checked" : "unchecked");
    check(
        spec,
        budget(o),
        Json.obj("op", "checkedMixed"),
        Json.obj("t", "checked", "want", want),
        false,
        s -> {
          Object c = Json.get(r(s), "c");
          if (c instanceof Boolean) {
            return Expect.Sample.of((Boolean) c ? "checked" : "unchecked");
          }
          return new Expect.Sample();
        });
  }

  public void isDisabled() {
    isDisabled(new IsDisabledOptions());
  }

  public void isDisabled(IsDisabledOptions o) {
    state("toBeDisabled", "disabled", "enabled", "disabled", true, o);
  }

  public void isEnabled() {
    isEnabled(new IsEnabledOptions());
  }

  public void isEnabled(IsEnabledOptions o) {
    if (o.enabled != null && !o.enabled) {
      state("toBeDisabled", "disabled", "enabled", "disabled", true, o);
      return;
    }
    state("toBeEnabled", "disabled", "enabled", "disabled", false, o);
  }

  public void isEditable() {
    isEditable(new IsEditableOptions());
  }

  public void isEditable(IsEditableOptions o) {
    state("toBeEditable", "editable", "readOnly", "editable", o.editable == null || o.editable, o);
  }

  public void isFocused() {
    isFocused(new IsFocusedOptions());
  }

  public void isFocused(IsFocusedOptions o) {
    state("toBeFocused", "focused", "inactive", "focused", true, o);
  }

  public void isEmpty() {
    isEmpty(new IsEmptyOptions());
  }

  public void isEmpty(IsEmptyOptions o) {
    state("toBeEmpty", "empty", "notEmpty", "empty", true, o);
  }

  /** The element intersects the viewport (by at least the ratio when given). */
  public void isInViewport() {
    isInViewport(new IsInViewportOptions());
  }

  public void isInViewport(IsInViewportOptions o) {
    String arg = o.ratio == null ? "" : "{ ratio: " + Json.stringify(o.ratio) + " }";
    Expect.Spec spec = new Expect.Spec("toBeInViewport", arg, "in viewport");
    check(
        spec,
        budget(o),
        Json.obj("op", "inViewport"),
        Json.obj("t", "ratio", "min", o.ratio),
        false,
        s -> {
          Object v = r(s);
          return Expect.Sample.of("viewport ratio " + Json.stringify(v instanceof Number ? ((Number) v).doubleValue() : 0.0));
        });
  }

  // --- text ---------------------------------------------------------------

  /** The element's text equals {@code expected} (whitespace-normalized). */
  public void hasText(String expected) {
    text("toHaveText", TextMatch.text(expected), false, null, false, null);
  }

  public void hasText(Pattern expected) {
    text("toHaveText", TextMatch.of(expected), false, null, false, null);
  }

  public void hasText(String expected, HasTextOptions o) {
    text("toHaveText", TextMatch.text(expected), false, o.ignoreCase, o.useInnerText, o);
  }

  public void hasText(Pattern expected, HasTextOptions o) {
    text("toHaveText", TextMatch.of(expected), false, o.ignoreCase, o.useInnerText, o);
  }

  /** The matches' texts, one per element, in order. */
  public void hasText(String[] expected) {
    texts("toHaveText", matches(expected), false, null, false, null);
  }

  public void hasText(Pattern[] expected) {
    texts("toHaveText", matches(expected), false, null, false, null);
  }

  public void hasText(String[] expected, HasTextOptions o) {
    texts("toHaveText", matches(expected), false, o.ignoreCase, o.useInnerText, o);
  }

  /** The element's text contains {@code expected}. */
  public void containsText(String expected) {
    text("toContainText", TextMatch.text(expected), true, null, false, null);
  }

  public void containsText(Pattern expected) {
    text("toContainText", TextMatch.of(expected), true, null, false, null);
  }

  public void containsText(String expected, ContainsTextOptions o) {
    text("toContainText", TextMatch.text(expected), true, o.ignoreCase, o.useInnerText, o);
  }

  public void containsText(Pattern expected, ContainsTextOptions o) {
    text("toContainText", TextMatch.of(expected), true, o.ignoreCase, o.useInnerText, o);
  }

  /** Matches whose texts contain the expected ones, in order. */
  public void containsText(String[] expected) {
    texts("toContainText", matches(expected), true, null, false, null);
  }

  public void containsText(Pattern[] expected) {
    texts("toContainText", matches(expected), true, null, false, null);
  }

  public void containsText(String[] expected, ContainsTextOptions o) {
    texts("toContainText", matches(expected), true, o.ignoreCase, o.useInnerText, o);
  }

  private static List<TextMatch> matches(Object[] items) {
    List<TextMatch> out = new ArrayList<>();
    for (Object o : items) {
      out.add(TextMatch.of(o));
    }
    return out;
  }

  private void text(String name, TextMatch expected, boolean substring, Boolean ignoreCase, boolean innerText, TimeoutOptions<?> o) {
    Expect.Spec spec = new Expect.Spec(name, "expected", Expect.showText(expected));
    if (expected.isRegex()) {
      spec.labels("Expected pattern", "Received string");
    } else if (substring) {
      spec.labels("Expected substring", "Received string");
    }
    boolean isRe = expected.isRegex();
    check(
        spec,
        budget(o),
        Json.obj("op", innerText ? "innerText" : "elText"),
        Json.obj("t", "text", "e", expected.wirePlain(), "substring", substring, "ignoreCase", ignoreCase),
        false,
        s -> {
          Object v = r(s);
          String t = v instanceof String ? (String) v : "";
          return Expect.Sample.of(Json.quote(isRe ? t : Expect.normalize(t)));
        });
  }

  private void texts(String name, List<TextMatch> expected, boolean substring, Boolean ignoreCase, boolean innerText, TimeoutOptions<?> o) {
    Expect.Spec spec = new Expect.Spec(name, "expected", Expect.listJson(expected));
    List<Object> wire = new ArrayList<>();
    for (TextMatch t : expected) {
      wire.add(t.wirePlain());
    }
    check(
        spec,
        budget(o),
        Json.obj("op", innerText ? "innerTexts" : "elTexts", "many", true),
        Json.obj("t", "texts", "e", wire, "substring", substring, "ignoreCase", ignoreCase),
        false,
        s -> {
          List<String> got = strings(r(s));
          Expect.Sample out = Expect.arrayOut(expected, got, bools(Json.get(s, "m")), negated);
          out.log = Expect.resolvedLog(got.size());
          return out;
        });
  }

  private static List<String> strings(Object v) {
    List<String> out = new ArrayList<>();
    List<Object> l = Json.asList(v);
    if (l != null) {
      for (Object x : l) {
        out.add(x instanceof String ? (String) x : String.valueOf(x));
      }
    }
    return out;
  }

  private static List<Boolean> bools(Object v) {
    List<Boolean> out = new ArrayList<>();
    List<Object> l = Json.asList(v);
    if (l != null) {
      for (Object x : l) {
        out.add(Boolean.TRUE.equals(x));
      }
    }
    return out;
  }

  // --- values and attributes ------------------------------------------------

  /** The field's value equals {@code expected} exactly. */
  public void hasValue(String expected) {
    value(TextMatch.text(expected), null);
  }

  public void hasValue(Pattern expected) {
    value(TextMatch.of(expected), null);
  }

  public void hasValue(String expected, HasValueOptions o) {
    value(TextMatch.text(expected), o);
  }

  public void hasValue(Pattern expected, HasValueOptions o) {
    value(TextMatch.of(expected), o);
  }

  private void value(TextMatch expected, TimeoutOptions<?> o) {
    Expect.Spec spec = new Expect.Spec("toHaveValue", "expected", Expect.showText(expected));
    check(
        spec,
        budget(o),
        Json.obj("op", "value"),
        Json.obj("t", "text", "e", expected.wirePlain(), "normalize", false),
        false,
        s -> Expect.Sample.of(Expect.show(r(s))));
  }

  /** A multi-select's selected values. */
  public void hasValues(String[] expected) {
    values(matches(expected), null);
  }

  public void hasValues(Pattern[] expected) {
    values(matches(expected), null);
  }

  public void hasValues(String[] expected, HasValuesOptions o) {
    values(matches(expected), o);
  }

  private void values(List<TextMatch> expected, TimeoutOptions<?> o) {
    Expect.Spec spec = new Expect.Spec("toHaveValues", "expected", Expect.listJson(expected));
    List<Object> wire = new ArrayList<>();
    for (TextMatch t : expected) {
      wire.add(t.wirePlain());
    }
    check(
        spec,
        budget(o),
        Json.obj("op", "values"),
        Json.obj("t", "texts", "e", wire, "normalize", false),
        false,
        s -> {
          List<String> v = strings(r(s));
          // A one-element read carries no per-item matches; compare as shown.
          List<Boolean> m = new ArrayList<>();
          for (int i = 0; i < Math.min(v.size(), expected.size()); i++) {
            TextMatch e = expected.get(i);
            m.add(!e.isRegex() && e.text.equals(v.get(i)));
          }
          return Expect.arrayOut(expected, v, m, negated);
        });
  }

  /** The attribute is present. */
  public void hasAttribute(String name) {
    attribute(name, null, null);
  }

  /** The attribute equals {@code value}. */
  public void hasAttribute(String name, String value) {
    attribute(name, TextMatch.text(value), null);
  }

  public void hasAttribute(String name, Pattern value) {
    attribute(name, TextMatch.of(value), null);
  }

  public void hasAttribute(String name, String value, HasAttributeOptions o) {
    attribute(name, TextMatch.text(value), o);
  }

  public void hasAttribute(String name, Pattern value, HasAttributeOptions o) {
    attribute(name, TextMatch.of(value), o);
  }

  private void attribute(String name, TextMatch value, TimeoutOptions<?> o) {
    Expect.Spec spec;
    if (value == null) {
      spec = new Expect.Spec("toHaveAttribute", "expected", "have attribute");
    } else if (value.isRegex()) {
      spec = new Expect.Spec("toHaveAttribute", "expected", Expect.showText(value)).labels("Expected pattern", "Received string");
    } else {
      spec = new Expect.Spec("toHaveAttribute", "expected", Expect.showText(value));
    }
    Map<String, Object> test = Json.obj("t", "attr", "normalize", false);
    if (value != null) {
      test.put("e", value.wirePlain());
    }
    check(
        spec,
        budget(o),
        Json.obj("op", "attr", "args", Json.obj("name", name)),
        test,
        false,
        s -> {
          Object v = r(s);
          String got = v instanceof String ? (String) v : null;
          String received;
          if (value == null) {
            received = got != null ? "have attribute" : "not have attribute";
          } else if (got == null && value.isRegex()) {
            received = "\"\"";
          } else if (got == null && value.text.isEmpty()) {
            // null and "" print alike, so say that instead of a confusing "null".
            received = "serializes to the same string";
          } else if (got == null) {
            received = "null";
          } else {
            received = Json.quote(got);
          }
          return Expect.Sample.of(received);
        });
  }

  /** The class attribute equals {@code expected} (whitespace-normalized). */
  public void hasClass(String expected) {
    hasClass(TextMatch.text(expected), null);
  }

  public void hasClass(Pattern expected) {
    hasClass(TextMatch.of(expected), null);
  }

  public void hasClass(String expected, HasClassOptions o) {
    hasClass(TextMatch.text(expected), o);
  }

  public void hasClass(Pattern expected, HasClassOptions o) {
    hasClass(TextMatch.of(expected), o);
  }

  private void hasClass(TextMatch expected, TimeoutOptions<?> o) {
    Expect.Spec spec = new Expect.Spec("toHaveClass", "expected", Expect.showText(expected));
    if (expected.isRegex()) {
      spec.labels("Expected pattern", "Received string");
    }
    check(
        spec,
        budget(o),
        Json.obj("op", "attr", "args", Json.obj("name", "class")),
        Json.obj("t", "text", "e", expected.wirePlain()),
        false,
        LocatorAssertions::quoted);
  }

  /** Every class in {@code expected} (space-separated) is present. */
  public void containsClass(String expected) {
    containsClass(expected, null);
  }

  public void containsClass(String expected, ContainsClassOptions o) {
    Expect.Spec spec = new Expect.Spec("toContainClass", "expected", Json.quote(expected)).labels("Expected", "Received");
    check(
        spec,
        budget(o),
        Json.obj("op", "attr", "args", Json.obj("name", "class")),
        Json.obj("t", "classes", "e", expected),
        false,
        LocatorAssertions::quoted);
  }

  public void hasId(String expected) {
    hasId(TextMatch.text(expected), null);
  }

  public void hasId(Pattern expected) {
    hasId(TextMatch.of(expected), null);
  }

  public void hasId(String expected, HasIdOptions o) {
    hasId(TextMatch.text(expected), o);
  }

  private void hasId(TextMatch expected, TimeoutOptions<?> o) {
    Expect.Spec spec = new Expect.Spec("toHaveId", "expected", Expect.showText(expected));
    check(
        spec,
        budget(o),
        Json.obj("op", "attr", "args", Json.obj("name", "id")),
        Json.obj("t", "text", "e", expected.wirePlain(), "normalize", false),
        false,
        LocatorAssertions::quoted);
  }

  /** A computed style property equals {@code value}. */
  public void hasCSS(String name, String value) {
    css(name, TextMatch.text(value), null);
  }

  public void hasCSS(String name, Pattern value) {
    css(name, TextMatch.of(value), null);
  }

  public void hasCSS(String name, String value, HasCSSOptions o) {
    css(name, TextMatch.text(value), o);
  }

  private void css(String name, TextMatch value, TimeoutOptions<?> o) {
    Expect.Spec spec = new Expect.Spec("toHaveCSS", "expected", Expect.showText(value));
    check(
        spec,
        budget(o),
        Json.obj("op", "css", "args", Json.obj("name", name)),
        Json.obj("t", "text", "e", value.wirePlain(), "normalize", false),
        false,
        s -> Expect.Sample.of(Expect.show(r(s))));
  }

  /** A JavaScript property of the element equals {@code value} (deeply). */
  public void hasJSProperty(String name, Object value) {
    hasJSProperty(name, value, null);
  }

  public void hasJSProperty(String name, Object value, HasJSPropertyOptions o) {
    Expect.Spec spec = new Expect.Spec("toHaveJSProperty", "expected", Expect.show(value));
    check(
        spec,
        budget(o),
        Json.obj("op", "prop", "args", Json.obj("name", name)),
        Json.obj("t", "eq", "v", Serialize.encode(value), "ser", true),
        false,
        s -> Expect.Sample.of(Expect.show(r(s))));
  }

  public void hasRole(AriaRole role) {
    hasRole(role, null);
  }

  public void hasRole(AriaRole role, HasRoleOptions o) {
    Expect.Spec spec = new Expect.Spec("toHaveRole", "expected", Json.quote(role.value()));
    check(spec, budget(o), Json.obj("op", "role"), Json.obj("t", "eq", "v", role.value()), false, s -> Expect.Sample.of(Expect.show(r(s))));
  }

  public void hasAccessibleName(String name) {
    accessible("toHaveAccessibleName", "name", TextMatch.text(name), null);
  }

  public void hasAccessibleName(Pattern name) {
    accessible("toHaveAccessibleName", "name", TextMatch.of(name), null);
  }

  public void hasAccessibleName(String name, HasAccessibleNameOptions o) {
    accessible("toHaveAccessibleName", "name", TextMatch.text(name), o);
  }

  public void hasAccessibleDescription(String description) {
    accessible("toHaveAccessibleDescription", "description", TextMatch.text(description), null);
  }

  public void hasAccessibleDescription(Pattern description) {
    accessible("toHaveAccessibleDescription", "description", TextMatch.of(description), null);
  }

  public void hasAccessibleDescription(String description, HasAccessibleDescriptionOptions o) {
    accessible("toHaveAccessibleDescription", "description", TextMatch.text(description), o);
  }

  private void accessible(String name, String op, TextMatch t, TimeoutOptions<?> o) {
    Expect.Spec spec = new Expect.Spec(name, "expected", Expect.showText(t));
    check(spec, budget(o), Json.obj("op", op), Json.obj("t", "text", "e", t.wirePlain()), false, s -> Expect.Sample.of(Expect.show(r(s))));
  }

  /** The locator matches {@code count} elements. */
  public void hasCount(int count) {
    hasCount(count, null);
  }

  public void hasCount(int count, HasCountOptions o) {
    Expect.Spec spec = new Expect.Spec("toHaveCount", "expected", Integer.toString(count));
    check(
        spec,
        budget(o),
        Json.obj("op", "count", "many", true),
        Json.obj("t", "count", "v", count),
        false,
        s -> {
          Object v = r(s);
          long n = v instanceof Number ? ((Number) v).longValue() : 0;
          Expect.Sample out = Expect.Sample.of(Long.toString(n));
          out.log = Expect.resolvedLog(n);
          return out;
        });
  }

  // --- aria and screenshots ---------------------------------------------------

  /**
   * The element's accessibility subtree matches {@code template} (one
   * {@code - role "name"} line per node, children indented under a colon).
   */
  public void matchesAriaSnapshot(String template) {
    matchesAriaSnapshot(template, null);
  }

  public void matchesAriaSnapshot(String template, MatchesAriaSnapshotOptions o) {
    double budget = budget(o);
    Aria.Result got = Aria.call(locator.page, locator, template, negated ? 0 : budget);
    boolean pass = Boolean.TRUE.equals(got.matched);
    if (pass != negated) {
      return;
    }
    String not = negated ? "not." : "";
    String received = got.found ? "\n" + got.text : "<element(s) not found>";
    throw new AssertionFailedError(
        "expect(locator)."
            + not
            + "toMatchAriaSnapshot(expected) failed\n\nLocator: "
            + locator
            + "\nExpected: \n"
            + template.strip()
            + "\nReceived: "
            + received
            + "\nTimeout: "
            + (long) budget
            + "ms\n");
  }

  /** The element looks like its baseline {@code name} (see {@link Snapshots}). */
  public void hasScreenshot(String name) {
    hasScreenshot(name, new Snapshots.Options());
  }

  public void hasScreenshot(String name, Snapshots.Options options) {
    if (negated) {
      throw TestsurferException.usage("toHaveScreenshot cannot be negated");
    }
    double budget = options.timeout != null ? options.timeout : budget(null);
    Snapshots.assertScreenshot(locator.toString(), name, options, budget, () -> locator.screenshot());
  }
}
