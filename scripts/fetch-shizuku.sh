#!/usr/bin/env bash
# Downloads the Shizuku client API into artifacts/third_party/shizuku (not committed).
#
# Pinned to 13.0.0 on purpose: 13.1.x made Shizuku.newProcess private, and that method is the
# supported way to run a shell command from an app without a PC. The 13.x server still serves it.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
VERSION="${SHIZUKU_VERSION:-13.0.0}"
DEST="$ROOT/artifacts/third_party/shizuku"
BASE="https://repo1.maven.org/maven2/dev/rikka/shizuku"

mkdir -p "$DEST"

for artifact in api provider; do
    jar="$DEST/$artifact-classes.jar"
    if [ -f "$jar" ]; then
        echo "==> Shizuku $artifact $VERSION already present"
        continue
    fi
    echo "==> Fetching Shizuku $artifact $VERSION"
    tmp="$(mktemp -d)"
    curl -fsSL -o "$tmp/$artifact.aar" "$BASE/$artifact/$VERSION/$artifact-$VERSION.aar"
    (cd "$tmp" && unzip -oq "$artifact.aar" classes.jar)
    mv "$tmp/classes.jar" "$jar"
    rm -rf "$tmp"
done

echo "==> Shizuku jars in $DEST"
ls -l "$DEST"/*-classes.jar
