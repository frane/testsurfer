package dev.testsurfer;

import java.io.ByteArrayOutputStream;
import java.io.EOFException;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.io.RandomAccessFile;
import java.net.StandardProtocolFamily;
import java.net.UnixDomainSocketAddress;
import java.nio.channels.Channels;
import java.nio.channels.SocketChannel;
import java.nio.charset.StandardCharsets;
import java.nio.file.Path;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Deque;
import java.util.List;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.ScheduledFuture;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;

/**
 * The line protocol to the vibesurfer daemon.
 *
 * <p>A request is one line; a response is optional {@code ? warning} lines, an
 * envelope ({@code @<token>} or {@code ! CODE args}), body lines, and a blank
 * line. A connection carries one request at a time, so calls take a
 * connection from a pool: a call the daemon blocks on (a locator wait) never
 * holds up the others.
 */
final class Wire {
  /** Above the daemon's own 60 s cap on any wait: a timeout here means the daemon is stuck. */
  static final long REQUEST_TIMEOUT_MS = 70_000;

  private static final ScheduledExecutorService WATCHDOG =
      Executors.newSingleThreadScheduledExecutor(
          r -> {
            Thread t = new Thread(r, "testsurfer-wire-watchdog");
            t.setDaemon(true);
            return t;
          });

  /** One answer from the daemon. */
  static final class Response {
    String token = "";
    final List<String> warnings = new ArrayList<>();
    final List<String> body = new ArrayList<>();

    /** The JSON of a {@code result=} line. */
    String resultLine() {
      for (String l : body) {
        if (l.startsWith("result=")) {
          return l.substring(7);
        }
      }
      return null;
    }

    /** The lines after the {@code result=} line. */
    List<String> afterResult() {
      for (int i = 0; i < body.size(); i++) {
        if (body.get(i).startsWith("result=")) {
          return new ArrayList<>(body.subList(i + 1, body.size()));
        }
      }
      return new ArrayList<>();
    }

    /** The rest of the first body line that starts with {@code prefix}. */
    String field(String prefix) {
      for (String l : body) {
        if (l.startsWith(prefix)) {
          return l.substring(prefix.length());
        }
      }
      return null;
    }
  }

  private final String address;
  private final Deque<Conn> idle = new ArrayDeque<>();

  Wire(String address) {
    this.address = address;
  }

  String address() {
    return address;
  }

  /** Send {@code req} and wait for its answer. An error envelope becomes a DAEMON error. */
  Response call(WireRequest req) {
    String line = req.encode();
    Conn conn;
    synchronized (idle) {
      conn = idle.pollLast();
    }
    if (conn == null) {
      conn = Conn.open(address);
    }
    AtomicBoolean timedOut = new AtomicBoolean();
    Conn c = conn;
    ScheduledFuture<?> watch =
        WATCHDOG.schedule(
            () -> {
              timedOut.set(true);
              c.close();
            },
            REQUEST_TIMEOUT_MS,
            TimeUnit.MILLISECONDS);
    try {
      Response r = conn.roundTrip(line);
      watch.cancel(false);
      release(conn);
      return r;
    } catch (TestsurferException e) {
      watch.cancel(false);
      if (e.kind() == ErrorKind.DAEMON) {
        // An error envelope leaves the connection usable.
        release(conn);
        throw e;
      }
      conn.close();
      if (timedOut.get()) {
        throw timeoutError(req);
      }
      throw e;
    } catch (IOException e) {
      watch.cancel(false);
      conn.close();
      if (timedOut.get()) {
        throw timeoutError(req);
      }
      throw TestsurferException.connection("vibesurfer daemon: " + e.getMessage());
    }
  }

  private TestsurferException timeoutError(WireRequest req) {
    return TestsurferException.connection(
        "vibesurfer daemon did not answer " + req.primitive + " within " + REQUEST_TIMEOUT_MS / 1000 + "s");
  }

  private void release(Conn c) {
    synchronized (idle) {
      idle.addLast(c);
    }
  }

  /** Close every idle connection. */
  void closeIdle() {
    synchronized (idle) {
      for (Conn c : idle) {
        c.close();
      }
      idle.clear();
    }
  }

  /** Whether a connection can be opened at all. */
  static boolean reachable(String address) {
    try {
      Conn.open(address).close();
      return true;
    } catch (RuntimeException e) {
      return false;
    }
  }

  static boolean isWindows() {
    return System.getProperty("os.name", "").toLowerCase().startsWith("windows");
  }

  /** The daemon's socket path on Unix ({@code $HOME/.vibesurfer/daemon.sock}); null on Windows. */
  static String defaultAddress() {
    if (isWindows()) {
      // The pipe name is a hash of the socket path; only `vs socket` knows it.
      return null;
    }
    String home = Daemon.homeDir();
    return home == null ? null : Path.of(home, ".vibesurfer", "daemon.sock").toString();
  }

  /** One connection: a Unix socket, or a named pipe on Windows. */
  static final class Conn {
    private final InputStream in;
    private final OutputStream out;
    private final AutoCloseable handle;
    private final byte[] buf = new byte[65536];
    private int pos;
    private int len;

    private Conn(InputStream in, OutputStream out, AutoCloseable handle) {
      this.in = in;
      this.out = out;
      this.handle = handle;
    }

    static Conn open(String address) {
      try {
        if (address.startsWith("\\\\.\\pipe\\") || address.startsWith("//./pipe/")) {
          RandomAccessFile pipe = new RandomAccessFile(address, "rw");
          InputStream in =
              new InputStream() {
                @Override
                public int read() throws IOException {
                  return pipe.read();
                }

                @Override
                public int read(byte[] b, int off, int n) throws IOException {
                  return pipe.read(b, off, n);
                }
              };
          OutputStream out =
              new OutputStream() {
                @Override
                public void write(int b) throws IOException {
                  pipe.write(b);
                }

                @Override
                public void write(byte[] b, int off, int n) throws IOException {
                  pipe.write(b, off, n);
                }
              };
          return new Conn(in, out, pipe);
        }
        SocketChannel ch = SocketChannel.open(StandardProtocolFamily.UNIX);
        try {
          ch.connect(UnixDomainSocketAddress.of(address));
        } catch (IOException e) {
          ch.close();
          throw e;
        }
        return new Conn(Channels.newInputStream(ch), Channels.newOutputStream(ch), ch);
      } catch (IOException e) {
        throw TestsurferException.connection("vibesurfer daemon: " + e.getMessage());
      }
    }

    void close() {
      try {
        handle.close();
      } catch (Exception ignored) {
        // Closing is best effort.
      }
    }

    /** One line without its line break, or null at the end of the stream. */
    private String readLine() throws IOException {
      ByteArrayOutputStream line = null;
      while (true) {
        if (pos == len) {
          len = in.read(buf, 0, buf.length);
          pos = 0;
          if (len <= 0) {
            len = 0;
            if (line == null) {
              return null;
            }
            throw new EOFException("vibesurfer daemon closed the connection");
          }
        }
        int start = pos;
        while (pos < len && buf[pos] != '\n') {
          pos++;
        }
        if (line == null) {
          line = new ByteArrayOutputStream(Math.max(64, pos - start));
        }
        line.write(buf, start, pos - start);
        if (pos < len) {
          pos++;
          byte[] b = line.toByteArray();
          int n = b.length;
          if (n > 0 && b[n - 1] == '\r') {
            n--;
          }
          return new String(b, 0, n, StandardCharsets.UTF_8);
        }
      }
    }

    Response roundTrip(String line) throws IOException {
      out.write(line.getBytes(StandardCharsets.UTF_8));
      out.flush();
      Response resp = new Response();
      String token = null;
      String errCode = null;
      List<String> errArgs = null;
      while (true) {
        String l = readLine();
        if (l == null) {
          throw TestsurferException.connection("vibesurfer daemon closed the connection");
        }
        if (token == null && errCode == null) {
          if (l.isEmpty()) {
            continue;
          }
          if (l.startsWith("?")) {
            resp.warnings.add(l.substring(1).trim());
            continue;
          }
          if (l.startsWith("@")) {
            token = l.substring(1);
            continue;
          }
          if (l.startsWith("!")) {
            List<String> parts = tokens(l.substring(1));
            errCode = parts.isEmpty() ? "" : parts.get(0);
            errArgs = parts.isEmpty() ? new ArrayList<>() : new ArrayList<>(parts.subList(1, parts.size()));
            continue;
          }
          throw TestsurferException.connection("vibesurfer sent \"" + l + "\": envelope must start with `@` or `!`");
        }
        if (l.isEmpty()) {
          break;
        }
        resp.body.add(l);
      }
      if (token != null) {
        resp.token = token;
        return resp;
      }
      throw TestsurferException.daemon(errCode, errArgs);
    }
  }

  /** Split on unquoted spaces and tabs; one layer of surrounding quotes is removed. */
  static List<String> tokens(String s) {
    List<String> out = new ArrayList<>();
    int i = 0;
    int n = s.length();
    while (i < n) {
      while (i < n && (s.charAt(i) == ' ' || s.charAt(i) == '\t')) {
        i++;
      }
      if (i >= n) {
        break;
      }
      int start = i;
      boolean quoted = false;
      while (i < n) {
        char c = s.charAt(i);
        if (c == '"') {
          quoted = !quoted;
        } else if (!quoted && (c == ' ' || c == '\t')) {
          break;
        }
        i++;
      }
      String t = s.substring(start, i);
      if (t.length() >= 2 && t.startsWith("\"") && t.endsWith("\"")) {
        t = t.substring(1, t.length() - 1);
      }
      out.add(t);
    }
    return out;
  }
}
