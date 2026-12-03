using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>What <c>DropAsync</c> drops: files on disk, files as bytes, and strings by MIME type.</summary>
public sealed class LocatorDropOptions
{
    public IEnumerable<string>? Files { get; set; }
    public IEnumerable<FilePayload>? FilePayloads { get; set; }
    /// <summary>MIME type to string, e.g. <c>text/plain</c>.</summary>
    public IEnumerable<KeyValuePair<string, string>>? Data { get; set; }
}

internal sealed partial class Locator
{
    static async Task<bool> UniqueAsync(ILocator l)
    {
        try
        {
            return await l.CountAsync().ConfigureAwait(false) == 1;
        }
        catch (TestsurferException)
        {
            return false;
        }
    }

    /// <summary>The most readable locator that finds the same single element: by test id, then by role and name, then by text; this one otherwise.</summary>
    public async Task<ILocator> NormalizeAsync()
    {
        try
        {
            if (await GetAttributeAsync(Page.TestIdAttribute).ConfigureAwait(false) is { } id)
            {
                var l = Page.GetByTestId(id);
                if (await UniqueAsync(l).ConfigureAwait(false))
                {
                    return l;
                }
            }
        }
        catch (TestsurferException)
        {
        }
        var (role, name) = await RoleAndNameAsync().ConfigureAwait(false);
        if (role.Length > 0 && name.Length > 0 && role != "text")
        {
            var l = Page.GetByRole(role, new PageGetByRoleOptions { Name = name, Exact = true });
            if (await UniqueAsync(l).ConfigureAwait(false))
            {
                return l;
            }
        }
        string text;
        try
        {
            text = (await TextContentAsync().ConfigureAwait(false) ?? "").Trim();
        }
        catch (TestsurferException)
        {
            text = "";
        }
        if (text.Length > 0)
        {
            var l = Page.GetByText(text, new PageGetByTextOptions { Exact = true });
            if (await UniqueAsync(l).ConfigureAwait(false))
            {
                return l;
            }
        }
        return this;
    }

    /// <summary>The element's ARIA role and accessible name, as the engine computes them.</summary>
    async Task<(string Role, string Name)> RoleAndNameAsync()
    {
        try
        {
            var role = Serialize.Str(await ReadAsync("locator.normalize", "role", new JsonObject()).ConfigureAwait(false)) ?? "";
            var name = Serialize.Str(await ReadAsync("locator.normalize", "name", new JsonObject()).ConfigureAwait(false)) ?? "";
            return (role, name);
        }
        catch (TestsurferException)
        {
            return ("", "");
        }
    }

    /// <summary>Drop files and strings on the element as a native drag from another application.</summary>
    public async Task DropAsync(LocatorDropOptions options)
    {
        var b = await BoundingBoxAsync().ConfigureAwait(false) ?? throw TestsurferException.Timeout($"locator.drop: {this} is not rendered");
        var (x, y) = (b.X + b.Width / 2.0, b.Y + b.Height / 2.0);
        var dir = Path.Combine(Path.GetTempPath(), $"testsurfer-drop-{Environment.ProcessId}-{DateTime.UtcNow.Ticks}");
        var paths = new List<string>(options.Files ?? Enumerable.Empty<string>());
        try
        {
            foreach (var f in options.FilePayloads ?? Enumerable.Empty<FilePayload>())
            {
                Directory.CreateDirectory(dir);
                var p = Path.Combine(dir, f.Name);
                await File.WriteAllBytesAsync(p, f.Buffer).ConfigureAwait(false);
                paths.Add(p);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw TestsurferException.Usage($"locator.drop: {e.Message}");
        }
        var payload = new JsonObject
        {
            ["files"] = new JsonArray(paths.Select(p => (JsonNode?)p).ToArray()),
            ["data"] = new JsonArray((options.Data ?? Enumerable.Empty<KeyValuePair<string, string>>()).Select(kv => (JsonNode?)new JsonArray(kv.Key, kv.Value)).ToArray()),
        };
        var pageId = await Page.EnsureOpenAsync().ConfigureAwait(false);
        var req = new WireRequest("vs_drop")
            .Arg(pageId)
            .Arg(Fmt.Num(x))
            .Arg(Fmt.Num(y))
            .Arg(Convert.ToBase64String(Encoding.UTF8.GetBytes(Serialize.ToJson(payload))))
            .Flag("session", Page.SessionId);
        WireResponse got;
        try
        {
            got = await Page.Wire.CallAsync(req).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
            catch (IOException)
            {
            }
        }
        if (got.Body.FirstOrDefault() != "accepted")
        {
            throw TestsurferException.Usage("locator.drop: the page did not accept the drop");
        }
    }
}
