#!/usr/bin/env bash
# Runs the complete local verification suite (no phone required).
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

echo "==> Building the solution"
dotnet build "$ROOT/OxygenForge.PhoneLink.sln" --nologo -v q

echo "==> .NET tests"
dotnet test "$ROOT/OxygenForge.PhoneLink.sln" --nologo

echo "==> Kotlin/.NET protocol conformance"
"$ROOT/scripts/verify-protocol.sh"

echo "==> XAML resource keys"
python3 "$ROOT/scripts/verify-xaml-resources.py"

echo "==> Shizuku command strings"
"$ROOT/scripts/verify-shizuku-commands.sh"
