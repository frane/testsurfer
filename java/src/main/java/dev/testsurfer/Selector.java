package dev.testsurfer;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;
import java.util.Locale;

/**
 * Playwright's string selector syntax, compiled to locator steps: {@code >>}
 * chains, the {@code css=}, {@code text=}, {@code xpath=}, {@code id=},
 * {@code data-testid=}, {@code role=}, {@code nth=} and {@code visible=}
 * engines, and {@code *} capture parts. CSS goes to the engine whole: it
 * handles Playwright's pseudo-classes.
 */
final class Selector {
  private Selector() {}

  /** A selector as chain steps. One that does not parse fails when the locator is used. */
  static Chain steps(String selector) {
    try {
      return parseSteps(selector);
    } catch (Bad e) {
      return Chain.of(Query.invalid(selector, e.getMessage()));
    }
  }

  private static final class Bad extends Exception {
    private static final long serialVersionUID = 1L;

    Bad(String m) {
      super(m, null, false, false);
    }
  }

  /** One part: a query, an index, or a visibility filter. */
  private static final class Part {
    Query query;
    Long nth;
    Boolean visible;
    boolean capture;
  }

  private static Chain parseSteps(String selector) throws Bad {
    List<Part> parts = new ArrayList<>();
    for (String p : splitTop(selector, ">>")) {
      parts.add(onePart(p));
    }
    int capture = -1;
    for (int i = 0; i < parts.size(); i++) {
      if (parts.get(i).capture) {
        capture = i;
        break;
      }
    }
    if (capture >= 0 && capture + 1 < parts.size()) {
      // A capture: keep the marked part's matches that contain the rest.
      Chain head = stepsOf(parts.subList(0, capture + 1));
      Chain rest = stepsOf(parts.subList(capture + 1, parts.size()));
      Step tail = head.steps.get(head.steps.size() - 1);
      FilterSpec f = new FilterSpec();
      f.has = rest;
      tail.filters.add(f);
      tail.capture = true;
      return head;
    }
    return stepsOf(parts);
  }

  private static Chain stepsOf(List<Part> parts) throws Bad {
    List<Step> steps = new ArrayList<>();
    for (Part p : parts) {
      if (p.nth != null) {
        if (steps.isEmpty()) {
          throw new Bad("\"nth=\" cannot start a selector");
        }
        steps.get(steps.size() - 1).index = p.nth;
      } else if (p.visible != null) {
        if (steps.isEmpty()) {
          throw new Bad("\"visible=\" cannot start a selector");
        }
        FilterSpec f = new FilterSpec();
        f.visible = p.visible;
        steps.get(steps.size() - 1).filters.add(f);
      } else {
        steps.add(new Step(p.query));
      }
    }
    if (steps.isEmpty()) {
      throw new Bad("empty selector");
    }
    return new Chain(steps);
  }

  /** Split on a top-level separator, ignoring it inside quotes, brackets and parentheses. */
  static List<String> splitTop(String s, String sep) {
    List<String> out = new ArrayList<>();
    int depth = 0;
    char quote = 0;
    int start = 0;
    int i = 0;
    while (i < s.length()) {
      char c = s.charAt(i);
      if (quote != 0) {
        if (c == '\\') {
          i++;
        } else if (c == quote) {
          quote = 0;
        }
        i++;
        continue;
      }
      // A quote opens a string only where one can start: a part's start, or after =, ( or ,.
      String before = s.substring(start, i).stripTrailing();
      boolean opens = before.isEmpty() || before.endsWith("=") || before.endsWith("(") || before.endsWith(",");
      if ((c == '"' || c == '\'' || c == '`') && opens) {
        quote = c;
      } else if (c == '(' || c == '[') {
        depth++;
      } else if (c == ')' || c == ']') {
        depth--;
      } else if (depth == 0 && s.startsWith(sep, i)) {
        out.add(s.substring(start, i));
        start = i + sep.length();
        i += sep.length();
        continue;
      }
      i++;
    }
    out.add(s.substring(start));
    return out;
  }

  /** A quoted body: value, whether it was quoted, and a trailing i or s flag (0 for none). */
  private static Object[] unquote(String v) {
    String t = v.trim();
    if (t.isEmpty()) {
      return new Object[] {t, false, (char) 0};
    }
    char q = t.charAt(0);
    if (q != '"' && q != '\'' && q != '`') {
      return new Object[] {t, false, (char) 0};
    }
    String body = t.substring(1);
    int end;
    char flag = 0;
    int n = body.length();
    if (n >= 2 && (body.charAt(n - 1) == 'i' || body.charAt(n - 1) == 's') && body.charAt(n - 2) == q) {
      end = n - 2;
      flag = body.charAt(n - 1);
    } else if (n >= 1 && body.charAt(n - 1) == q) {
      end = n - 1;
    } else {
      return new Object[] {t, false, (char) 0};
    }
    StringBuilder value = new StringBuilder();
    for (int i = 0; i < end; i++) {
      char c = body.charAt(i);
      if (c == '\\') {
        if (i + 1 < end) {
          value.append(body.charAt(++i));
        }
      } else {
        value.append(c);
      }
    }
    return new Object[] {value.toString(), true, flag};
  }

  /** {@code /source/flags} as a pattern, or null. */
  private static TextMatch parseRegex(String v) {
    String t = v.trim();
    if (!t.startsWith("/")) {
      return null;
    }
    String rest = t.substring(1);
    int end = rest.lastIndexOf('/');
    if (end < 0) {
      return null;
    }
    String flags = rest.substring(end + 1);
    for (char c : flags.toCharArray()) {
      if (c < 'a' || c > 'z') {
        return null;
      }
    }
    return TextMatch.regex(rest.substring(0, end), flags);
  }

  private static Query textPart(String body) {
    TextMatch re = parseRegex(body);
    if (re != null) {
      return Query.text(re, false, false, false);
    }
    // Only a quote right at the start makes a quoted body.
    if (!(body.startsWith("\"") || body.startsWith("'") || body.startsWith("`"))) {
      return Query.text(TextMatch.text(body.trim()), false, false, false);
    }
    Object[] u = unquote(body);
    boolean quoted = (Boolean) u[1];
    char flag = (Character) u[2];
    // "quoted" matches the element's own text, case-sensitively; a trailing i relaxes that.
    return Query.text(TextMatch.text((String) u[0]), quoted && flag != 'i', false, true);
  }

  private static final List<String> ROLE_ATTRS =
      Arrays.asList("checked", "disabled", "expanded", "include-hidden", "level", "name", "pressed", "selected");

  private static List<String> roleSupport(String key) {
    switch (key) {
      case "checked":
        return Arrays.asList("checkbox", "menuitemcheckbox", "option", "radio", "switch", "menuitemradio", "treeitem");
      case "pressed":
        return Arrays.asList("button");
      case "selected":
        return Arrays.asList("row", "gridcell", "tab", "option", "columnheader", "rowheader", "treeitem");
      case "level":
        return Arrays.asList("heading", "listitem", "row", "treeitem");
      default:
        return null;
    }
  }

  /** One {@code [key op value flag]} of a role selector, and the rest after it. */
  private static final class RoleAttr {
    String key;
    String op;
    String raw;
    char flag;
    String rest;
  }

  private static RoleAttr roleAttr(String s) {
    if (!s.startsWith("[")) {
      return null;
    }
    String inner = s.substring(1);
    int keyEnd = inner.length();
    for (int i = 0; i < inner.length(); i++) {
      char c = inner.charAt(i);
      if (c == ']' || c == '=' || "*~^$|".indexOf(c) >= 0) {
        keyEnd = i;
        break;
      }
    }
    RoleAttr a = new RoleAttr();
    a.key = inner.substring(0, keyEnd).replaceAll("\\s", "");
    String rest = inner.substring(keyEnd).stripLeading();
    if (rest.startsWith("]")) {
      a.rest = rest.substring(1);
      return a;
    }
    for (String op : new String[] {"*=", "~=", "^=", "$=", "|=", "="}) {
      if (rest.startsWith(op)) {
        a.op = op;
        break;
      }
    }
    if (a.op == null) {
      return null;
    }
    rest = rest.substring(a.op.length()).stripLeading();
    if (rest.isEmpty()) {
      return null;
    }
    char first = rest.charAt(0);
    String after;
    if (first == '"' || first == '\'' || first == '/') {
      boolean esc = false;
      int end = -1;
      for (int i = 1; i < rest.length(); i++) {
        char c = rest.charAt(i);
        if (esc) {
          esc = false;
        } else if (c == '\\') {
          esc = true;
        } else if (c == first) {
          end = i;
          break;
        }
      }
      if (end < 0) {
        return null;
      }
      int stop = end + 1;
      if (first == '/') {
        while (stop < rest.length() && rest.charAt(stop) >= 'a' && rest.charAt(stop) <= 'z') {
          stop++;
        }
      }
      a.raw = rest.substring(0, stop);
      after = rest.substring(stop);
    } else {
      int len = rest.length();
      for (int i = 0; i < rest.length(); i++) {
        char c = rest.charAt(i);
        if (c == ']' || Character.isWhitespace(c)) {
          len = i;
          break;
        }
      }
      a.raw = rest.substring(0, len);
      after = rest.substring(len);
    }
    after = after.stripLeading();
    if (!after.isEmpty() && (after.charAt(0) == 'i' || after.charAt(0) == 's')) {
      a.flag = after.charAt(0);
      after = after.substring(1).stripLeading();
    }
    if (!after.startsWith("]")) {
      return null;
    }
    a.rest = after.substring(1);
    return a;
  }

  /** {@code role=button[name="OK"i][pressed]}, with Playwright's attribute grammar and errors. */
  private static Query rolePart(String body) throws Bad {
    String src = body.trim();
    int roleLen = 0;
    while (roleLen < src.length() && Character.isLetter(src.charAt(roleLen)) && src.charAt(roleLen) < 128) {
      roleLen++;
    }
    String role = src.substring(0, roleLen).toLowerCase(Locale.ROOT);
    if (role.isEmpty()) {
      throw new Bad("Error: Role must not be empty");
    }
    RoleSpec o = new RoleSpec();
    String rest = src.substring(roleLen).trim();
    while (!rest.isEmpty()) {
      RoleAttr a = roleAttr(rest);
      if (a == null) {
        throw new Bad("Error: Unexpected token while parsing role selector \"role=" + src + "\"");
      }
      rest = a.rest.trim();
      if (!ROLE_ATTRS.contains(a.key)) {
        List<String> all = new ArrayList<>();
        for (String x : ROLE_ATTRS) {
          all.add("\"" + x + "\"");
        }
        throw new Bad("Error: Unknown attribute \"" + a.key + "\", must be one of " + String.join(", ", all) + ".");
      }
      List<String> roles = roleSupport(a.key);
      if (roles != null && !roles.contains(role)) {
        List<String> all = new ArrayList<>();
        for (String x : roles) {
          all.add("\"" + x + "\"");
        }
        throw new Bad("Error: \"" + a.key + "\" attribute is only supported for roles: " + String.join(", ", all));
      }
      boolean quoted = a.raw != null && (a.raw.startsWith("\"") || a.raw.startsWith("'"));
      String value = a.raw == null ? null : quoted ? (String) unquote(a.raw)[0] : a.raw;
      if (a.op != null && !a.op.equals("=") && !(a.key.equals("name") && a.op.equals("*="))) {
        throw new Bad("Error: cannot use " + a.op + " in attribute with non-string matching value");
      }
      switch (a.key) {
        case "name":
          {
            if (value == null) {
              throw new Bad("Error: \"name\" attribute must have a value");
            }
            TextMatch re = quoted ? null : parseRegex(a.raw);
            if (re != null) {
              o.name = re;
            } else if ("*=".equals(a.op)) {
              o.name = TextMatch.text(value);
            } else {
              o.name = TextMatch.text(value);
              if (a.flag == 's') {
                o.exact = true;
              } else {
                o.nameFull = true;
              }
            }
            break;
          }
        case "level":
          {
            Integer n = null;
            if (value != null && !quoted) {
              try {
                n = Integer.parseInt(value);
                if (n < 0) {
                  n = null;
                }
              } catch (NumberFormatException e) {
                n = null;
              }
            }
            if (n == null) {
              throw new Bad("Error: \"level\" attribute must be compared to a number");
            }
            o.level = n;
            break;
          }
        default:
          {
            boolean tri = a.key.equals("checked") || a.key.equals("pressed");
            Object v;
            if (value == null) {
              v = true;
            } else if (value.equals("true") && !quoted) {
              v = true;
            } else if (value.equals("false") && !quoted) {
              v = false;
            } else if (value.equals("mixed") && tri) {
              v = "mixed";
            } else if (tri) {
              throw new Bad("Error: \"" + a.key + "\" must be one of true, false, \"mixed\"");
            } else {
              throw new Bad("Error: \"" + a.key + "\" must be one of true, false");
            }
            boolean b = Boolean.TRUE.equals(v);
            switch (a.key) {
              case "checked":
                o.checked = v;
                break;
              case "pressed":
                o.pressed = v;
                break;
              case "disabled":
                o.disabled = b;
                break;
              case "expanded":
                o.expanded = b;
                break;
              case "selected":
                o.selected = b;
                break;
              default:
                o.includeHidden = b;
            }
          }
      }
    }
    return Query.role(role, o);
  }

  /** One part of a chain, and whether it is the capture part. */
  private static Part onePart(String raw) throws Bad {
    String part = raw.trim();
    // *css=div >> span: the result is the marked part, among those the rest matches inside.
    if (part.startsWith("*") && engineName(part.substring(1)) != null) {
      Part p = basePart(part.substring(1));
      p.capture = true;
      return p;
    }
    return basePart(part);
  }

  /** {@code name=} at the start of a part: the engine name and the body after {@code =}. */
  private static String[] engineName(String part) {
    if (part.isEmpty()) {
      return null;
    }
    char first = part.charAt(0);
    if (!((first < 128 && Character.isLetter(first)) || first == '_')) {
      return null;
    }
    int len = part.length();
    for (int i = 0; i < part.length(); i++) {
      char c = part.charAt(i);
      if (!((c < 128 && Character.isLetterOrDigit(c)) || c == '_' || c == '-' || c == ':')) {
        len = i;
        break;
      }
    }
    String name = part.substring(0, len);
    String after = part.substring(len).stripLeading();
    if (!after.startsWith("=")) {
      return null;
    }
    int colon = name.indexOf(':');
    if (colon >= 0 && !name.substring(colon + 1).equals("light")) {
      return null;
    }
    return new String[] {name, after.substring(1)};
  }

  private static Part query(Query q) {
    Part p = new Part();
    p.query = q;
    return p;
  }

  private static Part basePart(String part) throws Bad {
    String[] e = engineName(part);
    if (e != null) {
      String name = e[0];
      String body = e[1];
      switch (name) {
        case "css":
          return query(Query.css(body.trim(), false));
        case "css:light":
          return query(Query.css(body.trim(), true));
        case "text":
          return query(textPart(body));
        case "text:light":
          return query(textPart(body).withLight());
        case "xpath":
          return query(Query.xpath(body.trim()));
        case "id":
        case "data-testid":
        case "data-test-id":
        case "data-test":
          return query(Query.attr("locator", name, TextMatch.text((String) unquote(body)[0]), true));
        case "role":
          return query(rolePart(body));
        case "nth":
          {
            Part p = new Part();
            try {
              p.nth = Long.parseLong(body.trim());
            } catch (NumberFormatException ex) {
              throw new Bad("Error: bad nth= index " + Json.quote(body));
            }
            return p;
          }
        case "visible":
          {
            Part p = new Part();
            p.visible = !body.trim().equals("false");
            return p;
          }
        default:
          throw new Bad("Unknown engine \"" + name + "\" while parsing selector " + part);
      }
    }
    if (part.startsWith("//") || part.startsWith("..") || part.startsWith("(//")) {
      return query(Query.xpath(part));
    }
    // A quoted string alone is a text selector.
    if ((part.startsWith("\"") || part.startsWith("'") || part.startsWith("`")) && (Boolean) unquote(part)[1]) {
      return query(textPart(part));
    }
    return query(Query.css(part, false));
  }
}
