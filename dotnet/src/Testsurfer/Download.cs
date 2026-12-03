using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>
/// A file the page saved (Playwright's <c>Download</c>). A headless web view has
/// nowhere to put it, so the daemon captures each one and reports it on the
/// stream; <c>PathAsync</c> fetches the bytes to disk on first use.
/// </summary>
internal sealed class Download : IDownload
{
    readonly long _id;
    readonly string? _error;
    readonly SemaphoreSlim _fetch = new(1, 1);
    string? _saved;

    internal Download(Page page, long id, string filename, long size, string mime, string url, string? error)
    {
        Page = page;
        _id = id;
        SuggestedFilename = filename;
        Size = size;
        Mime = mime;
        Url = url;
        _error = error;
    }

    public Page Page { get; }

    IPage IDownload.Page => Page;

    public string Url { get; }

    /// <summary>The name the page gave it (<c>download</c> attribute or <c>Content-Disposition</c>).</summary>
    public string SuggestedFilename { get; }

    public string Mime { get; }

    public long Size { get; }

    /// <summary>Why the capture failed, or null.</summary>
    public Task<string?> FailureAsync() => Task.FromResult(_error);

    /// <summary>Where the file is on disk, fetching it on first call.</summary>
    public async Task<string> PathAsync()
    {
        await _fetch.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_saved != null)
            {
                return _saved;
            }
            if (_error != null)
            {
                throw TestsurferException.Usage($"download.path: {_error}");
            }
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"testsurfer-dl-{Environment.ProcessId}-{_id}");
            Directory.CreateDirectory(dir);
            var name = SuggestedFilename.Length == 0 ? $"download-{_id}" : SuggestedFilename;
            var dest = System.IO.Path.Combine(dir, name);
            var pageId = await Page.EnsureOpenAsync().ConfigureAwait(false);
            var req = new WireRequest("vs_download")
                .Arg(pageId)
                .Flag("session", Page.SessionId)
                .Flag("id", _id.ToString())
                .Flag("dest", dest);
            var resp = await Page.Wire.CallAsync(req).ConfigureAwait(false);
            _saved = resp.Field("path\t") ?? dest;
            return _saved;
        }
        finally
        {
            _fetch.Release();
        }
    }

    /// <summary>Copy the file to <paramref name="path"/>.</summary>
    public async Task SaveAsAsync(string path)
    {
        var from = await PathAsync().ConfigureAwait(false);
        try
        {
            if (System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)) is { } dir)
            {
                Directory.CreateDirectory(dir);
            }
            File.Copy(from, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw TestsurferException.Usage($"download.saveAs: {e.Message}");
        }
    }

    /// <summary>Remove the fetched file.</summary>
    public Task DeleteAsync()
    {
        if (_saved != null)
        {
            try
            {
                File.Delete(_saved);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
        return Task.CompletedTask;
    }

    public override string ToString() => $"Download(\"{SuggestedFilename}\")";
}
