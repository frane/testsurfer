using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>A page's recorded video; its file is there once the page closes.</summary>
internal sealed class Video : IVideo
{
    readonly TaskCompletionSource<string?> _file = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal void Finish(string? path) => _file.TrySetResult(path);

    /// <summary>The video's path, once the page has closed and the file is written.</summary>
    public async Task<string> PathAsync() =>
        await _file.Task.ConfigureAwait(false) ?? throw TestsurferException.Usage("video: the recording ended without a file");

    /// <summary>Copy the video to <paramref name="path"/>.</summary>
    public async Task SaveAsAsync(string path)
    {
        var from = await PathAsync().ConfigureAwait(false);
        try
        {
            if (System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)) is { } d)
            {
                Directory.CreateDirectory(d);
            }
            File.Copy(from, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw TestsurferException.Usage($"video.saveAs: {e.Message}");
        }
    }

    /// <summary>Remove the file.</summary>
    public async Task DeleteAsync()
    {
        try
        {
            File.Delete(await PathAsync().ConfigureAwait(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>One screencast frame: a PNG of the viewport.</summary>
public sealed class ScreencastFrame
{
    internal ScreencastFrame(byte[] data, long timestamp)
    {
        Data = data;
        Timestamp = timestamp;
    }

    public byte[] Data { get; }

    /// <summary>Unix milliseconds.</summary>
    public long Timestamp { get; }
}

/// <summary>What a screencast does: frames to <see cref="OnFrame"/> (about every 100 ms) and a video to <see cref="Path"/>.</summary>
public sealed class ScreencastStartOptions
{
    public Action<ScreencastFrame>? OnFrame { get; set; }
    public string? Path { get; set; }
    public int? Width { get; set; }
}

public sealed class ScreencastShowChapterOptions
{
    public string? Description { get; set; }
    /// <summary>Milliseconds; default 2000.</summary>
    public float? Duration { get; set; }
}

/// <summary>Ends what started it when disposed.</summary>
internal sealed class Disposable : IAsyncDisposable
{
    readonly Func<Task> _end;
    int _done;

    public Disposable(Func<Task> end)
    {
        _end = end;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _done, 1) == 0)
        {
            await _end().ConfigureAwait(false);
        }
    }
}

/// <summary>A page's screencast (Playwright's <c>page.screencast</c>): frames, video and annotations. Chapters and overlays are page elements in a top layer.</summary>
internal sealed class Screencast : IScreencast
{
    readonly Page _page;
    volatile bool _running;
    string? _path;
    long _seq;

    internal Screencast(Page page)
    {
        _page = page;
    }

    const string Layer = @"(() => {
  let l = document.getElementById('__ts_overlays');
  if (!l) {
    l = document.createElement('div');
    l.id = '__ts_overlays';
    l.style.cssText = 'position:fixed;inset:0;pointer-events:none;z-index:2147483647;';
    (document.body || document.documentElement).appendChild(l);
  }
  return l;
})()";

    /// <summary>Start sending frames and/or recording a video. Dispose the result to stop.</summary>
    public async Task<IAsyncDisposable> StartAsync(ScreencastStartOptions? options = null)
    {
        options ??= new ScreencastStartOptions();
        _running = true;
        if (options.Path != null)
        {
            Volatile.Write(ref _path, options.Path);
            await _page.RecordStartAsync(options.Width).ConfigureAwait(false);
        }
        if (options.OnFrame is { } onFrame)
        {
            // The first frame before start returns: on a busy machine a short
            // screencast could otherwise end before the loop's first capture.
            try
            {
                onFrame(new ScreencastFrame(await _page.CaptureAsync(false, null).ConfigureAwait(false), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
            }
            catch (TestsurferException)
            {
            }
            _ = Task.Run(async () =>
            {
                while (_running)
                {
                    try
                    {
                        onFrame(new ScreencastFrame(await _page.CaptureAsync(false, null).ConfigureAwait(false), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
                    }
                    catch (Exception)
                    {
                    }
                    await Task.Delay(100).ConfigureAwait(false);
                }
            });
        }
        return new Disposable(StopAsync);
    }

    /// <summary>Stop frames and the recording, copying the video to its path.</summary>
    public async Task StopAsync()
    {
        _running = false;
        var to = Interlocked.Exchange(ref _path, null);
        if (to == null)
        {
            return;
        }
        var id = await _page.EnsureOpenAsync().ConfigureAwait(false);
        if (await _page.RecordStopAsync(id).ConfigureAwait(false) is { } recorded)
        {
            try
            {
                if (Path.GetDirectoryName(Path.GetFullPath(to)) is { } d)
                {
                    Directory.CreateDirectory(d);
                }
                File.Copy(recorded, to, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw TestsurferException.Usage($"screencast: {e.Message}");
            }
        }
    }

    async Task<string> OverlayAsync(string html, TimeSpan duration, string place)
    {
        var id = $"__ts_overlay_{Interlocked.Increment(ref _seq)}";
        var script = @"([id, html, duration, where]) => {
              const l = " + Layer + @";
              const d = document.createElement('div');
              d.id = id;
              d.style.cssText = 'position:absolute;' + where;
              d.innerHTML = html;
              l.appendChild(d);
              if (duration > 0) setTimeout(() => d.remove(), duration);
              return null;
            }";
        await _page.EvaluateAsync<JsonNode?>(script, new object[] { id, html, (long)duration.TotalMilliseconds, place }).ConfigureAwait(false);
        return id;
    }

    /// <summary>A full-page title card for a while (2 s by default).</summary>
    public async Task ShowChapterAsync(string title, ScreencastShowChapterOptions? options = null)
    {
        var desc = options?.Description is { } d ? $"<div style=\"font:400 18px system-ui;margin-top:8px\">{Escape(d)}</div>" : "";
        var html = "<div style=\"position:absolute;inset:0;display:flex;flex-direction:column;align-items:center;justify-content:center;background:rgba(0,0,0,.6);color:#fff;font:600 32px system-ui\">"
            + Escape(title) + desc + "</div>";
        var duration = TimeSpan.FromMilliseconds(options?.Duration ?? 2000);
        await OverlayAsync(html, duration, "inset:0;").ConfigureAwait(false);
        await Task.Delay(duration).ConfigureAwait(false);
    }

    /// <summary>Show <paramref name="html"/> over the page until disposed.</summary>
    public async Task<IAsyncDisposable> ShowOverlayAsync(string html)
    {
        var id = await OverlayAsync(html, TimeSpan.Zero, "top:0;left:0;").ConfigureAwait(false);
        return new Disposable(async () =>
            await _page.EvaluateAsync<JsonNode?>("(id) => { const n = document.getElementById(id); if (n) n.remove(); return null; }", id).ConfigureAwait(false));
    }

    static string Escape(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}

internal sealed partial class Page
{
    const string RecordFps = "25";
    static long _videoSeq;
    Video? _video;
    string? _videoDir;
    Screencast? _screencast;

    /// <summary>The page's video, when its context records them.</summary>
    IVideo? IPage.Video => Video;

    IScreencast IPage.Screencast => Screencast;

    public Video? Video
    {
        get
        {
            lock (_lock)
            {
                return _video;
            }
        }
    }

    /// <summary>Screencast frames, video and annotations for this page.</summary>
    public Screencast Screencast
    {
        get
        {
            lock (_lock)
            {
                return _screencast ??= new Screencast(this);
            }
        }
    }

    async Task RecordStartOnAsync(string pageId, int? width)
    {
        var req = new WireRequest("vs_record").Arg("start").Arg(pageId).Flag("session", SessionId).Flag("fps", RecordFps).Flag("format", "webm");
        if (width is { } w)
        {
            req.Flag("width", w.ToString());
        }
        await Wire.CallAsync(req).ConfigureAwait(false);
    }

    internal async Task RecordStartAsync(int? width) => await RecordStartOnAsync(await EnsureOpenAsync().ConfigureAwait(false), width).ConfigureAwait(false);

    /// <summary>Start recording a page that just opened into <paramref name="dir"/> (the context's <c>RecordVideoDir</c>).</summary>
    async Task BeginVideoAsync(string pageId, string dir, int? width)
    {
        lock (_lock)
        {
            if (_video != null)
            {
                return;
            }
            _video = new Video();
            _videoDir = dir;
        }
        await RecordStartOnAsync(pageId, width).ConfigureAwait(false);
    }

    /// <summary>Stop recording; the file the daemon wrote.</summary>
    internal async Task<string?> RecordStopAsync(string pageId)
    {
        try
        {
            var r = await Wire.CallAsync(new WireRequest("vs_record").Arg("stop").Arg(pageId).Flag("session", SessionId)).ConfigureAwait(false);
            return r.Field("path\t");
        }
        catch (TestsurferException)
        {
            return null;
        }
    }

    /// <summary>Finish the video before the page's web view goes.</summary>
    async Task FinishVideoAsync(string pageId)
    {
        Video? video;
        string? dir;
        lock (_lock)
        {
            video = _video;
            dir = _videoDir;
        }
        if (video == null || dir == null)
        {
            return;
        }
        var recorded = await RecordStopAsync(pageId).ConfigureAwait(false);
        if (recorded == null)
        {
            video.Finish(null);
            return;
        }
        Directory.CreateDirectory(dir);
        var ext = Path.GetExtension(recorded);
        var to = Path.Combine(dir, $"{Environment.ProcessId}-{Interlocked.Increment(ref _videoSeq)}{(ext.Length > 0 ? ext : ".webm")}");
        try
        {
            File.Move(recorded, to, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Copy(recorded, to, overwrite: true);
            }
            catch (Exception e2) when (e2 is IOException or UnauthorizedAccessException)
            {
            }
        }
        video.Finish(to);
    }
}
