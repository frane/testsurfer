package dev.testsurfer;

/** The keyboard of a page. Keys go to the focused element. */
public final class Keyboard {
  private final Page page;

  Keyboard(Page page) {
    this.page = page;
  }

  /** Press a key or chord on the focused element: {@code Enter}, {@code Shift+Tab}, {@code ControlOrMeta+a}. */
  public void press(String key) {
    page.engineCall("E.key(" + Serialize.jsString(key) + ")", null);
  }

  public void down(String key) {
    page.engineCall("E.key(" + Serialize.jsString(key) + ",'down')", null);
  }

  public void up(String key) {
    page.engineCall("E.key(" + Serialize.jsString(key) + ",'up')", null);
  }

  /** Type {@code text} with trusted per-character key events. */
  public void type(String text) {
    page.typeTrusted(text);
  }

  /** Insert {@code text} as an input event, without key events. */
  public void insertText(String text) {
    page.engineCall("E.insertText(" + Serialize.jsString(text) + ")", null);
  }
}
