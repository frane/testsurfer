/**
 * Running code in the page: plain evaluation through vs_inspect, and
 * calls into the page engine vibesurfer installs in each document
 * (vs_engine for one call, vs_locate for locator requests, which the
 * daemon retries until the element is ready). The Page owns one and
 * delegates evaluate(), evaluateHandle(), waitForFunction() and the
 * engine calls locators make.
 */

import type { WireClient } from './client.ts';
import { ElementHandle } from './element-handle.ts';
import type { PageEvents } from './events.ts';
import { JSHandle } from './handle.ts';
import type { Page } from './page.ts';
import { FRAMES_CALL } from './page-frames.ts';
import type { PageSession } from './page-session.ts';
import { sleep } from './retry.ts';
import { deserializeValue, serializeValue } from './serialize.ts';

/** Page state every engine reply carries. */
interface PageState {
  /** location.href when the call returned. */
  u?: string;
  /** A service worker controls the page. */
  sw?: boolean;
  /** The page's iframe count. */
  fc?: number;
  e?: { name?: string; message: string; stack?: string };
  /** The document went away under the call (a navigation). */
  gone?: boolean;
}

/** What vs_engine answers. */
interface EngineReply extends PageState {
  v?: unknown;
}

/** What vs_locate answers. */
export interface LocateReply extends PageState {
  k?: 'ok' | 'none' | 'strict' | 'retry' | 'handler';
  /** The op's result (k: ok), deserialized. */
  v?: unknown;
  /** Elements matched. */
  n?: number;
  /** Preview of the element a one-element op ran on. */
  p?: string;
  /** What the element was not yet (k: retry). */
  why?: string;
  /** Previews of the matches (k: strict). */
  strict?: string[];
  /** Which handler's locator showed up (k: handler). */
  i?: number;
  /** The wait ran out; the rest is the last attempt. */
  timeout?: boolean;
  /** An assertion's last sample (op expect, k: retry), deserialized. */
  sample?: unknown;
  /** With a click: how many native clicks it took (a lost click is repeated). */
  clicks?: number;
  /** With a click: the page's token after it. */
  token?: string;
  /** With a click: the tree change of its last click (delta or full tree lines). */
  change?: string[];
}

/** A locator request: the chain, the op, its arguments. */
export interface LocateRequest {
  steps: unknown[];
  op: string;
  args?: unknown;
  many?: boolean;
  first?: boolean;
}

/** waitForFunction's default polling interval, one animation frame. */
const DEFAULT_POLL_MS = 16;
/**
 * The longest single vs_locate wait. Longer waits are made of several,
 * so each request stays inside the wire client's request timeout.
 */
const LOCATE_CHUNK_MS = 30_000;

/** What PageEngine needs from its page. */
export interface EngineHost {
  readonly page: Page;
  readonly client: WireClient;
  readonly sessionId: string;
  readonly session: PageSession;
  readonly events: PageEvents;
  ensureOpen(): Promise<void>;
  actionTimeout(): number;
  /** An engine call in the main frame saw this URL and service-worker state. */
  noteLocation(href: string | undefined, sw: boolean | undefined): void;
  /** An engine call in the main frame counted this many iframes. */
  noteFrameCount(count: number): Promise<void>;
}

export class PageEngine {
  private readonly host: EngineHost;

  constructor(host: EngineHost) {
    this.host = host;
  }

  /**
   * Evaluate a JavaScript expression or function in the page and
   * return its JSON-serializable result. A function is called with no
   * arguments. Runs through vs_inspect eval, which reads the page
   * without mutating the daemon's state token.
   */
  async evaluate<T = unknown, A = unknown>(fn: string | ((arg: A) => unknown), arg?: A): Promise<T> {
    const a = JSON.stringify(serializeValue(arg));
    // A function, or a string holding one, is called with `arg`; any
    // other string is an expression. Promises are awaited.
    const src = typeof fn === 'function' ? fn.toString() : fn;
    const body = `(function(){var v=(${src});return typeof v==='function'?v(E.des(${a})):v;})()`;
    return (await this.engineCall(body)) as T;
  }

  /** Raw evaluate through vs_inspect: JSON in, JSON out, no promise handling. */
  async rawEval<T>(src: string, frame: string | null = null): Promise<T> {
    await this.host.ensureOpen();
    const flags: Record<string, string | true> = { session: this.host.sessionId, full: true };
    // A subframe by URL, cross-origin ones included (vibesurfer 0.2.16+).
    if (frame !== null) flags['frame'] = frame;
    const resp = await this.host.client.call('vs_inspect', ['eval', this.host.session.id, `JSON.stringify(${src}) ?? "null"`], flags);
    const line = resp.body.find((l) => l.startsWith('result='));
    if (line === undefined) {
      throw new Error(`evaluate failed: ${resp.body.join(' ').slice(0, 300)}`);
    }
    return JSON.parse(line.slice('result='.length)) as T;
  }

  /**
   * Run `body` (an expression that may use the engine as `E`) in the
   * page, or in the subframe with URL `frame`. The daemon installs the
   * engine and waits out promises; page exceptions become thrown Errors.
   */
  async engineCall(body: string, frame: string | null = null): Promise<unknown> {
    await this.host.ensureOpen();
    const flags: Record<string, string | true> = { session: this.host.sessionId };
    if (frame !== null) flags['frame'] = frame;
    // The daemon waits out a promise the page has not settled (a fetch
    // a route holds), so the call blocks its connection: take it off
    // the shared one, as Playwright runs overlapping evaluates at once.
    const resp = await this.host.client.callAside('vs_engine', [this.host.session.id, body], flags);
    const r = this.replyOf<EngineReply>(resp.body, 'vs_engine');
    await this.afterCall(r, frame === null, body !== FRAMES_CALL, !body.startsWith('E.doc'));
    return deserializeValue(r.v);
  }

  /**
   * One locator request (vs_locate). With `wait`, the daemon retries
   * until the element is there and ready, more than one matches, a
   * handler's locator shows up, or `timeout` runs out; 0 waits without
   * limit. `fn` is a function source the op calls. With `click`
   * (op clickPoint), vibesurfer clicks the point once it is ready.
   */
  async locate(
    req: LocateRequest,
    opts: { fn?: string | undefined; wait?: boolean; timeout?: number; handlers?: unknown[][]; click?: Record<string, unknown> } = {},
  ): Promise<LocateReply> {
    await this.host.ensureOpen();
    const wait = opts.wait ?? false;
    const budget = opts.timeout ?? 0;
    const deadline = budget > 0 ? Date.now() + budget : Infinity;
    for (;;) {
      const chunk = Math.max(1, Math.min(LOCATE_CHUNK_MS, deadline - Date.now()));
      const request = {
        ...req,
        wait,
        ...(opts.fn ? { fn: opts.fn } : {}),
        ...(opts.handlers?.length ? { handlers: opts.handlers } : {}),
        ...(opts.click ? { click: opts.click } : {}),
      };
      // A wait, or an op that awaits a promise, blocks its connection;
      // take it off the shared one.
      const resp = await this.host.client.callAside('vs_locate', [this.host.session.id, JSON.stringify(request)], {
        session: this.host.sessionId,
        timeout: String(wait ? chunk : 0),
      });
      const r = this.replyOf<LocateReply>(resp.body, 'vs_locate');
      await this.afterCall(r, true, true, true);
      r.v = deserializeValue(r.v);
      if (r.sample !== undefined) r.sample = deserializeValue(r.sample);
      if (r.clicks !== undefined) {
        r.token = resp.token;
        r.change = resp.body.slice(resp.body.findIndex((l) => l.startsWith('result=')) + 1);
      }
      // A chunk of a longer wait ran out: wait on.
      if (r.timeout && Date.now() < deadline) continue;
      return r;
    }
  }

  /** The `result=` reply of an engine primitive; a destroyed document throws. */
  private replyOf<T extends PageState>(body: string[], primitive: string): T {
    const line = body.find((l) => l.startsWith('result='));
    if (line === undefined) throw new Error(`${primitive} failed: ${body.join(' ').slice(0, 300)}`);
    const r = JSON.parse(line.slice('result='.length)) as T | null;
    if (!r || r.gone) throw new Error('Execution context was destroyed, most likely because of a navigation');
    return r;
  }

  /** What every engine reply updates, then its error, if it carries one. */
  private async afterCall(r: PageState, mainFrame: boolean, countFrames: boolean, flushEvents: boolean): Promise<void> {
    if (mainFrame) {
      this.host.noteLocation(typeof r.u === 'string' ? r.u : undefined, typeof r.sw === 'boolean' ? r.sw : undefined);
      // Keep frames() current: re-read the frame tree when the page's iframe count changed.
      if (typeof r.fc === 'number' && countFrames) await this.host.noteFrameCount(r.fc);
    }
    // Bindings, console messages and page errors a call caused are
    // delivered before it returns, as Playwright's protocol events are.
    if (flushEvents && (this.host.events.hasBindings || this.host.events.hasListeners('console') || this.host.events.hasListeners('pageerror'))) {
      await this.host.events.flush();
    }
    if (r.e) {
      // As Playwright prints a page exception: "TypeError: Load failed".
      const name = r.e.name && r.e.name !== 'Error' ? r.e.name : null;
      const err = new Error(name ? `${name}: ${r.e.message}` : r.e.message);
      err.name = r.e.name ?? 'Error';
      throw err;
    }
  }

  /**
   * One locator request without waiting, in the shape locators read:
   * { v, n, p } on a match, { none }, { strict, n }, or { v: { retry } }
   * when the element is not ready.
   */
  async engineRun<T>(req: LocateRequest, fn?: string): Promise<T> {
    const r = await this.locate(req, { fn });
    switch (r.k) {
      case 'none':
        return { none: true } as T;
      case 'strict':
        return { strict: r.strict, n: r.n } as T;
      case 'retry':
        return { v: { retry: r.why }, p: r.p } as T;
      default:
        return { v: r.v, n: r.n, p: r.p } as T;
    }
  }

  /** @internal page.evaluate() inside a cross-origin subframe, addressed by URL. */
  async evaluateInFrame<T = unknown, A = unknown>(frame: string, fn: string | ((arg: A) => unknown), arg?: A): Promise<T> {
    const a = JSON.stringify(serializeValue(arg));
    const src = typeof fn === 'function' ? fn.toString() : fn;
    const body = `(function(){var v=(${src});return typeof v==='function'?v(E.des(${a})):v;})()`;
    return (await this.engineCall(body, frame)) as T;
  }

  /** Poll `fn(arg)` in the page until it returns a truthy value, and return that value. */
  async waitForFunction<T = unknown, A = unknown>(
    fn: string | ((arg: A) => unknown),
    arg?: A,
    options: { timeout?: number; polling?: number | 'raf' } = {},
  ): Promise<JSHandle & { jsonValue(): Promise<T> }> {
    const budget = options.timeout ?? this.host.actionTimeout();
    const deadline = Date.now() + budget;
    const every = typeof options.polling === 'number' ? options.polling : DEFAULT_POLL_MS;
    const a = JSON.stringify(serializeValue(arg));
    const src = typeof fn === 'function' ? fn.toString() : fn;
    // A truthy value is adopted in the same call and handed back as a JSHandle, as in Playwright.
    const body =
      `(function(){var f=(${src});var v=typeof f==='function'?f(E.des(${a})):f;` +
      `var fin=function(x){return x?E.adoptValue(x):null;};return v&&typeof v.then==='function'?v.then(fin):fin(v);})()`;
    for (;;) {
      const r = (await this.engineCall(body)) as { id: number; el: boolean; p?: string } | null;
      if (r) {
        const h = r.el ? new ElementHandle(this.host.page, r.id) : new JSHandle(this.host.page, r.id);
        h.previewText = r.p ?? '';
        return h as JSHandle & { jsonValue(): Promise<T> };
      }
      if (budget > 0 && Date.now() >= deadline) {
        throw new Error(`page.waitForFunction: Timeout ${budget}ms exceeded.`);
      }
      await sleep(every);
    }
  }

  /** Like evaluate(), but keeps the result in the page and returns a handle to it. */
  async evaluateHandle<A = unknown>(fn: string | ((arg: A) => unknown), arg?: A): Promise<JSHandle> {
    const a = JSON.stringify(serializeValue(arg));
    const src = typeof fn === 'function' ? fn.toString() : fn;
    return this.adoptResult(`(function(){var v=(${src});return typeof v==='function'?v(E.des(${a})):v;})()`);
  }

  /** @internal Evaluate `expr` (may be a promise) and hand back a handle to its value. */
  async adoptResult(expr: string): Promise<JSHandle> {
    const r = (await this.engineCall(`E.adoptValue(${expr})`)) as { id: number; el: boolean; p?: string };
    const h = r.el ? new ElementHandle(this.host.page, r.id) : new JSHandle(this.host.page, r.id);
    h.previewText = r.p ?? '';
    return h;
  }
}
