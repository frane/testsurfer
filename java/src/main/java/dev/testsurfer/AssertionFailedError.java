package dev.testsurfer;

/**
 * A web-first assertion that did not hold. It is an {@link AssertionError},
 * so test runners report it as a failure, not an error.
 */
public class AssertionFailedError extends AssertionError {
  private static final long serialVersionUID = 1L;

  public AssertionFailedError(String message) {
    super(message);
  }

  public ErrorKind kind() {
    return ErrorKind.ASSERTION;
  }
}
