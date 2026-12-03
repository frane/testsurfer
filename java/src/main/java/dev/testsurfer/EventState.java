package dev.testsurfer;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.TreeMap;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicLong;
import java.util.function.Consumer;
import java.util.function.Predicate;

/** One page's (or a context's) listeners, waiters, logs and handlers. */
final class EventState {
  /** Kept per page, as Playwright keeps them. */
  static final int CONSOLE_CAP = 200;

  static final int REQUEST_CAP = 100;

  private static final AtomicLong NEXT_ID = new AtomicLong(1);

  static long nextId() {
    return NEXT_ID.getAndIncrement();
  }

  static final class Waiter {
    final Predicate<Event> test;
    final CompletableFuture<Event> future = new CompletableFuture<>();

    Waiter(Predicate<Event> test) {
      this.test = test;
    }
  }

  static final class RouteEntry {
    final UrlMatcher matcher;
    final Consumer<Route> handler;
    /** Runs left; null for unlimited. */
    Integer times;
    final long id = nextId();

    RouteEntry(UrlMatcher matcher, Consumer<Route> handler, Integer times) {
      this.matcher = matcher;
      this.handler = handler;
      this.times = times;
    }
  }

  static final class DialogHandler {
    final Consumer<Dialog> handler;
    final boolean once;

    DialogHandler(Consumer<Dialog> handler, boolean once) {
      this.handler = handler;
      this.once = once;
    }
  }

  private final List<Map.Entry<Long, Consumer<Event>>> listeners = new ArrayList<>();
  private final List<Waiter> waiters = new ArrayList<>();
  final List<DialogHandler> dialogs = new ArrayList<>();
  final Map<String, BindingCallback> bindings = new HashMap<>();
  final List<RouteEntry> routes = new ArrayList<>();
  final List<ConsoleMessage> console = new ArrayList<>();
  final List<PageError> errors = new ArrayList<>();
  final List<Request> requests = new ArrayList<>();
  /** {@code setExtraHTTPHeaders}, lowercase names. */
  final Map<String, String> extraHeaders = new TreeMap<>();

  /** A function the page calls by name (exposeFunction). */
  interface BindingCallback {
    Object call(List<Object> args);
  }

  /** Hand {@code e} to waiters (once) and listeners. */
  void deliver(Event e) {
    List<Consumer<Event>> ls = new ArrayList<>();
    synchronized (this) {
      List<Waiter> keep = new ArrayList<>();
      for (Waiter w : waiters) {
        if (w.future.isDone()) {
          continue;
        }
        boolean hit;
        try {
          hit = w.test.test(e);
        } catch (RuntimeException ex) {
          hit = false;
        }
        if (hit) {
          w.future.complete(e);
        } else {
          keep.add(w);
        }
      }
      waiters.clear();
      waiters.addAll(keep);
      for (Map.Entry<Long, Consumer<Event>> l : listeners) {
        ls.add(l.getValue());
      }
    }
    for (Consumer<Event> l : ls) {
      try {
        l.accept(e);
      } catch (RuntimeException | AssertionError ex) {
        // A listener's failure stays with the listener.
      }
    }
  }

  synchronized Waiter waiter(Predicate<Event> test) {
    Waiter w = new Waiter(test);
    waiters.add(w);
    return w;
  }

  synchronized void dropWaiter(Waiter w) {
    waiters.remove(w);
  }

  synchronized long addListener(Consumer<Event> l) {
    long id = nextId();
    listeners.add(Map.entry(id, l));
    return id;
  }

  synchronized void removeListener(long id) {
    listeners.removeIf(e -> e.getKey() == id);
  }

  synchronized void addRoute(UrlMatcher m, Consumer<Route> h, Integer times) {
    routes.add(new RouteEntry(m, h, times));
  }

  synchronized boolean hasRoutes() {
    return !routes.isEmpty();
  }

  synchronized void addBinding(String name, BindingCallback f) {
    if (bindings.containsKey(name)) {
      throw TestsurferException.usage("Function \"" + name + "\" has been already registered");
    }
    bindings.put(name, f);
  }

  synchronized BindingCallback binding(String name) {
    return bindings.get(name);
  }

  synchronized void addDialogHandler(Consumer<Dialog> h, boolean once) {
    dialogs.add(new DialogHandler(h, once));
  }

  synchronized void removeDialogHandler(Consumer<Dialog> h) {
    dialogs.removeIf(d -> d.handler == h);
  }

  /** The first dialog handler, removed when it is a once handler. */
  synchronized Consumer<Dialog> takeDialogHandler() {
    if (dialogs.isEmpty()) {
      return null;
    }
    DialogHandler d = dialogs.get(0);
    if (d.once) {
      dialogs.remove(0);
    }
    return d.handler;
  }

  synchronized Map<String, String> extraHeaders() {
    return new TreeMap<>(extraHeaders);
  }

  /** Wait on a waiter, failing after {@code timeoutMs} (zero: no limit). */
  static Event await(EventState owner, Waiter w, double timeoutMs, String what) {
    try {
      if (timeoutMs <= 0) {
        return w.future.get();
      }
      return w.future.get((long) Math.ceil(timeoutMs), TimeUnit.MILLISECONDS);
    } catch (java.util.concurrent.TimeoutException e) {
      owner.dropWaiter(w);
      throw TestsurferException.timeout(what + ": Timeout " + (long) timeoutMs + "ms exceeded while waiting for event");
    } catch (InterruptedException e) {
      Thread.currentThread().interrupt();
      owner.dropWaiter(w);
      throw TestsurferException.usage(what + ": interrupted");
    } catch (ExecutionException e) {
      throw TestsurferException.usage(what + ": Target page, context or browser has been closed");
    }
  }

  /** Fail every waiter: the page or context closed. */
  void closeWaiters() {
    List<Waiter> ws;
    synchronized (this) {
      ws = new ArrayList<>(waiters);
      waiters.clear();
    }
    for (Waiter w : ws) {
      w.future.completeExceptionally(new IllegalStateException("closed"));
    }
  }
}
