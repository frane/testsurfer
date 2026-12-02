//! Screenshot and snapshot assertions (Playwright's `toHaveScreenshot`
//! and `toMatchSnapshot`), compared as testsurfer for Node compares them:
//! a pixel counts as changed when one of its channels differs by more
//! than `threshold`, and the test fails when more pixels changed than
//! `max_diff_pixels` (or the `max_diff_pixel_ratio` share) allows.
//!
//! Baselines live in `tests/snapshots/` of the crate under test (or
//! `TESTSURFER_SNAPSHOT_DIR`), named `<name>-<platform>.png`. A missing
//! baseline is written and the test fails, as in Playwright;
//! `TESTSURFER_UPDATE_SNAPSHOTS=1` rewrites them all. A failed
//! comparison leaves `<name>-actual.png` and `<name>-diff.png` in
//! `TESTSURFER_OUTPUT_DIR` (default `target/testsurfer-results`).

use std::path::{Path, PathBuf};
use std::time::Duration;

use crate::error::{Error, ErrorKind, Result};

/// Options for screenshot comparisons.
#[derive(Debug, Clone, Default)]
pub struct ScreenshotOptions {
    /// Per-channel difference (0 to 1) a pixel may have and still match. Default 0.2.
    pub threshold: Option<f64>,
    /// Changed pixels allowed. Default 0.
    pub max_diff_pixels: Option<u64>,
    /// Changed pixels allowed, as a share of all pixels (0 to 1). Default 0.
    pub max_diff_pixel_ratio: Option<f64>,
    /// Page screenshots only: the whole scrollable page.
    pub full_page: bool,
    /// How long `to_have_screenshot` retries. Default: the assertion timeout.
    pub timeout: Option<Duration>,
}

/// An RGBA image.
struct Image {
    width: u32,
    height: u32,
    rgba: Vec<u8>,
}

fn decode(png_bytes: &[u8]) -> Result<Image> {
    let bad = |e: &dyn std::fmt::Display| Error::usage(format!("snapshot: not a PNG: {e}"));
    let mut decoder = png::Decoder::new(std::io::Cursor::new(png_bytes));
    decoder.set_transformations(png::Transformations::normalize_to_color8());
    let mut reader = decoder.read_info().map_err(|e| bad(&e))?;
    let size = reader.output_buffer_size().ok_or_else(|| bad(&"too large"))?;
    let mut buf = vec![0; size];
    let info = reader.next_frame(&mut buf).map_err(|e| bad(&e))?;
    buf.truncate(info.buffer_size());
    let rgba = match info.color_type {
        png::ColorType::Rgba => buf,
        png::ColorType::Rgb => buf.as_chunks::<3>().0.iter().flat_map(|p| [p[0], p[1], p[2], 255]).collect(),
        png::ColorType::GrayscaleAlpha => buf.as_chunks::<2>().0.iter().flat_map(|p| [p[0], p[0], p[0], p[1]]).collect(),
        png::ColorType::Grayscale => buf.iter().flat_map(|&g| [g, g, g, 255]).collect(),
        png::ColorType::Indexed => return Err(bad(&"palette left unexpanded")),
    };
    Ok(Image { width: info.width, height: info.height, rgba })
}

fn encode(img: &Image) -> Vec<u8> {
    let mut out = Vec::new();
    let mut enc = png::Encoder::new(&mut out, img.width, img.height);
    enc.set_color(png::ColorType::Rgba);
    enc.set_depth(png::BitDepth::Eight);
    if let Ok(mut w) = enc.write_header() {
        let _ = w.write_image_data(&img.rgba);
    }
    out
}

/// Changed pixels between two same-size images, and the diff image:
/// red where pixels differ, the expected image faded elsewhere.
fn diff(expected: &Image, actual: &Image, threshold: f64) -> (u64, Image) {
    let limit = threshold * 255.0;
    let mut changed = 0u64;
    let mut rgba = Vec::with_capacity(expected.rgba.len());
    for (a, b) in expected.rgba.as_chunks::<4>().0.iter().zip(actual.rgba.as_chunks::<4>().0) {
        let max = a.iter().zip(b).map(|(x, y)| x.abs_diff(*y)).max().unwrap_or(0);
        if f64::from(max) > limit {
            changed += 1;
            rgba.extend_from_slice(&[255, 0, 0, 255]);
        } else {
            let gray = (f64::from(a[0]) + f64::from(a[1]) + f64::from(a[2])) / 3.0;
            #[allow(clippy::cast_possible_truncation, clippy::cast_sign_loss)]
            let faded = (255.0 - (255.0 - gray) * 0.3) as u8;
            rgba.extend_from_slice(&[faded, faded, faded, 255]);
        }
    }
    (changed, Image { width: expected.width, height: expected.height, rgba })
}

fn platform() -> &'static str {
    match std::env::consts::OS {
        "macos" => "darwin",
        "windows" => "win32",
        os => os,
    }
}

fn safe(name: &str) -> String {
    let s: String = name.chars().map(|c| if c.is_ascii_alphanumeric() || "._-".contains(c) { c } else { '-' }).collect();
    let s = s.trim_matches('-');
    if s.is_empty() { "screenshot".into() } else { s.chars().take(100).collect() }
}

fn snapshot_dir() -> PathBuf {
    if let Ok(d) = std::env::var("TESTSURFER_SNAPSHOT_DIR") {
        return d.into();
    }
    std::env::var("CARGO_MANIFEST_DIR").map_or_else(|_| PathBuf::from("snapshots"), |d| Path::new(&d).join("tests").join("snapshots"))
}

fn output_dir() -> PathBuf {
    std::env::var("TESTSURFER_OUTPUT_DIR").map_or_else(
        |_| std::env::var("CARGO_MANIFEST_DIR").map_or_else(|_| PathBuf::from("testsurfer-results"), |d| Path::new(&d).join("target").join("testsurfer-results")),
        PathBuf::from,
    )
}

/// Where the baseline for `name` lives.
#[must_use]
pub fn snapshot_path(name: &str) -> PathBuf {
    let p = Path::new(name);
    let stem = p.file_stem().and_then(|s| s.to_str()).unwrap_or(name);
    let ext = p.extension().and_then(|e| e.to_str()).map_or_else(|| ".png".to_string(), |e| format!(".{e}"));
    snapshot_dir().join(format!("{}-{}{ext}", safe(stem), platform()))
}

fn update_all() -> bool {
    std::env::var("TESTSURFER_UPDATE_SNAPSHOTS").is_ok_and(|v| v == "1" || v == "all")
}

fn write(path: &Path, bytes: &[u8]) -> Result<()> {
    if let Some(dir) = path.parent() {
        std::fs::create_dir_all(dir).map_err(|e| Error::usage(format!("snapshot: {}: {e}", dir.display())))?;
    }
    std::fs::write(path, bytes).map_err(|e| Error::usage(format!("snapshot: {}: {e}", path.display())))
}

/// What one comparison found.
enum Compared {
    Match,
    /// Changed pixels, the pixels allowed, and the diff image.
    Differs(u64, u64, Image),
    /// Expected and actual sizes.
    Size((u32, u32), (u32, u32)),
}

fn compare(expected: &Image, actual_png: &[u8], o: &ScreenshotOptions) -> Result<Compared> {
    let actual = decode(actual_png)?;
    if (actual.width, actual.height) != (expected.width, expected.height) {
        return Ok(Compared::Size((expected.width, expected.height), (actual.width, actual.height)));
    }
    let total = u64::from(expected.width) * u64::from(expected.height);
    #[allow(clippy::cast_possible_truncation, clippy::cast_sign_loss, clippy::cast_precision_loss)]
    let by_ratio = (o.max_diff_pixel_ratio.unwrap_or(0.0) * total as f64).floor() as u64;
    let allowed = o.max_diff_pixels.unwrap_or(0).max(by_ratio);
    let (changed, image) = diff(expected, &actual, o.threshold.unwrap_or(0.2));
    Ok(if changed <= allowed { Compared::Match } else { Compared::Differs(changed, allowed, image) })
}

/// The failure for a comparison that did not match; leaves the actual
/// image and the diff in the output directory.
fn mismatch(what: &str, baseline: &Path, name: &str, actual_png: &[u8], found: Compared) -> Error {
    let out = output_dir();
    let name = Path::new(name).file_stem().and_then(|s| s.to_str()).unwrap_or(name);
    let actual_file = out.join(format!("{}-actual.png", safe(name)));
    let _ = write(&actual_file, actual_png);
    let detail = match found {
        Compared::Match => String::new(),
        Compared::Differs(changed, allowed, image) => {
            let diff_file = out.join(format!("{}-diff.png", safe(name)));
            let _ = write(&diff_file, &encode(&image));
            format!("{changed} pixels differ (allowed {allowed}); diff: {}", diff_file.display())
        }
        Compared::Size((ew, eh), (aw, ah)) => format!("expected an image {ew}px by {eh}px, received {aw}px by {ah}px"),
    };
    Error::new(ErrorKind::Assertion, format!("{what}: {} does not match {}: {detail}; actual: {}", name, baseline.display(), actual_file.display()))
}

/// A missing baseline (or one being updated): write `bytes`. Returns
/// the error that fails the test, or `None` when updating.
fn record_baseline(what: &str, path: &Path, bytes: &[u8]) -> Result<Option<Error>> {
    write(path, bytes)?;
    if update_all() {
        return Ok(None);
    }
    Ok(Some(Error::new(ErrorKind::Assertion, format!("{what}: no baseline; wrote {}. Check it in and run again.", path.display()))))
}

/// `toMatchSnapshot` for bytes: a PNG compares as an image, anything
/// else byte for byte. A missing baseline is written and fails.
pub fn match_snapshot(value: &[u8], name: &str, options: &ScreenshotOptions) -> Result<()> {
    let path = snapshot_path(name);
    if update_all() || !path.exists() {
        return record_baseline("toMatchSnapshot", &path, value)?.map_or(Ok(()), Err);
    }
    let want = std::fs::read(&path).map_err(|e| Error::usage(format!("toMatchSnapshot: {}: {e}", path.display())))?;
    let png_magic = [137u8, 80, 78, 71];
    if value.starts_with(&png_magic) && want.starts_with(&png_magic) {
        let expected = decode(&want)?;
        return match compare(&expected, value, options)? {
            Compared::Match => Ok(()),
            other => Err(mismatch("toMatchSnapshot", &path, name, value, other)),
        };
    }
    if value == want.as_slice() {
        Ok(())
    } else {
        Err(Error::new(ErrorKind::Assertion, format!("toMatchSnapshot: {} differs from the received value.", path.display())))
    }
}

/// `toHaveScreenshot`: capture until it matches the baseline or `budget`
/// runs out. A missing baseline is taken once two captures in a row are
/// identical (animations settled), written, and fails the test.
pub(crate) async fn assert_screenshot<F, Fut>(target: &str, name: &str, options: &ScreenshotOptions, budget: Duration, capture: F) -> Result<()>
where
    F: Fn() -> Fut,
    Fut: std::future::Future<Output = Result<Vec<u8>>>,
{
    const SETTLE: Duration = Duration::from_millis(100);
    let path = snapshot_path(name);
    let deadline = tokio::time::Instant::now() + budget;
    if update_all() || !path.exists() {
        let mut prev = capture().await?;
        while tokio::time::Instant::now() < deadline {
            tokio::time::sleep(SETTLE).await;
            let next = capture().await?;
            if next == prev {
                break;
            }
            prev = next;
        }
        return record_baseline(&format!("{target} toHaveScreenshot"), &path, &prev)?.map_or(Ok(()), Err);
    }
    let want = std::fs::read(&path).map_err(|e| Error::usage(format!("toHaveScreenshot: {}: {e}", path.display())))?;
    let expected = decode(&want)?;
    loop {
        let shot = capture().await?;
        let found = compare(&expected, &shot, options)?;
        if matches!(found, Compared::Match) {
            return Ok(());
        }
        if tokio::time::Instant::now() >= deadline {
            return Err(mismatch(&format!("{target} toHaveScreenshot"), &path, name, &shot, found));
        }
        tokio::time::sleep(SETTLE).await;
    }
}

fn not_negated(negated: bool) -> Result<()> {
    if negated {
        return Err(Error::usage("toHaveScreenshot cannot be negated"));
    }
    Ok(())
}

impl crate::expect::LocatorAssertions {
    /// The element looks like its baseline `name` (see the module docs).
    pub async fn to_have_screenshot(&self, name: &str, options: ScreenshotOptions) -> Result<()> {
        let (locator, budget, negated) = self.parts();
        not_negated(negated)?;
        let budget = options.timeout.unwrap_or(budget);
        assert_screenshot(&locator.to_string(), name, &options, budget, || locator.screenshot()).await
    }
}

impl crate::expect::PageAssertions {
    /// The page looks like its baseline `name` (see the module docs).
    pub async fn to_have_screenshot(&self, name: &str, options: ScreenshotOptions) -> Result<()> {
        let (page, budget, negated) = self.parts();
        not_negated(negated)?;
        let budget = options.timeout.unwrap_or(budget);
        let full = options.full_page;
        assert_screenshot("page", name, &options, budget, || page.screenshot(full)).await
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn solid(w: u32, h: u32, px: [u8; 4]) -> Image {
        Image { width: w, height: h, rgba: px.iter().copied().cycle().take((w * h * 4) as usize).collect() }
    }

    #[test]
    fn png_round_trip_and_diff() {
        let a = solid(4, 2, [10, 20, 30, 255]);
        let back = decode(&encode(&a)).expect("decodes");
        assert_eq!((back.width, back.height), (4, 2));
        assert_eq!(back.rgba, a.rgba);
        let mut b = solid(4, 2, [10, 20, 30, 255]);
        b.rgba[0] = 200;
        assert_eq!(diff(&a, &b, 0.2).0, 1);
        // Within the threshold: 0.2 * 255 = 51.
        b.rgba[0] = 50;
        assert_eq!(diff(&a, &b, 0.2).0, 0);
    }

    #[test]
    fn baselines_are_named_per_platform() {
        let p = snapshot_path("Home Page.png");
        assert!(p.to_string_lossy().ends_with(&format!("Home-Page-{}.png", platform())), "{}", p.display());
    }
}
