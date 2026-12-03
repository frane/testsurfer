using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>
/// One request line to the vibesurfer daemon: <c>primitive [arg]... [--flag[=value]]...</c>.
/// Flags go out sorted by name, as vibesurfer's own client sends them.
/// </summary>
internal sealed class WireRequest
{
    public string Primitive { get; }
    public List<string> Args { get; } = new();
    public SortedDictionary<string, string?> Flags { get; } = new(StringComparer.Ordinal);

    public WireRequest(string primitive)
    {
        Primitive = primitive;
    }

    public WireRequest Arg(string value)
    {
        Args.Add(value);
        return this;
    }

    public WireRequest Flag(string name)
    {
        Flags[name] = null;
        return this;
    }

    public WireRequest Flag(string name, string value)
    {
        Flags[name] = value;
        return this;
    }

    /// <summary>The request as one wire line, newline included.</summary>
    public string Encode()
    {
        var sb = new StringBuilder(Primitive);
        foreach (var a in Args)
        {
            sb.Append(' ').Append(QuoteArg(EscapeWire(a)));
        }
        foreach (var (k, v) in Flags)
        {
            sb.Append(" --").Append(k);
            if (v != null)
            {
                sb.Append('=').Append(QuoteArg(EscapeWire(v)));
            }
        }
        sb.Append('\n');
        return sb.ToString();
    }

    public override string ToString() => Encode().TrimEnd('\n');

    internal static string EscapeWire(string s)
    {
        if (s.IndexOfAny(new[] { '\\', '"', '\n', '\r', '\t' }) < 0)
        {
            return s;
        }
        var sb = new StringBuilder(s.Length + 8);
        foreach (var c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    internal static string QuoteArg(string escaped) =>
        escaped.Length == 0 || escaped.IndexOfAny(new[] { ' ', '\t' }) >= 0 ? $"\"{escaped}\"" : escaped;
}

/// <summary>One answer from the daemon.</summary>
internal sealed class WireResponse
{
    /// <summary>The state token of the <c>@</c> envelope.</summary>
    public string Token { get; set; } = "";
    public List<string> Warnings { get; } = new();
    public List<string> Body { get; } = new();

    /// <summary>The JSON of a <c>result=</c> line (<c>vs_engine</c>, <c>vs_locate</c>).</summary>
    public string? ResultLine()
    {
        foreach (var l in Body)
        {
            if (l.StartsWith("result=", StringComparison.Ordinal))
            {
                return l.Substring("result=".Length);
            }
        }
        return null;
    }

    /// <summary>The lines after the <c>result=</c> line.</summary>
    public List<string> AfterResult()
    {
        var i = Body.FindIndex(l => l.StartsWith("result=", StringComparison.Ordinal));
        return i < 0 ? new List<string>() : Body.GetRange(i + 1, Body.Count - i - 1);
    }

    /// <summary>The rest of the first body line starting with <paramref name="prefix"/>.</summary>
    public string? Field(string prefix)
    {
        foreach (var l in Body)
        {
            if (l.StartsWith(prefix, StringComparison.Ordinal))
            {
                return l.Substring(prefix.Length);
            }
        }
        return null;
    }
}

/// <summary>An envelope line: <c>@token</c> or <c>! CODE args</c>.</summary>
internal static class Envelope
{
    /// <summary>
    /// Parse <paramref name="line"/>: the token of a success, or the code and
    /// arguments of an error. Anything else is a protocol error.
    /// </summary>
    public static bool TryParse(string line, out string token, out string? code, out List<string> args, out string? problem)
    {
        token = "";
        code = null;
        args = new List<string>();
        problem = null;
        if (line.StartsWith('@'))
        {
            var t = line.Substring(1);
            if (t.Length != 16 || !IsLowerHex(t))
            {
                problem = $"invalid state token: {t}";
                return false;
            }
            token = t;
            return true;
        }
        if (line.StartsWith('!'))
        {
            var tokens = Tokenize(line.Substring(1));
            if (tokens.Count == 0)
            {
                problem = "error missing code";
                return false;
            }
            code = tokens[0];
            for (var i = 1; i < tokens.Count; i++)
            {
                args.Add(StripQuotes(tokens[i]));
            }
            return true;
        }
        problem = "envelope must start with `@` or `!`";
        return false;
    }

    static bool IsLowerHex(string s)
    {
        foreach (var c in s)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Whitespace-separated tokens; a double-quoted span stays one token.</summary>
    internal static List<string> Tokenize(string s)
    {
        var outList = new List<string>();
        var i = 0;
        while (true)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t'))
            {
                i++;
            }
            if (i >= s.Length)
            {
                return outList;
            }
            var start = i;
            var inQuotes = false;
            while (i < s.Length)
            {
                var c = s[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        inQuotes = false;
                    }
                }
                else if (c == '"')
                {
                    inQuotes = true;
                }
                else if (c == ' ' || c == '\t')
                {
                    break;
                }
                i++;
            }
            outList.Add(s.Substring(start, i - start));
        }
    }

    internal static string StripQuotes(string s) =>
        s.Length >= 2 && s[0] == '"' && s[^1] == '"' ? s.Substring(1, s.Length - 2) : s;
}

/// <summary>
/// A pool of connections to one daemon. A connection carries one request
/// at a time, so a call the daemon blocks on (a locator wait) never holds
/// up the others, and calls a test awaits one after another run in order.
/// </summary>
internal sealed class Wire
{
    /// <summary>
    /// How long a request may go unanswered: above the daemon's own 60 s cap
    /// on any wait, so a timeout here means the daemon is stuck.
    /// </summary>
    static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(70);

    readonly string _address;
    readonly Stack<Conn> _idle = new();

    public Wire(string address)
    {
        _address = address;
    }

    public string Address => _address;

    /// <summary>Send <paramref name="req"/> and wait for its answer. An error envelope throws a Daemon error.</summary>
    public async Task<WireResponse> CallAsync(WireRequest req)
    {
        var line = req.Encode();
        Conn? conn = null;
        lock (_idle)
        {
            if (_idle.Count > 0)
            {
                conn = _idle.Pop();
            }
        }
        conn ??= await Conn.OpenAsync(_address).ConfigureAwait(false);
        using var cts = new CancellationTokenSource(RequestTimeout);
        try
        {
            var resp = await conn.RoundTripAsync(line, cts.Token).ConfigureAwait(false);
            Release(conn);
            return resp;
        }
        catch (TestsurferException e) when (e.Kind == ErrorKind.Daemon)
        {
            // An error envelope leaves the connection usable.
            Release(conn);
            throw;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            conn.Dispose();
            throw TestsurferException.Connection($"vibesurfer daemon did not answer {req.Primitive} within {(int)RequestTimeout.TotalSeconds}s");
        }
        catch (TestsurferException)
        {
            conn.Dispose();
            throw;
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
        {
            // Half a response may be left on it: drop it.
            conn.Dispose();
            throw TestsurferException.Connection($"vibesurfer daemon: {e.Message}");
        }
    }

    void Release(Conn conn)
    {
        lock (_idle)
        {
            _idle.Push(conn);
        }
    }

    /// <summary>Whether a connection can be opened at all.</summary>
    public static async Task<bool> ReachableAsync(string address)
    {
        try
        {
            using var c = await Conn.OpenAsync(address).ConfigureAwait(false);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>The daemon's socket path on Unix: <c>$HOME/.vibesurfer/daemon.sock</c>. On Windows only <c>vs socket</c> knows the pipe.</summary>
    public static string? DefaultAddress()
    {
        if (OperatingSystem.IsWindows())
        {
            return null;
        }
        var home = Environment.GetEnvironmentVariable("HOME");
        return string.IsNullOrEmpty(home) ? null : Path.Combine(home, ".vibesurfer", "daemon.sock");
    }

    /// <summary>One connection: a Unix socket, or a named pipe on Windows.</summary>
    sealed class Conn : IDisposable
    {
        readonly Stream _stream;
        readonly byte[] _buf = new byte[64 * 1024];
        int _start;
        int _end;

        Conn(Stream stream)
        {
            _stream = stream;
        }

        public static async Task<Conn> OpenAsync(string address)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    const string prefix = @"\\.\pipe\";
                    var name = address.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? address.Substring(prefix.Length) : address;
                    var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
                    await pipe.ConnectAsync(5000).ConfigureAwait(false);
                    return new Conn(pipe);
                }
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(address)).ConfigureAwait(false);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
                return new Conn(new NetworkStream(socket, ownsSocket: true));
            }
            catch (Exception e) when (e is IOException or SocketException or System.TimeoutException or UnauthorizedAccessException)
            {
                throw TestsurferException.Connection($"vibesurfer daemon: {e.Message}");
            }
        }

        public async Task<WireResponse> RoundTripAsync(string line, CancellationToken ct)
        {
            var bytes = Encoding.UTF8.GetBytes(line);
            await _stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
            var resp = new WireResponse();
            var haveEnvelope = false;
            string? code = null;
            List<string>? args = null;
            while (true)
            {
                var l = await ReadLineAsync(ct).ConfigureAwait(false)
                    ?? throw TestsurferException.Connection("vibesurfer daemon closed the connection");
                if (!haveEnvelope)
                {
                    if (l.Length == 0)
                    {
                        continue;
                    }
                    if (l.StartsWith('?'))
                    {
                        resp.Warnings.Add(l.Substring(1).Trim());
                        continue;
                    }
                    if (!Envelope.TryParse(l, out var token, out code, out args, out var problem))
                    {
                        throw TestsurferException.Connection($"vibesurfer sent \"{l}\": {problem}");
                    }
                    resp.Token = token;
                    haveEnvelope = true;
                    continue;
                }
                if (l.Length == 0)
                {
                    break;
                }
                resp.Body.Add(l);
            }
            if (code != null)
            {
                throw TestsurferException.FromDaemon(code, args ?? new List<string>());
            }
            return resp;
        }

        /// <summary>The next line, without its <c>\n</c> (and a <c>\r</c> before it); null at the end of the stream.</summary>
        async Task<string?> ReadLineAsync(CancellationToken ct)
        {
            using var line = new MemoryStream();
            while (true)
            {
                if (_start == _end)
                {
                    _start = 0;
                    _end = await _stream.ReadAsync(_buf.AsMemory(0, _buf.Length), ct).ConfigureAwait(false);
                    if (_end == 0)
                    {
                        return null;
                    }
                }
                var nl = Array.IndexOf(_buf, (byte)'\n', _start, _end - _start);
                if (nl < 0)
                {
                    line.Write(_buf, _start, _end - _start);
                    _start = _end;
                    continue;
                }
                line.Write(_buf, _start, nl - _start);
                _start = nl + 1;
                var s = Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length);
                return s.TrimEnd('\r', '\n');
            }
        }

        public void Dispose() => _stream.Dispose();
    }
}
