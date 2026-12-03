package dev.testsurfer;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;

/**
 * A file the page saved (Playwright's {@code Download}). A headless web view has
 * nowhere to put it, so the daemon captures each one; {@link #path()} fetches
 * the bytes to disk on first use.
 */
public final class Download {
  private final Page page;
  private final long id;
  private final String filename;
  private final long size;
  private final String mime;
  private final String url;
  private final String error;
  private Path saved;

  Download(Page page, long id, String filename, long size, String mime, String url, String error) {
    this.page = page;
    this.id = id;
    this.filename = filename;
    this.size = size;
    this.mime = mime;
    this.url = url;
    this.error = error;
  }

  public Page page() {
    return page;
  }

  public String url() {
    return url;
  }

  /** The name the page gave it ({@code download} attribute or {@code Content-Disposition}). */
  public String suggestedFilename() {
    return filename;
  }

  public String mime() {
    return mime;
  }

  public long size() {
    return size;
  }

  /** Why the capture failed, or null. */
  public String failure() {
    return error;
  }

  /** Where the file is on disk, fetching it on first call. */
  public synchronized Path path() {
    if (saved != null) {
      return saved;
    }
    if (error != null) {
      throw TestsurferException.usage("download.path: " + error);
    }
    try {
      Path dir = Files.createTempDirectory("testsurfer-dl-" + id + "-");
      String name = filename.isEmpty() ? "download-" + id : filename;
      Path dest = dir.resolve(name);
      String pageId = page.ensureOpen();
      Wire.Response r =
          page.wire.call(new WireRequest("vs_download").arg(pageId).flag("session", page.sessionId).flag("id", id).flag("dest", dest.toString()));
      String p = r.field("path\t");
      saved = p == null ? dest : Path.of(p);
      return saved;
    } catch (IOException e) {
      throw TestsurferException.usage("download.path: " + e.getMessage());
    }
  }

  /** Copy the file to {@code to}. */
  public void saveAs(Path to) {
    Path from = path();
    try {
      if (to.toAbsolutePath().getParent() != null) {
        Files.createDirectories(to.toAbsolutePath().getParent());
      }
      Files.copy(from, to, StandardCopyOption.REPLACE_EXISTING);
    } catch (IOException e) {
      throw TestsurferException.usage("download.saveAs: " + e.getMessage());
    }
  }

  /** Remove the fetched file. */
  public synchronized void delete() {
    if (saved != null) {
      try {
        Files.deleteIfExists(saved);
      } catch (IOException ignored) {
        // Best effort.
      }
    }
  }

  @Override
  public String toString() {
    return "Download(" + Json.quote(filename) + ")";
  }
}
