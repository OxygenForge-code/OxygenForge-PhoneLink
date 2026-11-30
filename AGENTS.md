# Repository notes

OxygenForge PhoneLink: Windows (C#/WPF) client + Android (Kotlin) companion that streams a phone's
display over ADB and forwards input back. The Android app runs on the phone; nothing is emulated.

## Build

```bash
dotnet build OxygenForge.PhoneLink.sln          # desktop, core, protocol, adb, tests
./scripts/build-android-server.sh               # artifacts/android/server.dex (needs kotlinc + SDK)
./scripts/build-apk.sh                          # artifacts/android/OxygenForge.PhoneLink.apk (signed)
./scripts/run-tests.sh                          # all tests + cross-language protocol check
```

`PhoneLink.Desktop` targets `net8.0-windows` with `UseWPF`; it cross-compiles on Linux thanks to
`EnableWindowsTargeting` in `Directory.Build.props`, so the whole solution builds here.

## Conventions

* Wire protocol changes must update `tests/PhoneLink.VectorGen` → regenerate
  `tests/fixtures/protocol_vectors.txt` → the Kotlin checker must still pass. Both sides are tested
  against the same bytes on purpose.
* High-frequency paths (video, input) use binary framing, `ArrayPool`, and no per-frame allocations.
* Never add a dependency that needs the network at runtime; the product works offline.
* Do not add root/Shizuku/system-app requirements. ADB shell UID and user consent are the only
  sanctioned privilege sources; see `docs/limitations.md` before claiming a capability is possible.
* Media Foundation GUIDs are copied from the Windows SDK headers (mfapi.h, mfobjects.h,
  mftransform.h, wmcodecdsp.h). Do not reorder the interop interface members.

## Gotchas

* `ProtocolFrame.Dispose` only returns pooled buffers; `FromOwned` frames must not be returned.
* `Framing.Encode` mirrors `VideoPacketMessage.Flags` into the header flags — keep them in sync.
* The video queue never evicts a key frame while a non-key frame is queued.
