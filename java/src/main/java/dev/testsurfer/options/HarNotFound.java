package dev.testsurfer.options;

/** What {@code routeFromHAR} does with a request the HAR has no entry for. */
public enum HarNotFound {
  ABORT,
  FALLBACK
}
