/**
 * Traces for Playwright's trace viewer (context.tracing). vibesurfer
 * records them (`vs_trace`): screenshots, DOM snapshots, console
 * messages and the network, written as the zip the viewer opens. What
 * only the client knows is its API calls: the methods of Page, Locator,
 * Frame, BrowserContext and the assertions a test calls (not the calls
 * they make in turn) are marked here as calls of the trace.
 */

import { AsyncLocalStorage } from 'node:async_hooks';
import * as fs from 'node:fs';
import * as os from 'node:os';
import * as path from 'node:path';

/** What the tracer needs from its context: `vs_trace <args>` on its session. */
export interface TracedContext {
  call(args: string[], flags?: Record<string, string | true>): Promise<string[]>;
}

const inCall = new AsyncLocalStorage<boolean>();
const active = new Set<Tracing>();
/** Per page: a callback shown each action (page.screencast.showActions). */
const annotators = new Map<unknown, (method: string, selector: string | undefined) => Promise<void>>();

/** @internal Label actions on `page` (null stops). */
export function setActionAnnotator(page: unknown, fn: ((method: string, selector: string | undefined) => Promise<void>) | null): void {
  if (fn) annotators.set(page, fn);
  else annotators.delete(page);
}

const b64 = (v: unknown) => Buffer.from(JSON.stringify(v)).toString('base64');

/** A path for a trace nobody asked to keep. */
const scratch = () => path.join(os.tmpdir(), `testsurfer-trace-${process.pid}-${Date.now()}.zip`);

export class Tracing {
  private readonly ctx: TracedContext;
  private started = false;

  /** @internal */
  constructor(ctx: TracedContext) {
    this.ctx = ctx;
  }

  /** Start recording: API calls, network and console, a screenshot after each call with `screenshots`, the DOM around it with `snapshots`. */
  async start(options: { name?: string; title?: string; screenshots?: boolean; snapshots?: boolean; sources?: boolean } = {}): Promise<void> {
    if (this.started) throw new Error('Tracing has been already started');
    const flags: Record<string, string | true> = {};
    if (options.screenshots) flags['screenshots'] = true;
    if (options.snapshots) flags['snapshots'] = true;
    const title = options.title ?? options.name;
    if (title) flags['title'] = title;
    await this.ctx.call(['start'], flags);
    this.started = true;
    active.add(this);
  }

  /** Begin a new chunk of an ongoing trace. */
  async startChunk(options: { name?: string; title?: string } = {}): Promise<void> {
    if (!this.started) await this.start(options);
  }

  /** Save the chunk so far to `path` and keep recording. */
  async stopChunk(options: { path?: string } = {}): Promise<void> {
    if (!this.started) throw new Error('Must start tracing before stopping');
    await this.write('chunk', options.path);
  }

  /** Stop recording; write the trace to `path` when given. */
  async stop(options: { path?: string } = {}): Promise<void> {
    if (!this.started) throw new Error('Must start tracing before stopping');
    this.started = false;
    active.delete(this);
    await this.write('stop', options.path);
  }

  private async write(op: 'chunk' | 'stop', file: string | undefined): Promise<void> {
    const out = file ? path.resolve(file) : scratch();
    await this.ctx.call([op, out]);
    if (!file) fs.rmSync(out, { force: true });
  }

  /** Open a named group: the calls until groupEnd() show nested under it. */
  async group(name: string): Promise<void> {
    if (this.started) await this.ctx.call(['group', name]);
  }

  async groupEnd(): Promise<void> {
    if (this.started) await this.ctx.call(['group-end']);
  }

  /** @internal Record one API call made on an object of this context. */
  async call<T>(cls: string, method: string, params: Record<string, unknown>, pageId: string | undefined, run: () => Promise<T>): Promise<T> {
    if (!this.started) return run();
    const spec: Record<string, unknown> = { class: cls, method, params };
    if (pageId) spec['pageId'] = pageId;
    const id = (await this.ctx.call(['call', b64(spec)]))[0] ?? '';
    let error: unknown = null;
    try {
      return await run();
    } catch (e) {
      error = e;
      throw e;
    } finally {
      const flags: Record<string, string> = {};
      if (error) flags['error'] = b64({ message: error instanceof Error ? error.message : String(error), name: error instanceof Error ? error.name : 'Error' });
      await this.ctx.call(['end', id], flags).catch(() => {});
    }
  }
}

/**
 * Record the public async methods of `proto` as `cls` calls while a
 * trace of their context runs. `tracerOf` finds the tracer and page id
 * of an instance; calls made inside a recorded call are not recorded.
 */
export function instrument(
  proto: object,
  cls: string,
  tracerOf: (self: unknown) => { tracing: Tracing | null; pageId?: string | undefined; selector?: string | undefined; page?: unknown },
  skip: string[] = [],
): void {
  for (const name of Object.getOwnPropertyNames(proto)) {
    if (name === 'constructor' || name.startsWith('_') || skip.includes(name)) continue;
    const d = Object.getOwnPropertyDescriptor(proto, name);
    if (!d || typeof d.value !== 'function' || d.value.constructor.name !== 'AsyncFunction') continue;
    const orig = d.value as (...a: unknown[]) => Promise<unknown>;
    Object.defineProperty(proto, name, {
      ...d,
      value: function (this: unknown, ...args: unknown[]) {
        if ((active.size === 0 && annotators.size === 0) || inCall.getStore()) return orig.apply(this, args);
        const { tracing, pageId, selector, page } = tracerOf(this);
        const note = page !== undefined ? annotators.get(page) : undefined;
        if (note && cls !== 'Expect') {
          const sel = selector ?? (cls === 'Locator' ? (this as { toString?: () => string }).toString?.() : undefined);
          void note(name, sel).catch(() => {});
        }
        if (!tracing || !active.has(tracing)) return note ? inCall.run(true, () => orig.apply(this, args)) : orig.apply(this, args);
        const params: Record<string, unknown> = {};
        const sel = selector ?? (cls === 'Locator' ? (this as { toString?: () => string }).toString?.() : undefined);
        if (sel) params['selector'] = sel;
        if (cls === 'Expect') params['expression'] = name;
        args.forEach((a, i) => {
          if (typeof a === 'string' || typeof a === 'number' || typeof a === 'boolean') params[i === 0 && cls !== 'Locator' ? 'arg' : `arg${i}`] = a;
        });
        // Assertions show as Playwright's: Frame.expect with the matcher as expression.
        const [c, m] = cls === 'Expect' ? ['Frame', 'expect'] : [cls, name];
        return tracing.call(c, m, params, pageId, () => inCall.run(true, () => orig.apply(this, args)));
      },
    });
  }
}
