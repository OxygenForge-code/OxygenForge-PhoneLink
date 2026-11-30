#!/usr/bin/env bash
# Pushes the ADB-trusted server to a connected phone and runs it in the foreground so its log
# is visible. Useful for checking projection and input injection without the desktop app.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DEX="$ROOT/artifacts/android/server.dex"
SERIAL="${1:-}"
PORT="${PORT:-27183}"

[ -f "$DEX" ] || { echo "error: $DEX missing. Run scripts/build-android-server.sh first." >&2; exit 1; }

ADB_ARGS=()
if [ -n "$SERIAL" ]; then ADB_ARGS=(-s "$SERIAL"); fi

echo "==> Pushing server.dex"
adb "${ADB_ARGS[@]}" shell mkdir -p /data/local/tmp/oxygenforge
adb "${ADB_ARGS[@]}" push "$DEX" /data/local/tmp/oxygenforge/server.dex

echo "==> Forwarding tcp:$PORT"
adb "${ADB_ARGS[@]}" forward "tcp:$PORT" "tcp:$PORT"

echo "==> Starting server (Ctrl+C to stop)"
adb "${ADB_ARGS[@]}" shell "CLASSPATH=/data/local/tmp/oxygenforge/server.dex app_process / org.oxygenforge.phonelink.server.Server --port=$PORT --log=verbose"
