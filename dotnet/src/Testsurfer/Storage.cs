using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>One name and value of a Web Storage area.</summary>
public sealed class NameValue
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("value")] public string Value { get; set; } = "";
}

/// <summary>An origin's localStorage.</summary>
public sealed class OriginState
{
    [JsonPropertyName("origin")] public string Origin { get; set; } = "";
    [JsonPropertyName("localStorage")] public List<NameValue> LocalStorage { get; set; } = new();
}

/// <summary>Cookies and localStorage, as Playwright saves them (<c>storageState</c>).</summary>
public sealed class StorageState
{
    [JsonPropertyName("cookies")] public List<BrowserContextCookiesResult> Cookies { get; set; } = new();
    [JsonPropertyName("origins")] public List<OriginState> Origins { get; set; } = new();

    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = Serialize.Relaxed.Encoder };

    public string ToJson() => JsonSerializer.Serialize(this, Pretty);

    /// <summary>A state from the JSON <c>StorageStateAsync</c> returns.</summary>
    public static StorageState Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<StorageState>(json) ?? new StorageState();
        }
        catch (JsonException e)
        {
            throw TestsurferException.Usage($"storageState: {e.Message}");
        }
    }

    /// <summary>A state saved to a file.</summary>
    public static StorageState Load(string path)
    {
        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw TestsurferException.Usage($"storageState {path}: {e.Message}");
        }
    }

    internal void Save(string path)
    {
        try
        {
            if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir)
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(path, ToJson());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw TestsurferException.Usage($"storageState {path}: {e.Message}");
        }
    }
}

internal sealed partial class BrowserContext
{
    const string ReadOrigin = @"() => {
  const o = location.origin;
  if (!o || o === 'null') return null;
  const items = [];
  for (let i = 0; i < localStorage.length; i++) {
    const k = localStorage.key(i);
    if (k !== null) items.push({ name: k, value: localStorage.getItem(k) ?? '' });
  }
  return { origin: o, localStorage: items };
}";

    /// <summary>
    /// The context's cookies and the localStorage of its pages' origins, as
    /// JSON; with a path, also written there.
    /// </summary>
    public async Task<string> StorageStateAsync(BrowserContextStorageStateOptions? options = null)
    {
        var state = await StorageStateObjectAsync().ConfigureAwait(false);
        if (options?.Path is { } p)
        {
            state.Save(p);
        }
        return state.ToJson();
    }

    internal async Task<StorageState> StorageStateObjectAsync()
    {
        var cookies = await CookiesAsync().ConfigureAwait(false);
        var origins = new List<OriginState>();
        foreach (var p in PagesList())
        {
            if (p.PageIdOrNull == null)
            {
                continue;
            }
            try
            {
                var o = await p.EvaluateAsync<OriginState?>(ReadOrigin).ConfigureAwait(false);
                if (o != null && o.LocalStorage.Count > 0 && origins.All(x => x.Origin != o.Origin))
                {
                    origins.Add(o);
                }
            }
            catch (TestsurferException)
            {
            }
        }
        return new StorageState { Cookies = cookies.ToList(), Origins = origins };
    }

    /// <summary>Put the state's cookies in the jar and its localStorage in each origin.</summary>
    internal async Task ApplyStorageStateAsync(StorageState state)
    {
        if (state.Cookies.Count > 0)
        {
            await JarAsync("set", state.Cookies.Select(WireCookie.From).ToList()).ConfigureAwait(false);
        }
        var origins = state.Origins.Where(o => o.LocalStorage.Count > 0).ToList();
        if (origins.Count == 0)
        {
            return;
        }
        // A page at each origin, its document made up by a route, sets the items.
        var page = NewPageConcrete();
        foreach (var o in origins)
        {
            var url = $"{o.Origin}/__testsurfer_storage_state__";
            await page.RouteAsync(url, r => r.FulfillAsync(new RouteFulfillOptions { Body = "<!doctype html><title>storage</title>", ContentType = "text/html" })).ConfigureAwait(false);
            await page.GotoAsync(url).ConfigureAwait(false);
            var items = new JsonArray(o.LocalStorage.Select(i => (JsonNode?)new JsonObject { ["name"] = i.Name, ["value"] = i.Value }).ToArray());
            await page.EvaluateAsync<JsonNode?>("(items) => { for (const i of items) localStorage.setItem(i.name, i.value); }", items).ConfigureAwait(false);
            await page.UnrouteAllAsync().ConfigureAwait(false);
        }
        await page.CloseAsync().ConfigureAwait(false);
    }
}

/// <summary>A page's localStorage or sessionStorage, for its current origin.</summary>
internal sealed class WebStorage : IWebStorage
{
    readonly Page _page;
    readonly string _area;

    internal WebStorage(Page page, string area)
    {
        _page = page;
        _area = area;
    }

    Task<T> CallAsync<T>(string body, object? arg) => _page.EvaluateAsync<T>($"(a) => {{ const s = window.{_area}; {body} }}", arg);

    public Task<string?> GetItemAsync(string name) => CallAsync<string?>("return s.getItem(a);", name);

    public async Task SetItemAsync(string name, string value) => await CallAsync<JsonNode?>("s.setItem(a[0], a[1]); return null;", new[] { name, value }).ConfigureAwait(false);

    public async Task RemoveItemAsync(string name) => await CallAsync<JsonNode?>("s.removeItem(a); return null;", name).ConfigureAwait(false);

    public async Task ClearAsync() => await CallAsync<JsonNode?>("s.clear(); return null;", null).ConfigureAwait(false);

    /// <summary>Every item, in key order.</summary>
    public async Task<IReadOnlyList<NameValue>> ItemsAsync() =>
        await CallAsync<List<NameValue>>(
            "const out = []; for (let i = 0; i < s.length; i++) { const k = s.key(i); out.push({ name: k, value: s.getItem(k) ?? '' }); } return out;", null)
            .ConfigureAwait(false);
}
