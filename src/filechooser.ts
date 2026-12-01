/**
 * File choosers (Playwright's FileChooser). vibesurfer's page shims stop a file
 * input from opening a dialog (a click on it, input.click(),
 * input.showPicker()) and reports the input instead, as a
 * `filechooser` event; setFiles() fills it.
 */

import type { ElementHandle } from './element-handle.ts';
import type { Page } from './page.ts';

export class FileChooser {
  private readonly owner: Page;
  private readonly input: ElementHandle;
  private readonly multiple: boolean;

  /** @internal */
  constructor(page: Page, input: ElementHandle, multiple: boolean) {
    this.owner = page;
    this.input = input;
    this.multiple = multiple;
  }

  page(): Page {
    return this.owner;
  }

  element(): ElementHandle {
    return this.input;
  }

  isMultiple(): boolean {
    return this.multiple;
  }

  setFiles(files: Parameters<ElementHandle['setInputFiles']>[0], options?: Parameters<ElementHandle['setInputFiles']>[1]): Promise<void> {
    return this.input.setInputFiles(files, options);
  }
}
