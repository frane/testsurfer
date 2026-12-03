package dev.testsurfer;

/** An uncaught error in the page. */
public final class PageError {
  private final String name;
  private final String message;
  private final String stack;

  PageError(String name, String message, String stack) {
    this.name = name;
    this.message = message;
    this.stack = stack;
  }

  public String name() {
    return name;
  }

  public String message() {
    return message;
  }

  public String stack() {
    return stack;
  }

  @Override
  public String toString() {
    return name + ": " + message;
  }
}
