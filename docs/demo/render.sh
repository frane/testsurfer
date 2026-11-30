#!/usr/bin/env bash
# Render docs/demo/demo.gif and demo.mp4 from docs/demo/demo.tape.
#
# Runs the recording from a cold start: a copy of docs/demo/project in a
# temporary directory, a fresh HOME, and only node on PATH, so npm and
# the vibesurfer download are real. Short paths, since the daemon's
# socket lives under HOME (macOS limits socket paths to 104 bytes).
#
# Usage: docs/demo/render.sh

set -euo pipefail

cd "$(git rev-parse --show-toplevel)"

dir=$(mktemp -d /tmp/tsd.XXXX)
home=$(mktemp -d /tmp/tsh.XXXX)
cp -R docs/demo/project/. "$dir/"

work=$(mktemp -d /tmp/tst.XXXX)
tape="$work/demo.tape"
# vhs applies the tape's PATH to itself too, so it needs ttyd and ffmpeg
# there. Link just those, not their whole directory, which may hold a
# `vs` that would skip the download.
mkdir "$work/bin"
for tool in node ttyd ffmpeg; do
    ln -s "$(command -v "$tool")" "$work/bin/$tool"
done
sed -e "s|__DIR__|$dir|g" -e "s|__HOME__|$home|g" \
    -e "s|__NODE_DIR__|$work/bin:$(dirname "$(command -v node)")|g" \
    docs/demo/demo.tape > "$tape"

vhs "$tape"

# Stop the daemon the recording started; it belongs to this HOME only.
for vs in "$home"/.vibesurfer/bin/*/vs; do
    [[ -x "$vs" ]] && HOME="$home" "$vs" serve --stop || true
done
rm -rf "$dir" "$work"
echo "rendered docs/demo/demo.gif and docs/demo/demo.mp4 (HOME was $home)"
