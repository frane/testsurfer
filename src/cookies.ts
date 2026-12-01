/**
 * Cookies in Playwright's shape, and the conversions to and from the
 * jar vibesurfer keeps per context (`vs_cookies`, HttpOnly included).
 */

/** A cookie as context.cookies() returns it. `expires` is unix seconds, -1 for a session cookie. */
export interface Cookie {
  name: string;
  value: string;
  domain: string;
  path: string;
  expires: number;
  httpOnly: boolean;
  secure: boolean;
  sameSite: 'Strict' | 'Lax' | 'None';
}

/** A cookie for context.addCookies(): `url`, or `domain` and `path`. */
export interface CookieInput {
  name: string;
  value: string;
  url?: string;
  domain?: string;
  path?: string;
  expires?: number;
  httpOnly?: boolean;
  secure?: boolean;
  sameSite?: 'Strict' | 'Lax' | 'None';
}

/** The daemon's wire shape (vibesurfer's CookieData). */
export interface WireCookie {
  name: string;
  value: string;
  domain: string;
  path: string;
  expires_unix?: number;
  secure: boolean;
  http_only: boolean;
  same_site?: string;
}

export function fromWire(c: WireCookie): Cookie {
  const ss = (c.same_site ?? '').toLowerCase();
  return {
    name: c.name,
    value: c.value,
    domain: c.domain,
    path: c.path || '/',
    expires: c.expires_unix ?? -1,
    httpOnly: c.http_only,
    secure: c.secure,
    sameSite: ss === 'strict' ? 'Strict' : ss === 'lax' ? 'Lax' : 'None',
  };
}

export function toWire(c: CookieInput | Cookie): WireCookie {
  const u = 'url' in c && c.url ? new URL(c.url) : null;
  const domain = c.domain ?? u?.hostname;
  if (!domain) throw new Error('browserContext.addCookies: a cookie needs url or domain');
  const path = c.path ?? (u ? u.pathname.replace(/\/[^/]*$/, '/') || '/' : '/');
  const out: WireCookie = {
    name: c.name,
    value: c.value,
    domain,
    path,
    secure: c.secure ?? u?.protocol === 'https:',
    http_only: c.httpOnly ?? false,
  };
  if (c.expires !== undefined && c.expires > 0) out.expires_unix = Math.floor(c.expires);
  if (c.sameSite) out.same_site = c.sameSite;
  return out;
}

/** Whether `c` goes with a request to `url` (RFC 6265 domain, path and secure rules). */
export function matches(c: Cookie, url: string): boolean {
  let u: URL;
  try {
    u = new URL(url);
  } catch {
    return false;
  }
  const host = u.hostname.toLowerCase();
  const d = c.domain.toLowerCase();
  const domainOk = d.startsWith('.') ? host === d.slice(1) || host.endsWith(d) : host === d;
  if (!domainOk) return false;
  const p = u.pathname || '/';
  const pathOk = p === c.path || (p.startsWith(c.path) && (c.path.endsWith('/') || p[c.path.length] === '/'));
  if (!pathOk) return false;
  const loopback = host === 'localhost' || host === '127.0.0.1' || host === '[::1]';
  if (c.secure && u.protocol !== 'https:' && !loopback) return false;
  if (c.expires > 0 && c.expires * 1000 < Date.now()) return false;
  return true;
}

/** Storage state as Playwright saves it: the jar and each origin's localStorage. */
export interface StorageState {
  cookies: Cookie[];
  origins: { origin: string; localStorage: { name: string; value: string }[] }[];
}
