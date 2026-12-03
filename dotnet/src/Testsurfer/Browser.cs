using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>
/// Launching: <c>var browser = await BrowserType.LaunchAsync();</c> finds,
/// fetches and starts the vibesurfer daemon as needed, then opens a session.
/// </summary>
public static class BrowserType
{
    /// <summary>Connect to the daemon (fetching and starting it if needed) and open a session.</summary>
    public static async Task<IBrowser> LaunchAsync(BrowserLaunchOptions? options = null) =>
        await Browser.LaunchConcreteAsync(options).ConfigureAwait(false);

    /// <summary>Connect to a daemon at <paramref name="address"/> (its socket path, or pipe on Windows).</summary>
    public static async Task<IBrowser> ConnectAsync(string address, BrowserLaunchOptions? options = null) =>
        await Browser.ConnectConcreteAsync(address, options).ConfigureAwait(false);

    /// <summary>
    /// Launch with a context whose cookies and localStorage live in
    /// <paramref name="userDataDir"/>: loaded on launch, written back on close,
    /// so a later launch with the same directory starts where this one ended.
    /// Session cookies end with it. Closing the context closes the browser.
    /// </summary>
    public static async Task<IBrowserContext> LaunchPersistentContextAsync(string userDataDir, BrowserLaunchOptions? launch = null, BrowserNewContextOptions? options = null) =>
        await Browser.LaunchPersistentContextAsync(userDataDir, launch, options).ConfigureAwait(false);
}

/// <summary>A connection to the vibesurfer daemon with a session of its own, and the options its pages get.</summary>
internal sealed class Browser : IBrowser
{
    readonly object _lock = new();
    readonly List<BrowserContext> _contexts = new();
    BrowserContext? _defaultContext;
    int _closed;

    Browser(Wire wire, string sessionId, BrowserLaunchOptions options, string version)
    {
        Wire = wire;
        SessionId = sessionId;
        Options = options;
        Version = version;
        DefaultTimeouts = new Timeouts
        {
            Action = TimeSpan.FromMilliseconds(options.Timeout ?? 10_000),
            Expect = TimeSpan.FromMilliseconds(options.ExpectTimeout ?? 5_000),
            Navigation = TimeSpan.FromMilliseconds(options.NavigationTimeout ?? 30_000),
        };
    }

    internal Wire Wire { get; }

    internal string SessionId { get; }

    internal BrowserLaunchOptions Options { get; }

    internal Timeouts DefaultTimeouts { get; }

    /// <summary>The vibesurfer daemon's version.</summary>
    public string Version { get; }

    internal static async Task<Browser> LaunchConcreteAsync(BrowserLaunchOptions? options = null)
    {
        var address = await Daemon.AddressAsync().ConfigureAwait(false);
        return await ConnectConcreteAsync(address, options).ConfigureAwait(false);
    }

    internal static async Task<Browser> ConnectConcreteAsync(string address, BrowserLaunchOptions? options = null)
    {
        var wire = new Wire(address);
        var status = await wire.CallAsync(new WireRequest("vs_status")).ConfigureAwait(false);
        var (version, flags) = DaemonLine(status.Body);
        if (!flags.Contains("locate"))
        {
            throw TestsurferException.Connection(
                $"vibesurfer {version} is too old for testsurfer: it needs {Daemon.PinnedVibesurfer} or newer (the `locate` capability)");
        }
        var open = await wire.CallAsync(new WireRequest("vs_session_open")).ConfigureAwait(false);
        var sessionId = open.Body.FirstOrDefault() ?? throw TestsurferException.Connection("vs_session_open returned no session id");
        return new Browser(wire, sessionId, options ?? new BrowserLaunchOptions(), version);
    }

    /// <summary>The version and capability flags from <c>vs_status</c>'s <c>daemon</c> line.</summary>
    internal static (string Version, List<string> Flags) DaemonLine(IEnumerable<string> body)
    {
        var version = "";
        var flags = new List<string>();
        var line = body.FirstOrDefault(l => l.StartsWith("daemon", StringComparison.Ordinal));
        if (line != null)
        {
            foreach (var field in line.Split('\t').Skip(1))
            {
                var eq = field.IndexOf('=');
                if (eq < 0)
                {
                    continue;
                }
                var (k, v) = (field.Substring(0, eq), field.Substring(eq + 1));
                if (k == "version")
                {
                    version = v;
                }
                else if (k == "flags")
                {
                    flags = v.Split(',').Select(f => f.Trim()).ToList();
                }
            }
        }
        return (version, flags);
    }

    /// <summary>A new context: its own session, with its own cookie and storage jar, discarded on close, as a Playwright context is.</summary>
    public async Task<IBrowserContext> NewContextAsync(BrowserNewContextOptions? options = null) =>
        await NewContextConcreteAsync(options).ConfigureAwait(false);

    internal async Task<BrowserContext> NewContextConcreteAsync(BrowserNewContextOptions? options = null)
    {
        var ctx = await BrowserContext.OpenAsync(this, options ?? new BrowserNewContextOptions()).ConfigureAwait(false);
        lock (_lock)
        {
            _contexts.Add(ctx);
        }
        return ctx;
    }

    /// <summary>The context that shares the browser's own session (no interception).</summary>
    public IBrowserContext DefaultContext()
    {
        lock (_lock)
        {
            return _defaultContext ??= BrowserContext.Shared(this);
        }
    }

    /// <summary>A new page in a new context of its own, as Playwright's <c>browser.newPage</c>.</summary>
    public async Task<IPage> NewPageAsync(BrowserNewContextOptions? options = null)
    {
        var ctx = await NewContextConcreteAsync(options).ConfigureAwait(false);
        return await ctx.NewPageAsync().ConfigureAwait(false);
    }

    /// <summary>Whether the browser is open (<see cref="CloseAsync"/> not called yet).</summary>
    public bool IsConnected => Volatile.Read(ref _closed) == 0;

    /// <summary>The contexts this browser opened, the default one first.</summary>
    public IReadOnlyList<IBrowserContext> Contexts
    {
        get
        {
            lock (_lock)
            {
                var all = new List<BrowserContext>();
                if (_defaultContext != null)
                {
                    all.Add(_defaultContext);
                }
                all.AddRange(_contexts);
                return all;
            }
        }
    }

    /// <summary>Close every context and the session.</summary>
    public async Task CloseAsync()
    {
        Interlocked.Exchange(ref _closed, 1);
        List<BrowserContext> contexts;
        BrowserContext? def;
        lock (_lock)
        {
            contexts = _contexts.ToList();
            _contexts.Clear();
            def = _defaultContext;
            _defaultContext = null;
        }
        foreach (var c in contexts)
        {
            try
            {
                await c.CloseAsync().ConfigureAwait(false);
            }
            catch (TestsurferException)
            {
            }
        }
        if (def != null)
        {
            try
            {
                await def.CloseAsync().ConfigureAwait(false);
            }
            catch (TestsurferException)
            {
            }
        }
        try
        {
            await Wire.CallAsync(new WireRequest("vs_session_close").Arg(SessionId)).ConfigureAwait(false);
        }
        catch (TestsurferException)
        {
        }
    }

    public async ValueTask DisposeAsync() => await CloseAsync().ConfigureAwait(false);

    internal void Forget(BrowserContext ctx)
    {
        lock (_lock)
        {
            _contexts.Remove(ctx);
        }
    }

    internal static async Task<BrowserContext> LaunchPersistentContextAsync(string userDataDir, BrowserLaunchOptions? launch = null, BrowserNewContextOptions? options = null)
    {
        try
        {
            Directory.CreateDirectory(userDataDir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw TestsurferException.Usage($"launchPersistentContext {userDataDir}: {e.Message}");
        }
        var file = Path.Combine(userDataDir, "testsurfer-state.json");
        options ??= new BrowserNewContextOptions();
        if (File.Exists(file))
        {
            options = Clone(options);
            options.StorageStatePath = file;
            options.StorageState = null;
        }
        var browser = await LaunchConcreteAsync(launch).ConfigureAwait(false);
        var context = await browser.NewContextConcreteAsync(options).ConfigureAwait(false);
        context.MakePersistent(file);
        return context;
    }

    static BrowserNewContextOptions Clone(BrowserNewContextOptions o) => (BrowserNewContextOptions)typeof(BrowserNewContextOptions)
        .GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
        .Invoke(o, null)!;
}
