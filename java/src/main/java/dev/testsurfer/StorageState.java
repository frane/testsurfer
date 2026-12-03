package dev.testsurfer;

import dev.testsurfer.options.Cookie;
import dev.testsurfer.options.SameSiteAttribute;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/** Cookies and each origin's localStorage, in Playwright's {@code storageState} JSON. */
final class StorageState {
  static final String READ_ORIGIN =
      "() => {\n"
          + "  const o = location.origin;\n"
          + "  if (!o || o === 'null') return null;\n"
          + "  const items = [];\n"
          + "  for (let i = 0; i < localStorage.length; i++) {\n"
          + "    const k = localStorage.key(i);\n"
          + "    if (k !== null) items.push({ name: k, value: localStorage.getItem(k) ?? '' });\n"
          + "  }\n"
          + "  return { origin: o, localStorage: items };\n"
          + "}";

  static final class Origin {
    final String origin;
    final List<String[]> localStorage = new ArrayList<>();

    Origin(String origin) {
      this.origin = origin;
    }
  }

  final List<Cookie> cookies = new ArrayList<>();
  final List<Origin> origins = new ArrayList<>();

  String toJson() {
    List<Object> cs = new ArrayList<>();
    for (Cookie c : cookies) {
      Map<String, Object> m = new LinkedHashMap<>();
      m.put("name", c.name);
      m.put("value", c.value);
      m.put("domain", c.domain);
      m.put("path", c.path);
      m.put("expires", c.expires == null ? -1L : (long) c.expires.doubleValue());
      m.put("httpOnly", Boolean.TRUE.equals(c.httpOnly));
      m.put("secure", Boolean.TRUE.equals(c.secure));
      m.put("sameSite", BrowserContext.Cookies.sameSiteName(c.sameSite == null ? SameSiteAttribute.LAX : c.sameSite));
      cs.add(m);
    }
    List<Object> os = new ArrayList<>();
    for (Origin o : origins) {
      List<Object> items = new ArrayList<>();
      for (String[] kv : o.localStorage) {
        items.add(Json.obj("name", kv[0], "value", kv[1]));
      }
      os.add(Json.obj("origin", o.origin, "localStorage", items));
    }
    return Json.pretty(Json.obj("cookies", cs, "origins", os));
  }

  static StorageState parse(String json) {
    StorageState s = new StorageState();
    Object root;
    try {
      root = Json.parse(json);
    } catch (IllegalArgumentException e) {
      throw TestsurferException.usage("storageState: " + e.getMessage());
    }
    List<Object> cs = Json.asList(Json.get(root, "cookies"));
    if (cs != null) {
      for (Object o : cs) {
        Cookie c = new Cookie(Json.getString(o, "name"), Json.getString(o, "value"));
        c.domain = Json.getString(o, "domain");
        c.path = Json.getString(o, "path");
        Object exp = Json.get(o, "expires");
        c.expires = exp instanceof Number ? ((Number) exp).doubleValue() : -1.0;
        c.httpOnly = Json.getBool(o, "httpOnly");
        c.secure = Json.getBool(o, "secure");
        String ss = Json.getString(o, "sameSite");
        c.sameSite = "Strict".equalsIgnoreCase(ss) ? SameSiteAttribute.STRICT : "Lax".equalsIgnoreCase(ss) ? SameSiteAttribute.LAX : SameSiteAttribute.NONE;
        s.cookies.add(c);
      }
    }
    List<Object> os = Json.asList(Json.get(root, "origins"));
    if (os != null) {
      for (Object o : os) {
        Origin or = new Origin(Json.getString(o, "origin"));
        List<Object> items = Json.asList(Json.get(o, "localStorage"));
        if (items != null) {
          for (Object i : items) {
            or.localStorage.add(new String[] {Json.getString(i, "name"), Json.getString(i, "value")});
          }
        }
        s.origins.add(or);
      }
    }
    return s;
  }

  static void save(Path path, String json) {
    try {
      Path dir = path.toAbsolutePath().getParent();
      if (dir != null) {
        Files.createDirectories(dir);
      }
      Files.writeString(path, json);
    } catch (IOException e) {
      throw TestsurferException.usage("storageState " + path + ": " + e.getMessage());
    }
  }
}
