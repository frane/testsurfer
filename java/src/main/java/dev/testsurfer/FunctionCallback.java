package dev.testsurfer;

/** A function the page calls through {@code exposeFunction}; it gets the call's arguments as JSON values. */
@FunctionalInterface
public interface FunctionCallback {
  Object call(Object... args);
}
