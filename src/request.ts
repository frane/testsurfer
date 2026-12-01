/**
 * page.request / context.request: HTTP calls that are not the page's
 * own (Playwright's APIRequestContext). vibesurfer sends them
 * (`vs_request`): it follows redirects and keeps cookies in a jar. A
 * context's requests use the context's jar, shared with its pages both
 * ways; request.newContext() gets a jar of its own in the daemon.
 */

import { fromWire, toWire, type Cookie, type StorageState, type WireCookie } from './cookies.ts';
import { WireError } from './errors.ts';
import type { APIResponse } from './http.ts';
import { parseFetchReply } from './net.ts';

/** Where an APIRequestContext's requests go: a vs_request call with the jar's flags. */
export interface RequestTarget {
  /** `vs_request <args>` with the session and jar flags; resolves the reply's body lines. */
  call(args: string[]): Promise<string[]>;
  /** The jar's cookies, for storageState(). */
  cookies(): Promise<Cookie[]>;
  /** Headers every request carries (setExtraHTTPHeaders, newContext options). */
  extraHeaders(): Record<string, string>;
  ignoreHTTPSErrors?: boolean;
  dispose?(): Promise<void>;
}

export interface RequestOptions {
  method?: string;
  headers?: Record<string, string>;
  /** A string or Buffer is sent as-is; anything else as JSON. */
  data?: unknown;
  form?: Record<string, string | number | boolean>;
  params?: Record<string, string | number | boolean> | string;
  timeout?: number;
  failOnStatusCode?: boolean;
  maxRedirects?: number;
}

/** Playwright's defaults for APIRequestContext.fetch. */
const DEFAULT_MAX_REDIRECTS = 20;
const DEFAULT_TIMEOUT_MS = 30_000;

/** The request URL: `url` against the base URL, with `params` set on its query. */
function requestURL(url: string, baseURL: string | undefined, params: RequestOptions['params']): URL {
  const out = new URL(url, baseURL);
  if (params) {
    const p = typeof params === 'string' ? new URLSearchParams(params) : params;
    const entries = p instanceof URLSearchParams ? [...p.entries()] : Object.entries(p);
    for (const [k, v] of entries) out.searchParams.set(k, String(v));
  }
  return out;
}

/** The body for `form` or `data`, setting a content-type in `headers` unless one is given. */
function encodeBody(options: RequestOptions, headers: Record<string, string>): Buffer | undefined {
  const has = (k: string) => Object.keys(headers).some((h) => h.toLowerCase() === k);
  if (options.form) {
    if (!has('content-type')) headers['content-type'] = 'application/x-www-form-urlencoded';
    return Buffer.from(new URLSearchParams(Object.entries(options.form).map(([k, v]): [string, string] => [k, String(v)])).toString());
  }
  if (options.data === undefined) return undefined;
  if (typeof options.data === 'string') return Buffer.from(options.data);
  if (Buffer.isBuffer(options.data)) return options.data;
  if (!has('content-type')) headers['content-type'] = 'application/json';
  return Buffer.from(JSON.stringify(options.data));
}

export class APIRequestContext {
  private readonly baseURL: string | undefined;
  private readonly target: RequestTarget;

  constructor(baseURL: string | undefined, target: RequestTarget) {
    this.baseURL = baseURL;
    this.target = target;
  }

  async fetch(urlOrRequest: string, options: RequestOptions = {}): Promise<APIResponse> {
    const url = requestURL(urlOrRequest, this.baseURL, options.params).href;
    const headers: Record<string, string> = { ...this.target.extraHeaders(), ...options.headers };
    const body = encodeBody(options, headers);
    const spec: Record<string, unknown> = {
      method: (options.method ?? (body !== undefined ? 'POST' : 'GET')).toUpperCase(),
      url,
      headers,
      maxRedirects: options.maxRedirects ?? DEFAULT_MAX_REDIRECTS,
    };
    if (body !== undefined) spec['body'] = body.toString('base64');
    if (this.target.ignoreHTTPSErrors) spec['ignoreHttpsErrors'] = true;
    const timeout = options.timeout ?? DEFAULT_TIMEOUT_MS;
    let timer: NodeJS.Timeout | undefined;
    const sent = this.target.call(['fetch', Buffer.from(JSON.stringify(spec)).toString('base64')]);
    const late = new Promise<never>((_, reject) => {
      if (timeout > 0) timer = setTimeout(() => reject(new Error(`apiRequestContext.fetch: Request timed out after ${timeout}ms`)), timeout);
    });
    let lines: string[];
    try {
      lines = await Promise.race([sent, late]);
    } catch (e) {
      if (e instanceof WireError) throw new Error(`apiRequestContext.fetch: ${e.args.join(' ').replace(/^"?vs_request: /, '').replace(/"$/, '')}`);
      throw e;
    } finally {
      clearTimeout(timer);
    }
    const out = parseFetchReply(lines, url);
    if (options.failOnStatusCode && !out.ok()) {
      throw new Error(`apiRequestContext.fetch: ${out.status()} ${out.statusText()}`);
    }
    return out;
  }

  get(url: string, options: RequestOptions = {}): Promise<APIResponse> {
    return this.fetch(url, { ...options, method: 'GET' });
  }
  head(url: string, options: RequestOptions = {}): Promise<APIResponse> {
    return this.fetch(url, { ...options, method: 'HEAD' });
  }
  post(url: string, options: RequestOptions = {}): Promise<APIResponse> {
    return this.fetch(url, { ...options, method: 'POST' });
  }
  put(url: string, options: RequestOptions = {}): Promise<APIResponse> {
    return this.fetch(url, { ...options, method: 'PUT' });
  }
  patch(url: string, options: RequestOptions = {}): Promise<APIResponse> {
    return this.fetch(url, { ...options, method: 'PATCH' });
  }
  delete(url: string, options: RequestOptions = {}): Promise<APIResponse> {
    return this.fetch(url, { ...options, method: 'DELETE' });
  }

  async dispose(): Promise<void> {
    await this.target.dispose?.();
  }

  /** The jar's cookies (and no origins: a request context has no storage), as Playwright saves them. */
  async storageState(options: { path?: string } = {}): Promise<StorageState> {
    const state: StorageState = { cookies: await this.target.cookies(), origins: [] };
    if (options.path) {
      const fs = await import('node:fs/promises');
      await fs.writeFile(options.path, JSON.stringify(state, null, 2));
    }
    return state;
  }
}

export interface NewRequestContextOptions {
  baseURL?: string;
  extraHTTPHeaders?: Record<string, string>;
  httpCredentials?: { username: string; password: string; origin?: string };
  ignoreHTTPSErrors?: boolean;
  storageState?: StorageState | string;
  userAgent?: string;
}

let jarSeq = 0;

/** Playwright's `request`: API request contexts of their own, outside any browser context. */
export const request = {
  async newContext(options: NewRequestContextOptions = {}): Promise<APIRequestContext> {
    const { Browser } = await import('./browser.ts');
    const browser = await Browser.launch();
    const jar = `api-${process.pid}-${++jarSeq}`;
    const jarCall = async (args: string[]) => (await browser.rawCall('vs_request', ['jar', jar, ...args])).body;
    if (options.storageState) {
      const st: StorageState =
        typeof options.storageState === 'string'
          ? (JSON.parse(await (await import('node:fs/promises')).readFile(options.storageState, 'utf8')) as StorageState)
          : options.storageState;
      const wire = (st.cookies ?? []).map(toWire);
      await jarCall(['set', Buffer.from(JSON.stringify(wire)).toString('base64')]);
    }
    const headers: Record<string, string> = { ...(options.extraHTTPHeaders ?? {}) };
    if (options.userAgent) headers['user-agent'] = options.userAgent;
    const c = options.httpCredentials;
    if (c) headers['authorization'] = `Basic ${Buffer.from(`${c.username}:${c.password}`).toString('base64')}`;
    return new APIRequestContext(options.baseURL, {
      call: async (args) => (await browser.rawCall('vs_request', args, { session: browser.sessionId, jar })).body,
      cookies: async () => (JSON.parse((await jarCall(['list']))[0] ?? '[]') as WireCookie[]).map(fromWire),
      extraHeaders: () => headers,
      ...(options.ignoreHTTPSErrors ? { ignoreHTTPSErrors: true } : {}),
      dispose: async () => {
        await jarCall(['drop']).catch(() => {});
        await browser.close();
      },
    });
  },
};
