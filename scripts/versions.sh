#!/usr/bin/env bash
# Every port carries the same version. `scripts/versions.sh` prints
# each one; `scripts/versions.sh check X.Y.Z` fails unless all equal it;
# `scripts/versions.sh set X.Y.Z` writes it everywhere.
set -euo pipefail
cd "$(dirname "$0")/.."

read_all() {
  printf 'npm\t%s\n' "$(node -p "require('./package.json').version")"
  printf 'rust\t%s\n' "$(sed -n 's/^version = "\(.*\)"/\1/p' rust/Cargo.toml | head -1)"
  printf 'python\t%s\n' "$(sed -n 's/^version = "\(.*\)"/\1/p' python/pyproject.toml | head -1)"
  printf 'ruby\t%s\n' "$(sed -n 's/.*VERSION = "\(.*\)".*/\1/p' ruby/lib/testsurfer/version.rb)"
  printf 'java\t%s\n' "$(perl -0ne 'print $1 if m|<artifactId>testsurfer</artifactId>\s*<version>([^<]*)|' java/pom.xml)"
  printf 'dotnet\t%s\n' "$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' dotnet/Directory.Build.props)"
}

case "${1:-}" in
  "") read_all ;;
  check)
    want="${2:?version}"
    bad=$(read_all | awk -v w="$want" -F'\t' '$2 != w')
    if [ -n "$bad" ]; then
      echo "not at $want:"; echo "$bad"; exit 1
    fi
    ;;
  set)
    v="${2:?version}"
    npm version "$v" --no-git-tag-version --allow-same-version >/dev/null
    perl -0pi -e "s/^version = \"[^\"]*\"/version = \"$v\"/m" rust/Cargo.toml python/pyproject.toml
    perl -pi -e "s/VERSION = \"[^\"]*\"/VERSION = \"$v\"/" ruby/lib/testsurfer/version.rb
    perl -0pi -e "s|(<artifactId>testsurfer</artifactId>\s*<version>)[^<]*|\${1}$v|" java/pom.xml
    perl -pi -e "s|<Version>[^<]*</Version>|<Version>$v</Version>|" dotnet/Directory.Build.props
    (cd rust && cargo update -q -p testsurfer 2>/dev/null || true)
    read_all
    ;;
  *) echo "usage: $0 [check X.Y.Z | set X.Y.Z]" >&2; exit 2 ;;
esac
