package dev.testsurfer;

import java.util.ArrayList;
import java.util.List;
import java.util.Map;

/**
 * Calls into vibesurfer's page engine: {@code vs_engine} for one call,
 * {@code vs_locate} for a locator request the daemon may wait on.
 */
final class Engine {
  /** The longest single {@code vs_locate} wait; longer ones are several, so each stays inside the wire's request timeout. */
  static final long LOCATE_CHUNK_MS = 30_000;

  private Engine() {}

  /** A page error as the engine reports it, as Playwright prints one: {@code TypeError: Load failed}. */
  static TestsurferException pageError(Object e) {
    String name = Json.getString(e, "name");
    String message = Json.getString(e, "message");
    message = message == null ? "" : message;
    if (name != null && !name.isEmpty() && !name.equals("Error")) {
      message = name + ": " + message;
    }
    return new TestsurferException(ErrorKind.PAGE, message);
  }

  static TestsurferException gone() {
    return new TestsurferException(ErrorKind.CONTEXT_DESTROYED, "Execution context was destroyed, most likely because of a navigation");
  }

  /** A locator request: the chain in wire form, an op and its arguments. */
  static final class LocateRequest {
    final List<Object> steps;
    final String op;
    final Object args;
    boolean many;
    boolean first;

    LocateRequest(List<Object> steps, String op, Object args) {
      this.steps = steps;
      this.op = op;
      this.args = args;
    }

    LocateRequest many() {
      this.many = true;
      return this;
    }
  }

  /** How a locate call runs. */
  static final class LocateOptions {
    /** A function source the op calls. */
    String func;
    boolean wait;
    /** Zero waits without a limit. */
    double timeoutMs;
    /** Locator chains whose appearance interrupts the wait. */
    List<Object> handlers = new ArrayList<>();
    /** Click the found point (op clickPoint). */
    Object click;
  }

  /** What {@code vs_locate} answers (vibesurfer docs/PRIMITIVES.md 19c). */
  static final class LocateReply {
    String k;
    /** The op's result, decoded. */
    Object v;
    Long n;
    /** Why the element was not ready. */
    String why;
    List<String> strict = new ArrayList<>();
    boolean timeout;
    /** An assertion's last reading, decoded. */
    Object sample;
    Integer clicks;
    String u;
    Object e;
    boolean gone;
    /** With a click: the page's token after it, and its tree change. */
    String token = "";
    List<String> change = new ArrayList<>();

    boolean is(String kind) {
      return kind.equals(k);
    }

    static LocateReply of(Object r) {
      LocateReply out = new LocateReply();
      out.k = Json.getString(r, "k");
      out.v = Json.get(r, "v");
      out.n = Json.getLong(r, "n");
      out.why = Json.getString(r, "why");
      List<Object> s = Json.asList(Json.get(r, "strict"));
      if (s != null) {
        for (Object x : s) {
          out.strict.add(String.valueOf(x));
        }
      }
      out.timeout = Json.getBool(r, "timeout");
      out.sample = Json.get(r, "sample");
      Long c = Json.getLong(r, "clicks");
      out.clicks = c == null ? null : c.intValue();
      out.u = Json.getString(r, "u");
      out.e = Json.get(r, "e");
      out.gone = Json.getBool(r, "gone");
      return out;
    }
  }

  /** Run {@code body} (an expression that may use the engine as {@code E}) in the page, or the subframe with URL {@code frame}. */
  static Object engineCall(Page page, String body, String frame) {
    String pageId = page.ensureOpen();
    WireRequest req = new WireRequest("vs_engine").arg(pageId).arg(body).flag("session", page.sessionId);
    if (frame != null) {
      req.flag("frame", frame);
    }
    Wire.Response resp = page.wire.call(req);
    String line = resp.resultLine();
    if (line == null) {
      throw new TestsurferException(ErrorKind.DAEMON, "vs_engine sent no result");
    }
    Object r = parse(line);
    if (r == null || Json.getBool(r, "gone")) {
      throw gone();
    }
    if (frame == null) {
      String u = Json.getString(r, "u");
      if (u != null) {
        page.noteLocation(u);
      }
    }
    Map<String, Object> m = Json.asMap(r);
    if (m != null && m.containsKey("e")) {
      throw pageError(m.get("e"));
    }
    return Serialize.decode(Json.get(r, "v"));
  }

  static Object parse(String line) {
    try {
      return Json.parse(line);
    } catch (IllegalArgumentException e) {
      throw new TestsurferException(ErrorKind.DAEMON, "vibesurfer sent a reply testsurfer cannot read: " + e.getMessage());
    }
  }

  /** One locator request; with {@code wait}, the daemon retries until the element is ready. */
  static LocateReply locate(Page page, LocateRequest req, LocateOptions opts) {
    String pageId = page.ensureOpen();
    long deadline = opts.timeoutMs > 0 ? System.nanoTime() + (long) (opts.timeoutMs * 1e6) : 0;
    while (true) {
      long chunk = LOCATE_CHUNK_MS;
      if (deadline != 0) {
        long left = (deadline - System.nanoTime()) / 1_000_000;
        chunk = Math.max(1, Math.min(left, LOCATE_CHUNK_MS));
      }
      Map<String, Object> body = Json.obj("steps", req.steps, "op", req.op, "args", req.args, "wait", opts.wait);
      if (req.many) {
        body.put("many", true);
      }
      if (req.first) {
        body.put("first", true);
      }
      if (opts.func != null) {
        body.put("fn", opts.func);
      }
      if (!opts.handlers.isEmpty()) {
        body.put("handlers", opts.handlers);
      }
      if (opts.click != null) {
        body.put("click", opts.click);
      }
      long timeout = opts.wait ? chunk : 0;
      WireRequest call =
          new WireRequest("vs_locate").arg(pageId).arg(Json.stringify(body)).flag("session", page.sessionId).flag("timeout", timeout);
      Wire.Response resp = page.wire.call(call);
      String line = resp.resultLine();
      if (line == null) {
        throw new TestsurferException(ErrorKind.DAEMON, "vs_locate sent no result");
      }
      LocateReply r = LocateReply.of(parse(line));
      if (r.gone) {
        throw gone();
      }
      if (r.u != null) {
        page.noteLocation(r.u);
      }
      if (r.e != null) {
        throw pageError(r.e);
      }
      r.v = Serialize.decode(r.v);
      r.sample = Serialize.decode(r.sample);
      if (r.clicks != null) {
        r.token = resp.token;
        r.change = resp.afterResult();
      }
      // A chunk of a longer wait ran out: wait on.
      if (r.timeout && (deadline == 0 || System.nanoTime() < deadline)) {
        continue;
      }
      return r;
    }
  }
}
