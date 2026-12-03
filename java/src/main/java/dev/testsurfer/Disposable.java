package dev.testsurfer;

/** Ends what started it when disposed (or closed, in try-with-resources). */
public final class Disposable implements AutoCloseable {
  private final Runnable end;
  private boolean done;

  Disposable(Runnable end) {
    this.end = end;
  }

  public synchronized void dispose() {
    if (!done) {
      done = true;
      end.run();
    }
  }

  @Override
  public void close() {
    dispose();
  }
}
