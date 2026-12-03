package dev.testsurfer;

import java.util.ArrayList;
import java.util.List;

/** One frame of a page: the main frame or an iframe. */
public final class Frame {
  private final Page page;
  /** The iframe element's handle; null for the main frame. */
  private final Long element;
  private final Long parent;
  private final String name;
  private final String url;
  private final boolean crossOrigin;
  /** The listing this frame came from, to find its parent. */
  private final List<Frame> listing;

  Frame(Page page, Long element, Long parent, String name, String url, boolean crossOrigin, List<Frame> listing) {
    this.page = page;
    this.element = element;
    this.parent = parent;
    this.name = name;
    this.url = url;
    this.crossOrigin = crossOrigin;
    this.listing = listing;
  }

  public Page page() {
    return page;
  }

  public String url() {
    return url;
  }

  public String name() {
    return name;
  }

  public boolean isMainFrame() {
    return element == null;
  }

  /** The frame this one sits in, from the listing it came from; null for the main frame. */
  public Frame parentFrame() {
    if (element == null || listing == null) {
      return null;
    }
    for (Frame f : new ArrayList<>(listing)) {
      if (parent == null ? f.isMainFrame() : parent.equals(f.element)) {
        return f;
      }
    }
    return null;
  }

  /** Locators in this frame. */
  public Locator locator(String selector) {
    if (element == null) {
      return page.locator(selector);
    }
    List<Step> steps = new ArrayList<>();
    steps.add(new Step(Query.handle(element)));
    steps.add(new Step(Query.frame()));
    return new Locator(page, new Chain(steps)).locator(selector);
  }

  public Object evaluate(String expression) {
    return evaluate(expression, null);
  }

  /** Run {@code expression} (or a function source called with {@code arg}) in this frame. */
  public Object evaluate(String expression, Object arg) {
    if (element == null) {
      return page.evaluate(expression, arg);
    }
    String encoded = Json.stringify(Serialize.encode(arg));
    if (crossOrigin) {
      String body = "(function(){var v=(" + expression + ");return typeof v==='function'?v(E.des(" + encoded + ")):v;})()";
      return page.engineCall(body, url);
    }
    String body =
        "(function(){var w=E.h("
            + element
            + ").contentWindow;var v=w.eval("
            + Serialize.jsString("(" + expression + ")")
            + ");return typeof v==='function'?v(E.des("
            + encoded
            + ")):v;})()";
    return page.engineCall(body, null);
  }

  @Override
  public String toString() {
    return "Frame(" + url + ")";
  }
}
