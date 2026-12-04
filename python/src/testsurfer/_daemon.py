"""Finding, fetching and starting the vibesurfer daemon.

testsurfer drives a local vibesurfer daemon. It uses, in order: the
binary `TESTSURFER_VS` names, `vs` on the PATH, or the release this
package pins, cached under `~/.vibesurfer/bin/<version>` (where `npx
vibesurfer` and the Rust crate cache it too) and downloaded there on
first use, with its checksum verified. `vs status` starts the daemon
when none runs.
"""

from __future__ import annotations

import hashlib
import os
import platform
import shutil
import subprocess
import sys
import tarfile
import tempfile
import threading
import urllib.request
import zipfile
from typing import List, Optional, Tuple

from . import _errors as errors
from . import _wire as wire

PINNED_VIBESURFER = "0.3.6"
"""The vibesurfer release this testsurfer is built and tested against."""

REPO = "frane/vibesurfer"

# The first `vs status` may download nothing but still start a cold
# daemon (and its web engine); allow for a slow runner.
START_TIMEOUT = 180.0

_lock = threading.Lock()


class VsCommand:
    """A way to run the vs binary: the program and any leading arguments."""

    def __init__(self, program: str, pre: Optional[List[str]] = None) -> None:
        self.program = program
        self.pre = pre or []

    def output(self, args: List[str]) -> str:
        """`vs <args>`, its stdout stripped."""
        cmd = [self.program, *self.pre, *args]
        try:
            out = subprocess.run(cmd, stdin=subprocess.DEVNULL, capture_output=True, timeout=START_TIMEOUT)
        except subprocess.TimeoutExpired:
            raise errors.connection(f"`{self.program} {' '.join(args)}` did not finish within {int(START_TIMEOUT)}s") from None
        except OSError as e:
            raise errors.connection(f"`{self.program} {' '.join(args)}`: {e}") from None
        if out.returncode != 0:
            msg = out.stdout.decode("utf-8", "replace").strip()
            err = out.stderr.decode("utf-8", "replace").strip()
            raise errors.connection(f"`{self.program} {' '.join(args)}` failed ({out.returncode}): {msg}{err}")
        return out.stdout.decode("utf-8", "replace").strip()


def bin_name() -> str:
    return "vs.exe" if sys.platform == "win32" else "vs"


def home() -> str:
    var = "USERPROFILE" if sys.platform == "win32" else "HOME"
    h = os.environ.get(var)
    if not h:
        raise errors.connection(f"${var} is not set")
    return h


def cache_dir() -> str:
    return os.path.join(home(), ".vibesurfer", "bin", PINNED_VIBESURFER)


def target() -> Tuple[str, str]:
    """The release asset for this platform: (target triple, archive extension)."""
    system = sys.platform
    machine = platform.machine().lower()
    if system == "darwin" and machine in ("arm64", "aarch64"):
        return "aarch64-apple-darwin", "tar.gz"
    if system == "darwin" and machine in ("x86_64", "amd64"):
        return "x86_64-apple-darwin", "tar.gz"
    if system.startswith("linux") and machine in ("x86_64", "amd64"):
        return "x86_64-unknown-linux-gnu", "tar.gz"
    if system == "win32" and machine in ("x86_64", "amd64"):
        return "x86_64-pc-windows-msvc", "zip"
    raise errors.connection(
        f"no prebuilt vibesurfer binary for {system}/{machine}; install it with "
        "`cargo install vibesurfer` and put `vs` on the PATH"
    )


def checksum_for(sums: str, asset: str) -> Optional[str]:
    """The checksum checksums.txt lists for `asset` (`<sha256>  <asset>` lines)."""
    for line in sums.splitlines():
        parts = line.split()
        if len(parts) >= 2 and parts[1] == asset and len(parts[0]) == 64:
            return parts[0].lower()
    return None


def _fetch(url: str, dest: str) -> None:
    req = urllib.request.Request(url, headers={"User-Agent": "testsurfer"})
    try:
        with urllib.request.urlopen(req, timeout=120) as r, open(dest, "wb") as f:
            shutil.copyfileobj(r, f)
    except OSError as e:
        raise errors.connection(
            f"fetching {url} failed: {e}; install vibesurfer yourself (`cargo install vibesurfer`) and put `vs` on the PATH"
        ) from None


def download(dest: str) -> None:
    """Fetch the pinned release into `dest`, checked against the release's checksums.txt."""
    triple, ext = target()
    tag = f"v{PINNED_VIBESURFER}"
    asset = f"vs-{tag}-{triple}.{ext}"
    base = f"https://github.com/{REPO}/releases/download/{tag}"
    sys.stderr.write(f"testsurfer: fetching vibesurfer {PINNED_VIBESURFER} ({asset}, first run)\n")
    tmp = tempfile.mkdtemp(prefix="testsurfer-vs-")
    try:
        archive = os.path.join(tmp, asset)
        sums = os.path.join(tmp, "checksums.txt")
        _fetch(f"{base}/{asset}", archive)
        _fetch(f"{base}/checksums.txt", sums)
        with open(sums, encoding="utf-8") as f:
            want = checksum_for(f.read(), asset)
        if want is None:
            raise errors.connection(f"{asset} is not listed in the release's checksums.txt")
        with open(archive, "rb") as f:
            got = hashlib.sha256(f.read()).hexdigest()
        if got != want:
            raise errors.connection(f"checksum mismatch for {asset}: got {got}, want {want}")
        out = os.path.join(tmp, "unpacked")
        os.makedirs(out)
        name = bin_name()
        if ext == "zip":
            with zipfile.ZipFile(archive) as z:
                member = next((m for m in z.namelist() if os.path.basename(m) == name), None)
                if member is None:
                    raise errors.connection(f"{asset} holds no {name}")
                with z.open(member) as src, open(os.path.join(out, name), "wb") as dst:
                    shutil.copyfileobj(src, dst)
        else:
            with tarfile.open(archive, "r:gz") as t:
                member = next((m for m in t.getmembers() if m.isfile() and os.path.basename(m.name) == name), None)
                if member is None:
                    raise errors.connection(f"{asset} holds no {name}")
                src = t.extractfile(member)
                assert src is not None
                with src, open(os.path.join(out, name), "wb") as dst:
                    shutil.copyfileobj(src, dst)
        os.makedirs(os.path.dirname(dest), exist_ok=True)
        part = dest + f".part{os.getpid()}"
        shutil.copyfile(os.path.join(out, name), part)
        if sys.platform != "win32":
            os.chmod(part, 0o755)
        os.replace(part, dest)
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


def vs_command() -> VsCommand:
    """The vs binary to use, fetching the pinned release if nothing else is there."""
    env = os.environ.get("TESTSURFER_VS", "")
    parts = env.split()
    if parts:
        return VsCommand(parts[0], parts[1:])
    on_path = shutil.which("vs")
    if on_path:
        return VsCommand(on_path)
    cached = os.path.join(cache_dir(), bin_name())
    with _lock:
        if not os.path.exists(cached):
            download(cached)
    return VsCommand(cached)


def address() -> str:
    """The daemon's address, starting the daemon if none answers there."""
    addr = wire.default_address()
    if addr is not None and wire.Wire.reachable(addr):
        return addr
    vs = vs_command()
    # `vs status` starts a daemon when none runs; `vs socket` names its address.
    vs.output(["status"])
    addr = wire.default_address()
    if addr is not None:
        return addr
    out = vs.output(["socket"])
    lines = out.splitlines()
    return lines[-1].strip() if lines else ""
