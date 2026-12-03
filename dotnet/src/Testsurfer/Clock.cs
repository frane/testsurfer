using System;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>
/// A point in time for the clock: Unix milliseconds, a <see cref="DateTime"/>
/// or <see cref="DateTimeOffset"/>, or an ISO 8601 string. Converts implicitly from each.
/// </summary>
public readonly struct ClockTime
{
    readonly long? _ms;
    readonly string? _iso;

    ClockTime(long? ms, string? iso)
    {
        _ms = ms;
        _iso = iso;
    }

    public static implicit operator ClockTime(long ms) => new(ms, null);

    public static implicit operator ClockTime(DateTime t) => new(new DateTimeOffset(t.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : t).ToUnixTimeMilliseconds(), null);

    public static implicit operator ClockTime(DateTimeOffset t) => new(t.ToUnixTimeMilliseconds(), null);

    public static implicit operator ClockTime(string iso) => new(null, iso);

    internal long Millis()
    {
        if (_ms is { } ms)
        {
            return ms;
        }
        return IsoMillis(_iso ?? "") ?? throw TestsurferException.Usage($"clock: not a time: \"{_iso}\"");
    }

    /// <summary><c>2024-02-02T08:00:00Z</c> (or with an offset or fraction) as Unix milliseconds.</summary>
    internal static long? IsoMillis(string s)
    {
        var t = s.IndexOf('T');
        var date = t < 0 ? s : s.Substring(0, t);
        var rest = t < 0 ? "00:00:00Z" : s.Substring(t + 1);
        var ymd = date.Split('-');
        if (ymd.Length < 3 || !long.TryParse(ymd[0], out var year) || !long.TryParse(ymd[1], out var month) || !long.TryParse(ymd[2], out var day))
        {
            return null;
        }
        string time;
        long offsetMin = 0;
        if (rest.EndsWith('Z'))
        {
            time = rest.Substring(0, rest.Length - 1);
        }
        else if (rest.LastIndexOfAny(new[] { '+', '-' }) is var i and >= 0)
        {
            time = rest.Substring(0, i);
            var offset = rest.Substring(i);
            var sign = offset.StartsWith('-') ? -1 : 1;
            var hm = offset.Substring(1).Split(':');
            if (!long.TryParse(hm[0], out var oh))
            {
                return null;
            }
            var om = hm.Length > 1 && long.TryParse(hm[1], out var x) ? x : 0;
            offsetMin = sign * (oh * 60 + om);
        }
        else
        {
            time = rest;
        }
        var hms = time.Split(':');
        if (!long.TryParse(hms[0], out var hour))
        {
            return null;
        }
        if (!long.TryParse(hms.Length > 1 ? hms[1] : "0", out var minute))
        {
            return null;
        }
        if (!double.TryParse(hms.Length > 2 ? hms[2] : "0", NumberStyles.Float, CultureInfo.InvariantCulture, out var sec))
        {
            return null;
        }
        // Days from the civil date (Howard Hinnant's algorithm).
        var (yy, mm) = month <= 2 ? (year - 1, month + 9) : (year, month - 3);
        var era = (long)Math.Floor(yy / 400.0);
        var yoe = yy - era * 400;
        var doy = (153 * mm + 2) / 5 + day - 1;
        var doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
        var days = era * 146_097 + doe - 719_468;
        var ms = (long)Math.Round(sec * 1000.0, MidpointRounding.AwayFromZero);
        return ((days * 24 + hour) * 60 + minute - offsetMin) * 60_000 + ms;
    }

    /// <summary>A span such as <c>"01:00"</c> or <c>"02:34:10"</c> in milliseconds.</summary>
    internal static long SpanMs(string s)
    {
        long ms = 0;
        foreach (var p in s.Split(':'))
        {
            if (!long.TryParse(p.Trim(), out var n))
            {
                throw TestsurferException.Usage($"clock: not a duration: \"{s}\"");
            }
            ms = ms * 60 + n;
        }
        return ms * 1000;
    }
}

/// <summary>Playwright's Clock: fake time in a page, or every page of a context, done by the daemon (<c>vs_clock</c>).</summary>
internal sealed class Clock : IClock
{
    readonly Page? _page;
    readonly BrowserContext? _context;

    internal Clock(Page? page, BrowserContext? context)
    {
        _page = page;
        _context = context;
    }

    async Task RunAsync(JsonObject op)
    {
        var arg = Emulation.B64(op);
        if (_page != null)
        {
            var id = await _page.EnsureOpenAsync().ConfigureAwait(false);
            await _page.Wire.CallAsync(new WireRequest("vs_clock").Arg(arg).Flag("session", _page.SessionId).Flag("page", id)).ConfigureAwait(false);
            return;
        }
        await _context!.Browser.Wire.CallAsync(new WireRequest("vs_clock").Arg(arg).Flag("session", _context.SessionId)).ConfigureAwait(false);
    }

    /// <summary>Fake Date, timers, animation frames and performance.now, from the given time (now by default).</summary>
    public Task InstallAsync(ClockInstallOptions? options = null)
    {
        var op = new JsonObject { ["kind"] = "install" };
        if (options?.Time is { } t)
        {
            op["time"] = t.Millis();
        }
        return RunAsync(op);
    }

    /// <summary>Jump ahead by <paramref name="ticks"/> milliseconds, firing each due timer at most once.</summary>
    public Task FastForwardAsync(long ticks) => RunAsync(new JsonObject { ["kind"] = "fastForward", ["ms"] = ticks });

    /// <summary>Jump ahead by a span such as <c>"01:00:00"</c>.</summary>
    public Task FastForwardAsync(string ticks) => RunAsync(new JsonObject { ["kind"] = "fastForward", ["ms"] = ClockTime.SpanMs(ticks) });

    /// <summary>Advance by <paramref name="ticks"/> milliseconds, firing every timer that comes due on the way.</summary>
    public Task RunForAsync(long ticks) => RunAsync(new JsonObject { ["kind"] = "runFor", ["ms"] = ticks });

    public Task RunForAsync(string ticks) => RunAsync(new JsonObject { ["kind"] = "runFor", ["ms"] = ClockTime.SpanMs(ticks) });

    /// <summary>Advance to <paramref name="time"/>, firing timers on the way, and stop the clock there.</summary>
    public Task PauseAtAsync(ClockTime time) => RunAsync(new JsonObject { ["kind"] = "pauseAt", ["time"] = time.Millis() });

    /// <summary>Let a paused clock run again.</summary>
    public Task ResumeAsync() => RunAsync(new JsonObject { ["kind"] = "resume" });

    /// <summary><c>Date.now()</c> and <c>new Date()</c> always answer <paramref name="time"/>; timers run as usual.</summary>
    public Task SetFixedTimeAsync(ClockTime time) => RunAsync(new JsonObject { ["kind"] = "fixed", ["time"] = time.Millis() });

    /// <summary>Change the wall-clock time without firing timers.</summary>
    public Task SetSystemTimeAsync(ClockTime time) => RunAsync(new JsonObject { ["kind"] = "system", ["time"] = time.Millis() });
}
