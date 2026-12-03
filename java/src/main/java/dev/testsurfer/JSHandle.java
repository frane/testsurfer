package dev.testsurfer;

/**
 * A page value held by the test (Playwright's {@code JSHandle}). Pass the
 * handle itself as an {@code evaluate} argument to hand the value back in.
 */
public final class JSHandle {
  private final Page page;
  private final long id;
  private final String preview;

  private JSHandle(Page page, long id, String preview) {
    this.page = page;
    this.id = id;
    this.preview = preview;
  }

  long id() {
    return id;
  }

  /** The handle the expression's value (awaited) gets. */
  static JSHandle adopt(Page page, String expr) {
    Object v = page.engineCall("E.adoptValue(" + expr + ")", null);
    Long id = Json.getLong(v, "id");
    if (id == null) {
      throw TestsurferException.usage("evaluateHandle: the page sent no handle");
    }
    String p = Json.getString(v, "p");
    return new JSHandle(page, id, p == null ? "" : p);
  }

  private String call(String function, Object arg) {
    return "(" + function + ")(E.h(" + id + "),E.des(" + Json.stringify(Serialize.encode(arg)) + "))";
  }

  /** Call {@code expression(value)} in the page and return its result. */
  public Object evaluate(String expression) {
    return evaluate(expression, null);
  }

  /** Call {@code expression(value, arg)} in the page and return its result. */
  public Object evaluate(String expression, Object arg) {
    return page.engineCall(call(expression, arg), null);
  }

  /** Like {@code evaluate}, keeping the result in the page. */
  public JSHandle evaluateHandle(String expression) {
    return evaluateHandle(expression, null);
  }

  public JSHandle evaluateHandle(String expression, Object arg) {
    return adopt(page, call(expression, arg));
  }

  /** The value, serialized back. */
  public Object jsonValue() {
    return page.engineCall("E.h(" + id + ")", null);
  }

  /** A handle to one property of the value. */
  public JSHandle getProperty(String name) {
    return adopt(page, "(function(v){return v==null?undefined:v[" + Serialize.jsString(name) + "];})(E.h(" + id + "))");
  }

  /** Let the page forget the value. */
  public void dispose() {
    try {
      page.engineCall("E.drop(" + id + ")", null);
    } catch (TestsurferException ignored) {
      // The page is gone, and the value with it.
    }
  }

  @Override
  public String toString() {
    return "JSHandle@" + preview;
  }
}
