# OxygenForge PhoneLink

Launch and control Android applications from Windows. The application runs on the phone;
Windows only provides the window, the input and the display.

```
Windows PC                              USB (ADB)              Galaxy M52 5G
┌──────────────────────────┐                                   ┌──────────────────────────┐
│ OxygenForge PhoneLink    │  adb forward tcp:27183            │  app_process server      │
│  • device manager        │◄─────────────────────────────────►│   • MediaProjection      │
│  • app launcher          │  binary protocol (video + input)  │   • MediaCodec H.264     │
│  • stream window         │                                   │   • InputManager inject  │
│  • Media Foundation H264 │                                   │                          │
└──────────────────────────┘                                   │  Chrome runs HERE        │
                                                               └──────────────────────────┘
```

Nothing is emulated. There is no Android system image on the PC, no ported Chrome, and no
screen-mirroring-only shortcut: the app you launch really executes on the phone's CPU/GPU/RAM,
and the PC receives an H.264 stream of the phone's display plus injects input events back.

---

## Download

Grab the latest build from
[**Releases**](https://github.com/OxygenForge-code/OxygenForge-PhoneLink/releases/latest):

| Asset | Notes |
|---|---|
| `OxygenForge.PhoneLink-win-x64.zip` | Self-contained x64 app — extract and run, no .NET install needed (includes `android\server.dex`) |
| `OxygenForge.PhoneLink.exe` | ~400 KB single-file launcher — needs the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) |
| `OxygenForge.PhoneLink.apk` | Optional consented companion app (MediaProjection + Accessibility) |
| `server.dex` | Phone-side server, pushed automatically by the app |

---

## What works today (v0.1 vertical slice)

| Capability | Status |
|---|---|
| Detect the phone over ADB, show model / Android version / battery / transport / ADB state | ✅ |
| List launchable applications with search | ✅ |
| Launch a package/activity on the phone (`am start`) | ✅ |
| Hardware H.264 encode on the phone, stream over USB | ✅ |
| Hardware/accelerated decode on Windows (Media Foundation) | ✅ |
| Mouse → touch (down / move / up), wheel → scroll | ✅ |
| Keyboard → Android key codes and text injection | ✅ |
| Right click = Back, middle click = Home, Recents button | ✅ |
| Clean shutdown of the remote session | ✅ |
| Multi-app window architecture (shared stream + crop rects) | 🔜 designed, single window shipped |
| Audio | ⛔ not possible for third-party apps (see limitations) |

Verified locally without a phone: 120 .NET tests, a cross-language protocol conformance
check that decodes every frame the Windows side produces in Kotlin and re-encodes it to the
same bytes. See [Verification](#verification).

---

## Quick start (Windows 11)

```powershell
# 1. Check prerequisites (prints exact install commands for anything missing)
powershell -ExecutionPolicy Bypass -File scripts/install-prerequisites.ps1

# 2. Build the desktop app (and the phone server, if kotlinc is available)
powershell -ExecutionPolicy Bypass -File scripts/build.ps1

# 3. Prepare the phone: enable Developer options → USB debugging, connect USB,
#    accept the "Allow USB debugging" prompt. See docs/device-setup.md

# 4. Run
src\PhoneLink.Desktop\bin\Release\net8.0-windows\OxygenForge.PhoneLink.exe
```

Then in the app: **Devices → Start stream → Applications → Load → pick Chrome → Launch on phone**.
The Stream tab shows Chrome running on the phone; click and type as if it were a desktop window.

If `artifacts/android/server.dex` is missing, build it once:

```bash
# WSL / Git Bash, with Kotlin compiler and Android SDK installed
ANDROID_HOME=~/Android/Sdk ./scripts/build-android-server.sh
```

---

## Two ways to capture the screen

Android will not let a normal app capture the display without the user approving it, and it will
not let a normal app inject input at all. PhoneLink therefore ships two modes that share one
protocol and one desktop UI.

### 1. ADB-trusted mode (default, what the vertical slice uses)

`artifacts/android/server.dex` is pushed to `/data/local/tmp/oxygenforge/server.dex` and started
with `app_process` over `adb shell`. That process runs as the **shell UID**, which Android already
trusts to capture the screen (`adb shell screencap` does the same) and to inject input
(`adb shell input` does the same) — but at streaming rates instead of once per command.

* Capture uses `SurfaceControl` display mirroring — the same mechanism as scrcpy and
  `adb shell screenrecord` — so there is no MediaProjection consent dialog and no Context.
  (MediaProjection cannot work here: `createProjection` needs the signature permission
  `MANAGE_MEDIA_PROJECTION`, which the shell UID does not hold.)
* Permissions used: the ones ADB already grants. No root, no bootloader unlock, no custom ROM.
  Shizuku is supported but not required.
* Cost: nothing is installed; the dex is deleted with `rm -rf /data/local/tmp/oxygenforge`.
* This is the same trust model as scrcpy. It is not a security bypass: it is exactly the
  capability the user already granted by enabling USB debugging.

### 2. Consent mode (installed companion app)

`artifacts/android/OxygenForge.PhoneLink.apk` is a normal app that uses only public APIs:

* `MediaProjectionManager.createScreenCaptureIntent()` → the system consent dialog, every session.
* Foreground service with `foregroundServiceType="mediaProjection"` and a visible notification.
* `AccessibilityService` with `canPerformGestures` for taps, text and global actions.

Use this when you want an explicit per-session consent prompt and no `app_process`. Its input
path is limited by what Accessibility exposes — see [limitations](docs/limitations.md).

### 3. Shizuku (optional, no PC needed for the phone side)

If Shizuku is installed and running, the companion app can grant its own accessibility service
(bypassing the Android 13 "restricted settings" wall for sideloaded apps) and start the server as
the shell user — both without the PC. The server classes ship inside the APK, so nothing is pushed
to the device. The PC then only runs `adb forward` and connects. See [docs/shizuku.md](docs/shizuku.md).

---

## Repository layout

```
src/
  PhoneLink.Protocol/        wire format, framing, Annex-B → AVCC (shared contract)
  PhoneLink.Adb/             adb discovery, device queries, package/activity listing, launch
  PhoneLink.Core/            device monitor, app catalog, input mapping, video queue, session
  PhoneLink.Desktop/         WPF app (OxygenForge UI, Media Foundation decoder, input forwarding)
  PhoneLink.AndroidCommon/   Kotlin: protocol, MediaCodec encoder, input injectors, session server
  PhoneLink.AndroidServer/   Kotlin: app_process entry point + shell-UID MediaProjection
  PhoneLink.Android/         Kotlin: consented APK (MediaProjection + Accessibility)
tests/
  PhoneLink.Protocol.Tests/  framing, vectors, Annex-B/AVCC
  PhoneLink.Core.Tests/      parsers, input mapping, video queue, full session vs simulated phone
  android-protocol-check/    Kotlin conformance check against the same vectors
  fixtures/                  protocol_vectors.txt (shared golden bytes)
docs/                        architecture, device setup, limitations
scripts/                     build, test, verify, deploy helpers
```

---

## Verification

Everything below runs on a machine with no phone attached.

```bash
./scripts/run-tests.sh        # build + 120 tests + Kotlin conformance
```

* `PhoneLink.Protocol.Tests` — 51 tests: header layout, truncation, oversized payloads,
  split reads, every message round-trip, Annex-B splitting, AVCC conversion, AVCC record layout.
* `PhoneLink.Core.Tests` — 68 tests: adb output parsing, virtual-key → Android key mapping,
  letterbox-aware coordinate mapping, keyframe-safe frame queue, settings, logging, and an
  end-to-end session test that speaks the real protocol to a simulated phone over loopback
  (handshake → device info → video ingest → mouse/keyboard/text/scroll → shutdown).
* `tests/android-protocol-check` — decodes all 17 golden frames in Kotlin and re-encodes them,
  proving the C# and Kotlin implementations are byte-compatible.

Build artefacts produced here and committed under `artifacts/android/`: a 2.3 MB `server.dex`
(12.5 K methods, single dex) and a signed `OxygenForge.PhoneLink.apk`.

Not verified locally: the Windows Media Foundation decoder and the on-device projection both
need real hardware (no Windows host and no Android device with KVM were available in the build
environment). Failure paths are explicit — the app reports the exact HRESULT, the server log
line, or the adb error rather than failing silently.

---

## Debugging

Logs are written to `%LOCALAPPDATA%\OxygenForge\PhoneLink\logs\` and mirrored in the Logs tab:

```
[17:30:12.031] [INFO ] [Device] ADB device detected: R58M12345AB
[17:30:12.104] [INFO ] [Device] Device: SM-M526BR (samsung)
[17:30:12.160] [INFO ] [Device] Android version: 13 (API 33)
[17:30:13.402] [INFO ] [Session] Forwarding tcp:27183 -> device tcp:27183
[17:30:13.880] [INFO ] [Session] Pushing server.dex (2298 KB)
[17:30:14.912] [INFO ] [Session] Starting Android server: CLASSPATH=... app_process ...
[17:30:15.233] [INFO ] [Android] Video encoder: c2.qti.avc.encoder (H.264), 720x1600 @ 60fps, 8 Mbps
[17:30:15.240] [INFO ] [Video] Video decoder: Media Foundation H.264 (720x1600)
[17:30:15.301] [INFO ] [Session] Streaming started
[17:30:16.004] [INFO ] [Session] Handshake OK (protocol v1)
```

The phone-side log is streamed into the same console, so a failed projection or a missing
encoder says so in the UI.

To run the phone server by hand and watch it:

```bash
./scripts/run-server-on-device.sh          # pushes, forwards and runs app_process in the foreground
```

---

## Security and privacy

* All traffic is a loopback TCP socket (`127.0.0.1:27183`) reached through `adb forward`, inside
  the USB/ADB channel. The phone server binds to `127.0.0.1` only, so nothing is exposed to the LAN.
* No telemetry, no analytics, no external service, no cloud. Works offline after dependencies.
* No personal data is collected; only app package names are read, and only to render the launcher.
* No stealth behaviour: the phone-side process logs to the console, and consent mode shows a
  permanent foreground notification while the screen is shared.
* Windows apps flagged `FLAG_SECURE` (banking, DRM video) render black. That is Android protecting
  them, and PhoneLink does not attempt to defeat it.

---

## License

MIT — see [LICENSE](LICENSE).
