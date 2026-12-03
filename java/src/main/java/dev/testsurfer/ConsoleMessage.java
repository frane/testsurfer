package dev.testsurfer;

import java.util.List;

/** A console message from the page or one of its workers. */
public final class ConsoleMessage {
  private final String type;
  private final String text;
  private final List<Object> args;
  private final Worker worker;
  private final Page page;

  ConsoleMessage(String type, String text, List<Object> args, Worker worker, Page page) {
    this.type = type;
    this.text = text;
    this.args = args;
    this.worker = worker;
    this.page = page;
  }

  /** {@code log}, {@code info}, {@code warning}, {@code error} or {@code debug}. */
  public String type() {
    return type;
  }

  public String text() {
    return text;
  }

  /** The arguments as JSON values ({@code null} for what JSON cannot hold). */
  public List<Object> args() {
    return args;
  }

  /** The worker that logged it, or null. */
  public Worker worker() {
    return worker;
  }

  public Page page() {
    return page;
  }

  @Override
  public String toString() {
    return "ConsoleMessage(" + type + " " + text + ")";
  }
}
