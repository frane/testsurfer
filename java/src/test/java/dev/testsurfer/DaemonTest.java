package dev.testsurfer;

import static org.junit.jupiter.api.Assertions.assertArrayEquals;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNull;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.util.zip.GZIPOutputStream;
import org.junit.jupiter.api.Test;

class DaemonTest {
  @Test
  void checksumsAreReadByAssetName() {
    String sums = "a".repeat(64) + "  vs-v1-x.tar.gz\n" + "B".repeat(64) + "  vs-v1-y.zip\n";
    assertEquals("b".repeat(64), Daemon.checksumFor(sums, "vs-v1-y.zip"));
    assertEquals("a".repeat(64), Daemon.checksumFor(sums, "vs-v1-x.tar.gz"));
    assertNull(Daemon.checksumFor(sums, "vs-v1-z.zip"));
    // A line whose sum is not a SHA-256 does not count.
    assertNull(Daemon.checksumFor("abc  vs-v1-q.zip\n", "vs-v1-q.zip"));
  }

  @Test
  void theAssetIsNamedByTagAndTriple() {
    assertEquals("vs-v" + Daemon.PINNED_VIBESURFER + "-aarch64-apple-darwin.tar.gz", Daemon.assetName("aarch64-apple-darwin", "tar.gz"));
    assertEquals("0.3.4", Daemon.PINNED_VIBESURFER);
  }

  @Test
  void sha256IsLowercaseHex() {
    assertEquals("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", Daemon.sha256Hex(new byte[0]));
  }

  private static void header(ByteArrayOutputStream out, String name, int size, char type) {
    byte[] h = new byte[512];
    byte[] n = name.getBytes(StandardCharsets.US_ASCII);
    System.arraycopy(n, 0, h, 0, n.length);
    byte[] s = String.format("%011o", size).getBytes(StandardCharsets.US_ASCII);
    System.arraycopy(s, 0, h, 124, s.length);
    h[156] = (byte) type;
    out.write(h, 0, 512);
  }

  @Test
  void theBinaryComesOutOfATarGz() throws IOException {
    ByteArrayOutputStream tar = new ByteArrayOutputStream();
    byte[] readme = "read me".getBytes(StandardCharsets.UTF_8);
    header(tar, "dist/README", readme.length, '0');
    tar.write(readme);
    tar.write(new byte[512 - readme.length]);
    byte[] bin = "#!/bin/sh\necho vs\n".getBytes(StandardCharsets.UTF_8);
    header(tar, "dist/vs", bin.length, '0');
    tar.write(bin);
    tar.write(new byte[512 - bin.length]);
    tar.write(new byte[1024]);
    ByteArrayOutputStream gz = new ByteArrayOutputStream();
    try (GZIPOutputStream z = new GZIPOutputStream(gz)) {
      z.write(tar.toByteArray());
    }
    assertArrayEquals(bin, Daemon.fromTarGz(gz.toByteArray(), "vs"));
    assertNull(Daemon.fromTarGz(gz.toByteArray(), "vs.exe"));
  }
}
