package dev.testsurfer;

import java.io.BufferedInputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.URI;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.nio.file.attribute.PosixFilePermissions;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.time.Duration;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;
import java.util.Locale;
import java.util.concurrent.TimeUnit;
import java.util.zip.GZIPInputStream;
import java.util.zip.ZipEntry;
import java.util.zip.ZipInputStream;

/**
 * Finding, fetching and starting the vibesurfer daemon.
 *
 * <p>testsurfer uses, in order: the binary {@code TESTSURFER_VS} names, {@code vs}
 * on the PATH, or the release this library pins, cached under
 * {@code ~/.vibesurfer/bin/<version>} (where {@code npx vibesurfer} caches it
 * too) and downloaded there on first use, with its checksum verified.
 * {@code vs status} starts the daemon when none runs.
 */
public final class Daemon {
  /** The vibesurfer release this testsurfer is built and tested against. */
  public static final String PINNED_VIBESURFER = "0.3.6";

  private static final String REPO = "frane/vibesurfer";

  /** A cold start may launch the daemon and its web engine; allow for a slow runner. */
  private static final long START_TIMEOUT_S = 180;

  private Daemon() {}

  /** The home directory: {@code $HOME} ({@code %USERPROFILE%} on Windows), else {@code user.home}. */
  static String homeDir() {
    String home = System.getenv(Wire.isWindows() ? "USERPROFILE" : "HOME");
    if (home == null || home.isEmpty()) {
      home = System.getProperty("user.home");
    }
    return home;
  }

  /** A way to run the vs binary: the program and any leading arguments. */
  static final class VsCommand {
    final List<String> argv;

    VsCommand(List<String> argv) {
      this.argv = argv;
    }

    /** {@code vs <args>}, its stdout trimmed. */
    String output(String... args) {
      List<String> cmd = new ArrayList<>(argv);
      cmd.addAll(Arrays.asList(args));
      String shown = String.join(" ", cmd);
      try {
        Process p = new ProcessBuilder(cmd).redirectInput(ProcessBuilder.Redirect.from(nullFile())).start();
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        ByteArrayOutputStream err = new ByteArrayOutputStream();
        Thread a = drain(p.getInputStream(), out);
        Thread b = drain(p.getErrorStream(), err);
        if (!p.waitFor(START_TIMEOUT_S, TimeUnit.SECONDS)) {
          p.destroy();
          throw TestsurferException.connection("`" + shown + "` did not finish within " + START_TIMEOUT_S + "s");
        }
        a.join();
        b.join();
        String o = out.toString(StandardCharsets.UTF_8).trim();
        if (p.exitValue() != 0) {
          throw TestsurferException.connection(
              "`" + shown + "` failed (exit status: " + p.exitValue() + "): " + o + err.toString(StandardCharsets.UTF_8).trim());
        }
        return o;
      } catch (IOException e) {
        throw TestsurferException.connection("running `" + shown + "`: " + e.getMessage());
      } catch (InterruptedException e) {
        Thread.currentThread().interrupt();
        throw TestsurferException.connection("interrupted while running `" + shown + "`");
      }
    }
  }

  private static java.io.File nullFile() {
    return new java.io.File(Wire.isWindows() ? "NUL" : "/dev/null");
  }

  private static Thread drain(InputStream in, ByteArrayOutputStream to) {
    Thread t =
        new Thread(
            () -> {
              try {
                in.transferTo(to);
              } catch (IOException ignored) {
                // The process ended.
              }
            });
    t.setDaemon(true);
    t.start();
    return t;
  }

  /** The vs binary to use, fetching the pinned release if nothing else is there. */
  static VsCommand vsCommand() {
    String env = System.getenv("TESTSURFER_VS");
    if (env != null && !env.isBlank()) {
      return new VsCommand(Arrays.asList(env.trim().split("\\s+")));
    }
    Path onPath = which("vs");
    if (onPath != null) {
      return new VsCommand(List.of(onPath.toString()));
    }
    Path cached = cacheDir().resolve(binName());
    if (!Files.exists(cached)) {
      download(cached);
    }
    return new VsCommand(List.of(cached.toString()));
  }

  private static String binName() {
    return Wire.isWindows() ? "vs.exe" : "vs";
  }

  private static Path cacheDir() {
    String home = homeDir();
    if (home == null) {
      throw TestsurferException.connection("$HOME is not set");
    }
    return Path.of(home, ".vibesurfer", "bin", PINNED_VIBESURFER);
  }

  /** {@code name} on the PATH, as the shell would find it. */
  private static Path which(String name) {
    String path = System.getenv("PATH");
    if (path == null) {
      return null;
    }
    String exe = Wire.isWindows() ? name + ".exe" : name;
    for (String dir : path.split(java.io.File.pathSeparator)) {
      if (dir.isEmpty()) {
        continue;
      }
      Path p = Path.of(dir, exe);
      if (Files.isRegularFile(p)) {
        return p;
      }
    }
    return null;
  }

  /** The release asset for this platform: target triple and archive extension. */
  static String[] target() {
    String os = System.getProperty("os.name", "").toLowerCase(Locale.ROOT);
    String arch = System.getProperty("os.arch", "").toLowerCase(Locale.ROOT);
    boolean arm = arch.equals("aarch64") || arch.equals("arm64");
    boolean x64 = arch.equals("x86_64") || arch.equals("amd64");
    if (os.contains("mac") && arm) {
      return new String[] {"aarch64-apple-darwin", "tar.gz"};
    }
    if (os.contains("mac") && x64) {
      return new String[] {"x86_64-apple-darwin", "tar.gz"};
    }
    if (os.contains("linux") && x64) {
      return new String[] {"x86_64-unknown-linux-gnu", "tar.gz"};
    }
    if (os.startsWith("windows") && x64) {
      return new String[] {"x86_64-pc-windows-msvc", "zip"};
    }
    throw TestsurferException.connection(
        "no prebuilt vibesurfer binary for " + os + "/" + arch
            + "; install it with `cargo install vibesurfer` and put `vs` on the PATH");
  }

  /** The name of the release archive for a target triple and extension. */
  static String assetName(String triple, String ext) {
    return "vs-v" + PINNED_VIBESURFER + "-" + triple + "." + ext;
  }

  /** Fetch the pinned release into {@code dest}, checking it against the release's checksums.txt. */
  private static void download(Path dest) {
    String[] t = target();
    String asset = assetName(t[0], t[1]);
    String base = "https://github.com/" + REPO + "/releases/download/v" + PINNED_VIBESURFER;
    System.err.println("testsurfer: fetching vibesurfer " + PINNED_VIBESURFER + " (" + asset + ", first run)");
    HttpClient http = HttpClient.newBuilder().followRedirects(HttpClient.Redirect.NORMAL).connectTimeout(Duration.ofSeconds(30)).build();
    byte[] archive = fetch(http, base + "/" + asset);
    String sums = new String(fetch(http, base + "/checksums.txt"), StandardCharsets.UTF_8);
    String want = checksumFor(sums, asset);
    if (want == null) {
      throw TestsurferException.connection(asset + " is not listed in the release's checksums.txt");
    }
    String got = sha256Hex(archive);
    if (!got.equals(want)) {
      throw TestsurferException.connection("checksum mismatch for " + asset + ": got " + got + ", want " + want);
    }
    byte[] bin;
    try {
      bin = t[1].equals("zip") ? fromZip(archive, binName()) : fromTarGz(archive, binName());
    } catch (IOException e) {
      throw TestsurferException.connection("unpacking " + asset + " failed: " + e.getMessage());
    }
    if (bin == null) {
      throw TestsurferException.connection(asset + " holds no " + binName());
    }
    try {
      Files.createDirectories(dest.getParent());
      Path tmp = Files.createTempFile(dest.getParent(), "vs-", ".part");
      Files.write(tmp, bin);
      if (!Wire.isWindows()) {
        Files.setPosixFilePermissions(tmp, PosixFilePermissions.fromString("rwxr-xr-x"));
      }
      Files.move(tmp, dest, StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE);
    } catch (IOException e) {
      throw TestsurferException.connection("installing vibesurfer to " + dest + ": " + e.getMessage());
    }
  }

  private static byte[] fetch(HttpClient http, String url) {
    IOException last = null;
    for (int attempt = 0; attempt < 4; attempt++) {
      try {
        HttpResponse<byte[]> r =
            http.send(HttpRequest.newBuilder(URI.create(url)).timeout(Duration.ofMinutes(5)).build(), HttpResponse.BodyHandlers.ofByteArray());
        if (r.statusCode() == 200) {
          return r.body();
        }
        last = new IOException("HTTP " + r.statusCode());
      } catch (IOException e) {
        last = e;
      } catch (InterruptedException e) {
        Thread.currentThread().interrupt();
        throw TestsurferException.connection("interrupted while fetching " + url);
      }
    }
    throw TestsurferException.connection(
        "fetching " + url + " failed (" + last.getMessage() + "); install vibesurfer yourself and put `vs` on the PATH");
  }

  /** The checksum checksums.txt lists for {@code asset} ({@code <sha256>  <asset>} lines), lowercase. */
  static String checksumFor(String sums, String asset) {
    for (String line : sums.split("\n")) {
      String[] parts = line.trim().split("\\s+");
      if (parts.length >= 2 && parts[1].equals(asset) && parts[0].length() == 64) {
        return parts[0].toLowerCase(Locale.ROOT);
      }
    }
    return null;
  }

  static String sha256Hex(byte[] data) {
    try {
      byte[] d = MessageDigest.getInstance("SHA-256").digest(data);
      StringBuilder out = new StringBuilder(64);
      for (byte b : d) {
        out.append(String.format("%02x", b));
      }
      return out.toString();
    } catch (NoSuchAlgorithmException e) {
      throw new IllegalStateException(e);
    }
  }

  /** The bytes of the entry whose file name is {@code name} in a .tar.gz. */
  static byte[] fromTarGz(byte[] archive, String name) throws IOException {
    try (InputStream in = new BufferedInputStream(new GZIPInputStream(new java.io.ByteArrayInputStream(archive)))) {
      byte[] header = new byte[512];
      while (true) {
        if (in.readNBytes(header, 0, 512) < 512) {
          return null;
        }
        boolean empty = true;
        for (byte b : header) {
          if (b != 0) {
            empty = false;
            break;
          }
        }
        if (empty) {
          return null;
        }
        String entry = cString(header, 0, 100);
        String prefix = cString(header, 345, 155);
        if (!prefix.isEmpty()) {
          entry = prefix + "/" + entry;
        }
        long size = Long.parseLong(cString(header, 124, 12).trim().isEmpty() ? "0" : cString(header, 124, 12).trim(), 8);
        byte type = header[156];
        byte[] data = in.readNBytes((int) size);
        long pad = (512 - size % 512) % 512;
        in.skipNBytes(pad);
        String base = entry.substring(entry.lastIndexOf('/') + 1);
        if ((type == '0' || type == 0) && base.equals(name)) {
          return data;
        }
      }
    }
  }

  private static String cString(byte[] b, int off, int len) {
    int end = off;
    while (end < off + len && b[end] != 0) {
      end++;
    }
    return new String(b, off, end - off, StandardCharsets.US_ASCII);
  }

  private static byte[] fromZip(byte[] archive, String name) throws IOException {
    try (ZipInputStream z = new ZipInputStream(new java.io.ByteArrayInputStream(archive))) {
      ZipEntry e;
      while ((e = z.getNextEntry()) != null) {
        String entry = e.getName();
        if (!e.isDirectory() && entry.substring(entry.lastIndexOf('/') + 1).equals(name)) {
          return z.readAllBytes();
        }
      }
      return null;
    }
  }

  /** The daemon's address, starting the daemon if none answers there. */
  static String address() {
    String addr = Wire.defaultAddress();
    if (addr != null && Wire.reachable(addr)) {
      return addr;
    }
    VsCommand vs = vsCommand();
    // `vs status` starts a daemon when none runs; `vs socket` names its address.
    vs.output("status");
    addr = Wire.defaultAddress();
    if (addr != null) {
      return addr;
    }
    String[] lines = vs.output("socket").split("\n");
    return lines[lines.length - 1].trim();
  }
}
