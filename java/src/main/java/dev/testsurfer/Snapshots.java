package dev.testsurfer;

import java.awt.image.BufferedImage;
import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.Arrays;
import java.util.Locale;
import java.util.function.Supplier;
import javax.imageio.ImageIO;

/**
 * Screenshot and snapshot assertions (Playwright's {@code toHaveScreenshot} and
 * {@code toMatchSnapshot}), compared as testsurfer for Node compares them: a
 * pixel counts as changed when one of its channels differs by more than
 * {@code threshold}, and the test fails when more pixels changed than
 * {@code maxDiffPixels} (or the {@code maxDiffPixelRatio} share) allows.
 *
 * <p>Baselines live in {@code src/test/snapshots/} of the project under test
 * (or {@code TESTSURFER_SNAPSHOT_DIR}, or the {@code testsurfer.snapshotDir}
 * system property), named {@code <name>-<platform>.png}. A missing baseline is
 * written and the test fails, as in Playwright; {@code TESTSURFER_UPDATE_SNAPSHOTS=1}
 * rewrites them all. A failed comparison leaves {@code <name>-actual.png} and
 * {@code <name>-diff.png} in {@code TESTSURFER_OUTPUT_DIR} (default
 * {@code target/testsurfer-results}).
 */
public final class Snapshots {
  private static final long SETTLE_MS = 100;
  private static final byte[] PNG_MAGIC = {(byte) 137, 80, 78, 71};

  static {
    if (System.getProperty("java.awt.headless") == null) {
      System.setProperty("java.awt.headless", "true");
    }
  }

  private Snapshots() {}

  /** Options for screenshot comparisons. */
  public static class Options {
    public Double threshold;
    public Long maxDiffPixels;
    public Double maxDiffPixelRatio;
    public boolean fullPage;
    public Double timeout;

    /** Per-channel difference (0 to 1) a pixel may have and still match. Default 0.2. */
    public Options setThreshold(double threshold) {
      this.threshold = threshold;
      return this;
    }

    /** Changed pixels allowed. Default 0. */
    public Options setMaxDiffPixels(long n) {
      this.maxDiffPixels = n;
      return this;
    }

    /** Changed pixels allowed, as a share of all pixels (0 to 1). Default 0. */
    public Options setMaxDiffPixelRatio(double ratio) {
      this.maxDiffPixelRatio = ratio;
      return this;
    }

    /** Page screenshots only: the whole scrollable page. */
    public Options setFullPage(boolean fullPage) {
      this.fullPage = fullPage;
      return this;
    }

    /** How long {@code hasScreenshot} retries (milliseconds). Default: the assertion timeout. */
    public Options setTimeout(double ms) {
      this.timeout = ms;
      return this;
    }
  }

  /** An RGBA image. */
  static final class Image {
    final int width;
    final int height;
    final int[] argb;

    Image(int width, int height, int[] argb) {
      this.width = width;
      this.height = height;
      this.argb = argb;
    }
  }

  static Image decode(byte[] png) {
    try {
      BufferedImage img = ImageIO.read(new ByteArrayInputStream(png));
      if (img == null) {
        throw TestsurferException.usage("snapshot: not a PNG");
      }
      int w = img.getWidth();
      int h = img.getHeight();
      return new Image(w, h, img.getRGB(0, 0, w, h, null, 0, w));
    } catch (IOException e) {
      throw TestsurferException.usage("snapshot: not a PNG: " + e.getMessage());
    }
  }

  static byte[] encode(Image img) {
    BufferedImage out = new BufferedImage(img.width, img.height, BufferedImage.TYPE_INT_ARGB);
    out.setRGB(0, 0, img.width, img.height, img.argb, 0, img.width);
    ByteArrayOutputStream b = new ByteArrayOutputStream();
    try {
      ImageIO.write(out, "png", b);
    } catch (IOException e) {
      throw TestsurferException.usage("snapshot: " + e.getMessage());
    }
    return b.toByteArray();
  }

  /** Changed pixels between two same-size images, and the diff image: red where they differ, the expected faded elsewhere. */
  static Object[] diff(Image expected, Image actual, double threshold) {
    double limit = threshold * 255.0;
    long changed = 0;
    int[] out = new int[expected.argb.length];
    for (int i = 0; i < expected.argb.length; i++) {
      int a = expected.argb[i];
      int b = actual.argb[i];
      int max = 0;
      for (int shift = 0; shift < 32; shift += 8) {
        max = Math.max(max, Math.abs(((a >>> shift) & 0xff) - ((b >>> shift) & 0xff)));
      }
      if (max > limit) {
        changed++;
        out[i] = 0xffff0000;
      } else {
        double gray = (((a >>> 16) & 0xff) + ((a >>> 8) & 0xff) + (a & 0xff)) / 3.0;
        int faded = (int) (255.0 - (255.0 - gray) * 0.3);
        out[i] = 0xff000000 | (faded << 16) | (faded << 8) | faded;
      }
    }
    return new Object[] {changed, new Image(expected.width, expected.height, out)};
  }

  static String platform() {
    String os = System.getProperty("os.name", "").toLowerCase(Locale.ROOT);
    if (os.contains("mac")) {
      return "darwin";
    }
    if (os.startsWith("windows")) {
      return "win32";
    }
    return os.contains("linux") ? "linux" : os;
  }

  static String safe(String name) {
    StringBuilder s = new StringBuilder();
    for (char c : name.toCharArray()) {
      s.append((c < 128 && Character.isLetterOrDigit(c)) || "._-".indexOf(c) >= 0 ? c : '-');
    }
    String t = s.toString().replaceAll("^-+|-+$", "");
    if (t.isEmpty()) {
      return "screenshot";
    }
    return t.length() > 100 ? t.substring(0, 100) : t;
  }

  private static String setting(String property, String env) {
    String v = System.getProperty(property);
    return v != null ? v : System.getenv(env);
  }

  static Path snapshotDir() {
    String d = setting("testsurfer.snapshotDir", "TESTSURFER_SNAPSHOT_DIR");
    return d != null ? Path.of(d) : Path.of(System.getProperty("user.dir"), "src", "test", "snapshots");
  }

  static Path outputDir() {
    String d = setting("testsurfer.outputDir", "TESTSURFER_OUTPUT_DIR");
    return d != null ? Path.of(d) : Path.of(System.getProperty("user.dir"), "target", "testsurfer-results");
  }

  private static boolean updateAll() {
    String v = setting("testsurfer.updateSnapshots", "TESTSURFER_UPDATE_SNAPSHOTS");
    return "1".equals(v) || "all".equals(v);
  }

  private static String[] stemExt(String name) {
    String file = Path.of(name).getFileName().toString();
    int dot = file.lastIndexOf('.');
    return dot <= 0 ? new String[] {file, ".png"} : new String[] {file.substring(0, dot), file.substring(dot)};
  }

  /** Where the baseline for {@code name} lives. */
  public static Path snapshotPath(String name) {
    String[] se = stemExt(name);
    return snapshotDir().resolve(safe(se[0]) + "-" + platform() + se[1]);
  }

  private static void write(Path path, byte[] bytes) {
    Page.writeFile(path, bytes, "snapshot");
  }

  /** Expected and actual sizes, or changed and allowed pixels with the diff; null when they match. */
  private static Object[] compare(Image expected, byte[] actualPng, Options o) {
    Image actual = decode(actualPng);
    if (actual.width != expected.width || actual.height != expected.height) {
      return new Object[] {"size", expected.width, expected.height, actual.width, actual.height};
    }
    long total = (long) expected.width * expected.height;
    long byRatio = (long) Math.floor((o.maxDiffPixelRatio == null ? 0 : o.maxDiffPixelRatio) * total);
    long allowed = Math.max(o.maxDiffPixels == null ? 0 : o.maxDiffPixels, byRatio);
    Object[] d = diff(expected, actual, o.threshold == null ? 0.2 : o.threshold);
    long changed = (Long) d[0];
    return changed <= allowed ? null : new Object[] {"differs", changed, allowed, d[1]};
  }

  /** The failure for a comparison that did not match; leaves the actual image and the diff in the output directory. */
  private static AssertionFailedError mismatch(String what, Path baseline, String name, byte[] actualPng, Object[] found) {
    Path out = outputDir();
    String stem = safe(stemExt(name)[0]);
    Path actualFile = out.resolve(stem + "-actual.png");
    try {
      write(actualFile, actualPng);
    } catch (TestsurferException ignored) {
      // The message still says what differs.
    }
    String detail;
    if (found[0].equals("differs")) {
      Path diffFile = out.resolve(stem + "-diff.png");
      try {
        write(diffFile, encode((Image) found[3]));
      } catch (TestsurferException ignored) {
        // As above.
      }
      detail = found[1] + " pixels differ (allowed " + found[2] + "); diff: " + diffFile;
    } else {
      detail = "expected an image " + found[1] + "px by " + found[2] + "px, received " + found[3] + "px by " + found[4] + "px";
    }
    return new AssertionFailedError(what + ": " + stemExt(name)[0] + " does not match " + baseline + ": " + detail + "; actual: " + actualFile);
  }

  /** A missing baseline (or one being updated): write it. Returns the failure, or null when updating. */
  private static AssertionFailedError recordBaseline(String what, Path path, byte[] bytes) {
    write(path, bytes);
    if (updateAll()) {
      return null;
    }
    return new AssertionFailedError(what + ": no baseline; wrote " + path + ". Check it in and run again.");
  }

  public static void matchSnapshot(byte[] value, String name) {
    matchSnapshot(value, name, new Options());
  }

  /** {@code toMatchSnapshot} for bytes: a PNG compares as an image, anything else byte for byte. A missing baseline is written and fails. */
  public static void matchSnapshot(byte[] value, String name, Options options) {
    Path path = snapshotPath(name);
    if (updateAll() || !Files.exists(path)) {
      AssertionFailedError e = recordBaseline("toMatchSnapshot", path, value);
      if (e != null) {
        throw e;
      }
      return;
    }
    byte[] want;
    try {
      want = Files.readAllBytes(path);
    } catch (IOException e) {
      throw TestsurferException.usage("toMatchSnapshot: " + path + ": " + e.getMessage());
    }
    if (startsWith(value, PNG_MAGIC) && startsWith(want, PNG_MAGIC)) {
      Object[] found = compare(decode(want), value, options);
      if (found != null) {
        throw mismatch("toMatchSnapshot", path, name, value, found);
      }
      return;
    }
    if (!Arrays.equals(value, want)) {
      throw new AssertionFailedError("toMatchSnapshot: " + path + " differs from the received value.");
    }
  }

  private static boolean startsWith(byte[] b, byte[] prefix) {
    if (b.length < prefix.length) {
      return false;
    }
    for (int i = 0; i < prefix.length; i++) {
      if (b[i] != prefix[i]) {
        return false;
      }
    }
    return true;
  }

  /**
   * {@code toHaveScreenshot}: capture until it matches the baseline or the
   * budget runs out. A missing baseline is taken once two captures in a row are
   * identical (animations settled), written, and fails the test.
   */
  static void assertScreenshot(String target, String name, Options options, double budgetMs, Supplier<byte[]> capture) {
    Path path = snapshotPath(name);
    long deadline = System.nanoTime() + (long) (budgetMs * 1e6);
    String what = target + " toHaveScreenshot";
    if (updateAll() || !Files.exists(path)) {
      byte[] prev = capture.get();
      while (System.nanoTime() < deadline) {
        Tasks.sleep(SETTLE_MS);
        byte[] next = capture.get();
        if (Arrays.equals(next, prev)) {
          break;
        }
        prev = next;
      }
      AssertionFailedError e = recordBaseline(what, path, prev);
      if (e != null) {
        throw e;
      }
      return;
    }
    Image expected;
    try {
      expected = decode(Files.readAllBytes(path));
    } catch (IOException e) {
      throw TestsurferException.usage("toHaveScreenshot: " + path + ": " + e.getMessage());
    }
    while (true) {
      byte[] shot = capture.get();
      Object[] found = compare(expected, shot, options);
      if (found == null) {
        return;
      }
      if (System.nanoTime() >= deadline) {
        throw mismatch(what, path, name, shot, found);
      }
      Tasks.sleep(SETTLE_MS);
    }
  }
}
