using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Testsurfer;

/// <summary>ARIA roles for <c>GetByRole</c>, as in Playwright for .NET.</summary>
public enum AriaRole
{
    Alert, Alertdialog, Application, Article, Banner, Blockquote, Button, Caption, Cell, Checkbox, Code, Columnheader,
    Combobox, Complementary, Contentinfo, Definition, Deletion, Dialog, Directory, Document, Emphasis, Feed, Figure,
    Form, Generic, Grid, Gridcell, Group, Heading, Img, Insertion, Link, List, Listbox, Listitem, Log, Main, Marquee,
    Math, Meter, Menu, Menubar, Menuitem, Menuitemcheckbox, Menuitemradio, Navigation, None, Note, Option, Paragraph,
    Presentation, Progressbar, Radio, Radiogroup, Region, Row, Rowgroup, Rowheader, Scrollbar, Search, Searchbox,
    Separator, Slider, Spinbutton, Status, Strong, Subscript, Superscript, Switch, Tab, Table, Tablist, Tabpanel, Term,
    Textbox, Time, Timer, Toolbar, Tooltip, Tree, Treegrid, Treeitem,
}

/// <summary>A mouse button.</summary>
public enum MouseButton
{
    Left,
    Right,
    Middle,
}

/// <summary>A modifier key held during a click.</summary>
public enum KeyboardModifier
{
    Alt,
    Control,
    ControlOrMeta,
    Meta,
    Shift,
}

/// <summary>What <c>WaitForAsync</c> waits for.</summary>
public enum WaitForSelectorState
{
    Attached,
    Detached,
    Visible,
    Hidden,
}

/// <summary>Cursor and keyboard cadence for trusted input.</summary>
public enum InputMode
{
    /// <summary>Instant: right for tests.</summary>
    Robotic,
    /// <summary>A single move, no path.</summary>
    Careful,
    /// <summary>A humanized path and timing, for flows that score input behavior.</summary>
    Human,
}

public enum ColorScheme { Light, Dark, NoPreference }

public enum ReducedMotion { Reduce, NoPreference }

public enum ForcedColors { Active, None }

public enum Contrast { More, NoPreference }

public enum Media { Screen, Print }

public enum SameSiteAttribute { Strict, Lax, None }

public enum HarContentPolicy { Embed, Attach, Omit }

/// <summary>What <c>RouteFromHARAsync</c> does with a request the HAR has no entry for.</summary>
public enum HarNotFound { Abort, Fallback }

internal static class EnumWire
{
    public static string Role(AriaRole r) => r.ToString().ToLowerInvariant();

    public static string Mode(InputMode m) => m switch
    {
        InputMode.Careful => "careful",
        InputMode.Human => "human",
        _ => "robotic",
    };

    public static string Kebab(Enum e) => e switch
    {
        ColorScheme.NoPreference or ReducedMotion.NoPreference or Contrast.NoPreference => "no-preference",
        _ => e.ToString().ToLowerInvariant(),
    };
}

/// <summary>A page size in CSS pixels.</summary>
public sealed class ViewportSize
{
    public int Width { get; set; }
    public int Height { get; set; }
}

/// <summary>A point, relative to an element's top left corner.</summary>
public sealed class Position
{
    public float X { get; set; }
    public float Y { get; set; }
}

/// <summary>A rectangle in CSS pixels, relative to the main frame's viewport.</summary>
public sealed class BoundingBox
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Width { get; set; }
    public float Height { get; set; }
}

/// <summary>A position <c>navigator.geolocation</c> reports.</summary>
public sealed class Geolocation
{
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double? Accuracy { get; set; }
}

/// <summary>Credentials for HTTP authentication, sent to <see cref="Origin"/> (every origin when null).</summary>
public sealed class HttpCredentials
{
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string? Origin { get; set; }
}

/// <summary>A file for <c>SetInputFilesAsync</c>: bytes with a name.</summary>
public sealed class FilePayload
{
    public string Name { get; set; } = "";
    public string MimeType { get; set; } = "";
    public byte[] Buffer { get; set; } = Array.Empty<byte>();
}

/// <summary>One option for <c>SelectOptionAsync</c>.</summary>
public sealed class SelectOptionValue
{
    public string? Value { get; set; }
    public string? Label { get; set; }
    public int? Index { get; set; }
}

/// <summary>How to launch: the options every page of the browser starts with.</summary>
public sealed class BrowserLaunchOptions
{
    /// <summary>Actions (click, fill, ...) wait this long for their element, in milliseconds. Default 10000.</summary>
    public float? Timeout { get; set; }
    /// <summary>Web-first assertions poll this long, in milliseconds. Default 5000.</summary>
    public float? ExpectTimeout { get; set; }
    /// <summary>Navigations wait this long, in milliseconds. Default 30000.</summary>
    public float? NavigationTimeout { get; set; }
    /// <summary>Robotic (instant) suits tests; human makes a humanized path for flows behind bot detection.</summary>
    public InputMode InputMode { get; set; } = InputMode.Robotic;
    /// <summary>Relative <c>GotoAsync</c> URLs resolve against this, e.g. <c>http://localhost:3000</c>.</summary>
    public string? BaseURL { get; set; }
    /// <summary>The attribute <c>GetByTestId</c> matches. Default <c>data-testid</c>.</summary>
    public string? TestIdAttribute { get; set; }
    /// <summary>Page size in CSS pixels. Default 1280x720.</summary>
    public ViewportSize? ViewportSize { get; set; }
    /// <summary>Keep the engine's own page size.</summary>
    public bool NoViewport { get; set; }
    /// <summary>Device pixel ratio for screenshots. Default 1.</summary>
    public float? DeviceScaleFactor { get; set; }
}

/// <summary>How to open a context: Playwright's <c>browser.newContext</c> options.</summary>
public sealed class BrowserNewContextOptions
{
    /// <summary>Its own in-memory cookie and storage jar, discarded on close (default). False shares the engine's persistent jar.</summary>
    public bool Isolated { get; set; } = true;
    /// <summary>Every request goes through vibesurfer's proxy, which routes, network and page events need (default; isolated contexts only).</summary>
    public bool Intercept { get; set; } = true;
    public bool IgnoreHTTPSErrors { get; set; }
    public string? UserAgent { get; set; }
    /// <summary><c>navigator.language</c>, Intl defaults and Accept-Language, e.g. <c>de-DE</c>.</summary>
    public string? Locale { get; set; }
    /// <summary>Local time, an IANA zone such as <c>Asia/Tokyo</c>.</summary>
    public string? TimezoneId { get; set; }
    public bool HasTouch { get; set; }
    /// <summary>Lay pages out as a phone does (implies <see cref="HasTouch"/>).</summary>
    public bool IsMobile { get; set; }
    /// <summary>False runs no page script.</summary>
    public bool JavaScriptEnabled { get; set; } = true;
    public bool BypassCSP { get; set; }
    public Geolocation? Geolocation { get; set; }
    public IEnumerable<string>? Permissions { get; set; }
    public bool Offline { get; set; }
    public IEnumerable<KeyValuePair<string, string>>? ExtraHTTPHeaders { get; set; }
    public HttpCredentials? HttpCredentials { get; set; }
    public ColorScheme? ColorScheme { get; set; }
    public ReducedMotion? ReducedMotion { get; set; }
    public ForcedColors? ForcedColors { get; set; }
    public Contrast? Contrast { get; set; }
    public Media? Media { get; set; }
    /// <summary>Cookies and localStorage to start with, as the JSON <c>StorageStateAsync</c> returns.</summary>
    public string? StorageState { get; set; }
    /// <summary>A file holding the JSON <c>StorageStateAsync</c> wrote.</summary>
    public string? StorageStatePath { get; set; }
    /// <summary>Record every page to a WebM in this directory.</summary>
    public string? RecordVideoDir { get; set; }
    /// <summary>Video frame size (the width is used; default the page's).</summary>
    public ViewportSize? RecordVideoSize { get; set; }
    /// <summary>Write the context's exchanges to this HAR (or .zip) when it closes.</summary>
    public string? RecordHarPath { get; set; }
    /// <summary>Only URLs matching this glob go in the HAR.</summary>
    public string? RecordHarUrlFilter { get; set; }
    public HarContentPolicy? RecordHarContent { get; set; }
}

/// <summary>Options of <c>GetByRole</c>.</summary>
public class PageGetByRoleOptions
{
    /// <summary>Accessible name: a string matches as a case-insensitive substring (whole and case-sensitive with <see cref="Exact"/>); a regex as given.</summary>
    public TextMatch? Name { get; set; }
    /// <summary>The name as a regex (same as setting <see cref="Name"/> to one).</summary>
    public Regex? NameRegex { set => Name = value is null ? null : (TextMatch)value; }
    public bool? Exact { get; set; }
    public Tristate? Checked { get; set; }
    public bool? Disabled { get; set; }
    public bool? Expanded { get; set; }
    public bool? IncludeHidden { get; set; }
    /// <summary>Heading level, from h1-h6 or aria-level.</summary>
    public int? Level { get; set; }
    public Tristate? Pressed { get; set; }
    public bool? Selected { get; set; }

    internal RoleOptions ToRole() => new()
    {
        Name = Name,
        Exact = Exact,
        Checked = Checked,
        Disabled = Disabled,
        Expanded = Expanded,
        IncludeHidden = IncludeHidden,
        Level = Level,
        Pressed = Pressed,
        Selected = Selected,
    };
}

public sealed class LocatorGetByRoleOptions : PageGetByRoleOptions
{
}

public sealed class FrameLocatorGetByRoleOptions : PageGetByRoleOptions
{
}

/// <summary>Options of the <c>GetByText</c> family.</summary>
public class PageGetByTextOptions
{
    /// <summary>Whole string, case-sensitive.</summary>
    public bool? Exact { get; set; }
}

public sealed class PageGetByLabelOptions
{
    public bool? Exact { get; set; }
}

public sealed class PageGetByPlaceholderOptions
{
    public bool? Exact { get; set; }
}

public sealed class PageGetByAltTextOptions
{
    public bool? Exact { get; set; }
}

public sealed class PageGetByTitleOptions
{
    public bool? Exact { get; set; }
}

/// <summary>Filters on a locator's matches (Playwright's <c>filter()</c>).</summary>
public class LocatorFilterOptions
{
    /// <summary>Keep matches whose text contains this (case-insensitive) or matches the regex.</summary>
    public TextMatch? HasText { get; set; }
    public Regex? HasTextRegex { set => HasText = value is null ? null : (TextMatch)value; }
    /// <summary>Drop matches whose text contains this.</summary>
    public TextMatch? HasNotText { get; set; }
    public Regex? HasNotTextRegex { set => HasNotText = value is null ? null : (TextMatch)value; }
    /// <summary>Keep matches that contain an element this locator matches.</summary>
    public ILocator? Has { get; set; }
    /// <summary>Drop matches that contain an element this locator matches.</summary>
    public ILocator? HasNot { get; set; }
    /// <summary>Keep only visible (true) or only hidden (false) matches.</summary>
    public bool? Visible { get; set; }

    internal FilterSpec ToSpec() => new()
    {
        HasText = HasText,
        HasNotText = HasNotText,
        Has = Has == null ? null : Locator.Of(Has).Chain,
        HasNot = HasNot == null ? null : Locator.Of(HasNot).Chain,
        Visible = Visible,
    };
}

/// <summary>Filters applied by <c>Locator(selector, options)</c>.</summary>
public sealed class PageLocatorOptions : LocatorFilterOptions
{
}

/// <summary>Options of <c>ClickAsync</c> and <c>DblClickAsync</c>.</summary>
public sealed class LocatorClickOptions
{
    public MouseButton? Button { get; set; }
    /// <summary>2 for a double click.</summary>
    public int? ClickCount { get; set; }
    public IEnumerable<KeyboardModifier>? Modifiers { get; set; }
    /// <summary>Where to click, relative to the element's top left corner.</summary>
    public Position? Position { get; set; }
    /// <summary>Skip the actionability checks.</summary>
    public bool? Force { get; set; }
    /// <summary>Wait for the element and stop before clicking.</summary>
    public bool? Trial { get; set; }
    /// <summary>Milliseconds; default the action timeout.</summary>
    public float? Timeout { get; set; }
}

/// <summary>Options of actions that only take a timeout.</summary>
public sealed class LocatorActionOptions
{
    /// <summary>Milliseconds; default the action timeout.</summary>
    public float? Timeout { get; set; }
}

public sealed class LocatorWaitForOptions
{
    /// <summary>Default <see cref="WaitForSelectorState.Visible"/>.</summary>
    public WaitForSelectorState? State { get; set; }
    public float? Timeout { get; set; }
}

public sealed class PageScreenshotOptions
{
    /// <summary>The whole scrollable page.</summary>
    public bool? FullPage { get; set; }
    /// <summary>Crop to this rectangle (CSS px).</summary>
    public BoundingBox? Clip { get; set; }
    /// <summary>Also write the PNG here.</summary>
    public string? Path { get; set; }
}

public sealed class LocatorScreenshotOptions
{
    /// <summary>Also write the PNG here.</summary>
    public string? Path { get; set; }
}

/// <summary>Media features, as <c>EmulateMediaAsync</c> takes them. Null leaves one as it is.</summary>
public sealed class PageEmulateMediaOptions
{
    public Media? Media { get; set; }
    public ColorScheme? ColorScheme { get; set; }
    public ReducedMotion? ReducedMotion { get; set; }
    public ForcedColors? ForcedColors { get; set; }
    public Contrast? Contrast { get; set; }
}

public sealed class MouseClickOptions
{
    public MouseButton? Button { get; set; }
    public int? ClickCount { get; set; }
}

/// <summary>Options of the event waits (<c>WaitForPopupAsync</c> and the rest).</summary>
public sealed class WaitForEventOptions<T>
{
    /// <summary>Wait for an event this accepts.</summary>
    public Func<T, bool>? Predicate { get; set; }
    /// <summary>Milliseconds; default the action timeout. Zero waits without a limit.</summary>
    public float? Timeout { get; set; }
}

public sealed class PageRouteOptions
{
    /// <summary>Handle only the first this many matching requests.</summary>
    public int? Times { get; set; }
}

public sealed class RouteFromHAROptions
{
    /// <summary>Only requests whose URL matches this glob are answered from the HAR.</summary>
    public string? Url { get; set; }
    public HarNotFound? NotFound { get; set; }
}

public sealed class ClockInstallOptions
{
    /// <summary>Where the fake clock starts (now by default).</summary>
    public ClockTime? Time { get; set; }
}

public sealed class TracingStartOptions
{
    /// <summary>A screenshot after each action.</summary>
    public bool? Screenshots { get; set; }
    /// <summary>The DOM before and after each action, for the viewer to replay.</summary>
    public bool? Snapshots { get; set; }
    public string? Title { get; set; }
}

public sealed class TracingStopOptions
{
    /// <summary>Where to write the trace zip.</summary>
    public string? Path { get; set; }
}

public sealed class TracingGroupOptions
{
}

public sealed class BrowserContextClearCookiesOptions
{
    public string? Name { get; set; }
    public string? Domain { get; set; }
    public string? Path { get; set; }
}

public sealed class BrowserContextStorageStateOptions
{
    /// <summary>Also write the state here.</summary>
    public string? Path { get; set; }
}

public sealed class PageWaitForFunctionOptions
{
    public float? Timeout { get; set; }
}

public sealed class PageWaitForURLOptions
{
    public float? Timeout { get; set; }
}
