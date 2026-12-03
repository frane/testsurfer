package dev.testsurfer;

import java.util.ArrayList;
import java.util.Base64;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.TreeMap;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicLong;
import java.util.function.Consumer;

/**
 * Events: what a context's pages report, read from one stream.
 *
 * <p>vibesurfer puts everything on the session's {@code vs_net_poll} stream:
 * network traffic, popups, closes and dialogs, and the page events its shims
 * record (console, page errors, the document lifecycle, binding calls). A
 * context reads it on one background thread and hands each event to its
 * page's listeners, waiters, logs, routes and bindings.
 */
final class Hub {
  /** How long a stream read blocks in the daemon when nothing happens. */
  private static final int POLL_WAIT_MS = 1000;

  /** Ids for service worker requests, apart from the proxy's. */
  private static final AtomicLong SW_SEQ = new AtomicLong(1L << 62);

  private static final class Held {
    final Request request;
    final List<String> owners;

    Held(Request request, List<String> owners) {
      this.request = request;
      this.owners = owners;
    }
  }

  private final Map<String, Page> pages = new LinkedHashMap<>();
  /** Popups, which get their own navigation request only. */
  private final List<String> popups = new ArrayList<>();
  /** The popup whose navigation request comes next. */
  private String pendingPopup;
  private final Map<Long, Held> requests = new HashMap<>();
  private final AtomicBoolean routing = new AtomicBoolean();
  final EventState state = new EventState();
  /** Where a redirect leads, to the request that redirected. */
  private final Map<String, Request> redirects = new HashMap<>();
  /** Each page's last main-document response (what {@code goto} returns). */
  private final Map<String, Response> lastNav = new HashMap<>();

  synchronized void register(String pageId, Page page) {
    pages.put(pageId, page);
  }

  synchronized Page page(String id) {
    return pages.get(id);
  }

  synchronized void forgetNav(String pageId) {
    lastNav.remove(pageId);
  }

  synchronized Response lastNav(String pageId) {
    return lastNav.get(pageId);
  }

  /** Pages that get session-wide network events: every non-popup page. */
  private synchronized List<Map.Entry<String, Page>> netPages() {
    List<Map.Entry<String, Page>> out = new ArrayList<>();
    for (Map.Entry<String, Page> e : pages.entrySet()) {
      if (!popups.contains(e.getKey())) {
        out.add(Map.entry(e.getKey(), e.getValue()));
      }
    }
    return out;
  }

  private synchronized List<Page> allPages() {
    return new ArrayList<>(pages.values());
  }

  private boolean anyRoutes() {
    for (Page p : allPages()) {
      if (p.events.hasRoutes()) {
        return true;
      }
    }
    return state.hasRoutes();
  }

  /** The context's extra headers, then the pages'. */
  private Map<String, String> extraHeaders(List<Page> owners) {
    Map<String, String> out = state.extraHeaders();
    for (Page p : owners) {
      out.putAll(p.events.extraHeaders());
    }
    return out;
  }

  private boolean anyExtraHeaders() {
    for (Page p : allPages()) {
      if (!p.events.extraHeaders().isEmpty()) {
        return true;
      }
    }
    return !state.extraHeaders().isEmpty();
  }

  /** Hold requests while any route or extra header exists. */
  void syncRouting(Wire wire, String sessionId) {
    boolean want = anyRoutes() || anyExtraHeaders();
    if (routing.getAndSet(want) != want) {
      wire.call(new WireRequest("vs_net_route").arg(want ? "on" : "off").flag("session", sessionId));
    }
  }

  /** Start reading the context's stream on a background thread. */
  static void start(BrowserContext ctx) {
    Thread t =
        new Thread(
            () -> {
              while (!ctx.closed.get()) {
                Wire.Response resp;
                try {
                  resp = ctx.wire().call(new WireRequest("vs_net_poll").flag("session", ctx.sessionId).flag("wait-ms", POLL_WAIT_MS));
                } catch (RuntimeException e) {
                  try {
                    Thread.sleep(100);
                  } catch (InterruptedException ie) {
                    return;
                  }
                  continue;
                }
                for (StreamEvent ev : StreamEvent.parse(resp.body)) {
                  try {
                    ctx.hub.dispatch(ctx, ev);
                  } catch (RuntimeException e) {
                    // One bad event must not stop the stream.
                  }
                }
              }
            },
            "testsurfer-events-" + ctx.sessionId);
    t.setDaemon(true);
    t.start();
  }

  private void dispatch(BrowserContext ctx, StreamEvent ev) {
    switch (ev.type) {
      case EV:
        {
          Page p = page(ev.page);
          if (p != null) {
            for (Object e : ev.events) {
              pageEvent(p, e);
            }
          }
          break;
        }
      case REQ:
        onRequestEvent(ctx, ev);
        break;
      case RES:
        onResponse(ev);
        break;
      case FIN:
        {
          Held h;
          synchronized (this) {
            h = requests.remove(ev.id);
          }
          if (h != null) {
            deliverTo(h.owners, new Event("requestfinished", h.request));
          }
          break;
        }
      case FAIL:
        {
          Held h;
          synchronized (this) {
            h = requests.remove(ev.id);
          }
          if (h != null) {
            if (h.request.failure == null) {
              h.request.failure = ev.error;
            }
            deliverTo(h.owners, new Event("requestfailed", h.request));
          }
          break;
        }
      case PAGE:
        onPopup(ctx, ev.opener, ev.page, ev.url);
        break;
      case CLOSE:
        {
          Page p = page(ev.page);
          if (p != null) {
            p.markClosed();
            p.events.deliver(new Event("close", p));
          }
          break;
        }
      case CRASH:
        {
          Page p = page(ev.page);
          if (p != null) {
            p.events.deliver(new Event("crash", p));
          }
          break;
        }
      case DIALOG:
        {
          Page p = page(ev.page);
          if (p != null) {
            onDialog(p, new Dialog(ev.id, ev.kind, ev.message, ev.defaultValue, ctx.wire(), ctx.sessionId, p));
          }
          break;
        }
      case DOWNLOAD:
        {
          Page p = page(ev.page);
          if (p != null) {
            p.events.deliver(new Event("download", new Download(p, ev.id, ev.filename, ev.size, ev.mime, ev.url, ev.error)));
          }
          break;
        }
      case SW:
        serviceWorkerResponse(ctx, ev.info);
        break;
      default:
        break;
    }
  }

  /** A new request: linked to the redirect it continues, kept, delivered, then routed when routing is on. */
  private void onRequestEvent(BrowserContext ctx, StreamEvent ev) {
    // A popup's own navigation goes to the popup; the rest to every other page.
    String popup = null;
    if (ev.nav && ev.mainFrame) {
      synchronized (this) {
        popup = pendingPopup;
        pendingPopup = null;
      }
    }
    List<Map.Entry<String, Page>> owners;
    Page pp = popup == null ? null : page(popup);
    if (pp != null) {
      owners = new ArrayList<>();
      owners.add(Map.entry(popup, pp));
    } else {
      owners = netPages();
    }
    List<Page> ownerPages = new ArrayList<>();
    List<String> ownerIds = new ArrayList<>();
    for (Map.Entry<String, Page> o : owners) {
      ownerIds.add(o.getKey());
      ownerPages.add(o.getValue());
    }
    // Extra headers are part of the request, as handlers and listeners see it.
    Map<String, String> extra = extraHeaders(ownerPages);
    boolean extended = !extra.isEmpty();
    Map<String, String> headers = new TreeMap<>(ev.headers);
    headers.putAll(extra);
    // A hop of a redirect already reported: linked, and let through without routes.
    Request from;
    synchronized (this) {
      from = redirects.remove(ev.url);
    }
    Request request = new Request(ev.id, ev.url, ev.method, headers, ev.body, ev.kind, ev.nav, ev.mainFrame, ctx.wire(), ctx.sessionId);
    request.redirectedFrom = from;
    if (from != null) {
      from.redirectedTo = request;
    }
    synchronized (this) {
      requests.put(request.id, new Held(request, ownerIds));
    }
    for (Page p : ownerPages) {
      synchronized (p.events) {
        p.events.requests.add(request);
        if (p.events.requests.size() > EventState.REQUEST_CAP) {
          p.events.requests.remove(0);
        }
      }
      p.events.deliver(new Event("request", request));
    }
    state.deliver(new Event("request", request));
    if (routing.get()) {
      List<Page> routePages = from != null ? new ArrayList<>() : ownerPages;
      boolean skip = from != null;
      Tasks.spawn(() -> route(ctx, request, routePages, skip, extended));
    }
  }

  /** A response to a known request: attached to it, noted as a redirect or a page's last navigation, and delivered. */
  private void onResponse(StreamEvent ev) {
    Held h;
    synchronized (this) {
      h = requests.get(ev.id);
    }
    if (h == null) {
      return;
    }
    Request request = h.request;
    Response response = new Response(ev.id, ev.url, ev.status, ev.reason, new TreeMap<>(ev.headers), false, request, null);
    request.response = response;
    boolean redirect = ev.status >= 300 && ev.status < 400;
    if (redirect) {
      String loc = response.headerValue("location");
      if (loc != null) {
        String next = Page.resolveAgainst(response.url(), loc);
        synchronized (this) {
          redirects.put(next, request);
        }
      }
    } else if (request.isNavigationRequest() && request.mainFrame) {
      synchronized (this) {
        for (String owner : h.owners) {
          lastNav.put(owner, response);
        }
      }
    }
    deliverTo(h.owners, new Event("response", response));
  }

  /** A page the daemon opened as a popup: adopted, linked to its opener, and delivered. */
  private void onPopup(BrowserContext ctx, String opener, String pageId, String url) {
    Page popup = Page.adopt(ctx, pageId, url);
    synchronized (this) {
      popups.add(pageId);
      pendingPopup = pageId;
    }
    ctx.remember(popup);
    Page o = page(opener);
    if (o != null) {
      popup.opener = o;
      o.events.deliver(new Event("popup", popup));
    }
    state.deliver(new Event("page", popup));
  }

  /** A dialog on {@code p}: delivered, then answered by the page's first handler, or dismissed. */
  private static void onDialog(Page p, Dialog dialog) {
    Consumer<Dialog> handler = p.events.takeDialogHandler();
    p.events.deliver(new Event("dialog", dialog));
    Tasks.spawn(
        () -> {
          if (handler != null) {
            handler.accept(dialog);
          } else if (!dialog.answered()) {
            // No handler: dismissed, as Playwright does.
            dialog.dismiss();
          }
        });
  }

  /** A response a service worker built: a request and its response, body included, for every non-popup page. */
  private void serviceWorkerResponse(BrowserContext ctx, Object info) {
    String url = text(info, "url");
    long id = SW_SEQ.getAndIncrement();
    Request request = new Request(id, url, text(info, "method"), headersOf(info, "headers"), null, "fetch", false, true, ctx.wire(), ctx.sessionId);
    Long st = Json.getLong(info, "status");
    Response response =
        new Response(id, url, st == null ? 200 : st.intValue(), text(info, "statusText"), headersOf(info, "responseHeaders"), true, request, StreamEvent.unb64(text(info, "body")));
    request.response = response;
    List<String> owners = new ArrayList<>();
    for (Map.Entry<String, Page> e : netPages()) {
      owners.add(e.getKey());
    }
    deliverTo(owners, new Event("request", request));
    deliverTo(owners, new Event("response", response));
    deliverTo(owners, new Event("requestfinished", request));
  }

  private static String text(Object info, String k) {
    String s = Json.getString(info, k);
    return s == null ? "" : s;
  }

  private static Map<String, String> headersOf(Object info, String k) {
    Map<String, String> out = new TreeMap<>();
    List<Object> list = Json.asList(Json.get(info, k));
    if (list != null) {
      for (Object p : list) {
        List<Object> kv = Json.asList(p);
        if (kv != null && kv.size() >= 2 && kv.get(0) instanceof String && kv.get(1) instanceof String) {
          out.put(((String) kv.get(0)).toLowerCase(Locale.ROOT), (String) kv.get(1));
        }
      }
    }
    return out;
  }

  private void deliverTo(List<String> owners, Event e) {
    for (String id : owners) {
      Page p = page(id);
      if (p != null) {
        p.events.deliver(e);
      }
    }
    state.deliver(e);
  }

  /** A page event the shims recorded. */
  private static void pageEvent(Page page, Object e) {
    if (Hooks.hookEvent(page, e)) {
      return;
    }
    EventState st = page.events;
    String t = Json.getString(e, "t");
    switch (t == null ? "" : t) {
      case "console":
        {
          List<Object> args = new ArrayList<>();
          List<Object> raw = Json.asList(Json.get(e, "args"));
          if (raw != null) {
            for (Object x : raw) {
              args.add(Json.get(x, "v"));
            }
          }
          Long w = Json.getLong(e, "worker");
          String type = Json.getString(e, "type");
          String text = Json.getString(e, "text");
          ConsoleMessage m = new ConsoleMessage(type == null ? "log" : type, text == null ? "" : text, args, w == null ? null : page.worker(w), page);
          synchronized (st) {
            st.console.add(m);
            if (st.console.size() > EventState.CONSOLE_CAP) {
              st.console.remove(0);
            }
          }
          st.deliver(new Event("console", m));
          break;
        }
      case "pageerror":
        {
          String name = Json.getString(e, "name");
          String message = Json.getString(e, "message");
          String stack = Json.getString(e, "stack");
          PageError err = new PageError(name == null ? "Error" : name, message == null ? "" : message, stack == null ? "" : stack);
          synchronized (st) {
            st.errors.add(err);
            if (st.errors.size() > EventState.CONSOLE_CAP) {
              st.errors.remove(0);
            }
          }
          st.deliver(new Event("pageerror", err));
          break;
        }
      case "nav":
        {
          String url = Json.getString(e, "url");
          page.noteLocation(url == null ? "" : url);
          st.deliver(new Event("framenavigated", page.mainFrame()));
          break;
        }
      case "domcontentloaded":
        st.deliver(new Event("domcontentloaded", page));
        break;
      case "load":
        st.deliver(new Event("load", page));
        break;
      case "call":
        {
          String name = Json.getString(e, "name");
          Object id = Json.get(e, "id");
          List<Object> raw = Json.asList(Json.get(e, "args"));
          List<Object> args = raw == null ? new ArrayList<>() : raw;
          EventState.BindingCallback binding = st.binding(name);
          if (binding == null) {
            binding = page.context.hub.state.binding(name);
          }
          EventState.BindingCallback f = binding;
          Tasks.spawn(
              () -> {
                Map<String, Object> d;
                if (f == null) {
                  d = Json.obj("ok", true);
                } else {
                  try {
                    Object v = f.call(args);
                    d = v == null ? Json.obj("ok", true) : Json.obj("ok", true, "v", v);
                  } catch (RuntimeException ex) {
                    d = Json.obj("ok", false, "e", String.valueOf(ex.getMessage()));
                  }
                }
                String script = "window.__ts ? window.__ts.settle(" + Json.stringify(id) + ", " + Json.stringify(d) + ") : 'gone'";
                page.engineCall(script, null);
              });
          break;
        }
      case "request":
      case "response":
      case "requestfailed":
        // In proxy mode the stream reports every request; the shims' copies would double them.
        break;
      default:
        st.deliver(new Event("other", e));
    }
  }

  /**
   * Run the routes for a held request: the owning pages' first, then the
   * context's; with none deciding, it continues. A redirect hop skips them.
   * Extra headers go on whichever way it continues.
   */
  private static void route(BrowserContext ctx, Request request, List<Page> pages, boolean skipRoutes, boolean extended) {
    Route.Overrides fallthrough = new Route.Overrides();
    if (extended) {
      fallthrough.headers = new TreeMap<>(request.headers);
    }
    List<EventState> states = new ArrayList<>();
    if (!skipRoutes) {
      for (Page p : pages) {
        states.add(p.events);
      }
      states.add(ctx.hub.state);
    }
    for (EventState st : states) {
      // Later routes take precedence, as in Playwright.
      List<Consumer<Route>> picked = new ArrayList<>();
      synchronized (st) {
        for (int i = st.routes.size() - 1; i >= 0; i--) {
          EventState.RouteEntry r = st.routes.get(i);
          if (r.matcher.matches(request.url()) && (r.times == null || r.times > 0)) {
            if (r.times != null) {
              r.times--;
            }
            picked.add(r.handler);
          }
        }
        st.routes.removeIf(r -> r.times != null && r.times <= 0);
      }
      for (Consumer<Route> handler : picked) {
        Route route = new Route(request, fallthrough);
        boolean failed = false;
        try {
          handler.accept(route);
        } catch (RuntimeException | AssertionError e) {
          failed = true;
        }
        switch (route.settled()) {
          case FELL_BACK:
            fallthrough = route.fallthrough();
            break;
          case DECIDED:
            return;
          case PENDING:
          default:
            // Returned without deciding: the request waits, as in Playwright, unless the handler failed.
            if (failed) {
              try {
                route.abort();
              } catch (RuntimeException ignored) {
                // Already gone.
              }
            }
            return;
        }
      }
    }
    try {
      new Route(request, fallthrough).resume();
    } catch (RuntimeException ignored) {
      // The page went away.
    }
  }

  static String b64(byte[] b) {
    return Base64.getEncoder().encodeToString(b);
  }
}
