#!/usr/bin/env bash
# Verifies the Shizuku command strings on a desktop JVM (no phone needed).
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ANDROID_HOME="${ANDROID_HOME:-$HOME/Android/Sdk}"
API="${API:-34}"
KOTLINC="${KOTLINC:-kotlinc}"
ANDROID_JAR="$ANDROID_HOME/platforms/android-$API/android.jar"
KOTLIN_STDLIB="$(dirname "$(command -v "$KOTLINC")")/../lib/kotlin-stdlib.jar"
WORK="$ROOT/artifacts/build/shizuku-check"

[ -f "$ANDROID_JAR" ] || { echo "error: $ANDROID_JAR not found" >&2; exit 1; }

rm -rf "$WORK" && mkdir -p "$WORK"
echo "==> Compiling the command builders"
"$KOTLINC" -classpath "$ANDROID_JAR" -jvm-target 1.8 -d "$WORK/check.jar" \
    "$ROOT"/src/PhoneLink.AndroidCommon/src/main/kotlin/org/oxygenforge/phonelink/*.kt \
    "$ROOT"/tests/shizuku/ShizukuCommandTest.kt 2>&1 | grep -v "^warning:" || true

echo "==> Running"
java -classpath "$KOTLIN_STDLIB:$WORK/check.jar:$ANDROID_JAR" ShizukuCommandTestKt
