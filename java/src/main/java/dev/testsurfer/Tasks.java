package dev.testsurfer;

import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.atomic.AtomicInteger;

/** Background work: route, dialog, binding and socket handlers, and each context's event stream. */
final class Tasks {
  private static final AtomicInteger SEQ = new AtomicInteger();
  private static final ExecutorService POOL =
      Executors.newCachedThreadPool(
          r -> {
            Thread t = new Thread(r, "testsurfer-" + SEQ.incrementAndGet());
            t.setDaemon(true);
            return t;
          });

  private Tasks() {}

  /** Run {@code r} in the background; what it throws is dropped. */
  static void spawn(Runnable r) {
    POOL.execute(
        () -> {
          try {
            r.run();
          } catch (RuntimeException | AssertionError e) {
            // A handler's failure has nowhere to go; the call that waits on it times out.
          }
        });
  }

  static void sleep(long ms) {
    try {
      Thread.sleep(ms);
    } catch (InterruptedException e) {
      Thread.currentThread().interrupt();
      throw TestsurferException.usage("interrupted");
    }
  }
}
