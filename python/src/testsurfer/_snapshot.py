"""Screenshot and snapshot assertions (Playwright's `toHaveScreenshot` and
`toMatchSnapshot`), compared as testsurfer for Node compares them: a
pixel counts as changed when one of its channels differs by more than
`threshold`, and the test fails when more pixels changed than
`max_diff_pixels` (or the `max_diff_pixel_ratio` share) allows.

Baselines live in `tests/snapshots/` under the current directory (or
`TESTSURFER_SNAPSHOT_DIR`), named `<name>-<platform>.png`. A missing
baseline is written and the test fails, as in Playwright;
`TESTSURFER_UPDATE_SNAPSHOTS=1` rewrites them all. A failed comparison
leaves `<name>-actual.png` and `<name>-diff.png` in
`TESTSURFER_OUTPUT_DIR` (default `testsurfer-results`).
"""

from __future__ import annotations

import os
import struct
import sys
import time
import zlib
from typing import Any, Callable, Dict, Optional, Tuple

from . import _errors as errors

PNG_MAGIC = b"\x89PNG\r\n\x1a\n"


class Image:
    """An RGBA image."""

    __slots__ = ("width", "height", "rgba")

    def __init__(self, width: int, height: int, rgba: bytes) -> None:
        self.width = width
        self.height = height
        self.rgba = rgba


def _paeth(a: int, b: int, c: int) -> int:
    p = a + b - c
    pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
    if pa <= pb and pa <= pc:
        return a
    return b if pb <= pc else c


def decode_png(data: bytes) -> Image:
    """A non-interlaced PNG of 8-bit (or 16-bit) gray, gray+alpha, RGB, RGBA or palette pixels, as RGBA."""

    def bad(why: str) -> errors.Error:
        return errors.usage(f"snapshot: not a PNG: {why}")

    if not data.startswith(PNG_MAGIC):
        raise bad("no PNG signature")
    pos = 8
    width = height = depth = ctype = interlace = 0
    palette = b""
    trns = b""
    idat = bytearray()
    while pos + 8 <= len(data):
        (length,) = struct.unpack(">I", data[pos:pos + 4])
        kind = data[pos + 4:pos + 8]
        chunk = data[pos + 8:pos + 8 + length]
        pos += 12 + length
        if kind == b"IHDR":
            width, height, depth, ctype, _, _, interlace = struct.unpack(">IIBBBBB", chunk)
        elif kind == b"PLTE":
            palette = chunk
        elif kind == b"tRNS":
            trns = chunk
        elif kind == b"IDAT":
            idat += chunk
        elif kind == b"IEND":
            break
    if interlace:
        raise bad("interlaced images are not supported")
    channels = {0: 1, 2: 3, 3: 1, 4: 2, 6: 4}.get(ctype)
    if channels is None or depth not in (8, 16) and not (ctype == 3 and depth == 8):
        raise bad(f"color type {ctype} at depth {depth} is not supported")
    bpp = channels * depth // 8
    stride = width * bpp
    try:
        raw = zlib.decompress(bytes(idat))
    except zlib.error as e:
        raise bad(str(e)) from None
    out = bytearray(height * stride)
    prev = bytearray(stride)
    i = 0
    for y in range(height):
        f = raw[i]
        i += 1
        line = bytearray(raw[i:i + stride])
        i += stride
        if f == 1:
            for x in range(bpp, stride):
                line[x] = (line[x] + line[x - bpp]) & 0xFF
        elif f == 2:
            for x in range(stride):
                line[x] = (line[x] + prev[x]) & 0xFF
        elif f == 3:
            for x in range(stride):
                left = line[x - bpp] if x >= bpp else 0
                line[x] = (line[x] + ((left + prev[x]) >> 1)) & 0xFF
        elif f == 4:
            for x in range(stride):
                left = line[x - bpp] if x >= bpp else 0
                upleft = prev[x - bpp] if x >= bpp else 0
                line[x] = (line[x] + _paeth(left, prev[x], upleft)) & 0xFF
        out[y * stride:(y + 1) * stride] = line
        prev = line
    if depth == 16:
        out = out[0::2]
    px = bytes(out)
    n = width * height
    if ctype == 6:
        rgba = px
    elif ctype == 2:
        rgba = bytearray(n * 4)
        rgba[0::4], rgba[1::4], rgba[2::4] = px[0::3], px[1::3], px[2::3]
        rgba[3::4] = b"\xff" * n
        rgba = bytes(rgba)
    elif ctype == 0:
        rgba = bytearray(n * 4)
        rgba[0::4] = rgba[1::4] = rgba[2::4] = px
        rgba[3::4] = b"\xff" * n
        rgba = bytes(rgba)
    elif ctype == 4:
        rgba = bytearray(n * 4)
        g = px[0::2]
        rgba[0::4] = rgba[1::4] = rgba[2::4] = g
        rgba[3::4] = px[1::2]
        rgba = bytes(rgba)
    else:
        table = bytearray()
        for k in range(256):
            r, gg, b = palette[k * 3:k * 3 + 3] if k * 3 + 3 <= len(palette) else (0, 0, 0)
            a = trns[k] if k < len(trns) else 255
            table += bytes((r, gg, b, a))
        rgba = b"".join(bytes(table[p * 4:p * 4 + 4]) for p in px)
    return Image(width, height, rgba)


def encode_png(img: Image) -> bytes:
    """An RGBA PNG."""

    def chunk(kind: bytes, body: bytes) -> bytes:
        return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body) & 0xFFFFFFFF)

    stride = img.width * 4
    raw = b"".join(b"\x00" + img.rgba[y * stride:(y + 1) * stride] for y in range(img.height))
    ihdr = struct.pack(">IIBBBBB", img.width, img.height, 8, 6, 0, 0, 0)
    return PNG_MAGIC + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b"")


def diff(expected: Image, actual: Image, threshold: float) -> Tuple[int, Image]:
    """Changed pixels between two same-size images, and the diff image:
    red where pixels differ, the expected image faded elsewhere."""
    limit = threshold * 255.0
    changed = 0
    a, b = expected.rgba, actual.rgba
    out = bytearray(len(a))
    for i in range(0, len(a), 4):
        m = max(abs(a[i] - b[i]), abs(a[i + 1] - b[i + 1]), abs(a[i + 2] - b[i + 2]), abs(a[i + 3] - b[i + 3]))
        if m > limit:
            changed += 1
            out[i:i + 4] = b"\xff\x00\x00\xff"
        else:
            gray = (a[i] + a[i + 1] + a[i + 2]) / 3.0
            faded = int(255.0 - (255.0 - gray) * 0.3)
            out[i:i + 4] = bytes((faded, faded, faded, 255))
    return changed, Image(expected.width, expected.height, bytes(out))


def platform_name() -> str:
    if sys.platform == "darwin":
        return "darwin"
    if sys.platform == "win32":
        return "win32"
    return "linux" if sys.platform.startswith("linux") else sys.platform


def _safe(name: str) -> str:
    s = "".join(c if (c.isascii() and c.isalnum()) or c in "._-" else "-" for c in name).strip("-")
    return s[:100] if s else "screenshot"


def _snapshot_dir() -> str:
    return os.environ.get("TESTSURFER_SNAPSHOT_DIR") or os.path.join(os.getcwd(), "tests", "snapshots")


def _output_dir() -> str:
    return os.environ.get("TESTSURFER_OUTPUT_DIR") or os.path.join(os.getcwd(), "testsurfer-results")


def snapshot_path(name: str) -> str:
    """Where the baseline for `name` lives."""
    stem, ext = os.path.splitext(os.path.basename(name))
    return os.path.join(_snapshot_dir(), f"{_safe(stem or name)}-{platform_name()}{ext or '.png'}")


def _update_all() -> bool:
    return os.environ.get("TESTSURFER_UPDATE_SNAPSHOTS") in ("1", "all")


def _write(path: str, data: bytes) -> None:
    try:
        os.makedirs(os.path.dirname(os.path.abspath(path)), exist_ok=True)
        with open(path, "wb") as f:
            f.write(data)
    except OSError as e:
        raise errors.usage(f"snapshot: {path}: {e}") from None


def _compare(expected: Image, actual_png: bytes, o: Dict[str, Any]) -> Tuple[str, Any]:
    actual = decode_png(actual_png)
    if (actual.width, actual.height) != (expected.width, expected.height):
        return "size", ((expected.width, expected.height), (actual.width, actual.height))
    if actual.rgba == expected.rgba:
        return "match", None
    total = expected.width * expected.height
    by_ratio = int((o.get("max_diff_pixel_ratio") or 0.0) * total)
    allowed = max(int(o.get("max_diff_pixels") or 0), by_ratio)
    threshold = o.get("threshold")
    changed, image = diff(expected, actual, 0.2 if threshold is None else threshold)
    if changed <= allowed:
        return "match", None
    return "differs", (changed, allowed, image)


def _mismatch(what: str, baseline: str, name: str, actual_png: bytes, kind: str, found: Any) -> errors.Error:
    out = _output_dir()
    stem = os.path.splitext(os.path.basename(name))[0] or name
    actual_file = os.path.join(out, f"{_safe(stem)}-actual.png")
    try:
        _write(actual_file, actual_png)
    except errors.Error:
        pass
    if kind == "differs":
        changed, allowed, image = found
        diff_file = os.path.join(out, f"{_safe(stem)}-diff.png")
        try:
            _write(diff_file, encode_png(image))
        except errors.Error:
            pass
        detail = f"{changed} pixels differ (allowed {allowed}); diff: {diff_file}"
    else:
        (ew, eh), (aw, ah) = found
        detail = f"expected an image {ew}px by {eh}px, received {aw}px by {ah}px"
    return errors.ExpectError(f"{what}: {stem} does not match {baseline}: {detail}; actual: {actual_file}")


def _record_baseline(what: str, path: str, data: bytes) -> Optional[errors.Error]:
    _write(path, data)
    if _update_all():
        return None
    return errors.ExpectError(f"{what}: no baseline; wrote {path}. Check it in and run again.")


def match_snapshot(value: bytes, name: str, threshold: Optional[float] = None, max_diff_pixels: Optional[int] = None, max_diff_pixel_ratio: Optional[float] = None) -> None:
    """`toMatchSnapshot` for bytes: a PNG compares as an image, anything
    else byte for byte. A missing baseline is written and fails."""
    opts = {"threshold": threshold, "max_diff_pixels": max_diff_pixels, "max_diff_pixel_ratio": max_diff_pixel_ratio}
    path = snapshot_path(name)
    if _update_all() or not os.path.exists(path):
        e = _record_baseline("toMatchSnapshot", path, value)
        if e is not None:
            raise e
        return
    with open(path, "rb") as f:
        want = f.read()
    if value.startswith(PNG_MAGIC[:4]) and want.startswith(PNG_MAGIC[:4]):
        kind, found = _compare(decode_png(want), value, opts)
        if kind != "match":
            raise _mismatch("toMatchSnapshot", path, name, value, kind, found)
        return
    if value != want:
        raise errors.ExpectError(f"toMatchSnapshot: {path} differs from the received value.")


def assert_screenshot(target: str, name: str, options: Dict[str, Any], budget: float, capture: Callable[[], bytes]) -> None:
    """`toHaveScreenshot`: capture until it matches the baseline or `budget`
    (ms) runs out. A missing baseline is taken once two captures in a row
    are identical (animations settled), written, and fails the test."""
    settle = 0.1
    path = snapshot_path(name)
    deadline = time.monotonic() + budget / 1000.0
    what = f"{target} toHaveScreenshot"
    if _update_all() or not os.path.exists(path):
        prev = capture()
        while time.monotonic() < deadline:
            time.sleep(settle)
            nxt = capture()
            if nxt == prev:
                break
            prev = nxt
        e = _record_baseline(what, path, prev)
        if e is not None:
            raise e
        return
    with open(path, "rb") as f:
        baseline = f.read()
    expected = decode_png(baseline)
    while True:
        shot = capture()
        if shot == baseline:
            return
        kind, found = _compare(expected, shot, options)
        if kind == "match":
            return
        if time.monotonic() >= deadline:
            raise _mismatch(what, path, name, shot, kind, found)
        time.sleep(settle)
