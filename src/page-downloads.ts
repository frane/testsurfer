/**
 * `download` events: vibesurfer captures every file a page saves and
 * reports each on the session's event stream (`download` lines), which
 * the page hands here.
 */

import { Download, type DownloadEntry } from './download.ts';
import type { Page } from './page.ts';

/** What DownloadWatcher needs from its page. */
export interface DownloadHost {
  readonly page: Page;
  /** Save capture `id` to `dest`; resolves the path it was written to. */
  save(id: number, dest: string): Promise<string>;
  emit(download: Download): void;
}

export class DownloadWatcher {
  private readonly host: DownloadHost;
  private watching = false;
  /** Files saved before anyone watched. */
  private readonly backlog: DownloadEntry[] = [];

  constructor(host: DownloadHost) {
    this.host = host;
  }

  /**
   * Report downloads from now on. Every captured download is reported
   * once, from the first time anyone watches: one that came just before
   * the watcher started (an action raced with waitForEvent) still counts.
   */
  start(): void {
    if (this.watching) return;
    this.watching = true;
    for (const e of this.backlog.splice(0)) this.report(e);
  }

  stop(): void {
    this.watching = false;
    this.backlog.length = 0;
  }

  /** A file the page saved. */
  add(e: DownloadEntry): void {
    if (this.watching) this.report(e);
    else this.backlog.push(e);
  }

  private report(e: DownloadEntry): void {
    this.host.emit(new Download(this.host.page, e, (id, dest) => this.host.save(id, dest)));
  }
}
