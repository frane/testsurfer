/**
 * Playwright's Clock: fake Date, timers, animation frames and
 * performance.now in the page, driven from the test. vibesurfer runs it
 * (`vs_clock`): each call applies to the open documents, and install,
 * fixed and system times carry over to later ones.
 */

type Op =
  | { kind: 'install'; time?: number }
  | { kind: 'fixed'; time: number }
  | { kind: 'system'; time: number }
  | { kind: 'fastForward'; ms: number }
  | { kind: 'runFor'; ms: number }
  | { kind: 'pauseAt'; time: number }
  | { kind: 'resume' };

/** What the clock needs from its page (or context): one vs_clock call. */
export interface ClockHost {
  clock(op: Op): Promise<void>;
}

const toMs = (t: number | string | Date): number => (t instanceof Date ? t.getTime() : typeof t === 'string' ? Date.parse(t) : t);
/** `"01:00"`, `"30:00"`, `"02:34:10"` or a number of ms. */
const ticks = (t: number | string): number => {
  if (typeof t === 'number') return t;
  const parts = t.split(':').map(Number);
  let ms = 0;
  for (const p of parts) ms = ms * 60 + p;
  return ms * 1000;
};

/** The `vs_clock` argument for `op`. */
export function clockArg(op: Op): string {
  return Buffer.from(JSON.stringify(op)).toString('base64');
}

export class Clock {
  private readonly host: ClockHost;

  constructor(host: ClockHost) {
    this.host = host;
  }

  /** Fake Date, timers, animation frames and performance.now, starting at `time` (now by default). */
  async install(options: { time?: number | string | Date } = {}): Promise<void> {
    await this.host.clock({ kind: 'install', ...(options.time === undefined ? {} : { time: toMs(options.time) }) });
  }

  /** Jump ahead, firing each due timer at most once. */
  async fastForward(t: number | string): Promise<void> {
    await this.host.clock({ kind: 'fastForward', ms: ticks(t) });
  }

  /** Advance, firing every timer that comes due on the way. */
  async runFor(t: number | string): Promise<void> {
    await this.host.clock({ kind: 'runFor', ms: ticks(t) });
  }

  /** Advance to `time`, firing timers on the way, and stop the clock there (installing it first if needed). */
  async pauseAt(time: number | string | Date): Promise<void> {
    await this.host.clock({ kind: 'pauseAt', time: toMs(time) });
  }

  /** Let a paused clock run again. */
  async resume(): Promise<void> {
    await this.host.clock({ kind: 'resume' });
  }

  /** Date.now() and new Date() always answer `time`; timers run as usual. */
  async setFixedTime(time: number | string | Date): Promise<void> {
    await this.host.clock({ kind: 'fixed', time: toMs(time) });
  }

  /** Change the wall-clock time without firing timers. */
  async setSystemTime(time: number | string | Date): Promise<void> {
    await this.host.clock({ kind: 'system', time: toMs(time) });
  }
}
