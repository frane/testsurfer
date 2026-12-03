package dev.testsurfer;

import java.util.concurrent.atomic.AtomicBoolean;

/** An {@code alert}, {@code confirm}, {@code prompt} or {@code beforeunload} the page opened. Answer it, or it is dismissed. */
public final class Dialog {
  private final long id;
  private final String type;
  private final String message;
  private final String defaultValue;
  private final Wire wire;
  private final String sessionId;
  private final Page page;
  private final AtomicBoolean answered = new AtomicBoolean();

  Dialog(long id, String type, String message, String defaultValue, Wire wire, String sessionId, Page page) {
    this.id = id;
    this.type = type;
    this.message = message;
    this.defaultValue = defaultValue;
    this.wire = wire;
    this.sessionId = sessionId;
    this.page = page;
  }

  /** {@code alert}, {@code confirm}, {@code prompt} or {@code beforeunload}. */
  public String type() {
    return type;
  }

  public String message() {
    return message;
  }

  /** A prompt's default text. */
  public String defaultValue() {
    return defaultValue;
  }

  public Page page() {
    return page;
  }

  private void answer(boolean accept, String text) {
    if (answered.getAndSet(true)) {
      throw TestsurferException.usage("Cannot accept dialog which is already handled!");
    }
    WireRequest req = new WireRequest("vs_net_dialog").arg(id).arg(accept ? "accept" : "dismiss").flag("session", sessionId);
    if (text != null) {
      req.flag("text", text);
    }
    wire.call(req);
  }

  /** Accept (OK); a prompt gets its default text. */
  public void accept() {
    answer(true, null);
  }

  /** Accept (OK); a prompt gets {@code promptText}. */
  public void accept(String promptText) {
    answer(true, promptText);
  }

  /** Dismiss (Cancel). */
  public void dismiss() {
    answer(false, null);
  }

  boolean answered() {
    return answered.get();
  }

  @Override
  public String toString() {
    return "Dialog(" + type + " " + Json.quote(message) + ")";
  }
}
