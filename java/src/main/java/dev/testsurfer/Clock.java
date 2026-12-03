package dev.testsurfer;

import java.nio.charset.StandardCharsets;
import java.time.Instant;
import java.time.OffsetDateTime;
import java.time.format.DateTimeParseException;
import java.util.Base64;
import java.util.Date;
import java.util.Map;

/** Fake time in the page, done by the daemon ({@code vs_clock}): Playwright's Clock. */
public final class Clock {
  private final Page page;
  private final BrowserContext context;

  Clock(Page page, BrowserContext context) {
    this.page = page;
    this.context = context;
  }

  private void run(Map<String, Object> op) {
    String arg = Base64.getEncoder().encodeToString(Json.stringify(op).getBytes(StandardCharsets.UTF_8));
    if (page != null) {
      String id = page.ensureOpen();
      page.wire.call(new WireRequest("vs_clock").arg(arg).flag("session", page.sessionId).flag("page", id));
    } else {
      context.wire().call(new WireRequest("vs_clock").arg(arg).flag("session", context.sessionId));
    }
  }

  /** {@code 2024-02-02T08:00:00Z} (or with an offset or fraction, or a date alone) as Unix milliseconds. */
  static long isoMillis(String s) {
    try {
      if (!s.contains("T")) {
        s = s + "T00:00:00Z";
      }
      if (s.endsWith("Z") || s.matches(".*[+-]\\d\\d(:?\\d\\d)?$")) {
        return OffsetDateTime.parse(s).toInstant().toEpochMilli();
      }
      return OffsetDateTime.parse(s + "Z").toInstant().toEpochMilli();
    } catch (DateTimeParseException e) {
      throw TestsurferException.usage("clock: not a time: " + Json.quote(s));
    }
  }

  /** A span: {@code "01:00"} or {@code "02:34:10"} as milliseconds. */
  static long spanMs(String s) {
    long ms = 0;
    for (String p : s.split(":")) {
      try {
        ms = ms * 60 + Long.parseLong(p.trim());
      } catch (NumberFormatException e) {
        throw TestsurferException.usage("clock: not a duration: " + Json.quote(s));
      }
    }
    return ms * 1000;
  }

  /** Options of {@code install}. */
  public static class InstallOptions {
    public Long time;

    /** Start at Unix milliseconds. */
    public InstallOptions setTime(long ms) {
      this.time = ms;
      return this;
    }

    /** Start at an ISO 8601 time, e.g. {@code 2024-02-02T08:00:00Z}. */
    public InstallOptions setTime(String iso) {
      this.time = isoMillis(iso);
      return this;
    }

    public InstallOptions setTime(Date time) {
      this.time = time.getTime();
      return this;
    }

    public InstallOptions setTime(Instant time) {
      this.time = time.toEpochMilli();
      return this;
    }
  }

  /** Fake Date, timers, animation frames and performance.now, from now. */
  public void install() {
    install(new InstallOptions());
  }

  public void install(InstallOptions options) {
    Map<String, Object> op = Json.obj("kind", "install");
    if (options.time != null) {
      op.put("time", options.time);
    }
    run(op);
  }

  /** Jump ahead by {@code ms}, firing each due timer at most once. */
  public void fastForward(long ms) {
    run(Json.obj("kind", "fastForward", "ms", ms));
  }

  /** {@code fastForward} with a span such as {@code "01:00:00"}. */
  public void fastForward(String span) {
    run(Json.obj("kind", "fastForward", "ms", spanMs(span)));
  }

  /** Advance by {@code ms}, firing every timer that comes due on the way. */
  public void runFor(long ms) {
    run(Json.obj("kind", "runFor", "ms", ms));
  }

  public void runFor(String span) {
    run(Json.obj("kind", "runFor", "ms", spanMs(span)));
  }

  /** Advance to {@code time} (Unix milliseconds), firing timers on the way, and stop the clock there. */
  public void pauseAt(long time) {
    run(Json.obj("kind", "pauseAt", "time", time));
  }

  public void pauseAt(String iso) {
    pauseAt(isoMillis(iso));
  }

  public void pauseAt(Date time) {
    pauseAt(time.getTime());
  }

  /** Let a paused clock run again. */
  public void resume() {
    run(Json.obj("kind", "resume"));
  }

  /** {@code Date.now()} and {@code new Date()} always answer {@code time}; timers run as usual. */
  public void setFixedTime(long time) {
    run(Json.obj("kind", "fixed", "time", time));
  }

  public void setFixedTime(String iso) {
    setFixedTime(isoMillis(iso));
  }

  public void setFixedTime(Date time) {
    setFixedTime(time.getTime());
  }

  /** Change the wall-clock time without firing timers. */
  public void setSystemTime(long time) {
    run(Json.obj("kind", "system", "time", time));
  }

  public void setSystemTime(String iso) {
    setSystemTime(isoMillis(iso));
  }

  public void setSystemTime(Date time) {
    setSystemTime(time.getTime());
  }
}
