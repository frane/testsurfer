/**
 * Page videos (Playwright's recordVideo / page.video()). vibesurfer
 * records a page to WebM (`vs_record --format webm`, MP4 on daemons
 * before 0.2.19); the file lands in the context's video directory when
 * the page closes.
 */

import * as crypto from 'node:crypto';
import * as fs from 'node:fs';
import * as path from 'node:path';

export class Video {
  private readonly dir: string;
  private file: Promise<string>;
  private settle!: (p: string) => void;
  private reject!: (e: Error) => void;

  /** @internal */
  constructor(dir: string) {
    this.dir = dir;
    this.file = new Promise((resolve, reject) => {
      this.settle = resolve;
      this.reject = reject;
    });
    // Nobody may ask for the path; a failure is then not unhandled.
    this.file.catch(() => {});
  }

  /** @internal The recording could not be stopped or saved. */
  fail(e: Error): void {
    this.reject(e);
  }

  /** Where the video is, once the page has closed. */
  path(): Promise<string> {
    return this.file;
  }

  /** Copy the video to `to` (waits for the page to close). */
  async saveAs(to: string): Promise<void> {
    const from = await this.file;
    await fs.promises.mkdir(path.dirname(path.resolve(to)), { recursive: true });
    await fs.promises.copyFile(from, to);
  }

  async delete(): Promise<void> {
    await fs.promises.rm(await this.file, { force: true });
  }

  /** @internal The recording stopped at `recorded`: move it into the video directory. */
  async finish(recorded: string): Promise<void> {
    await fs.promises.mkdir(this.dir, { recursive: true });
    const to = path.join(this.dir, `${crypto.randomUUID()}${path.extname(recorded) || '.webm'}`);
    try {
      await fs.promises.rename(recorded, to);
    } catch {
      await fs.promises.copyFile(recorded, to);
    }
    this.settle(to);
  }
}
