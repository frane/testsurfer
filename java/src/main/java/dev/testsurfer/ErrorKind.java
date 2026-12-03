package dev.testsurfer;

/** The kind of a {@link TestsurferException}, for tests that expect a particular failure. */
public enum ErrorKind {
  /** An action or wait ran out of time. */
  TIMEOUT,
  /** A one-element operation matched more than one element. */
  STRICT_MODE,
  /** A web-first assertion did not hold before its timeout. */
  ASSERTION,
  /** Code in the page threw. */
  PAGE,
  /** The page navigated away while the call ran. */
  CONTEXT_DESTROYED,
  /** vibesurfer answered with an error envelope. */
  DAEMON,
  /** The daemon could not be found, started or reached. */
  CONNECTION,
  /** The call was used wrongly (bad arguments, a closed page). */
  USAGE
}
