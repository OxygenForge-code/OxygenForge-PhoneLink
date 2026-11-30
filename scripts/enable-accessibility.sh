#!/usr/bin/env bash
# Enables (or disables) the OxygenForge PhoneLink accessibility service over ADB.
#
# Why this exists: Android 13+ blocks the Accessibility toggle for apps installed outside a
# store ("restricted settings"). The shell UID already holds WRITE_SECURE_SETTINGS, so the
# same switch can be flipped over the USB debugging connection you already approved.
#
# Usage:  ./scripts/enable-accessibility.sh [--disable] [-s SERIAL] [--adb PATH]
set -euo pipefail

PACKAGE="org.oxygenforge.phonelink.app"
SERVICE="$PACKAGE/$PACKAGE.PhoneLinkAccessibilityService"
ADB=""
SERIAL=""
MODE="enable"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --disable) MODE="disable"; shift ;;
    -s) SERIAL="$2"; shift 2 ;;
    --adb) ADB="$2"; shift 2 ;;
    -h|--help) sed -n '2,9p' "$0"; exit 0 ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done

if [[ -z "$ADB" ]]; then
  for candidate in \
    "${ANDROID_HOME:-}/platform-tools/adb" \
    "${ANDROID_SDK_ROOT:-}/platform-tools/adb" \
    "$HOME/Android/Sdk/platform-tools/adb" \
    "$HOME/Library/Android/sdk/platform-tools/adb"; do
    if [[ -x "$candidate" ]]; then ADB="$candidate"; break; fi
  done
fi
[[ -z "$ADB" ]] && ADB="$(command -v adb || true)"
[[ -z "$ADB" ]] && { echo "adb not found. Install platform-tools or pass --adb PATH." >&2; exit 1; }

adb_run() {
  if [[ -n "$SERIAL" ]]; then "$ADB" -s "$SERIAL" "$@"; else "$ADB" "$@"; fi
}

if ! adb_run shell pm list packages 2>/dev/null | grep -qx "package:$PACKAGE"; then
  echo "$PACKAGE is not installed. Install artifacts/android/OxygenForge.PhoneLink.apk first." >&2
  exit 1
fi

current="$(adb_run shell settings get secure enabled_accessibility_services | tr -d '\r' | tr -d '\n')"
[[ "$current" == "null" ]] && current=""

# Split on ':' and drop our component, then re-add it unless we are disabling.
filtered=""
IFS=':' read -r -a parts <<< "$current"
for part in "${parts[@]}"; do
  [[ -z "$part" || "$part" == "$SERVICE" ]] && continue
  filtered="${filtered:+$filtered:}$part"
done

if [[ "$MODE" == "enable" ]]; then
  new_value="${filtered:+$filtered:}$SERVICE"
else
  new_value="$filtered"
fi

if [[ -n "$new_value" ]]; then
  adb_run shell settings put secure enabled_accessibility_services "$new_value"
else
  adb_run shell settings delete secure enabled_accessibility_services >/dev/null
fi

if [[ "$MODE" == "enable" ]]; then
  adb_run shell settings put secure accessibility_enabled 1
  echo "Enabled: $SERVICE"
else
  echo "Disabled: $SERVICE"
fi

echo "Now active: $(adb_run shell settings get secure enabled_accessibility_services | tr -d '\r')"
echo
echo "Verify in Settings > Accessibility > Installed apps, or check the app's Logs tab."
