package dev.testsurfer;

import java.util.ArrayList;
import java.util.List;
import java.util.function.Consumer;
import java.util.function.Predicate;

/** A WebSocket the page opened (Playwright's {@code page.onWebSocket}). */
public final class WebSocket {
  /** What happened on a socket. */
  static final class Ev {
    enum Kind {
      SENT,
      RECEIVED,
      CLOSE,
      ERROR
    }

    final Kind kind;
    final WebSocketFrame frame;

    Ev(Kind kind, WebSocketFrame frame) {
      this.kind = kind;
      this.frame = frame;
    }
  }

  private static final double FRAME_TIMEOUT_MS = 30_000;

  private final String url;
  private final List<Ev> history = new ArrayList<>();
  private final List<Consumer<Ev>> listeners = new ArrayList<>();
  private boolean closed;

  WebSocket(String url) {
    this.url = url;
  }

  void push(Ev e) {
    List<Consumer<Ev>> ls;
    synchronized (this) {
      if (e.kind == Ev.Kind.CLOSE) {
        if (closed) {
          return;
        }
        closed = true;
      }
      history.add(e);
      ls = new ArrayList<>(listeners);
      notifyAll();
    }
    for (Consumer<Ev> l : ls) {
      try {
        l.accept(e);
      } catch (RuntimeException ignored) {
        // A listener's failure stays with it.
      }
    }
  }

  public String url() {
    return url;
  }

  public synchronized boolean isClosed() {
    return closed;
  }

  /**
   * The first event {@code test} accepts, from the socket's start (events
   * nobody waited for are kept, so none is missed). Fails after {@code timeoutMs}.
   */
  private synchronized Ev waitFor(Predicate<Ev> test, double timeoutMs, String api) {
    long deadline = System.nanoTime() + (long) (timeoutMs * 1e6);
    while (true) {
      for (Ev e : history) {
        if (test.test(e)) {
          return e;
        }
      }
      long left = (deadline - System.nanoTime()) / 1_000_000;
      if (left <= 0) {
        throw TestsurferException.timeout(api + ": Timeout " + (long) timeoutMs + "ms exceeded");
      }
      try {
        wait(left);
      } catch (InterruptedException ex) {
        Thread.currentThread().interrupt();
        throw TestsurferException.usage(api + ": interrupted");
      }
    }
  }

  /** The first frame the page sent. */
  public WebSocketFrame waitForFrameSent() {
    return waitFor(e -> e.kind == Ev.Kind.SENT, FRAME_TIMEOUT_MS, "webSocket.waitForFrameSent").frame;
  }

  /** Runs {@code callback}, then returns the first frame the page sent. */
  public WebSocketFrame waitForFrameSent(Runnable callback) {
    callback.run();
    return waitForFrameSent();
  }

  /** The first frame the page received. */
  public WebSocketFrame waitForFrameReceived() {
    return waitFor(e -> e.kind == Ev.Kind.RECEIVED, FRAME_TIMEOUT_MS, "webSocket.waitForFrameReceived").frame;
  }

  public WebSocketFrame waitForFrameReceived(Runnable callback) {
    callback.run();
    return waitForFrameReceived();
  }

  /** Runs {@code callback}, then waits until the socket closes. */
  public void waitForClose(Runnable callback) {
    callback.run();
    waitFor(e -> e.kind == Ev.Kind.CLOSE, FRAME_TIMEOUT_MS, "webSocket.waitForClose");
  }

  private void on(Ev.Kind kind, Consumer<WebSocketFrame> handler) {
    synchronized (this) {
      listeners.add(e -> {
        if (e.kind == kind) {
          handler.accept(e.frame);
        }
      });
    }
  }

  public void onFrameSent(Consumer<WebSocketFrame> handler) {
    on(Ev.Kind.SENT, handler);
  }

  public void onFrameReceived(Consumer<WebSocketFrame> handler) {
    on(Ev.Kind.RECEIVED, handler);
  }

  public void onClose(Consumer<WebSocket> handler) {
    synchronized (this) {
      listeners.add(e -> {
        if (e.kind == Ev.Kind.CLOSE) {
          handler.accept(this);
        }
      });
    }
  }

  public void onSocketError(Consumer<String> handler) {
    synchronized (this) {
      listeners.add(e -> {
        if (e.kind == Ev.Kind.ERROR) {
          handler.accept("error");
        }
      });
    }
  }

  @Override
  public String toString() {
    return "WebSocket(" + url + ")";
  }
}
