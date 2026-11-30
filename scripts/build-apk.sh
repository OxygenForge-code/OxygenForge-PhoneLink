#!/usr/bin/env bash
# Builds and signs artifacts/android/OxygenForge.PhoneLink.apk (consented companion app).
# Uses the Android SDK command line tools directly so no Gradle download is needed.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ANDROID_HOME="${ANDROID_HOME:-$HOME/Android/Sdk}"
KOTLINC="${KOTLINC:-kotlinc}"
API="${API:-34}"
BUILD_TOOLS="${BUILD_TOOLS:-34.0.0}"

ANDROID_JAR="$ANDROID_HOME/platforms/android-$API/android.jar"
BT="$ANDROID_HOME/build-tools/$BUILD_TOOLS"
OUT="$ROOT/artifacts/android"
WORK="$ROOT/artifacts/build/apk"
KOTLIN_STDLIB="$(dirname "$(command -v "$KOTLINC")")/../lib/kotlin-stdlib.jar"
SRC="$ROOT/src/PhoneLink.Android/src/main"

rm -rf "$WORK" && mkdir -p "$WORK/classes" "$WORK/res" "$OUT"

echo "==> Compiling shared module"
"$KOTLINC" -classpath "$ANDROID_JAR" -jvm-target 1.8 -d "$WORK/common.jar" \
    "$ROOT"/src/PhoneLink.AndroidCommon/src/main/kotlin/org/oxygenforge/phonelink/*.kt

echo "==> Compiling companion app"
"$KOTLINC" -classpath "$ANDROID_JAR:$WORK/common.jar" -jvm-target 1.8 -d "$WORK/app.jar" \
    "$SRC"/kotlin/org/oxygenforge/phonelink/app/*.kt

echo "==> Dexing"
"$BT/d8" --min-api 26 --lib "$ANDROID_JAR" --output "$WORK/classes" \
    "$WORK/common.jar" "$WORK/app.jar" "$KOTLIN_STDLIB" 2>&1 | grep -v "kotlin.Metadata" || true

echo "==> Packaging resources and manifest"
"$BT/aapt2" compile --dir "$SRC/res" -o "$WORK/res/resources.zip"
"$BT/aapt2" link -o "$WORK/unsigned.apk" -I "$ANDROID_JAR" \
    --manifest "$SRC/AndroidManifest.xml" \
    --min-sdk-version 26 --target-sdk-version 34 \
    "$WORK/res/resources.zip"

(cd "$WORK/classes" && zip -q "$WORK/unsigned.apk" classes.dex)

echo "==> Aligning and signing"
"$BT/zipalign" -f 4 "$WORK/unsigned.apk" "$WORK/aligned.apk"
KEYSTORE="$OUT/debug.keystore"
if [ ! -f "$KEYSTORE" ]; then
    keytool -genkeypair -keystore "$KEYSTORE" -storepass android -keypass android \
        -alias androiddebugkey -keyalg RSA -keysize 2048 -validity 10000 \
        -dname "CN=OxygenForge Debug,O=OxygenForge,C=US" >/dev/null 2>&1
fi
"$BT/apksigner" sign --ks "$KEYSTORE" --ks-pass pass:android --key-pass pass:android \
    --out "$OUT/OxygenForge.PhoneLink.apk" "$WORK/aligned.apk"
"$BT/apksigner" verify --print-certs "$OUT/OxygenForge.PhoneLink.apk" | head -3
echo "==> Wrote $OUT/OxygenForge.PhoneLink.apk"
