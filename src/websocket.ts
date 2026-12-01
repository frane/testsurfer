/**
 * WebSockets: page.on('websocket') and page.routeWebSocket().
 *
 * vibesurfer's page shims wrap the page's WebSocket constructor at
 * document start. A socket nobody routes is the real one, with its
 * frames reported on the session's event stream. While routes exist, a new socket is a stand-in
 * the test drives (WebSocketRoute): it opens at once, what the page
 * sends goes to the route, and connectToServer() opens the real socket
 * behind it, forwarding both ways unless a handler takes the messages.
 */

import { EventEmitter } from 'node:events';

export interface WireFrame {
  s?: string;
  b?: string;
}

const payload = (d: WireFrame | undefined): string | Buffer => (d?.b !== undefined ? Buffer.from(d.b, 'base64') : (d?.s ?? ''));
const wire = (m: string | Buffer): WireFrame => (typeof m === 'string' ? { s: m } : { b: Buffer.from(m).toString('base64') });

/** A page's WebSocket as Playwright reports it. */
export class WebSocket extends EventEmitter {
  private readonly address: string;
  private closed = false;

  /** Frames that came before anyone listened for them, delivered to the first listener. */
  private readonly held = new Map<string, unknown[]>();

  constructor(url: string) {
    super();
    this.address = url;
    this.on('newListener', (event: string) => {
      const q = this.held.get(event);
      if (!q) return;
      this.held.delete(event);
      setImmediate(() => {
        for (const arg of q) this.emit(event, arg);
      });
    });
  }

  private deliver(event: string, arg: unknown): void {
    if (this.listenerCount(event) > 0) this.emit(event, arg);
    else {
      const q = this.held.get(event) ?? [];
      q.push(arg);
      this.held.set(event, q);
    }
  }

  url(): string {
    return this.address;
  }

  isClosed(): boolean {
    return this.closed;
  }

  /** @internal */
  frame(kind: 'framesent' | 'framereceived', d: WireFrame | undefined): void {
    this.deliver(kind, { payload: payload(d) });
  }

  /** @internal */
  ended(error: boolean): void {
    if (error) this.deliver('socketerror', 'WebSocket error');
    if (this.closed) return;
    this.closed = true;
    this.deliver('close', this);
  }

  waitForEvent(event: string, options: { predicate?: (arg: any) => boolean | Promise<boolean>; timeout?: number } | ((arg: any) => boolean) = {}): Promise<any> {
    const opts = typeof options === 'function' ? { predicate: options } : options;
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        this.off(event, fn);
        reject(new Error(`webSocket.waitForEvent: Timeout ${opts.timeout ?? 30_000}ms exceeded while waiting for event "${event}"`));
      }, opts.timeout ?? 30_000);
      const fn = (arg: unknown) => {
        void Promise.resolve(opts.predicate ? opts.predicate(arg) : true).then((ok) => {
          if (!ok) return;
          clearTimeout(timer);
          this.off(event, fn);
          resolve(arg);
        });
      };
      this.on(event, fn);
    });
  }
}

/** What a WebSocketRoute needs from its page. */
export interface WsPage {
  /** Run a `window.__ts` WebSocket call in the page. */
  wsCall(fn: string, ...args: unknown[]): Promise<void>;
}

type MessageHandler = (message: string | Buffer) => unknown;
type CloseHandler = (code: number | undefined, reason: string | undefined) => unknown;

/** One routed socket (Playwright's WebSocketRoute): the page's side, or with connectToServer() the server's. */
export class WebSocketRoute {
  private readonly page: WsPage;
  private readonly id: number;
  private readonly address: string;
  private readonly serverSide: boolean;
  /** @internal */ messageHandler: MessageHandler | null = null;
  /** @internal */ closeHandler: CloseHandler | null = null;
  /** @internal */ server: WebSocketRoute | null = null;
  /** @internal */ peer: WebSocketRoute | null = null;

  /** @internal */
  constructor(page: WsPage, id: number, url: string, serverSide: boolean) {
    this.page = page;
    this.id = id;
    this.address = url;
    this.serverSide = serverSide;
  }

  url(): string {
    return this.address;
  }

  /** Send a message to the page (or, on the server side, to the server). */
  async send(message: string | Buffer): Promise<void> {
    await this.page.wsCall(this.serverSide ? 'wsServerSend' : 'wsDeliver', this.id, wire(message));
  }

  /** Close the page's socket (or the server connection). */
  async close(options: { code?: number; reason?: string } = {}): Promise<void> {
    await this.page.wsCall(this.serverSide ? 'wsServerClose' : 'wsCloseFake', this.id, options.code ?? 1000, options.reason ?? '');
  }

  /** Take the messages this side receives, instead of forwarding them. */
  onMessage(handler: MessageHandler): void {
    this.messageHandler = handler;
  }

  /** Called when this side closes, instead of closing the other side. */
  onClose(handler: CloseHandler): void {
    this.closeHandler = handler;
  }

  /** Open the real connection behind the page's socket; returns its side. */
  connectToServer(): WebSocketRoute {
    if (this.serverSide) throw new Error('connectToServer must be called on the page side');
    if (this.server) return this.server;
    const s = new WebSocketRoute(this.page, this.id, this.address, true);
    s.peer = this;
    this.server = s;
    void this.page.wsCall('wsConnect', this.id);
    return s;
  }

  /** @internal What the page sent. */
  async fromPage(d: WireFrame | undefined): Promise<void> {
    const m = payload(d);
    if (this.messageHandler) await this.messageHandler(m);
    else if (this.server) await this.server.send(m);
  }

  /** @internal What the server sent. */
  async fromServer(d: WireFrame | undefined): Promise<void> {
    const m = payload(d);
    if (this.server?.messageHandler) await this.server.messageHandler(m);
    else await this.send(m);
  }

  /** @internal The page closed its socket. */
  async pageClosed(code: number | undefined, reason: string | undefined): Promise<void> {
    if (this.closeHandler) await this.closeHandler(code, reason);
    else if (this.server) await this.server.close({ ...(code ? { code } : {}), ...(reason ? { reason } : {}) });
    await this.page.wsCall('wsCloseFake', this.id, code ?? 1000, reason ?? '');
  }

  /** @internal The server closed the connection. */
  async serverClosed(code: number | undefined, reason: string | undefined): Promise<void> {
    if (this.server?.closeHandler) await this.server.closeHandler(code, reason);
    else await this.close({ ...(code ? { code } : {}), ...(reason ? { reason } : {}) });
  }
}
