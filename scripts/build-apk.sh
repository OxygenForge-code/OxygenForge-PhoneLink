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

SHIZUKU_DIR="$ROOT/artifacts/third_party/shizuku"
if [ ! -f "$SHIZUKU_DIR/api-classes.jar" ] || [ ! -f "$SHIZUKU_DIR/provider-classes.jar" ] \
    || [ ! -f "$SHIZUKU_DIR/aidl-classes.jar" ] || [ ! -f "$SHIZUKU_DIR/shared-classes.jar" ]; then
    "$ROOT/scripts/fetch-shizuku.sh"
fi
SHIZUKU_API="$SHIZUKU_DIR/api-classes.jar"
SHIZUKU_PROVIDER="$SHIZUKU_DIR/provider-classes.jar"
SHIZUKU_AIDL="$SHIZUKU_DIR/aidl-classes.jar"
SHIZUKU_SHARED="$SHIZUKU_DIR/shared-classes.jar"

echo "==> Compiling shared module"
"$KOTLINC" -classpath "$ANDROID_JAR" -jvm-target 1.8 -d "$WORK/common.jar" \
    "$ROOT"/src/PhoneLink.AndroidCommon/src/main/kotlin/org/oxygenforge/phonelink/*.kt

echo "==> Compiling companion app"
"$KOTLINC" -classpath "$ANDROID_JAR:$WORK/common.jar:$SHIZUKU_API:$SHIZUKU_PROVIDER:$SHIZUKU_AIDL:$SHIZUKU_SHARED" \
    -jvm-target 1.8 -d "$WORK/app.jar" \
    "$SRC"/kotlin/org/oxygenforge/phonelink/app/*.kt

# The shell server is compiled into the APK as well: Shizuku runs it with this APK as CLASSPATH,
# so no separate dex has to be pushed to the device.
echo "==> Compiling shell server (bundled for Shizuku)"
"$KOTLINC" -classpath "$ANDROID_JAR:$WORK/common.jar" -jvm-target 1.8 -d "$WORK/server.jar" \
    "$ROOT"/src/PhoneLink.AndroidServer/src/main/kotlin/org/oxygenforge/phonelink/server/*.kt

echo "==> Dexing"
if ! "$BT/d8" --min-api 26 --lib "$ANDROID_JAR" --output "$WORK/classes" \
    "$WORK/common.jar" "$WORK/app.jar" "$WORK/server.jar" \
    "$SHIZUKU_API" "$SHIZUKU_PROVIDER" "$SHIZUKU_AIDL" "$SHIZUKU_SHARED" \
    "$KOTLIN_STDLIB" > "$WORK/d8.log" 2>&1; then
    echo "error: d8 failed" >&2
    grep -vE "kotlin.Metadata|^[[:space:]]+at |^Caused by|^[[:space:]]+\.\.\." "$WORK/d8.log" | head -40 >&2
    exit 1
fi

echo "==> Verifying dex references"
python3 "$ROOT/scripts/verify-dex-references.py" "$WORK/classes/classes.dex" "$ANDROID_JAR"

# app_process loads only classes.dex from a CLASSPATH archive, so the server must fit in one dex.
if [ -f "$WORK/classes/classes2.dex" ]; then
    echo "error: the APK needed multiple dex files; app_process cannot load the server from it." >&2
    echo "       Split the server out into its own dex (see scripts/build-android-server.sh)." >&2
    exit 1
fi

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
# The manifest is linked by hand instead of merging AAR manifests, so the Shizuku entries are
# checked here: each one has failed at least once, and each failure is silent on the phone.
echo "==> Verifying Shizuku manifest entries"
"$BT/aapt2" dump xmltree "$OUT/OxygenForge.PhoneLink.apk" --file AndroidManifest.xml > "$WORK/manifest.txt" 2>&1
for entry in moe.shizuku.manager.permission.API_V23 moe.shizuku.privileged.api \
             moe.shizuku.client.V3_SUPPORT rikka.shizuku.ShizukuProvider INTERACT_ACROSS_USERS_FULL; do
    if ! grep -q "$entry" "$WORK/manifest.txt"; then
        echo "error: the packaged manifest is missing $entry" >&2
        exit 1
    fi
done
echo "    Shizuku provider, V3 handover, API permission and package visibility present"

echo "==> Wrote $OUT/OxygenForge.PhoneLink.apk"
