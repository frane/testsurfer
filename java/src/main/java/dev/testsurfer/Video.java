package dev.testsurfer;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ExecutionException;

/** A page's recorded video; its file is there once the page closes. */
public final class Video {
  private final CompletableFuture<Path> file = new CompletableFuture<>();

  Video() {}

  void done(Path p) {
    file.complete(p);
  }

  void fail() {
    file.completeExceptionally(new IllegalStateException("no file"));
  }

  /** The video's path, once the page has closed and the file is written. Blocks until then. */
  public Path path() {
    try {
      return file.get();
    } catch (InterruptedException e) {
      Thread.currentThread().interrupt();
      throw TestsurferException.usage("video.path: interrupted");
    } catch (ExecutionException e) {
      throw TestsurferException.usage("video: the recording ended without a file");
    }
  }

  /** Copy the video to {@code to}. */
  public void saveAs(Path to) {
    Path from = path();
    try {
      Path dir = to.toAbsolutePath().getParent();
      if (dir != null) {
        Files.createDirectories(dir);
      }
      Files.copy(from, to, StandardCopyOption.REPLACE_EXISTING);
    } catch (IOException e) {
      throw TestsurferException.usage("video.saveAs: " + e.getMessage());
    }
  }

  /** Remove the video file. */
  public void delete() {
    try {
      Files.deleteIfExists(path());
    } catch (IOException ignored) {
      // Best effort.
    }
  }
}
