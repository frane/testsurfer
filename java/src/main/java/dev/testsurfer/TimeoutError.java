package dev.testsurfer;

/** An action or wait ran out of time (Playwright's {@code TimeoutError}). */
public class TimeoutError extends TestsurferException {
  private static final long serialVersionUID = 1L;

  public TimeoutError(String message) {
    super(ErrorKind.TIMEOUT, message);
  }
}
