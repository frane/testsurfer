package dev.testsurfer;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertThrows;

import java.io.IOException;
import java.net.StandardProtocolFamily;
import java.net.UnixDomainSocketAddress;
import java.nio.ByteBuffer;
import java.nio.channels.ServerSocketChannel;
import java.nio.channels.SocketChannel;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;
import org.junit.jupiter.api.Test;

class WireTest {
  @Test
  void plainArgumentsAndFlagsGoBareAndSorted() {
    WireRequest r = new WireRequest("vs_goto").arg("p_1").arg("http://h/a").flag("session", "s_2").flag("css");
    assertEquals("vs_goto p_1 http://h/a --css --session=s_2\n", r.encode());
  }

  @Test
  void spacesAndEmptyValuesAreQuoted() {
    WireRequest r = new WireRequest("vs_type").arg("p").arg("hello world").arg("").flag("text", "a b");
    assertEquals("vs_type p \"hello world\" \"\" --text=\"a b\"\n", r.encode());
  }

  @Test
  void quotesBackslashesAndLineBreaksAreEscaped() {
    WireRequest r = new WireRequest("vs_engine").arg("p").arg("q(\"a\")\\d\n\tx\r");
    assertEquals("vs_engine p q(\\\"a\\\")\\\\d\\n\\tx\\r\n", r.encode());
    assertEquals("x", WireRequest.escape("x"));
    assertEquals("\"\"", WireRequest.quoteArg(""));
  }

  @Test
  void tokensSplitOnUnquotedSpaceAndDropOneLayerOfQuotes() {
    assertEquals(List.of("NOT_FOUND", "page=p_1", "a b"), Wire.tokens(" NOT_FOUND page=p_1 \"a b\""));
  }

  @Test
  void resultLinesSplitFromWhatFollows() {
    Wire.Response r = new Wire.Response();
    r.body.add("result={\"k\":\"ok\"}");
    r.body.add("+3@1 btn \"Go\"");
    assertEquals("{\"k\":\"ok\"}", r.resultLine());
    assertEquals(List.of("+3@1 btn \"Go\""), r.afterResult());
    assertNull(new Wire.Response().resultLine());
  }

  @Test
  void theDaemonLineNamesVersionAndFlags() {
    String[] vf = Browser.daemonLine(List.of("daemon\tversion=0.3.0\tproto=1\tflags=actDeltas,locate"));
    assertEquals("0.3.0", vf[0]);
    assertEquals("actDeltas,locate", vf[1]);
  }

  /** A one-shot fake daemon on a Unix socket that answers every request with {@code reply}. */
  private static Path fakeDaemon(String reply) throws IOException {
    Path dir = Files.createTempDirectory("tsw");
    Path sock = dir.resolve("d.sock");
    ServerSocketChannel server = ServerSocketChannel.open(StandardProtocolFamily.UNIX);
    server.bind(UnixDomainSocketAddress.of(sock));
    Thread t =
        new Thread(
            () -> {
              try (server;
                  SocketChannel c = server.accept()) {
                ByteBuffer in = ByteBuffer.allocate(4096);
                for (int i = 0; i < 2; i++) {
                  in.clear();
                  c.read(in);
                  c.write(ByteBuffer.wrap(reply.getBytes(StandardCharsets.UTF_8)));
                }
              } catch (IOException ignored) {
                // The test ended.
              }
            });
    t.setDaemon(true);
    t.start();
    return sock;
  }

  @Test
  void aRoundTripReadsWarningsTheTokenAndTheBody() throws IOException {
    Path sock = fakeDaemon("? slow 3\r\n@a3f9b2c1d4e6f70a\nline one\nline two\n\n");
    Wire w = new Wire(sock.toString());
    Wire.Response r = w.call(new WireRequest("vs_status"));
    assertEquals("a3f9b2c1d4e6f70a", r.token);
    assertEquals(List.of("slow 3"), r.warnings);
    assertEquals(List.of("line one", "line two"), r.body);
    // The connection went back to the pool and carries the next call.
    assertEquals("a3f9b2c1d4e6f70a", w.call(new WireRequest("vs_status")).token);
  }

  @Test
  void anErrorEnvelopeBecomesADaemonError() throws IOException {
    Path sock = fakeDaemon("! NOT_FOUND page=p_9 \"no such page\"\n\n");
    TestsurferException e = assertThrows(TestsurferException.class, () -> new Wire(sock.toString()).call(new WireRequest("vs_close").arg("p_9")));
    assertEquals(ErrorKind.DAEMON, e.kind());
    assertEquals("NOT_FOUND", e.daemonCode());
    assertEquals("vibesurfer error: NOT_FOUND page=p_9 no such page", e.getMessage());
  }

  @Test
  void anUnreachableDaemonIsAConnectionError() {
    TestsurferException e =
        assertThrows(TestsurferException.class, () -> new Wire("/nonexistent/testsurfer/d.sock").call(new WireRequest("vs_status")));
    assertEquals(ErrorKind.CONNECTION, e.kind());
  }
}
