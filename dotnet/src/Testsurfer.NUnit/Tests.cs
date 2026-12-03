using System.Threading.Tasks;
using NUnit.Framework;

namespace Testsurfer.NUnit;

/// <summary>The web-first assertions, as <c>Expect(...)</c> on every test class.</summary>
public abstract class TestsurferTest
{
    /// <summary>Assertions on a locator.</summary>
    public static LocatorAssertions Expect(ILocator locator) => Assertions.Expect(locator);

    /// <summary>Assertions on a page.</summary>
    public static PageAssertions Expect(IPage page) => Assertions.Expect(page);
}

/// <summary>
/// A browser (a vibesurfer session) for the test fixture: launched before its
/// first test, closed after its last. Override <see cref="LaunchOptions"/> to
/// set a base URL, timeouts or the viewport.
/// </summary>
public abstract class BrowserTest : TestsurferTest
{
    public IBrowser Browser { get; private set; } = null!;

    /// <summary>The options the fixture's browser launches with.</summary>
    public virtual BrowserLaunchOptions LaunchOptions() => new();

    [OneTimeSetUp]
    public async Task BrowserSetUpAsync()
    {
        Browser = await BrowserType.LaunchAsync(LaunchOptions()).ConfigureAwait(false);
    }

    [OneTimeTearDown]
    public async Task BrowserTearDownAsync()
    {
        if (Browser != null)
        {
            await Browser.CloseAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>
/// A fresh context for every test, with its own cookies and storage, closed
/// after the test. Override <see cref="ContextOptions"/> to set context options.
/// </summary>
public abstract class ContextTest : BrowserTest
{
    public IBrowserContext Context { get; private set; } = null!;

    /// <summary>The options each test's context opens with.</summary>
    public virtual BrowserNewContextOptions ContextOptions() => new();

    [SetUp]
    public async Task ContextSetUpAsync()
    {
        Context = await Browser.NewContextAsync(ContextOptions()).ConfigureAwait(false);
    }

    [TearDown]
    public async Task ContextTearDownAsync()
    {
        if (Context != null)
        {
            await Context.CloseAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>A fresh page for every test, in the test's own context.</summary>
public abstract class PageTest : ContextTest
{
    public IPage Page { get; private set; } = null!;

    [SetUp]
    public async Task PageSetUpAsync()
    {
        Page = await Context.NewPageAsync().ConfigureAwait(false);
    }
}
