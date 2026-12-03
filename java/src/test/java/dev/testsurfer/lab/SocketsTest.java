package dev.testsurfer.lab;

import static dev.testsurfer.PlaywrightAssertions.assertThat;
import static dev.testsurfer.PlaywrightAssertions.expectPoll;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import dev.testsurfer.ConsoleMessage;
import dev.testsurfer.FileChooser;
import dev.testsurfer.Page;
import dev.testsurfer.WebSocket;
import dev.testsurfer.WebSocketFrame;
import dev.testsurfer.WebSocketRoute;
import dev.testsurfer.Worker;
import dev.testsurfer.options.AriaRole;
import dev.testsurfer.options.FilePayload;
import java.nio.charset.StandardCharsets;
import java.util.Locale;
import org.junit.jupiter.api.Test;

/** lab/tests/websocket.spec.ts, worker.spec.ts and filechooser.spec.ts */
class SocketsTest {
  private static String wsUrl() {
    return FixtureServer.wsOrigin() + "/ws";
  }

  private static final String ASK =
      "(u) => new Promise((r) => { const s = new WebSocket(u); s.onopen = () => s.send(window.__say); s.onmessage = (e) => r(e.data); })";

  @Test
  void pageWebsocketEventsReportFramesBothWays() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/page/nav-a.html");
      WebSocket ws =
          page.waitForWebSocket(
              () ->
                  page.evaluate(
                      "(u) => { const s = new WebSocket(u); window.__got = new Promise((r) => (s.onmessage = (e) => r(e.data))); s.onopen = () => s.send('hi'); return null; }",
                      wsUrl()));
      assertEquals(wsUrl(), ws.url());
      assertEquals(WebSocketFrame.text("hi"), ws.waitForFrameSent());
      assertEquals(WebSocketFrame.text("echo:hi"), ws.waitForFrameReceived());
      assertEquals("echo:hi", page.evaluate("window.__got"));
    }
  }

  @Test
  void routeWebSocketAnswersWithoutAServer() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.routeWebSocket("**/mock", ws -> ws.onMessage(m -> ws.send("mocked:" + m.text())));
      page.navigate("/page/nav-a.html");
      page.evaluate("(window.__say = 'ping', null)");
      assertEquals("mocked:ping", page.evaluate(ASK, wsUrl().replace("/ws", "/mock")));
    }
  }

  @Test
  void routeWebSocketWithConnectToServerChangesWhatTheServerSays() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.routeWebSocket(
          "**/ws",
          ws -> {
            WebSocketRoute server = ws.connectToServer();
            server.onMessage(m -> ws.send(m.text().toUpperCase(Locale.ROOT)));
          });
      page.navigate("/page/nav-a.html");
      page.evaluate("(window.__say = 'abc', null)");
      assertEquals("ECHO:ABC", page.evaluate(ASK, wsUrl()));
    }
  }

  @Test
  void workerEventsAndWorkerEvaluate() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/page/nav-a.html");
      Worker worker = page.waitForWorker(() -> page.evaluate("(window.w = new Worker('/page/worker.js'), null)"));
      assertTrue(worker.url().contains("/page/worker.js"));
      expectPoll(() -> worker.evaluate("() => self.counter + 1")).toEqual(42);
      assertEquals(1, page.workers().size());
      Object reply = page.evaluate("() => new Promise((r) => { window.w.onmessage = (e) => r(e.data); window.w.postMessage('hi'); })");
      assertEquals("worker got hi", reply);
    }
  }

  @Test
  void consoleMessagesFromAWorker() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/page/nav-a.html");
      ConsoleMessage m =
          page.waitForConsoleMessage(
              new Page.WaitForConsoleMessageOptions().setPredicate(c -> c.text().equals("from the worker")),
              () ->
                  page.evaluate(
                      "() => { new Worker(URL.createObjectURL(new Blob(['console.log(\"never\")']))); window.w2 = new Worker('/page/worker-log.js'); return null; }"));
      assertNotNull(m.worker());
    }
  }

  @Test
  void filechooserFromAButtonThatClicksTheInput() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/page/upload.html");
      FileChooser chooser =
          page.waitForFileChooser(() -> page.getByRole(AriaRole.BUTTON, new Page.GetByRoleOptions().setName("Choose files")).click());
      assertTrue(chooser.isMultiple());
      chooser.setFiles(
          new FilePayload[] {
            new FilePayload("a.txt", "text/plain", "a".getBytes(StandardCharsets.UTF_8)),
            new FilePayload("b.txt", "text/plain", "b".getBytes(StandardCharsets.UTF_8))
          });
      assertThat(page.locator("#names")).hasText("a.txt,b.txt");
    }
  }
}
