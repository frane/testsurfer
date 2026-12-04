using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>
/// Finding, fetching and starting the vibesurfer daemon. testsurfer uses,
/// in order: the binary <c>TESTSURFER_VS</c> names, <c>vs</c> on the PATH,
/// or the release this package pins, cached under
/// <c>~/.vibesurfer/bin/&lt;version&gt;</c> and downloaded there on first use,
/// with its checksum verified. <c>vs status</c> starts the daemon when none runs.
/// </summary>
public static class Daemon
{
    /// <summary>The vibesurfer release this testsurfer is built and tested against.</summary>
    public const string PinnedVibesurfer = "0.3.6";

    const string Repo = "frane/vibesurfer";

    /// <summary>
    /// The first <c>vs status</c> may download nothing but still start a cold
    /// daemon (and its web engine); allow for a slow runner.
    /// </summary>
    static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(180);

    static readonly SemaphoreSlim FetchLock = new(1, 1);

    /// <summary>A way to run the vs binary: the program and any leading arguments.</summary>
    internal sealed record VsCommand(string Program, IReadOnlyList<string> Pre)
    {
        /// <summary><c>vs &lt;args&gt;</c>, its stdout trimmed.</summary>
        public async Task<string> OutputAsync(params string[] args)
        {
            var psi = new ProcessStartInfo(Program)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                UseShellExecute = false,
            };
            foreach (var p in Pre)
            {
                psi.ArgumentList.Add(p);
            }
            foreach (var a in args)
            {
                psi.ArgumentList.Add(a);
            }
            var shown = $"{Program} {string.Join(" ", args)}";
            Process proc;
            try
            {
                proc = Process.Start(psi) ?? throw TestsurferException.Connection($"`{shown}` did not start");
            }
            catch (Exception e) when (e is not TestsurferException)
            {
                throw TestsurferException.Connection($"`{shown}` failed to start: {e.Message}");
            }
            using (proc)
            {
                proc.StandardInput.Close();
                var stdout = proc.StandardOutput.ReadToEndAsync();
                var stderr = proc.StandardError.ReadToEndAsync();
                using var cts = new CancellationTokenSource(StartTimeout);
                try
                {
                    await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw TestsurferException.Connection($"`{shown}` did not finish within {(int)StartTimeout.TotalSeconds}s");
                }
                var output = await stdout.ConfigureAwait(false);
                var error = await stderr.ConfigureAwait(false);
                if (proc.ExitCode != 0)
                {
                    throw TestsurferException.Connection($"`{shown}` failed (exit status: {proc.ExitCode}): {output.Trim()}{error.Trim()}");
                }
                return output.Trim();
            }
        }
    }

    /// <summary>The vs binary to use, fetching the pinned release if nothing else is there.</summary>
    internal static async Task<VsCommand> VsCommandAsync()
    {
        var env = Environment.GetEnvironmentVariable("TESTSURFER_VS");
        if (!string.IsNullOrWhiteSpace(env))
        {
            var parts = env.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return new VsCommand(parts[0], parts.Skip(1).ToArray());
        }
        var onPath = Which("vs");
        if (onPath != null)
        {
            return new VsCommand(onPath, Array.Empty<string>());
        }
        var cached = Path.Combine(CacheDir(), BinName);
        if (!File.Exists(cached))
        {
            await FetchLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!File.Exists(cached))
                {
                    await DownloadAsync(cached).ConfigureAwait(false);
                }
            }
            finally
            {
                FetchLock.Release();
            }
        }
        return new VsCommand(cached, Array.Empty<string>());
    }

    static string BinName => OperatingSystem.IsWindows() ? "vs.exe" : "vs";

    static string Home()
    {
        var var = OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME";
        var home = Environment.GetEnvironmentVariable(var);
        if (string.IsNullOrEmpty(home))
        {
            throw TestsurferException.Connection($"${var} is not set");
        }
        return home;
    }

    static string CacheDir() => Path.Combine(Home(), ".vibesurfer", "bin", PinnedVibesurfer);

    /// <summary><paramref name="name"/> on the PATH, as the shell would find it.</summary>
    static string? Which(string name)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }
        var exe = OperatingSystem.IsWindows() ? name + ".exe" : name;
        foreach (var dir in path.Split(Path.PathSeparator))
        {
            if (dir.Length == 0)
            {
                continue;
            }
            var p = Path.Combine(dir, exe);
            if (File.Exists(p))
            {
                return p;
            }
        }
        return null;
    }

    /// <summary>The release asset for this platform: (target triple, archive extension).</summary>
    static (string Triple, string Ext) Target()
    {
        var arch = RuntimeInformation.OSArchitecture;
        if (OperatingSystem.IsMacOS() && arch == Architecture.Arm64)
        {
            return ("aarch64-apple-darwin", "tar.gz");
        }
        if (OperatingSystem.IsMacOS() && arch == Architecture.X64)
        {
            return ("x86_64-apple-darwin", "tar.gz");
        }
        if (OperatingSystem.IsLinux() && arch == Architecture.X64)
        {
            return ("x86_64-unknown-linux-gnu", "tar.gz");
        }
        if (OperatingSystem.IsWindows() && arch == Architecture.X64)
        {
            return ("x86_64-pc-windows-msvc", "zip");
        }
        throw TestsurferException.Connection(
            $"no prebuilt vibesurfer binary for {RuntimeInformation.OSDescription}/{arch}; install it with `cargo install vibesurfer` and put `vs` on the PATH");
    }

    /// <summary>Fetch the pinned release into <paramref name="dest"/>, checking it against the release's checksums.txt.</summary>
    static async Task DownloadAsync(string dest)
    {
        var (triple, ext) = Target();
        var tag = $"v{PinnedVibesurfer}";
        var asset = $"vs-{tag}-{triple}.{ext}";
        var baseUrl = $"https://github.com/{Repo}/releases/download/{tag}";
        Console.Error.WriteLine($"testsurfer: fetching vibesurfer {PinnedVibesurfer} ({asset}, first run)");
        var tmp = Path.Combine(Path.GetTempPath(), $"testsurfer-vs-{Environment.ProcessId}");
        Directory.CreateDirectory(tmp);
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            byte[] archive;
            string sums;
            try
            {
                archive = await http.GetByteArrayAsync($"{baseUrl}/{asset}").ConfigureAwait(false);
                sums = await http.GetStringAsync($"{baseUrl}/checksums.txt").ConfigureAwait(false);
            }
            catch (HttpRequestException e)
            {
                throw TestsurferException.Connection(
                    $"fetching vibesurfer {PinnedVibesurfer} failed: {e.Message}; install vibesurfer yourself (`cargo install vibesurfer`) and put `vs` on the PATH");
            }
            var want = ChecksumFor(sums, asset)
                ?? throw TestsurferException.Connection($"{asset} is not listed in the release's checksums.txt");
            var got = Convert.ToHexString(SHA256.HashData(archive)).ToLowerInvariant();
            if (got != want)
            {
                throw TestsurferException.Connection($"checksum mismatch for {asset}: got {got}, want {want}");
            }
            var unpacked = Path.Combine(tmp, "unpacked");
            Directory.CreateDirectory(unpacked);
            if (ext == "zip")
            {
                using var zip = new ZipArchive(new MemoryStream(archive));
                zip.ExtractToDirectory(unpacked, overwriteFiles: true);
            }
            else
            {
                using var gz = new GZipStream(new MemoryStream(archive), CompressionMode.Decompress);
                await TarFile.ExtractToDirectoryAsync(gz, unpacked, overwriteFiles: true).ConfigureAwait(false);
            }
            var bin = Directory.GetFiles(unpacked, BinName, SearchOption.AllDirectories).FirstOrDefault()
                ?? throw TestsurferException.Connection($"{asset} holds no {BinName}");
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var partial = dest + ".partial";
            File.Copy(bin, partial, overwrite: true);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(partial, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
            File.Move(partial, dest, overwrite: true);
        }
        finally
        {
            try
            {
                Directory.Delete(tmp, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>The checksum checksums.txt lists for <paramref name="asset"/> (<c>&lt;sha256&gt;  &lt;asset&gt;</c> lines).</summary>
    internal static string? ChecksumFor(string sums, string asset)
    {
        foreach (var line in sums.Split('\n'))
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[1] == asset && parts[0].Length == 64)
            {
                return parts[0].ToLowerInvariant();
            }
        }
        return null;
    }

    /// <summary>The daemon's address, starting the daemon if none answers there.</summary>
    internal static async Task<string> AddressAsync()
    {
        var addr = Wire.DefaultAddress();
        if (addr != null && await Wire.ReachableAsync(addr).ConfigureAwait(false))
        {
            return addr;
        }
        var vs = await VsCommandAsync().ConfigureAwait(false);
        // `vs status` starts a daemon when none runs; `vs socket` names its address.
        await vs.OutputAsync("status").ConfigureAwait(false);
        if (addr != null)
        {
            return addr;
        }
        var outText = await vs.OutputAsync("socket").ConfigureAwait(false);
        return outText.Split('\n').Last().Trim();
    }
}
