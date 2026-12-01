/**
 * Context options that Playwright sets through its browser protocol,
 * done by vibesurfer (`vs_emulate`): the page side (user agent, locale,
 * time zone, touch, geolocation and permissions, the online state,
 * media features) at the start of every document, the request side
 * (headers, credentials, offline, scripts off, CSP bypass) in the
 * session's proxy.
 */

import type { ContextOptions } from './context.ts';

export interface Geolocation {
  latitude: number;
  longitude: number;
  accuracy?: number;
}

/** Options the daemon takes only before the session has pages. */
const FIXED = ['userAgent', 'locale', 'timezoneId', 'hasTouch', 'isMobile', 'javaScriptEnabled', 'bypassCSP'];

/**
 * The `vs_emulate` object for newContext() options. Without the proxy
 * (`intercept` false) the request-only options stay out: the context
 * does those with a route.
 */
export function emulationOptions(o: ContextOptions, intercept: boolean): Record<string, unknown> {
  const cfg: Record<string, unknown> = {};
  if (o.userAgent) cfg['userAgent'] = o.userAgent;
  if (o.locale) cfg['locale'] = o.locale;
  if (o.timezoneId) cfg['timezoneId'] = o.timezoneId;
  if (o.hasTouch || o.isMobile) cfg['hasTouch'] = true;
  if (o.isMobile) cfg['isMobile'] = true;
  if (o.geolocation) cfg['geolocation'] = { accuracy: 0, ...o.geolocation };
  if (o.permissions?.length) cfg['permissions'] = o.permissions;
  if (o.offline) cfg['offline'] = true;
  for (const k of ['colorScheme', 'reducedMotion', 'forcedColors', 'contrast'] as const) {
    if (o[k] !== undefined) cfg[k] = o[k];
  }
  if (intercept) {
    if (o.javaScriptEnabled === false) cfg['javaScriptEnabled'] = false;
    if (o.bypassCSP) cfg['bypassCSP'] = true;
    const c = o.httpCredentials;
    if (c) cfg['httpCredentials'] = { username: c.username, password: c.password, origin: c.origin ?? null };
  }
  return cfg;
}

/** `cfg` holds an option the daemon fixes when the session's first page opens. */
export function hasFixedOptions(cfg: Record<string, unknown>): boolean {
  return FIXED.some((k) => k in cfg);
}
