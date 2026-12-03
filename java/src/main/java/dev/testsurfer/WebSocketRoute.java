package dev.testsurfer;

import java.util.List;
import java.util.function.BiConsumer;
import java.util.function.Consumer;

/**
 * A socket the page opened that a {@code routeWebSocket} handler answers. The
 * page side talks to the page; {@link #connectToServer()} gives the side that
 * talks to the real server.
 */
public final class WebSocketRoute {
  private final Page page;
  final long id;
  private final String url;
  private final boolean serverSide;
  private Consumer<WebSocketFrame> onMessage;
  private BiConsumer<Integer, String> onClose;
  private WebSocketRoute server;

  WebSocketRoute(Page page, long id, String url, boolean serverSide) {
    this.page = page;
    this.id = id;
    this.url = url;
    this.serverSide = serverSide;
  }

  public String url() {
    return url;
  }

  /** Send to the page (page side) or to the server (server side). */
  public void send(String message) {
    send(WebSocketFrame.text(message));
  }

  public void send(byte[] message) {
    send(WebSocketFrame.binary(message));
  }

  void send(WebSocketFrame m) {
    if (!serverSide) {
      WebSocket ws = page.hooks.socket(id);
      if (ws != null) {
        ws.push(new WebSocket.Ev(WebSocket.Ev.Kind.RECEIVED, m));
      }
    }
    Hooks.wsCall(page, serverSide ? "wsServerSend" : "wsDeliver", List.of(id, m.wire()));
  }

  /** Options of {@code close}. */
  public static class CloseOptions {
    public Integer code;
    public String reason;

    public CloseOptions setCode(int code) {
      this.code = code;
      return this;
    }

    public CloseOptions setReason(String reason) {
      this.reason = reason;
      return this;
    }
  }

  /** Close the page's socket (page side) or the server's (server side). */
  public void close() {
    close(new CloseOptions());
  }

  public void close(CloseOptions options) {
    closeWith(options.code, options.reason);
  }

  void closeWith(Integer code, String reason) {
    Hooks.wsCall(page, serverSide ? "wsServerClose" : "wsCloseFake", List.of(id, code == null ? 1000 : code, reason == null ? "" : reason));
  }

  /** Handle each message instead of passing it on. */
  public synchronized void onMessage(Consumer<WebSocketFrame> handler) {
    this.onMessage = handler;
  }

  /** Handle the close (code, reason) instead of passing it on. */
  public synchronized void onClose(BiConsumer<Integer, String> handler) {
    this.onClose = handler;
  }

  /** Connect to the real server; messages flow through unless a handler takes them. */
  public WebSocketRoute connectToServer() {
    if (serverSide) {
      throw TestsurferException.usage("connectToServer must be called on the page side");
    }
    synchronized (this) {
      if (server != null) {
        return server;
      }
      server = new WebSocketRoute(page, id, url, true);
    }
    Tasks.spawn(() -> Hooks.wsCall(page, "wsConnect", List.of(id)));
    return server;
  }

  private synchronized WebSocketRoute server() {
    return server;
  }

  private synchronized Consumer<WebSocketFrame> messageHandler() {
    return onMessage;
  }

  private synchronized BiConsumer<Integer, String> closeHandler() {
    return onClose;
  }

  void onPageMessage(WebSocketFrame m) {
    Consumer<WebSocketFrame> h = messageHandler();
    WebSocketRoute s = server();
    if (h != null) {
      h.accept(m);
    } else if (s != null) {
      s.send(m);
    }
  }

  void onServerMessage(WebSocketFrame m) {
    WebSocketRoute s = server();
    Consumer<WebSocketFrame> h = s == null ? null : s.messageHandler();
    if (h != null) {
      h.accept(m);
    } else {
      send(m);
    }
  }

  void pageClosed(Integer code, String reason) {
    BiConsumer<Integer, String> h = closeHandler();
    WebSocketRoute s = server();
    if (h != null) {
      h.accept(code, reason);
    } else if (s != null) {
      s.closeWith(code, reason);
    }
    Hooks.wsCall(page, "wsCloseFake", List.of(id, code == null ? 1000 : code, reason == null ? "" : reason));
  }

  void serverClosed(Integer code, String reason) {
    WebSocketRoute s = server();
    BiConsumer<Integer, String> h = s == null ? null : s.closeHandler();
    if (h != null) {
      h.accept(code, reason);
    } else {
      closeWith(code, reason);
    }
  }
}
