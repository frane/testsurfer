// lab/tests/websocket.spec.ts, worker.spec.ts and filechooser.spec.ts

using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using Testsurfer.Lab.Support;
using static Testsurfer.Assertions;

namespace Testsurfer.Lab;

public class SocketsTests : LabTest
{
    static string WsUrl()
    {
        var o = FixtureServer.Origin;
        return "ws" + o.Substring(4) + "/ws";
    }

    [Test]
    public async Task PageWebSocketEventsReportFramesBothWays()
    {
        await Page.GotoAsync("/page/nav-a.html");
        var wait = Page.WaitForWebSocketAsync();
        await Page.EvaluateAsync(
            "(u) => { const s = new WebSocket(u); window.__got = new Promise((r) => (s.onmessage = (e) => r(e.data))); s.onopen = () => s.send('hi'); return null; }",
            WsUrl());
        var ws = await wait;
        Assert.That(ws.Url, Is.EqualTo(WsUrl()));
        Assert.That(await ws.WaitForFrameSentAsync(), Is.EqualTo(WebSocketFrame.FromText("hi")));
        Assert.That(await ws.WaitForFrameReceivedAsync(), Is.EqualTo(WebSocketFrame.FromText("echo:hi")));
        Assert.That(await Page.EvaluateAsync<string>("window.__got"), Is.EqualTo("echo:hi"));
    }

    const string Ask = "(u) => new Promise((r) => { const s = new WebSocket(u); s.onopen = () => s.send(window.__say); s.onmessage = (e) => r(e.data); })";

    [Test]
    public async Task RouteWebSocketAnswersWithoutAServer()
    {
        await Page.RouteWebSocketAsync("**/mock", ws =>
        {
            ws.OnMessage(m => ws.SendAsync("mocked:" + m.AsText()));
        });
        await Page.GotoAsync("/page/nav-a.html");
        await Page.EvaluateAsync("(window.__say = 'ping', null)");
        var got = await Page.EvaluateAsync<string>(Ask, WsUrl().Replace("/ws", "/mock"));
        Assert.That(got, Is.EqualTo("mocked:ping"));
    }

    [Test]
    public async Task RouteWebSocketWithConnectToServerChangesWhatTheServerSays()
    {
        await Page.RouteWebSocketAsync("**/ws", ws =>
        {
            var server = ws.ConnectToServer();
            server.OnMessage(m => ws.SendAsync(m.AsText().ToUpperInvariant()));
        });
        await Page.GotoAsync("/page/nav-a.html");
        await Page.EvaluateAsync("(window.__say = 'abc', null)");
        var got = await Page.EvaluateAsync<string>(Ask, WsUrl());
        Assert.That(got, Is.EqualTo("ECHO:ABC"));
    }

    [Test]
    public async Task WorkerEventsAndWorkerEvaluate()
    {
        await Page.GotoAsync("/page/nav-a.html");
        var worker = await Page.RunAndWaitForWorkerAsync(() => Page.EvaluateAsync("(window.w = new Worker('/page/worker.js'), null)"));
        Assert.That(worker.Url, Does.Contain("/page/worker.js"));
        await ExpectPoll(() => worker.EvaluateAsync<long>("() => self.counter + 1")).ToEqualAsync(42);
        Assert.That(Page.Workers, Has.Count.EqualTo(1));
        var reply = await Page.EvaluateAsync<string>("() => new Promise((r) => { window.w.onmessage = (e) => r(e.data); window.w.postMessage('hi'); })");
        Assert.That(reply, Is.EqualTo("worker got hi"));
    }

    [Test]
    public async Task ConsoleMessagesFromAWorker()
    {
        await Page.GotoAsync("/page/nav-a.html");
        var msg = Page.WaitForConsoleMessageAsync(new() { Predicate = m => m.Text == "from the worker" });
        await Page.EvaluateAsync("() => { new Worker(URL.createObjectURL(new Blob(['console.log(\"never\")']))); window.w2 = new Worker('/page/worker-log.js'); return null; }");
        var m = await msg;
        Assert.That(m.Worker, Is.Not.Null);
    }

    [Test]
    public async Task FilechooserFromAButtonThatClicksTheInput()
    {
        await Page.GotoAsync("/page/upload.html");
        var chooser = await Page.RunAndWaitForFileChooserAsync(() => Page.GetByRole(AriaRole.Button, new() { Name = "Choose files" }).ClickAsync());
        Assert.That(chooser.IsMultiple, Is.True);
        await chooser.SetFilesAsync(new[]
        {
            new FilePayload { Name = "a.txt", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes("a") },
            new FilePayload { Name = "b.txt", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes("b") },
        });
        await Expect(Page.Locator("#names")).ToHaveTextAsync("a.txt,b.txt");
    }
}
