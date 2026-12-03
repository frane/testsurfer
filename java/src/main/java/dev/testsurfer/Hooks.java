package dev.testsurfer;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.function.Consumer;

/**
 * WebSockets, workers and file choosers, from what the page shims report on
 * the session stream (vibesurfer's {@code engine/shims}): {@code ws*} rows for
 * sockets (and routed sockets the client answers), {@code worker} /
 * {@code workerClose}, and {@code filechooser}. Calls back into the page go
 * through {@code window.__ts}.
 */
final class Hooks {
  private Hooks() {}

  /** A page's sockets, socket routes and workers. */
  static final class State {
    private final Map<Long, WebSocket> sockets = new HashMap<>();
    private final Map<Long, WebSocketRoute> routed = new HashMap<>();
    private final List<Map.Entry<UrlMatcher, Consumer<WebSocketRoute>>> routes = new ArrayList<>();
    private final Map<Long, Worker> workers = new HashMap<>();

    synchronized WebSocket socket(long id) {
      return sockets.get(id);
    }

    synchronized WebSocketRoute routed(long id) {
      return routed.get(id);
    }

    synchronized List<Worker> workers() {
      return new ArrayList<>(workers.values());
    }

    synchronized Worker worker(long id) {
      return workers.get(id);
    }
  }

  static void wsCall(Page page, String f, Object args) {
    String script = "(a) => { if (window.__ts && window.__ts." + f + ") window.__ts." + f + "(...a); return null; }";
    page.evaluate(script, args);
  }

  /** Answer the page's WebSockets whose URL matches with {@code handler} instead of the server. */
  static void routeWebSocket(Page page, Object url, Consumer<WebSocketRoute> handler) {
    UrlMatcher m = UrlMatcher.of(url, s -> page.resolveUrl(s).replaceFirst("^http", "ws"));
    synchronized (page.hooks) {
      page.hooks.routes.add(0, Map.entry(m, handler));
    }
    String on = "window.__ts && (window.__ts.wsRouting = true);";
    page.addInitScript(on);
    if (page.pageIdOrNull() != null) {
      page.evaluate("() => { " + on + " return null; }");
    }
  }

  /** A shim row for sockets, workers or file choosers; false for other rows. */
  static boolean hookEvent(Page page, Object e) {
    String t = Json.getString(e, "t");
    t = t == null ? "" : t;
    Long idv = Json.getLong(e, "id");
    long id = idv == null ? 0 : idv;
    if (t.startsWith("ws")) {
      return socketEvent(page, t, id, e);
    }
    switch (t) {
      case "worker":
        {
          String url = Json.getString(e, "url");
          Worker w = new Worker(page, id, url == null ? "" : url);
          synchronized (page.hooks) {
            page.hooks.workers.put(id, w);
          }
          page.events.deliver(new Event("worker", w));
          return true;
        }
      case "workerClose":
        synchronized (page.hooks) {
          page.hooks.workers.remove(id);
        }
        return true;
      case "filechooser":
        page.events.deliver(new Event("filechooser", new FileChooser(page, id, Json.getBool(e, "multiple"))));
        return true;
      default:
        return false;
    }
  }

  /** A WebSocket shim row (type {@code t}, socket {@code id}); false for an unknown type. */
  private static boolean socketEvent(Page page, String t, long id, Object e) {
    WebSocketFrame d = WebSocketFrame.fromWire(Json.get(e, "d"));
    Long c = Json.getLong(e, "code");
    Integer code = c == null ? null : c.intValue();
    String reason = Json.getString(e, "reason");
    switch (t) {
      case "ws":
        {
          String url = Json.getString(e, "url");
          WebSocket ws = new WebSocket(url == null ? "" : url);
          synchronized (page.hooks) {
            page.hooks.sockets.put(id, ws);
          }
          page.events.deliver(new Event("websocket", ws));
          return true;
        }
      case "wsSent":
        push(page, id, WebSocket.Ev.Kind.SENT, d);
        return true;
      case "wsRecv":
        push(page, id, WebSocket.Ev.Kind.RECEIVED, d);
        return true;
      case "wsClose":
      case "wsError":
        {
          WebSocket ws = page.hooks.socket(id);
          if (ws != null) {
            if (t.equals("wsError")) {
              ws.push(new WebSocket.Ev(WebSocket.Ev.Kind.ERROR, null));
            }
            ws.push(new WebSocket.Ev(WebSocket.Ev.Kind.CLOSE, null));
          }
          return true;
        }
      case "wsRouted":
        {
          String url = Json.getString(e, "url");
          routedSocket(page, id, url == null ? "" : url);
          return true;
        }
      case "wsPageSend":
        {
          push(page, id, WebSocket.Ev.Kind.SENT, d);
          WebSocketRoute r = page.hooks.routed(id);
          if (r != null) {
            Tasks.spawn(() -> r.onPageMessage(d));
          }
          return true;
        }
      case "wsPageClose":
        {
          WebSocketRoute r = page.hooks.routed(id);
          if (r != null) {
            Tasks.spawn(() -> r.pageClosed(code, reason));
          }
          WebSocket ws = page.hooks.socket(id);
          if (ws != null) {
            ws.push(new WebSocket.Ev(WebSocket.Ev.Kind.CLOSE, null));
          }
          return true;
        }
      case "wsServerMsg":
        {
          WebSocketRoute r = page.hooks.routed(id);
          if (r != null) {
            Tasks.spawn(() -> r.onServerMessage(d));
          }
          return true;
        }
      case "wsServerClose":
        {
          WebSocketRoute r = page.hooks.routed(id);
          if (r != null) {
            Tasks.spawn(() -> r.serverClosed(code, reason));
          }
          return true;
        }
      case "wsServerOpen":
      case "wsServerError":
        return true;
      default:
        return false;
    }
  }

  private static void push(Page page, long id, WebSocket.Ev.Kind kind, WebSocketFrame d) {
    WebSocket ws = page.hooks.socket(id);
    if (ws != null) {
      ws.push(new WebSocket.Ev(kind, d));
    }
  }

  /**
   * A socket the page opened while routing is on: kept, delivered, then handed
   * to the first route matching its URL, or connected to the server.
   */
  private static void routedSocket(Page page, long id, String url) {
    WebSocketRoute route = new WebSocketRoute(page, id, url, false);
    WebSocket ws = new WebSocket(url);
    Consumer<WebSocketRoute> handler = null;
    synchronized (page.hooks) {
      page.hooks.sockets.put(id, ws);
      page.hooks.routed.put(id, route);
      for (Map.Entry<UrlMatcher, Consumer<WebSocketRoute>> r : page.hooks.routes) {
        if (r.getKey().matches(url)) {
          handler = r.getValue();
          break;
        }
      }
    }
    page.events.deliver(new Event("websocket", ws));
    Consumer<WebSocketRoute> h = handler;
    Tasks.spawn(
        () -> {
          try {
            wsCall(page, "wsOpen", List.of(id));
          } catch (RuntimeException ignored) {
            // The page went away.
          }
          if (h != null) {
            h.accept(route);
          } else {
            route.connectToServer();
          }
        });
  }
}
