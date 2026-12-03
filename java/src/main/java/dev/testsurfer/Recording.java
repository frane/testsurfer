package dev.testsurfer;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.concurrent.atomic.AtomicLong;

/** Videos: {@code vs_record} writes WebM in the daemon. */
final class Recording {
  private static final String RECORD_FPS = "25";
  private static final AtomicLong NEXT = new AtomicLong(1);

  private Recording() {}

  /** A page's recording state. */
  static final class Recorder {
    private Path dir;
    private Video video;

    synchronized Video video() {
      return video;
    }
  }

  static void recordStart(Page page, String pageId, Integer width) {
    WireRequest req =
        new WireRequest("vs_record").arg("start").arg(pageId).flag("session", page.sessionId).flag("fps", RECORD_FPS).flag("format", "webm");
    if (width != null) {
      req.flag("width", width);
    }
    page.wire.call(req);
  }

  /** Stop recording; the file the daemon wrote, or null. */
  static Path recordStop(Page page, String pageId) {
    try {
      Wire.Response r = page.wire.call(new WireRequest("vs_record").arg("stop").arg(pageId).flag("session", page.sessionId));
      String p = r.field("path\t");
      return p == null ? null : Path.of(p);
    } catch (TestsurferException e) {
      return null;
    }
  }

  /** Start recording a page that just opened into {@code dir} (the context's record-video option). */
  static void beginVideo(Page page, String pageId, Path dir, Integer width) {
    synchronized (page.recorder) {
      if (page.recorder.video != null) {
        return;
      }
      page.recorder.dir = dir;
      page.recorder.video = new Video();
    }
    recordStart(page, pageId, width);
  }

  /** Finish the video before the page's web view goes. */
  static void finishVideo(Page page, String pageId) {
    Path dir;
    Video video;
    synchronized (page.recorder) {
      dir = page.recorder.dir;
      video = page.recorder.video;
    }
    if (video == null) {
      return;
    }
    Path recorded = recordStop(page, pageId);
    if (recorded == null) {
      video.fail();
      return;
    }
    String name = recorded.getFileName().toString();
    int dot = name.lastIndexOf('.');
    String ext = dot < 0 ? "webm" : name.substring(dot + 1);
    Path to = dir.resolve(ProcessHandle.current().pid() + "-" + NEXT.getAndIncrement() + "." + ext);
    try {
      Files.createDirectories(dir);
      try {
        Files.move(recorded, to, StandardCopyOption.REPLACE_EXISTING);
      } catch (IOException e) {
        Files.copy(recorded, to, StandardCopyOption.REPLACE_EXISTING);
      }
      video.done(to);
    } catch (IOException e) {
      video.fail();
    }
  }
}
