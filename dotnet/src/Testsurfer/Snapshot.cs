using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>Options for screenshot comparisons.</summary>
public sealed class ScreenshotOptions
{
    /// <summary>Per-channel difference (0 to 1) a pixel may have and still match. Default 0.2.</summary>
    public float? Threshold { get; set; }
    /// <summary>Changed pixels allowed. Default 0.</summary>
    public int? MaxDiffPixels { get; set; }
    /// <summary>Changed pixels allowed, as a share of all pixels (0 to 1). Default 0.</summary>
    public float? MaxDiffPixelRatio { get; set; }
    /// <summary>Page screenshots only: the whole scrollable page.</summary>
    public bool FullPage { get; set; }
    /// <summary>How long <c>ToHaveScreenshotAsync</c> retries, in milliseconds. Default: the assertion timeout.</summary>
    public float? Timeout { get; set; }
}

/// <summary>
/// Screenshot and snapshot assertions (Playwright's <c>toHaveScreenshot</c> and
/// <c>toMatchSnapshot</c>), compared as testsurfer for Node compares them: a
/// pixel counts as changed when one of its channels differs by more than the
/// threshold, and the test fails when more pixels changed than allowed.
/// Baselines live in <c>snapshots/</c> of the test project (or
/// <c>TESTSURFER_SNAPSHOT_DIR</c>), named <c>&lt;name&gt;-&lt;platform&gt;.png</c>.
/// A missing baseline is written and the test fails; <c>TESTSURFER_UPDATE_SNAPSHOTS=1</c>
/// rewrites them all. A failed comparison leaves <c>&lt;name&gt;-actual.png</c> and
/// <c>&lt;name&gt;-diff.png</c> in <c>TESTSURFER_OUTPUT_DIR</c> (default
/// <c>testsurfer-results</c> in the test output directory).
/// </summary>
internal static class Snapshot
{
    static string Platform() => OperatingSystem.IsMacOS() ? "darwin" : OperatingSystem.IsWindows() ? "win32" : "linux";

    internal static string Safe(string name)
    {
        var s = new string(name.Select(c => char.IsAsciiLetterOrDigit(c) || "._-".Contains(c) ? c : '-').ToArray()).Trim('-');
        return s.Length == 0 ? "screenshot" : new string(s.Take(100).ToArray());
    }

    /// <summary>The test project's directory: the first one above the test binary that holds a project file.</summary>
    static string? ProjectDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (dir.EnumerateFiles("*.csproj").Any() || dir.EnumerateFiles("*.fsproj").Any())
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        return null;
    }

    static string SnapshotDir() =>
        Environment.GetEnvironmentVariable("TESTSURFER_SNAPSHOT_DIR") is { Length: > 0 } d ? d
        : Path.Combine(ProjectDir() ?? Directory.GetCurrentDirectory(), "snapshots");

    static string OutputDir() =>
        Environment.GetEnvironmentVariable("TESTSURFER_OUTPUT_DIR") is { Length: > 0 } d ? d
        : Path.Combine(AppContext.BaseDirectory, "testsurfer-results");

    /// <summary>Where the baseline for <paramref name="name"/> lives.</summary>
    public static string SnapshotPath(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        return Path.Combine(SnapshotDir(), $"{Safe(stem.Length == 0 ? name : stem)}-{Platform()}{(ext.Length == 0 ? ".png" : ext)}");
    }

    static bool UpdateAll() => Environment.GetEnvironmentVariable("TESTSURFER_UPDATE_SNAPSHOTS") is "1" or "all";

    static void Write(string path, byte[] bytes)
    {
        try
        {
            if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir)
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllBytes(path, bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw TestsurferException.Usage($"snapshot: {path}: {e.Message}");
        }
    }

    /// <summary>What one comparison found.</summary>
    sealed record Compared(bool Match, long Changed = 0, long Allowed = 0, Png.Image? Diff = null, (int W, int H)? Expected = null, (int W, int H)? Actual = null);

    static Compared Compare(Png.Image expected, byte[] actualPng, ScreenshotOptions o)
    {
        var actual = Png.Decode(actualPng);
        if (actual.Width != expected.Width || actual.Height != expected.Height)
        {
            return new Compared(false, Expected: (expected.Width, expected.Height), Actual: (actual.Width, actual.Height));
        }
        var total = (long)expected.Width * expected.Height;
        var byRatio = (long)Math.Floor((o.MaxDiffPixelRatio ?? 0) * (double)total);
        var allowed = Math.Max(o.MaxDiffPixels ?? 0, byRatio);
        var (changed, image) = Png.Diff(expected, actual, o.Threshold ?? 0.2);
        return changed <= allowed ? new Compared(true) : new Compared(false, changed, allowed, image);
    }

    /// <summary>The failure for a comparison that did not match; leaves the actual image and the diff in the output directory.</summary>
    static TestsurferException Mismatch(string what, string baseline, string name, byte[] actualPng, Compared found)
    {
        var o = OutputDir();
        var stem = Path.GetFileNameWithoutExtension(name);
        if (stem.Length == 0)
        {
            stem = name;
        }
        var actualFile = Path.Combine(o, $"{Safe(stem)}-actual.png");
        try
        {
            Write(actualFile, actualPng);
        }
        catch (TestsurferException)
        {
        }
        string detail;
        if (found.Diff != null)
        {
            var diffFile = Path.Combine(o, $"{Safe(stem)}-diff.png");
            try
            {
                Write(diffFile, Png.Encode(found.Diff));
            }
            catch (TestsurferException)
            {
            }
            detail = $"{found.Changed} pixels differ (allowed {found.Allowed}); diff: {diffFile}";
        }
        else if (found.Expected is { } e && found.Actual is { } a)
        {
            detail = $"expected an image {e.W}px by {e.H}px, received {a.W}px by {a.H}px";
        }
        else
        {
            detail = "";
        }
        return new TestsurferException(ErrorKind.Assertion, $"{what}: {stem} does not match {baseline}: {detail}; actual: {actualFile}");
    }

    /// <summary>A missing baseline (or one being updated): write it. Returns the error that fails the test, or null when updating.</summary>
    static TestsurferException? RecordBaseline(string what, string path, byte[] bytes)
    {
        Write(path, bytes);
        return UpdateAll() ? null : new TestsurferException(ErrorKind.Assertion, $"{what}: no baseline; wrote {path}. Check it in and run again.");
    }

    static bool IsPng(byte[] b) => b.Length >= 4 && b[0] == 137 && b[1] == 80 && b[2] == 78 && b[3] == 71;

    public static void Match(byte[] value, string name, ScreenshotOptions options)
    {
        var path = SnapshotPath(name);
        if (UpdateAll() || !File.Exists(path))
        {
            if (RecordBaseline("toMatchSnapshot", path, value) is { } err)
            {
                throw err;
            }
            return;
        }
        var want = File.ReadAllBytes(path);
        if (IsPng(value) && IsPng(want))
        {
            var found = Compare(Png.Decode(want), value, options);
            if (!found.Match)
            {
                throw Mismatch("toMatchSnapshot", path, name, value, found);
            }
            return;
        }
        if (!value.AsSpan().SequenceEqual(want))
        {
            throw new TestsurferException(ErrorKind.Assertion, $"toMatchSnapshot: {path} differs from the received value.");
        }
    }

    /// <summary>
    /// <c>toHaveScreenshot</c>: capture until it matches the baseline or the budget
    /// runs out. A missing baseline is taken once two captures in a row are
    /// identical (animations settled), written, and fails the test.
    /// </summary>
    public static async Task AssertScreenshotAsync(string target, string name, ScreenshotOptions options, TimeSpan budget, Func<Task<byte[]>> capture)
    {
        var settle = TimeSpan.FromMilliseconds(100);
        var path = SnapshotPath(name);
        var deadline = DateTime.UtcNow + budget;
        if (UpdateAll() || !File.Exists(path))
        {
            var prev = await capture().ConfigureAwait(false);
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(settle).ConfigureAwait(false);
                var next = await capture().ConfigureAwait(false);
                if (next.AsSpan().SequenceEqual(prev))
                {
                    break;
                }
                prev = next;
            }
            if (RecordBaseline($"{target} toHaveScreenshot", path, prev) is { } err)
            {
                throw err;
            }
            return;
        }
        var expected = Png.Decode(await File.ReadAllBytesAsync(path).ConfigureAwait(false));
        while (true)
        {
            var shot = await capture().ConfigureAwait(false);
            var found = Compare(expected, shot, options);
            if (found.Match)
            {
                return;
            }
            if (DateTime.UtcNow >= deadline)
            {
                throw Mismatch($"{target} toHaveScreenshot", path, name, shot, found);
            }
            await Task.Delay(settle).ConfigureAwait(false);
        }
    }
}

/// <summary>Just enough PNG for screenshot comparisons: decode to RGBA, encode RGBA.</summary>
internal static class Png
{
    internal sealed class Image
    {
        public int Width;
        public int Height;
        public byte[] Rgba = Array.Empty<byte>();
    }

    static TestsurferException Bad(string why) => TestsurferException.Usage($"snapshot: not a PNG: {why}");

    static uint BE(byte[] b, int at) => (uint)(b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3]);

    public static Image Decode(byte[] png)
    {
        if (png.Length < 8 || png[0] != 137 || png[1] != 80 || png[2] != 78 || png[3] != 71)
        {
            throw Bad("bad signature");
        }
        int width = 0, height = 0, depth = 0, color = 0, interlace = 0;
        byte[]? palette = null;
        byte[]? trns = null;
        using var idat = new MemoryStream();
        var p = 8;
        while (p + 8 <= png.Length)
        {
            var len = (int)BE(png, p);
            var type = System.Text.Encoding.ASCII.GetString(png, p + 4, 4);
            if (p + 12 + len > png.Length)
            {
                throw Bad("truncated chunk");
            }
            var data = new ReadOnlySpan<byte>(png, p + 8, len);
            switch (type)
            {
                case "IHDR":
                    width = (int)BE(png, p + 8);
                    height = (int)BE(png, p + 12);
                    depth = data[8];
                    color = data[9];
                    interlace = data[12];
                    break;
                case "PLTE":
                    palette = data.ToArray();
                    break;
                case "tRNS":
                    trns = data.ToArray();
                    break;
                case "IDAT":
                    idat.Write(data);
                    break;
            }
            p += 12 + len;
            if (type == "IEND")
            {
                break;
            }
        }
        if (interlace != 0)
        {
            throw Bad("interlaced images are not supported");
        }
        var channels = color switch
        {
            0 => 1,
            2 => 3,
            3 => 1,
            4 => 2,
            6 => 4,
            _ => throw Bad($"color type {color}"),
        };
        if (depth != 8 && depth != 16 && !(depth < 8 && (color == 0 || color == 3)))
        {
            throw Bad($"bit depth {depth}");
        }
        var bitsPerPixel = channels * depth;
        var stride = (width * bitsPerPixel + 7) / 8;
        var bpp = Math.Max(1, bitsPerPixel / 8);
        idat.Position = 0;
        byte[] raw;
        using (var z = new ZLibStream(idat, CompressionMode.Decompress))
        using (var outStream = new MemoryStream())
        {
            z.CopyTo(outStream);
            raw = outStream.ToArray();
        }
        if (raw.Length < (stride + 1) * height)
        {
            throw Bad("short image data");
        }
        var cur = new byte[stride];
        var prev = new byte[stride];
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var off = y * (stride + 1);
            var filter = raw[off];
            Array.Copy(raw, off + 1, cur, 0, stride);
            for (var i = 0; i < stride; i++)
            {
                int a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                cur[i] = filter switch
                {
                    0 => cur[i],
                    1 => (byte)(cur[i] + a),
                    2 => (byte)(cur[i] + b),
                    3 => (byte)(cur[i] + (a + b) / 2),
                    4 => (byte)(cur[i] + Paeth(a, b, c)),
                    _ => throw Bad($"filter {filter}"),
                };
            }
            for (var x = 0; x < width; x++)
            {
                var o = (y * width + x) * 4;
                int Sample(int ch)
                {
                    if (depth == 16)
                    {
                        return cur[(x * channels + ch) * 2];
                    }
                    if (depth == 8)
                    {
                        return cur[x * channels + ch];
                    }
                    var bit = x * depth;
                    var v = (cur[bit / 8] >> (8 - depth - bit % 8)) & ((1 << depth) - 1);
                    return color == 3 ? v : v * 255 / ((1 << depth) - 1);
                }
                switch (color)
                {
                    case 0:
                    {
                        var g = (byte)Sample(0);
                        rgba[o] = rgba[o + 1] = rgba[o + 2] = g;
                        rgba[o + 3] = 255;
                        break;
                    }
                    case 2:
                        rgba[o] = (byte)Sample(0);
                        rgba[o + 1] = (byte)Sample(1);
                        rgba[o + 2] = (byte)Sample(2);
                        rgba[o + 3] = 255;
                        break;
                    case 3:
                    {
                        var idx = Sample(0);
                        if (palette == null || idx * 3 + 2 >= palette.Length)
                        {
                            throw Bad("palette index out of range");
                        }
                        rgba[o] = palette[idx * 3];
                        rgba[o + 1] = palette[idx * 3 + 1];
                        rgba[o + 2] = palette[idx * 3 + 2];
                        rgba[o + 3] = trns != null && idx < trns.Length ? trns[idx] : (byte)255;
                        break;
                    }
                    case 4:
                    {
                        var g = (byte)Sample(0);
                        rgba[o] = rgba[o + 1] = rgba[o + 2] = g;
                        rgba[o + 3] = (byte)Sample(1);
                        break;
                    }
                    default:
                        rgba[o] = (byte)Sample(0);
                        rgba[o + 1] = (byte)Sample(1);
                        rgba[o + 2] = (byte)Sample(2);
                        rgba[o + 3] = (byte)Sample(3);
                        break;
                }
            }
            (prev, cur) = (cur, prev);
        }
        return new Image { Width = width, Height = height, Rgba = rgba };
    }

    static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    public static byte[] Encode(Image img)
    {
        using var raw = new MemoryStream();
        for (var y = 0; y < img.Height; y++)
        {
            raw.WriteByte(0);
            raw.Write(img.Rgba, y * img.Width * 4, img.Width * 4);
        }
        byte[] compressed;
        using (var z = new MemoryStream())
        {
            using (var zs = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true))
            {
                raw.Position = 0;
                raw.CopyTo(zs);
            }
            compressed = z.ToArray();
        }
        using var o = new MemoryStream();
        o.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var ihdr = new byte[13];
        PutBE(ihdr, 0, (uint)img.Width);
        PutBE(ihdr, 4, (uint)img.Height);
        ihdr[8] = 8;
        ihdr[9] = 6;
        Chunk(o, "IHDR", ihdr);
        Chunk(o, "IDAT", compressed);
        Chunk(o, "IEND", Array.Empty<byte>());
        return o.ToArray();
    }

    static void PutBE(byte[] b, int at, uint v)
    {
        b[at] = (byte)(v >> 24);
        b[at + 1] = (byte)(v >> 16);
        b[at + 2] = (byte)(v >> 8);
        b[at + 3] = (byte)v;
    }

    static void Chunk(Stream o, string type, byte[] data)
    {
        var len = new byte[4];
        PutBE(len, 0, (uint)data.Length);
        o.Write(len);
        var td = new byte[4 + data.Length];
        System.Text.Encoding.ASCII.GetBytes(type, 0, 4, td, 0);
        Array.Copy(data, 0, td, 4, data.Length);
        o.Write(td);
        var crc = new byte[4];
        PutBE(crc, 0, Crc32(td));
        o.Write(crc);
    }

    static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++)
        {
            c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        }
        return c;
    }).ToArray();

    internal static uint Crc32(byte[] data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        }
        return c ^ 0xFFFFFFFFu;
    }

    /// <summary>Changed pixels between two same-size images, and the diff image: red where pixels differ, the expected image faded elsewhere.</summary>
    public static (long Changed, Image Diff) Diff(Image expected, Image actual, double threshold)
    {
        var limit = threshold * 255.0;
        long changed = 0;
        var rgba = new byte[expected.Rgba.Length];
        for (var i = 0; i + 3 < expected.Rgba.Length; i += 4)
        {
            var max = 0;
            for (var c = 0; c < 4; c++)
            {
                max = Math.Max(max, Math.Abs(expected.Rgba[i + c] - actual.Rgba[i + c]));
            }
            if (max > limit)
            {
                changed++;
                rgba[i] = 255;
                rgba[i + 1] = 0;
                rgba[i + 2] = 0;
                rgba[i + 3] = 255;
            }
            else
            {
                var gray = (expected.Rgba[i] + expected.Rgba[i + 1] + expected.Rgba[i + 2]) / 3.0;
                var faded = (byte)(255.0 - (255.0 - gray) * 0.3);
                rgba[i] = rgba[i + 1] = rgba[i + 2] = faded;
                rgba[i + 3] = 255;
            }
        }
        return (changed, new Image { Width = expected.Width, Height = expected.Height, Rgba = rgba });
    }
}
