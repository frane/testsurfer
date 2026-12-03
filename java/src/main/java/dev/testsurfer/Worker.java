package dev.testsurfer;

/** A dedicated worker the page started. */
public final class Worker {
  private final Page page;
  final long id;
  private final String url;

  Worker(Page page, long id, String url) {
    this.page = page;
    this.id = id;
    this.url = url;
  }

  public String url() {
    return url;
  }

  public Object evaluate(String expression) {
    return evaluate(expression, null);
  }

  /** Run a function (or an expression) in the worker and return its result. */
  public Object evaluate(String expression, Object arg) {
    String src = isFunction(expression) ? expression : "() => (" + expression + ")";
    java.util.List<Object> a = new java.util.ArrayList<>();
    a.add(id);
    a.add(src);
    a.add(arg);
    return page.evaluate("([id, fn, arg]) => window.__ts.workerEval(id, fn, arg)", a);
  }

  /** Whether {@code src} is a function ({@code function ...}, {@code (a) => ...}, {@code a => ...}, any of them async). */
  static boolean isFunction(String src) {
    String s = src.stripLeading();
    if (s.startsWith("async")) {
      s = s.substring(5).stripLeading();
    }
    if (s.startsWith("(") || s.startsWith("function")) {
      return true;
    }
    int end = 0;
    while (end < s.length() && (Character.isLetterOrDigit(s.charAt(end)) || s.charAt(end) == '_' || s.charAt(end) == '$')) {
      end++;
    }
    return end > 0 && s.substring(end).stripLeading().startsWith("=>");
  }

  @Override
  public boolean equals(Object o) {
    return o instanceof Worker && ((Worker) o).id == id && ((Worker) o).page == page;
  }

  @Override
  public int hashCode() {
    return Long.hashCode(id);
  }

  @Override
  public String toString() {
    return "Worker(" + url + ")";
  }
}
