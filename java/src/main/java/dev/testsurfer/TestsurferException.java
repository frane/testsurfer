package dev.testsurfer;

/**
 * The error every call throws. The message reads like Playwright's for the
 * same failure, so a failing test looks the same in Java, Rust and Node.
 */
public class TestsurferException extends RuntimeException {
  private static final long serialVersionUID = 1L;
  private static final String DAEMON_PREFIX = "vibesurfer error: ";

  private final ErrorKind kind;

  public TestsurferException(ErrorKind kind, String message) {
    super(message);
    this.kind = kind;
  }

  public TestsurferException(ErrorKind kind, String message, Throwable cause) {
    super(message, cause);
    this.kind = kind;
  }

  public ErrorKind kind() {
    return kind;
  }

  /** The daemon's error code, for a {@link ErrorKind#DAEMON} error. */
  public String daemonCode() {
    String m = getMessage();
    if (kind != ErrorKind.DAEMON || m == null || !m.startsWith(DAEMON_PREFIX)) {
      return null;
    }
    String rest = m.substring(DAEMON_PREFIX.length());
    int sp = rest.indexOf(' ');
    return sp < 0 ? rest : rest.substring(0, sp);
  }

  static TestsurferException of(ErrorKind kind, String message) {
    return kind == ErrorKind.TIMEOUT ? new TimeoutError(message) : new TestsurferException(kind, message);
  }

  static TestsurferException usage(String message) {
    return new TestsurferException(ErrorKind.USAGE, message);
  }

  static TestsurferException connection(String message) {
    return new TestsurferException(ErrorKind.CONNECTION, message);
  }

  static TimeoutError timeout(String message) {
    return new TimeoutError(message);
  }

  /** An error envelope from the daemon: {@code ! CODE args...}. */
  static TestsurferException daemon(String code, java.util.List<String> args) {
    String message = args.isEmpty() ? DAEMON_PREFIX + code : DAEMON_PREFIX + code + " " + String.join(" ", args);
    return new TestsurferException(ErrorKind.DAEMON, message);
  }
}
