package dev.testsurfer;

import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/** A page's localStorage or sessionStorage, for its current origin. */
public final class WebStorage {
  private final Page page;
  private final String area;

  WebStorage(Page page, String area) {
    this.page = page;
    this.area = area;
  }

  private Object call(String body, Object arg) {
    return page.evaluate("(a) => { const s = window." + area + "; " + body + " }", arg);
  }

  /** The item's value, or null. */
  public String getItem(String name) {
    return (String) call("return s.getItem(a);", name);
  }

  public void setItem(String name, String value) {
    call("s.setItem(a[0], a[1]); return null;", List.of(name, value));
  }

  public void removeItem(String name) {
    call("s.removeItem(a); return null;", name);
  }

  public void clear() {
    call("s.clear(); return null;", null);
  }

  /** Every item, in key order. */
  public Map<String, String> items() {
    Object v = call("const out = []; for (let i = 0; i < s.length; i++) { const k = s.key(i); out.push({ name: k, value: s.getItem(k) ?? '' }); } return out;", null);
    Map<String, String> out = new LinkedHashMap<>();
    List<Object> list = Json.asList(v);
    for (Object o : list == null ? new ArrayList<>() : list) {
      out.put(Json.getString(o, "name"), Json.getString(o, "value"));
    }
    return out;
  }
}
