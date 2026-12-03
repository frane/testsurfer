package dev.testsurfer;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.List;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicLong;
import java.util.function.Consumer;

/**
 * A page's screencast (Playwright's {@code page.screencast}): screenshot
 * frames, a WebM video, and chapters and overlays drawn in a top layer.
 */
public final class Screencast {
  private final Page page;
  private final AtomicBoolean running = new AtomicBoolean();
  private static final AtomicLong SEQ = new AtomicLong();
  private Path path;

  Screencast(Page page) {
    this.page = page;
  }

  /** One screencast frame: a PNG of the viewport. */
  public static final class Frame {
    private final byte[] data;
    private final long timestamp;

    Frame(byte[] data, long timestamp) {
      this.data = data;
      this.timestamp = timestamp;
    }

    public byte[] data() {
      return data;
    }

    /** Unix milliseconds. */
    public long timestamp() {
      return timestamp;
    }
  }

  /** What a screencast does: frames to {@code onFrame} (about every 100 ms) and a video to {@code path}. */
  public static class StartOptions {
    public Consumer<Frame> onFrame;
    public Path path;
    public Integer width;

    public StartOptions setOnFrame(Consumer<Frame> onFrame) {
      this.onFrame = onFrame;
      return this;
    }

    public StartOptions setPath(Path path) {
      this.path = path;
      return this;
    }

    public StartOptions setWidth(int width) {
      this.width = width;
      return this;
    }
  }

  /** Start sending frames and/or recording a video; dispose the result to stop. */
  public Disposable start(StartOptions options) {
    running.set(true);
    if (options.path != null) {
      synchronized (this) {
        path = options.path;
      }
      Recording.recordStart(page, page.ensureOpen(), options.width);
    }
    Consumer<Frame> onFrame = options.onFrame;
    if (onFrame != null) {
      // The first frame before start returns: a short screencast could otherwise end before the loop's first capture.
      try {
        onFrame.accept(new Frame(page.screenshot(), System.currentTimeMillis()));
      } catch (TestsurferException ignored) {
        // The loop tries again.
      }
      Tasks.spawn(
          () -> {
            while (running.get()) {
              try {
                onFrame.accept(new Frame(page.screenshot(), System.currentTimeMillis()));
              } catch (TestsurferException ignored) {
                // A frame missed.
              }
              try {
                Thread.sleep(100);
              } catch (InterruptedException e) {
                return;
              }
            }
          });
    }
    return new Disposable(this::stop);
  }

  /** Stop frames and the recording, copying the video to its path. */
  public void stop() {
    running.set(false);
    Path to;
    synchronized (this) {
      to = path;
      path = null;
    }
    if (to != null) {
      Path recorded = Recording.recordStop(page, page.ensureOpen());
      if (recorded != null) {
        try {
          Path dir = to.toAbsolutePath().getParent();
          if (dir != null) {
            Files.createDirectories(dir);
          }
          Files.copy(recorded, to, StandardCopyOption.REPLACE_EXISTING);
        } catch (IOException e) {
          throw TestsurferException.usage("screencast: " + e.getMessage());
        }
      }
    }
  }

  private static final String LAYER =
      "(() => {\n"
          + "  let l = document.getElementById('__ts_overlays');\n"
          + "  if (!l) {\n"
          + "    l = document.createElement('div');\n"
          + "    l.id = '__ts_overlays';\n"
          + "    l.style.cssText = 'position:fixed;inset:0;pointer-events:none;z-index:2147483647;';\n"
          + "    (document.body || document.documentElement).appendChild(l);\n"
          + "  }\n"
          + "  return l;\n"
          + "})()";

  static String escapeHtml(String s) {
    return s.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\"", "&quot;");
  }

  private String overlay(String html, long durationMs, String place) {
    String id = "__ts_overlay_" + SEQ.incrementAndGet();
    String script =
        "([id, html, duration, where]) => {\n"
            + "  const l = "
            + LAYER
            + ";\n"
            + "  const d = document.createElement('div');\n"
            + "  d.id = id;\n"
            + "  d.style.cssText = 'position:absolute;' + where;\n"
            + "  d.innerHTML = html;\n"
            + "  l.appendChild(d);\n"
            + "  if (duration > 0) setTimeout(() => d.remove(), duration);\n"
            + "  return null;\n"
            + "}";
    page.evaluate(script, List.of(id, html, durationMs, place));
    return id;
  }

  /** Options of {@code showChapter}. */
  public static class ShowChapterOptions {
    public String description;
    public Double duration;

    public ShowChapterOptions setDescription(String description) {
      this.description = description;
      return this;
    }

    /** Milliseconds; default 2000. */
    public ShowChapterOptions setDuration(double ms) {
      this.duration = ms;
      return this;
    }
  }

  public void showChapter(String title) {
    showChapter(title, new ShowChapterOptions());
  }

  /** A full-page title card for its duration; returns once it is over. */
  public void showChapter(String title, ShowChapterOptions options) {
    String desc =
        options.description == null ? "" : "<div style=\"font:400 18px system-ui;margin-top:8px\">" + escapeHtml(options.description) + "</div>";
    String html =
        "<div style=\"position:absolute;inset:0;display:flex;flex-direction:column;align-items:center;justify-content:center;"
            + "background:rgba(0,0,0,.6);color:#fff;font:600 32px system-ui\">"
            + escapeHtml(title)
            + desc
            + "</div>";
    long duration = options.duration == null ? 2000 : options.duration.longValue();
    overlay(html, duration, "inset:0;");
    Tasks.sleep(duration);
  }

  /** Show {@code html} over the page until disposed. */
  public Disposable showOverlay(String html) {
    String id = overlay(html, 0, "top:0;left:0;");
    return new Disposable(() -> page.evaluate("(id) => { const n = document.getElementById(id); if (n) n.remove(); return null; }", id));
  }
}
