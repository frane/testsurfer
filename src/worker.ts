/**
 * Web workers (Playwright's Worker). vibesurfer's page shims wrap the
 * page's Worker constructor so each worker is reported; the proxy puts
 * a listener in front of worker scripts that evaluates code on request,
 * which worker.evaluate() sends through the page.
 */

import { EventEmitter } from 'node:events';

/** What a Worker needs from its page. */
export interface WorkerPage {
  evaluate<T = unknown>(fn: string, arg?: unknown): Promise<T>;
}

export class Worker extends EventEmitter {
  private readonly page: WorkerPage;
  private readonly id: number;
  private readonly address: string;

  /** @internal */
  constructor(page: WorkerPage, id: number, url: string) {
    super();
    this.page = page;
    this.id = id;
    this.address = url;
  }

  url(): string {
    return this.address;
  }

  /** Run `fn` inside the worker and return its (structured-cloneable) result. */
  async evaluate<T = unknown, A = unknown>(fn: string | ((arg: A) => unknown), arg?: A): Promise<T> {
    const src = typeof fn === 'function' ? fn.toString() : /^\s*(async\s*)?(\(|function\b|[\w$]+\s*=>)/.test(fn) ? fn : `() => (${fn})`;
    const v = await this.page.evaluate<unknown>(
      `([id, fn, arg]) => window.__ts.workerEval(id, fn, arg)`,
      [this.id, src, arg],
    );
    return v as T;
  }

  /** @internal */
  closed(): void {
    this.emit('close', this);
  }
}

