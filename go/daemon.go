package testsurfer

// Finding, fetching and starting the vibesurfer daemon.
//
// testsurfer uses, in order: the binary TESTSURFER_VS names, `vs` on the
// PATH, or the release this package pins, cached under
// ~/.vibesurfer/bin/<version> (where `npx vibesurfer` caches it too) and
// downloaded there on first use with its checksum verified. `vs status`
// starts the daemon when none runs.

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"time"
)

// PinnedVibesurfer is the vibesurfer release this testsurfer is built
// and tested against.
const PinnedVibesurfer = "0.3.5"

const vibesurferRepo = "frane/vibesurfer"

// startTimeout allows a cold daemon and its web engine on a slow runner.
const startTimeout = 180 * time.Second

type vsCommand struct {
	program string
	pre     []string
}

// output runs `vs <args>` and returns its trimmed stdout.
func (v vsCommand) output(args ...string) (string, error) {
	ctx, cancel := context.WithTimeout(context.Background(), startTimeout)
	defer cancel()
	cmd := exec.CommandContext(ctx, v.program, append(append([]string{}, v.pre...), args...)...)
	var stdout, stderr bytes.Buffer
	cmd.Stdout, cmd.Stderr = &stdout, &stderr
	if err := cmd.Run(); err != nil {
		return "", newError(KindConnection, "`%s %s` failed (%v): %s%s", v.program, strings.Join(args, " "), err,
			strings.TrimSpace(stdout.String()), strings.TrimSpace(stderr.String()))
	}
	return strings.TrimSpace(stdout.String()), nil
}

func binName() string {
	if runtime.GOOS == "windows" {
		return "vs.exe"
	}
	return "vs"
}

// findVs returns the vs binary to use, fetching the pinned release if
// nothing else is there.
func findVs() (vsCommand, error) {
	if v := strings.Fields(os.Getenv("TESTSURFER_VS")); len(v) > 0 {
		return vsCommand{program: v[0], pre: v[1:]}, nil
	}
	if p, err := exec.LookPath("vs"); err == nil {
		return vsCommand{program: p}, nil
	}
	home, err := os.UserHomeDir()
	if err != nil {
		return vsCommand{}, newError(KindConnection, "no home directory: %v", err)
	}
	cached := filepath.Join(home, ".vibesurfer", "bin", PinnedVibesurfer, binName())
	if _, err := os.Stat(cached); err != nil {
		if err := download(cached); err != nil {
			return vsCommand{}, err
		}
	}
	return vsCommand{program: cached}, nil
}

// releaseTarget is the release asset for this platform: target triple
// and archive extension.
func releaseTarget() (string, string, error) {
	switch runtime.GOOS + "/" + runtime.GOARCH {
	case "darwin/arm64":
		return "aarch64-apple-darwin", "tar.gz", nil
	case "darwin/amd64":
		return "x86_64-apple-darwin", "tar.gz", nil
	case "linux/amd64":
		return "x86_64-unknown-linux-gnu", "tar.gz", nil
	case "windows/amd64":
		return "x86_64-pc-windows-msvc", "zip", nil
	}
	return "", "", newError(KindConnection,
		"no prebuilt vibesurfer binary for %s/%s; install it with `cargo install vibesurfer` and put `vs` on the PATH",
		runtime.GOOS, runtime.GOARCH)
}

// download fetches the pinned release into dest, checked against the
// release's checksums.txt. It uses the system's curl and tar, which
// macOS, Linux and Windows 10+ all ship.
func download(dest string) error {
	triple, ext, err := releaseTarget()
	if err != nil {
		return err
	}
	tag := "v" + PinnedVibesurfer
	asset := fmt.Sprintf("vs-%s-%s.%s", tag, triple, ext)
	base := fmt.Sprintf("https://github.com/%s/releases/download/%s", vibesurferRepo, tag)
	fmt.Fprintf(os.Stderr, "testsurfer: fetching vibesurfer %s (%s, first run)\n", PinnedVibesurfer, asset)

	tmp, err := os.MkdirTemp("", "testsurfer-vs-")
	if err != nil {
		return newError(KindConnection, "temp dir: %v", err)
	}
	defer os.RemoveAll(tmp)
	archive := filepath.Join(tmp, asset)
	sums := filepath.Join(tmp, "checksums.txt")
	if err := curl(base+"/"+asset, archive); err != nil {
		return err
	}
	if err := curl(base+"/checksums.txt", sums); err != nil {
		return err
	}
	sumText, err := os.ReadFile(sums)
	if err != nil {
		return newError(KindConnection, "reading checksums: %v", err)
	}
	want := checksumFor(string(sumText), asset)
	if want == "" {
		return newError(KindConnection, "%s is not listed in the release's checksums.txt", asset)
	}
	data, err := os.ReadFile(archive)
	if err != nil {
		return newError(KindConnection, "reading %s: %v", asset, err)
	}
	sum := sha256.Sum256(data)
	if got := hex.EncodeToString(sum[:]); got != want {
		return newError(KindConnection, "checksum mismatch for %s: got %s, want %s", asset, got, want)
	}
	// bsdtar (macOS, Windows) unpacks both archive kinds; GNU tar (Linux) the .tar.gz.
	tar := "tar"
	if runtime.GOOS == "windows" {
		root := os.Getenv("SystemRoot")
		if root == "" {
			root = `C:\Windows`
		}
		tar = filepath.Join(root, "System32", "tar.exe")
	}
	if out, err := exec.Command(tar, "-xf", archive, "-C", tmp).CombinedOutput(); err != nil {
		return newError(KindConnection, "unpacking %s failed (%v): %s", asset, err, out)
	}
	if err := os.MkdirAll(filepath.Dir(dest), 0o755); err != nil {
		return newError(KindConnection, "creating %s: %v", filepath.Dir(dest), err)
	}
	bin, err := os.ReadFile(filepath.Join(tmp, binName()))
	if err != nil {
		return newError(KindConnection, "unpacked archive has no %s: %v", binName(), err)
	}
	if err := os.WriteFile(dest, bin, 0o755); err != nil {
		return newError(KindConnection, "writing %s: %v", dest, err)
	}
	return nil
}

func curl(url, to string) error {
	out, err := exec.Command("curl", "-fsSL", "--retry", "3", "-o", to, url).CombinedOutput()
	if err != nil {
		return newError(KindConnection, "fetching %s failed (%v): %s; install vibesurfer yourself (`cargo install vibesurfer`) and put `vs` on the PATH", url, err, out)
	}
	return nil
}

// checksumFor is the checksum checksums.txt lists for asset
// (`<sha256>  <asset>` lines), lowercased, or "".
func checksumFor(sums, asset string) string {
	for _, l := range strings.Split(sums, "\n") {
		f := strings.Fields(l)
		if len(f) >= 2 && f[1] == asset && len(f[0]) == 64 {
			return strings.ToLower(f[0])
		}
	}
	return ""
}

// daemonAddress is the daemon's address, starting the daemon if none
// answers there.
func daemonAddress() (string, error) {
	if addr := defaultAddress(); addr != "" && reachable(addr) {
		return addr, nil
	}
	vs, err := findVs()
	if err != nil {
		return "", err
	}
	// `vs status` starts a daemon when none runs; `vs socket` names its address.
	if _, err := vs.output("status"); err != nil {
		return "", err
	}
	if addr := defaultAddress(); addr != "" {
		return addr, nil
	}
	out, err := vs.output("socket")
	if err != nil {
		return "", err
	}
	lines := strings.Split(out, "\n")
	return strings.TrimSpace(lines[len(lines)-1]), nil
}
