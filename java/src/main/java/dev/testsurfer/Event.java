package dev.testsurfer;

import java.util.Map;

/**
 * Something a page (or a context) reported, as {@code onEvent} listeners get it:
 * its Playwright name and its value. The typed accessors return the value when
 * the event is of that kind, and null otherwise.
 *
 * <p>Names: {@code console}, {@code pageerror}, {@code request}, {@code response},
 * {@code requestfinished}, {@code requestfailed}, {@code popup}, {@code page},
 * {@code dialog}, {@code framenavigated}, {@code domcontentloaded}, {@code load},
 * {@code close}, {@code crash}, {@code download}, {@code websocket}, {@code worker},
 * {@code filechooser}, and {@code other} for a row the page's shims reported that
 * has no event of its own (its JSON as a map).
 */
public final class Event {
  final String name;
  final Object value;

  Event(String name, Object value) {
    this.name = name;
    this.value = value;
  }

  /** The event's Playwright name, e.g. {@code console}, {@code request}, {@code other}. */
  public String name() {
    return name;
  }

  /** The event's value: a {@link ConsoleMessage}, {@link Request}, {@link Page}, ... */
  public Object value() {
    return value;
  }

  private <T> T as(Class<T> type, String... names) {
    for (String n : names) {
      if (n.equals(name) && type.isInstance(value)) {
        return type.cast(value);
      }
    }
    return null;
  }

  public ConsoleMessage consoleMessage() {
    return as(ConsoleMessage.class, "console");
  }

  public PageError pageError() {
    return as(PageError.class, "pageerror");
  }

  /** For {@code request}, {@code requestfinished} and {@code requestfailed}. */
  public Request request() {
    return as(Request.class, "request", "requestfinished", "requestfailed");
  }

  public Response response() {
    return as(Response.class, "response");
  }

  /** For {@code popup}, {@code page}, {@code domcontentloaded}, {@code load}, {@code close} and {@code crash}. */
  public Page page() {
    return as(Page.class, "popup", "page", "domcontentloaded", "load", "close", "crash");
  }

  public Dialog dialog() {
    return as(Dialog.class, "dialog");
  }

  /** For {@code framenavigated}: the main frame, at its new URL. */
  public Frame frame() {
    return as(Frame.class, "framenavigated");
  }

  public Download download() {
    return as(Download.class, "download");
  }

  public WebSocket webSocket() {
    return as(WebSocket.class, "websocket");
  }

  public Worker worker() {
    return as(Worker.class, "worker");
  }

  public FileChooser fileChooser() {
    return as(FileChooser.class, "filechooser");
  }

  /** For {@code other}: the shim row as JSON. */
  @SuppressWarnings("unchecked")
  public Map<String, Object> other() {
    return as(Map.class, "other");
  }

  @Override
  public String toString() {
    return "Event(" + name + (value == null ? "" : " " + value) + ")";
  }
}
