package dev.testsurfer;

import java.nio.file.Path;

/** A context's tracing, recorded by the daemon ({@code vs_trace}): its actions, screenshots after them, and its network. */
public final class Tracing {
  private final BrowserContext ctx;

  Tracing(BrowserContext ctx) {
    this.ctx = ctx;
  }

  private void call(WireRequest req) {
    ctx.wire().call(req.flag("session", ctx.sessionId));
  }

  /** Options of {@code start}. */
  public static class StartOptions {
    public boolean screenshots;
    public boolean snapshots;
    public String title;

    /** A screenshot after each action. */
    public StartOptions setScreenshots(boolean screenshots) {
      this.screenshots = screenshots;
      return this;
    }

    /** The DOM before and after each action, for the viewer to replay. */
    public StartOptions setSnapshots(boolean snapshots) {
      this.snapshots = snapshots;
      return this;
    }

    public StartOptions setTitle(String title) {
      this.title = title;
      return this;
    }
  }

  /** Options of {@code stop} and {@code stopChunk}. */
  public static class StopOptions {
    public Path path;

    /** Where the trace zip goes; open it with {@code npx playwright show-trace}. */
    public StopOptions setPath(Path path) {
      this.path = path;
      return this;
    }
  }

  public void start() {
    start(new StartOptions());
  }

  public void start(StartOptions options) {
    WireRequest req = new WireRequest("vs_trace").arg("start");
    if (options.screenshots) {
      req.flag("screenshots");
    }
    if (options.snapshots) {
      req.flag("snapshots");
    }
    if (options.title != null) {
      req.flag("title", options.title);
    }
    call(req);
  }

  /** Write the trace zip to the options' path and stop. */
  public void stop(StopOptions options) {
    WireRequest req = new WireRequest("vs_trace").arg("stop");
    if (options.path != null) {
      req.arg(options.path.toString());
    }
    call(req);
  }

  public void stop() {
    stop(new StopOptions());
  }

  /** Write the trace so far to the options' path and go on with a new chunk. */
  public void stopChunk(StopOptions options) {
    WireRequest req = new WireRequest("vs_trace").arg("chunk");
    if (options.path != null) {
      req.arg(options.path.toString());
    }
    call(req);
  }

  /** Nest the calls until {@code groupEnd} under {@code name}. */
  public void group(String name) {
    call(new WireRequest("vs_trace").arg("group").arg(name));
  }

  public void groupEnd() {
    call(new WireRequest("vs_trace").arg("group-end"));
  }
}
