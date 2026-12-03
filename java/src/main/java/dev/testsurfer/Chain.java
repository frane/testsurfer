package dev.testsurfer;

import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.function.Consumer;

/**
 * A locator's chain of steps: what a locator stores, how it reads in messages
 * (Playwright's notation, as the Node client prints it), and the wire form
 * vibesurfer's page engine resolves.
 */
final class Chain {
  final List<Step> steps;

  Chain(List<Step> steps) {
    this.steps = steps;
  }

  static Chain of(Query q) {
    List<Step> s = new ArrayList<>();
    s.add(new Step(q));
    return new Chain(s);
  }

  /** A string in Playwright's locator notation: single quotes, escaped. */
  static String quote(String s) {
    return "'" + s.replace("\\", "\\\\").replace("'", "\\'") + "'";
  }

  /** The chain as Playwright prints it: {@code getByRole('button', { name: 'Go' }).first()}. */
  String describe() {
    StringBuilder out = new StringBuilder();
    for (Step s : steps) {
      StringBuilder part = new StringBuilder(s.query.describe());
      for (FilterSpec f : s.filters) {
        part.append('.').append(f.describe());
      }
      if (s.index != null) {
        long i = s.index;
        part.append(i == 0 ? ".first()" : i == -1 ? ".last()" : ".nth(" + i + ")");
      }
      String p = part.toString();
      if (out.length() == 0) {
        while (p.startsWith(".")) {
          p = p.substring(1);
        }
        out.append(p);
      } else if (p.startsWith(".")) {
        out.append(p);
      } else {
        out.append('.').append(p);
      }
    }
    return out.toString();
  }

  /** The wire form; an unparsable selector fails here with its message. */
  List<Object> wireChecked() {
    List<Object> out = new ArrayList<>();
    for (int i = 0; i < steps.size(); i++) {
      Step s = steps.get(i);
      if (s.capture && s.index != null) {
        throw new WireError("Error: Can't query n-th element in a request with the capture.");
      }
      Map<String, Object> q = s.query.wire();
      if (s.query.kind == Query.Kind.FRAME) {
        // A frame hop names its <iframe> locator in errors.
        q.put("d", new Chain(new ArrayList<>(steps.subList(0, i))).describe());
      }
      List<Object> filters = new ArrayList<>();
      for (FilterSpec f : s.filters) {
        filters.add(f.wire());
      }
      Map<String, Object> step = new LinkedHashMap<>();
      step.put("q", q);
      step.put("f", filters);
      step.put("i", s.index);
      out.add(step);
    }
    return out;
  }

  /** The wire form, for nested chains where an error surfaces later. */
  List<Object> wire() {
    try {
      return wireChecked();
    } catch (WireError e) {
      return new ArrayList<>();
    }
  }

  Chain then(Step step) {
    List<Step> s = new ArrayList<>(steps);
    s.add(step);
    return new Chain(s);
  }

  Chain thenAll(Chain more) {
    List<Step> s = new ArrayList<>(steps);
    for (Step x : more.steps) {
      s.add(x.copy());
    }
    return new Chain(s);
  }

  /**
   * The same chain with {@code f} applied to its last step (an index, a filter),
   * or a self step added when that step already has an index.
   */
  Chain withLast(Consumer<Step> f) {
    List<Step> s = new ArrayList<>();
    for (Step x : steps) {
      s.add(x.copy());
    }
    if (s.isEmpty() || s.get(s.size() - 1).index != null) {
      s.add(new Step(Query.self()));
    }
    f.accept(s.get(s.size() - 1));
    return new Chain(s);
  }

  /** An unparsable selector, reported when the locator is used. */
  static final class WireError extends RuntimeException {
    private static final long serialVersionUID = 1L;

    WireError(String message) {
      super(message, null, false, false);
    }
  }
}

/** One link of a chain: a query, its filters, and an optional index. */
final class Step {
  final Query query;
  final List<FilterSpec> filters = new ArrayList<>();
  /** {@code nth()}; negative counts from the end ({@code last()} is -1). */
  Long index;
  /** The marked part of a {@code *css=} capture selector. */
  boolean capture;

  Step(Query query) {
    this.query = query;
  }

  Step copy() {
    Step s = new Step(query);
    s.filters.addAll(filters);
    s.index = index;
    s.capture = capture;
    return s;
  }
}

/** Filters on a locator's matches: Playwright's {@code filter()} options. */
final class FilterSpec {
  TextMatch hasText;
  TextMatch hasNotText;
  Chain has;
  Chain hasNot;
  Boolean visible;

  String describe() {
    List<String> parts = new ArrayList<>();
    if (hasText != null) {
      parts.add("hasText: " + hasText.literal());
    }
    if (hasNotText != null) {
      parts.add("hasNotText: " + hasNotText.literal());
    }
    if (has != null) {
      parts.add("has: " + has.describe());
    }
    if (hasNot != null) {
      parts.add("hasNot: " + hasNot.describe());
    }
    if (visible != null) {
      parts.add("visible: " + visible);
    }
    return "filter({ " + String.join(", ", parts) + " })";
  }

  Map<String, Object> wire() {
    Map<String, Object> o = new LinkedHashMap<>();
    if (hasText != null) {
      o.put("hasText", hasText.wire(false));
    }
    if (hasNotText != null) {
      o.put("hasNotText", hasNotText.wire(false));
    }
    if (has != null) {
      o.put("has", has.wire());
    }
    if (hasNot != null) {
      o.put("hasNot", hasNot.wire());
    }
    if (visible != null) {
      o.put("visible", visible);
    }
    return o;
  }
}

/** Options of a role query, as Playwright's {@code getByRole} takes them. */
final class RoleSpec {
  TextMatch name;
  Boolean exact;
  /** Boolean, or "mixed". */
  Object checked;
  Boolean disabled;
  Boolean expanded;
  Boolean includeHidden;
  Integer level;
  /** Boolean, or "mixed". */
  Object pressed;
  Boolean selected;
  /** role= selector {@code [name="x"]}: whole string, case-insensitive. */
  boolean nameFull;

  private static String tri(Object v) {
    return "mixed".equals(v) ? "'mixed'" : String.valueOf(v);
  }

  String describe() {
    List<String> parts = new ArrayList<>();
    if (name != null) {
      parts.add("name: " + name.literal());
    }
    if (exact != null) {
      parts.add("exact: " + exact);
    }
    if (checked != null) {
      parts.add("checked: " + tri(checked));
    }
    if (disabled != null) {
      parts.add("disabled: " + disabled);
    }
    if (expanded != null) {
      parts.add("expanded: " + expanded);
    }
    if (includeHidden != null) {
      parts.add("includeHidden: " + includeHidden);
    }
    if (level != null) {
      parts.add("level: " + level);
    }
    if (pressed != null) {
      parts.add("pressed: " + tri(pressed));
    }
    if (selected != null) {
      parts.add("selected: " + selected);
    }
    return parts.isEmpty() ? "" : ", { " + String.join(", ", parts) + " }";
  }

  Map<String, Object> wire() {
    Map<String, Object> o = new LinkedHashMap<>();
    if (checked != null) {
      o.put("checked", checked);
    }
    if (disabled != null) {
      o.put("disabled", disabled);
    }
    if (expanded != null) {
      o.put("expanded", expanded);
    }
    if (includeHidden != null) {
      o.put("includeHidden", includeHidden);
    }
    if (level != null) {
      o.put("level", level);
    }
    if (pressed != null) {
      o.put("pressed", pressed);
    }
    if (selected != null) {
      o.put("selected", selected);
    }
    if (name != null) {
      if (!name.isRegex() && nameFull) {
        o.put("name", Json.obj("s", name.text, "full", true));
      } else {
        o.put("name", name.wire(exact != null && exact));
      }
    }
    return o;
  }
}

/** One kind of query a step runs. */
final class Query {
  enum Kind {
    ROLE,
    TEXT,
    LABEL,
    CSS,
    XPATH,
    ATTR,
    AND,
    OR,
    FRAME,
    SELF,
    HANDLE,
    INVALID
  }

  final Kind kind;
  String role;
  RoleSpec roleSpec;
  TextMatch text;
  boolean exact;
  boolean light;
  boolean legacy;
  /** CSS selector, XPath, or the selector that did not parse. */
  String selector;
  /** getByTestId, getByPlaceholder, getByAltText, getByTitle, or locator for id=-style engines. */
  String method;
  String attr;
  Chain left;
  Chain right;
  long handle;
  String message;

  private Query(Kind kind) {
    this.kind = kind;
  }

  static Query role(String role, RoleSpec spec) {
    Query q = new Query(Kind.ROLE);
    q.role = role;
    q.roleSpec = spec;
    return q;
  }

  static Query text(TextMatch t, boolean exact, boolean light, boolean legacy) {
    Query q = new Query(Kind.TEXT);
    q.text = t;
    q.exact = exact;
    q.light = light;
    q.legacy = legacy;
    return q;
  }

  static Query label(TextMatch t, boolean exact) {
    Query q = new Query(Kind.LABEL);
    q.text = t;
    q.exact = exact;
    return q;
  }

  static Query css(String selector, boolean light) {
    Query q = new Query(Kind.CSS);
    q.selector = selector;
    q.light = light;
    return q;
  }

  static Query xpath(String x) {
    Query q = new Query(Kind.XPATH);
    q.selector = x;
    return q;
  }

  static Query attr(String method, String attr, TextMatch value, boolean exact) {
    Query q = new Query(Kind.ATTR);
    q.method = method;
    q.attr = attr;
    q.text = value;
    q.exact = exact;
    return q;
  }

  static Query and(Chain l, Chain r) {
    Query q = new Query(Kind.AND);
    q.left = l;
    q.right = r;
    return q;
  }

  static Query or(Chain l, Chain r) {
    Query q = new Query(Kind.OR);
    q.left = l;
    q.right = r;
    return q;
  }

  static Query frame() {
    return new Query(Kind.FRAME);
  }

  static Query self() {
    return new Query(Kind.SELF);
  }

  static Query handle(long id) {
    Query q = new Query(Kind.HANDLE);
    q.handle = id;
    return q;
  }

  static Query invalid(String selector, String message) {
    Query q = new Query(Kind.INVALID);
    q.selector = selector;
    q.message = message;
    return q;
  }

  /** A copy with {@code light} set (text:light). */
  Query withLight() {
    Query q = text(text, exact, true, legacy);
    return q;
  }

  String describe() {
    switch (kind) {
      case ROLE:
        return "getByRole(" + Chain.quote(role) + roleSpec.describe() + ")";
      case TEXT:
        return "getByText(" + text.literal() + (exact ? ", { exact: true }" : "") + ")";
      case LABEL:
        return "getByLabel(" + text.literal() + (exact ? ", { exact: true }" : "") + ")";
      case CSS:
        return "locator(" + Chain.quote(selector) + ")";
      case XPATH:
        return "locator(" + Chain.quote("xpath=" + selector) + ")";
      case ATTR:
        if (method.equals("locator")) {
          String v = text.isRegex() ? text.literal() : text.text;
          return "locator(" + Chain.quote(attr + "=" + v) + ")";
        }
        return method + "(" + text.literal() + (exact && !method.equals("getByTestId") ? ", { exact: true }" : "") + ")";
      case AND:
        return left.describe() + ".and(" + right.describe() + ")";
      case OR:
        return left.describe() + ".or(" + right.describe() + ")";
      case FRAME:
        return "contentFrame()";
      case SELF:
        return "";
      case INVALID:
        return selector;
      case HANDLE:
      default:
        return "ElementHandle";
    }
  }

  Map<String, Object> wire() {
    switch (kind) {
      case ROLE:
        return Json.obj("k", "role", "role", role, "o", roleSpec.wire());
      case TEXT:
        return Json.obj("k", "text", "t", text.wire(exact), "light", light, "legacy", legacy);
      case LABEL:
        return Json.obj("k", "label", "t", text.wire(exact));
      case CSS:
        return Json.obj("k", "css", "sel", selector, "light", light);
      case XPATH:
        return Json.obj("k", "xpath", "xp", selector);
      case ATTR:
        return Json.obj("k", "attr", "a", attr, "t", text.wire(exact), "testid", method.equals("getByTestId") || method.equals("locator"));
      case AND:
        return Json.obj("k", "and", "l", left.wireChecked(), "r", right.wireChecked());
      case OR:
        return Json.obj("k", "or", "l", left.wireChecked(), "r", right.wireChecked());
      case FRAME:
        return Json.obj("k", "frame");
      case SELF:
        return Json.obj("k", "self");
      case HANDLE:
        return Json.obj("k", "handle", "id", handle);
      case INVALID:
      default:
        throw new Chain.WireError("Error: " + message);
    }
  }
}
