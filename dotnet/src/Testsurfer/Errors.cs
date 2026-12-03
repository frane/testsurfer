using System;
using System.Collections.Generic;

namespace Testsurfer;

/// <summary>The kind of a <see cref="TestsurferException"/>, for tests that expect a particular failure.</summary>
public enum ErrorKind
{
    /// <summary>An action or wait ran out of time.</summary>
    Timeout,
    /// <summary>A one-element operation matched more than one element.</summary>
    StrictMode,
    /// <summary>A web-first assertion did not hold before its timeout.</summary>
    Assertion,
    /// <summary>Code in the page threw.</summary>
    Page,
    /// <summary>The page navigated away while the call ran.</summary>
    ContextDestroyed,
    /// <summary>vibesurfer answered with an error envelope (<see cref="TestsurferException.DaemonCode"/> is its code).</summary>
    Daemon,
    /// <summary>The daemon could not be found, started or reached.</summary>
    Connection,
    /// <summary>The call was used wrongly (bad arguments, a closed page).</summary>
    Usage,
}

/// <summary>
/// What every call throws. The message reads like Playwright's for the same
/// failure, so a failing test looks the same in .NET and in Node.
/// </summary>
public class TestsurferException : Exception
{
    public ErrorKind Kind { get; }

    public TestsurferException(ErrorKind kind, string message) : base(message)
    {
        Kind = kind;
    }

    /// <summary>The daemon's error code, for an <see cref="ErrorKind.Daemon"/> error.</summary>
    public string? DaemonCode
    {
        get
        {
            const string prefix = "vibesurfer error: ";
            if (Kind != ErrorKind.Daemon || !Message.StartsWith(prefix, StringComparison.Ordinal))
            {
                return null;
            }
            return Message.Substring(prefix.Length).Split(' ')[0];
        }
    }

    internal static TestsurferException Of(ErrorKind kind, string message) =>
        kind == ErrorKind.Timeout ? new TimeoutException(message) : new TestsurferException(kind, message);

    internal static TestsurferException Timeout(string message) => new TimeoutException(message);

    internal static TestsurferException Usage(string message) => new(ErrorKind.Usage, message);

    internal static TestsurferException Connection(string message) => new(ErrorKind.Connection, message);

    /// <summary>An error envelope from the daemon: <c>! CODE args...</c>.</summary>
    internal static TestsurferException FromDaemon(string code, IReadOnlyList<string> args)
    {
        var message = args.Count == 0 ? $"vibesurfer error: {code}" : $"vibesurfer error: {code} {string.Join(" ", args)}";
        return new TestsurferException(ErrorKind.Daemon, message);
    }

    /// <summary>The same kind of error with another message.</summary>
    internal TestsurferException WithMessage(string message) => Of(Kind, message);
}

/// <summary>An action, wait or navigation ran out of time (<see cref="ErrorKind.Timeout"/>).</summary>
public sealed class TimeoutException : TestsurferException
{
    public TimeoutException(string message) : base(ErrorKind.Timeout, message)
    {
    }
}
