package dev.testsurfer.options;

/** Cursor and keyboard cadence for trusted input: {@code ROBOTIC} (instant, for tests), {@code CAREFUL} (a single move, no path) or {@code HUMAN} (a humanized path and timing). */
public enum InputMode {
  ROBOTIC,
  CAREFUL,
  HUMAN
}
