package dev.testsurfer;

import java.nio.charset.StandardCharsets;
import java.util.Base64;

/** Accessibility snapshots, rendered and matched by the daemon ({@code vs_aria}). */
final class Aria {
  private Aria() {}

  static final class Result {
    boolean found;
    Boolean matched;
    String text = "";
  }

  /** One {@code vs_aria} call: the page, or the element {@code scope} finds (strict). */
  static Result call(Page page, Locator scope, String template, double timeoutMs) {
    String id = page.ensureOpen();
    WireRequest req = new WireRequest("vs_aria").arg(id).flag("session", page.sessionId).flag("timeout", (long) timeoutMs);
    if (scope != null) {
      Engine.LocateRequest r = scope.request("refs", Json.obj());
      req.flag("locate", Json.stringify(Json.obj("steps", r.steps, "op", "refs", "args", Json.obj())));
    }
    if (template != null) {
      req.flag("expect", Base64.getEncoder().encodeToString(template.getBytes(StandardCharsets.UTF_8)));
    }
    Wire.Response resp = page.wire.call(req);
    Result out = new Result();
    String text = resp.field("text ");
    if (text != null) {
      try {
        out.text = new String(Base64.getDecoder().decode(text.trim()), StandardCharsets.UTF_8);
      } catch (IllegalArgumentException e) {
        out.text = "";
      }
    }
    out.found = "1".equals(resp.field("found "));
    String m = resp.field("match ");
    out.matched = m == null ? null : m.equals("1");
    return out;
  }
}
