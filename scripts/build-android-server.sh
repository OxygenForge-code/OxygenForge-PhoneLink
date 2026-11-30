#!/usr/bin/env bash
# Builds artifacts/android/server.dex: the ADB-trusted companion that runs through app_process.
#
# Requires: JDK 17+, Kotlin compiler (kotlinc), Android SDK with platform + build-tools.
#   ANDROID_HOME  Android SDK root (default: ~/Android/Sdk)
#   KOTLINC      path to kotlinc (default: kotlinc on PATH)
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ANDROID_HOME="${ANDROID_HOME:-$HOME/Android/Sdk}"
KOTLINC="${KOTLINC:-kotlinc}"
API="${API:-34}"
BUILD_TOOLS="${BUILD_TOOLS:-34.0.0}"

ANDROID_JAR="$ANDROID_HOME/platforms/android-$API/android.jar"
D8="$ANDROID_HOME/build-tools/$BUILD_TOOLS/d8"
OUT="$ROOT/artifacts/android"
WORK="$ROOT/artifacts/build/server"
KOTLIN_STDLIB="$(dirname "$(command -v "$KOTLINC")")/../lib/kotlin-stdlib.jar"

[ -f "$ANDROID_JAR" ] || { echo "error: $ANDROID_JAR not found. Install platforms;android-$API." >&2; exit 1; }
[ -x "$D8" ] || { echo "error: $D8 not found. Install build-tools;$BUILD_TOOLS." >&2; exit 1; }
[ -f "$KOTLIN_STDLIB" ] || { echo "error: kotlin-stdlib.jar not found at $KOTLIN_STDLIB" >&2; exit 1; }

rm -rf "$WORK" && mkdir -p "$WORK/classes" "$OUT"

echo "==> Compiling shared protocol/capture/input module"
"$KOTLINC" -classpath "$ANDROID_JAR" -jvm-target 1.8 \
    -d "$WORK/common.jar" \
    "$ROOT"/src/PhoneLink.AndroidCommon/src/main/kotlin/org/oxygenforge/phonelink/*.kt

echo "==> Compiling app_process server"
"$KOTLINC" -classpath "$ANDROID_JAR:$WORK/common.jar" -jvm-target 1.8 \
    -d "$WORK/server.jar" \
    "$ROOT"/src/PhoneLink.AndroidServer/src/main/kotlin/org/oxygenforge/phonelink/server/*.kt

echo "==> Dexing (single dex, min-api 26)"
if ! "$D8" --min-api 26 --lib "$ANDROID_JAR" --output "$WORK/classes" \
    "$WORK/common.jar" "$WORK/server.jar" "$KOTLIN_STDLIB" > "$WORK/d8.log" 2>&1; then
    echo "error: d8 failed" >&2
    grep -vE "kotlin.Metadata|^[[:space:]]+at |^Caused by" "$WORK/d8.log" | head -40 >&2
    exit 1
fi

cp "$WORK/classes/classes.dex" "$OUT/server.dex"
echo "==> Wrote $OUT/server.dex ($(stat -c%s "$OUT/server.dex" 2>/dev/null || stat -f%z "$OUT/server.dex") bytes)"
