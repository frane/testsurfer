using System;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using Testsurfer.NUnit;

[assembly: Parallelizable(ParallelScope.Fixtures)]
[assembly: LevelOfParallelism(4)]

namespace Testsurfer.Lab.Support;

/// <summary>
/// One lab case: a browser with the fixture server as base URL, and a fresh
/// context and page per test, as Playwright's test runner gives each.
/// </summary>
public abstract class LabTest : PageTest
{
    public override BrowserLaunchOptions LaunchOptions() => new() { BaseURL = FixtureServer.Origin };

    /// <summary>A context with options of its own, and a page in it, as Playwright's <c>test.use</c>.</summary>
    protected async Task<(IBrowserContext Context, IPage Page)> WithAsync(BrowserNewContextOptions options)
    {
        var ctx = await Browser.NewContextAsync(options);
        var page = await ctx.NewPageAsync();
        return (ctx, page);
    }

    /// <summary>A file in a fresh temporary directory.</summary>
    protected static string TempFile(string name, byte[] contents)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"lab-{Environment.ProcessId}-{name.Replace('.', '-')}");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, contents);
        return path;
    }

    /// <summary>The error <paramref name="call"/> fails with; the test fails when it does not.</summary>
    protected static async Task<TestsurferException> ThrowsAsync(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (TestsurferException e)
        {
            return e;
        }
        Assert.Fail("expected the call to fail");
        throw new InvalidOperationException("unreachable");
    }

    /// <summary>A fresh temporary directory.</summary>
    protected static string TempDir(string name)
    {
        var d = Path.Combine(Path.GetTempPath(), $"{name}-{Environment.ProcessId}-{DateTime.UtcNow.Ticks}");
        Directory.CreateDirectory(d);
        return d;
    }
}
