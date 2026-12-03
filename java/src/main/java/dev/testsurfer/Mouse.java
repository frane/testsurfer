package dev.testsurfer;

import dev.testsurfer.options.MouseButton;

/** The mouse of a page: native, trusted pointer input. Coordinates are CSS pixels in the viewport. */
public final class Mouse {
  private final Page page;

  Mouse(Page page) {
    this.page = page;
  }

  /** Options of {@code click}. */
  public static class ClickOptions {
    public MouseButton button = MouseButton.LEFT;
    public int clickCount = 1;

    public ClickOptions setButton(MouseButton button) {
      this.button = button;
      return this;
    }

    public ClickOptions setClickCount(int clickCount) {
      this.clickCount = clickCount;
      return this;
    }
  }

  /**
   * Move the pointer. While a button is down, the move is part of the drag
   * {@code up} makes (vibesurfer draws the path).
   */
  public void move(double x, double y) {
    boolean pressed;
    synchronized (page.pointer) {
      page.pointer[0] = x;
      page.pointer[1] = y;
      pressed = page.pressedAt != null;
    }
    if (!pressed) {
      page.mouseMove(x, y);
    }
  }

  /** Click at (x, y). */
  public void click(double x, double y) {
    click(x, y, new ClickOptions());
  }

  public void click(double x, double y, ClickOptions options) {
    synchronized (page.pointer) {
      page.pointer[0] = x;
      page.pointer[1] = y;
    }
    page.clickAt(x, y, options.button, options.clickCount);
  }

  public void dblclick(double x, double y) {
    click(x, y, new ClickOptions().setClickCount(2));
  }

  /** Press the button where the pointer is. */
  public void down() {
    synchronized (page.pointer) {
      page.pressedAt = new double[] {page.pointer[0], page.pointer[1]};
    }
  }

  /** Release it: a click where it was pressed, or a drag to where the pointer is now. */
  public void up() {
    double[] from;
    double x;
    double y;
    synchronized (page.pointer) {
      from = page.pressedAt;
      page.pressedAt = null;
      x = page.pointer[0];
      y = page.pointer[1];
    }
    if (from == null) {
      return;
    }
    if (from[0] == x && from[1] == y) {
      page.clickAt(x, y, MouseButton.LEFT, 1);
    } else {
      page.mouseDrag(from[0], from[1], x, y);
    }
  }

  /** Scroll by (deltaX, deltaY) where the pointer is, with native wheel input. */
  public void wheel(double deltaX, double deltaY) {
    double x;
    double y;
    synchronized (page.pointer) {
      x = page.pointer[0];
      y = page.pointer[1];
    }
    String id = page.ensureOpen();
    page.wire.call(
        new WireRequest("vs_wheel")
            .arg(id)
            .arg(Page.fmtNum(x))
            .arg(Page.fmtNum(y))
            .arg(Page.fmtNum(deltaX))
            .arg(Page.fmtNum(deltaY))
            .flag("css")
            .flag("session", page.sessionId)
            .flag("mode", page.modeName()));
    // Let the page see the scroll before the next call reads it.
    try {
      page.evaluate("() => new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(() => done(0))))");
    } catch (TestsurferException ignored) {
      // A navigation under the wait.
    }
  }
}
