//! Finding, fetching and starting the vibesurfer daemon.
//!
//! testsurfer drives a local vibesurfer daemon. It uses, in order: the
//! binary `TESTSURFER_VS` names, `vs` on the PATH, or the release this
//! crate pins, cached under `~/.vibesurfer/bin/<version>` (where `npx
//! vibesurfer` caches it too) and downloaded there on first use, with
//! its checksum verified. `vs status` starts the daemon when none runs.

use std::fmt::Write as _;
use std::path::{Path, PathBuf};
use std::process::Stdio;
use std::time::Duration;

use sha2::{Digest, Sha256};
use tokio::process::Command;

use crate::error::{Error, Result};

/// The vibesurfer release this testsurfer is built and tested against.
pub const PINNED_VIBESURFER: &str = "0.3.3";

const REPO: &str = "frane/vibesurfer";

/// The first `vs status` may download nothing but still start a cold
/// daemon (and its web engine); allow for a slow runner.
const START_TIMEOUT: Duration = Duration::from_secs(180);

/// A way to run the vs binary: the program and any leading arguments.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct VsCommand {
    pub program: PathBuf,
    pub pre: Vec<String>,
}

impl VsCommand {
    fn of(path: impl Into<PathBuf>) -> Self {
        Self { program: path.into(), pre: Vec::new() }
    }

    /// `vs <args>`, its stdout trimmed.
    pub(crate) async fn output(&self, args: &[&str]) -> Result<String> {
        let out = tokio::time::timeout(
            START_TIMEOUT,
            Command::new(&self.program).args(&self.pre).args(args).stdin(Stdio::null()).output(),
        )
        .await
        .map_err(|_| Error::connection(format!("`{} {}` did not finish within {}s", self.program.display(), args.join(" "), START_TIMEOUT.as_secs())))??;
        if !out.status.success() {
            let err = String::from_utf8_lossy(&out.stderr);
            let msg = String::from_utf8_lossy(&out.stdout);
            return Err(Error::connection(format!(
                "`{} {}` failed ({}): {}{}",
                self.program.display(),
                args.join(" "),
                out.status,
                msg.trim(),
                err.trim()
            )));
        }
        Ok(String::from_utf8_lossy(&out.stdout).trim().to_string())
    }
}

/// The vs binary to use, fetching the pinned release if nothing else is there.
pub(crate) async fn vs_command() -> Result<VsCommand> {
    if let Ok(v) = std::env::var("TESTSURFER_VS") {
        let mut parts = v.split_whitespace().map(str::to_string);
        if let Some(program) = parts.next() {
            return Ok(VsCommand { program: program.into(), pre: parts.collect() });
        }
    }
    if let Some(on_path) = which("vs") {
        return Ok(VsCommand::of(on_path));
    }
    let cached = cache_dir()?.join(bin_name());
    if !cached.exists() {
        download(&cached).await?;
    }
    Ok(VsCommand::of(cached))
}

fn bin_name() -> &'static str {
    if cfg!(windows) {
        "vs.exe"
    } else {
        "vs"
    }
}

fn home() -> Result<PathBuf> {
    let var = if cfg!(windows) { "USERPROFILE" } else { "HOME" };
    std::env::var_os(var).map(PathBuf::from).ok_or_else(|| Error::connection(format!("${var} is not set")))
}

fn cache_dir() -> Result<PathBuf> {
    Ok(home()?.join(".vibesurfer").join("bin").join(PINNED_VIBESURFER))
}

/// `name` on the PATH, as the shell would find it.
fn which(name: &str) -> Option<PathBuf> {
    let path = std::env::var_os("PATH")?;
    let exe = if cfg!(windows) { format!("{name}.exe") } else { name.to_string() };
    std::env::split_paths(&path).map(|d| d.join(&exe)).find(|p| p.is_file())
}

/// The release asset for this platform: (target triple, archive extension).
fn target() -> Result<(&'static str, &'static str)> {
    match (std::env::consts::OS, std::env::consts::ARCH) {
        ("macos", "aarch64") => Ok(("aarch64-apple-darwin", "tar.gz")),
        ("macos", "x86_64") => Ok(("x86_64-apple-darwin", "tar.gz")),
        ("linux", "x86_64") => Ok(("x86_64-unknown-linux-gnu", "tar.gz")),
        ("windows", "x86_64") => Ok(("x86_64-pc-windows-msvc", "zip")),
        (os, arch) => Err(Error::connection(format!(
            "no prebuilt vibesurfer binary for {os}/{arch}; install it with `cargo install vibesurfer` and put `vs` on the PATH"
        ))),
    }
}

/// Fetch the pinned release into `dest`, checking it against the
/// release's checksums.txt. Uses the system's curl and tar, which
/// macOS, Linux and Windows 10+ all ship.
async fn download(dest: &Path) -> Result<()> {
    let (triple, ext) = target()?;
    let tag = format!("v{PINNED_VIBESURFER}");
    let asset = format!("vs-{tag}-{triple}.{ext}");
    let base = format!("https://github.com/{REPO}/releases/download/{tag}");
    eprintln!("testsurfer: fetching vibesurfer {PINNED_VIBESURFER} ({asset}, first run)");

    let tmp = std::env::temp_dir().join(format!("testsurfer-vs-{}", std::process::id()));
    tokio::fs::create_dir_all(&tmp).await?;
    let result = async {
        let archive = tmp.join(&asset);
        let sums = tmp.join("checksums.txt");
        curl(&format!("{base}/{asset}"), &archive).await?;
        curl(&format!("{base}/checksums.txt"), &sums).await?;
        let want = checksum_for(&tokio::fs::read_to_string(&sums).await?, &asset)
            .ok_or_else(|| Error::connection(format!("{asset} is not listed in the release's checksums.txt")))?;
        let got = hex(&Sha256::digest(tokio::fs::read(&archive).await?));
        if got != want {
            return Err(Error::connection(format!("checksum mismatch for {asset}: got {got}, want {want}")));
        }
        // bsdtar (macOS, Windows) unpacks both archive kinds; GNU tar (Linux) the .tar.gz.
        let tar = if cfg!(windows) {
            PathBuf::from(std::env::var("SystemRoot").unwrap_or_else(|_| "C:\\Windows".into())).join("System32").join("tar.exe")
        } else {
            PathBuf::from("tar")
        };
        let status = Command::new(tar).arg("-xf").arg(&archive).arg("-C").arg(&tmp).status().await?;
        if !status.success() {
            return Err(Error::connection(format!("unpacking {asset} failed ({status})")));
        }
        let unpacked = tmp.join(bin_name());
        if let Some(dir) = dest.parent() {
            tokio::fs::create_dir_all(dir).await?;
        }
        tokio::fs::copy(&unpacked, dest).await?;
        #[cfg(unix)]
        {
            use std::os::unix::fs::PermissionsExt as _;
            tokio::fs::set_permissions(dest, std::fs::Permissions::from_mode(0o755)).await?;
        }
        Ok(())
    }
    .await;
    let _ = tokio::fs::remove_dir_all(&tmp).await;
    result
}

async fn curl(url: &str, to: &Path) -> Result<()> {
    let status = Command::new("curl").args(["-fsSL", "--retry", "3", "-o"]).arg(to).arg(url).status().await.map_err(|e| {
        Error::connection(format!("running curl to fetch vibesurfer: {e}; install vibesurfer yourself (`cargo install vibesurfer`) and put `vs` on the PATH"))
    })?;
    if status.success() {
        Ok(())
    } else {
        Err(Error::connection(format!("fetching {url} failed ({status})")))
    }
}

/// The checksum checksums.txt lists for `asset` (`<sha256>  <asset>` lines).
fn checksum_for(sums: &str, asset: &str) -> Option<String> {
    sums.lines().find_map(|l| {
        let mut parts = l.split_whitespace();
        let (sum, name) = (parts.next()?, parts.next()?);
        (name == asset && sum.len() == 64).then(|| sum.to_ascii_lowercase())
    })
}

fn hex(bytes: &[u8]) -> String {
    bytes.iter().fold(String::with_capacity(bytes.len() * 2), |mut out, b| {
        let _ = write!(out, "{b:02x}");
        out
    })
}

/// The daemon's address, starting the daemon if none answers there.
pub(crate) async fn address() -> Result<String> {
    if let Some(addr) = crate::wire::default_address() {
        if crate::wire::Wire::reachable(&addr).await {
            return Ok(addr);
        }
    }
    let vs = vs_command().await?;
    // `vs status` starts a daemon when none runs; `vs socket` names its address.
    vs.output(&["status"]).await?;
    match crate::wire::default_address() {
        Some(addr) => Ok(addr),
        None => vs.output(&["socket"]).await.map(|out| out.lines().last().unwrap_or_default().trim().to_string()),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn checksums_are_read_by_asset_name() {
        let sums = format!("{}  vs-v1-x.tar.gz\n{}  vs-v1-y.zip\n", "a".repeat(64), "B".repeat(64));
        assert_eq!(checksum_for(&sums, "vs-v1-y.zip"), Some("b".repeat(64)));
        assert_eq!(checksum_for(&sums, "vs-v1-z.zip"), None);
    }
}
