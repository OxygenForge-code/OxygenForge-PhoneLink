#!/usr/bin/env bash
# Verifies that the .NET and Kotlin implementations of the wire protocol agree byte-for-byte.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
KOTLINC="${KOTLINC:-kotlinc}"
WORK="$ROOT/artifacts/build/protocol"
FIXTURE="$ROOT/tests/fixtures/protocol_vectors.txt"

mkdir -p "$WORK"
echo "==> .NET side: encode every vector and compare with the fixture"
dotnet test "$ROOT/tests/PhoneLink.Protocol.Tests" --nologo --filter "FullyQualifiedName~ProtocolVectorTests" | tail -3

echo "==> Kotlin side: decode every vector, re-encode, compare with the fixture"
"$KOTLINC" "$ROOT/src/PhoneLink.AndroidCommon/src/main/kotlin/org/oxygenforge/phonelink/Protocol.kt" \
    "$ROOT/tests/android-protocol-check/ProtocolCheck.kt" \
    -include-runtime -jvm-target 1.8 -d "$WORK/protocolcheck.jar" 2>&1 | grep -E "error" || true
java -jar "$WORK/protocolcheck.jar" "$FIXTURE"
