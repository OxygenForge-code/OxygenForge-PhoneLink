# Device setup — Samsung Galaxy M52 5G (SM-M526BR/DS)

Target: Android 13, 8 GB RAM, Snapdragon 778G. No root, no bootloader unlock, no custom ROM.

## 1. Enable Developer options

1. Settings → About phone → Software information.
2. Tap **Build number** seven times.
3. Settings → Developer options → turn on **USB debugging**.

Optional but recommended on Samsung: Developer options → **Disable adb authorization timeout**,
so the phone does not re-prompt in the middle of a session.

## 2. Connect

1. Plug the phone into the PC with a **data** USB cable (many charge-only cables fail silently).
2. On the phone, pull down the notification shade, tap the USB notification and choose
   **File transfer / Android Auto** (not "Charging only"). ADB works on most Samsung devices even
   in charging mode, but file transfer avoids surprises.
3. Accept **Allow USB debugging?** and tick *Always allow from this computer*.

Verify from Windows:

```powershell
adb devices -l
# R58M12345AB   device product:m52xqxx model:SM_M526BR device:m52xq transport_id:3
```

If the state says `unauthorized`, unlock the phone and accept the prompt.
If it says `offline`, run `adb kill-server` and replug.

## 3. Start the desktop app

```
src\PhoneLink.Desktop\bin\Release\net8.0-windows\OxygenForge.PhoneLink.exe
```

The Devices tab should show `SM-M526BR`, Android 13 (API 33), battery percentage and `USB`.
The Logs tab shows the same information with timestamps.

Press **Start stream**. The first run pushes `server.dex` (~2.3 MB, one second over USB) and starts
the capture process. Expect these log lines:

```
[Session] Forwarding tcp:27183 -> device tcp:27183
[Session] Pushing server.dex
[Session] Starting Android server: CLASSPATH=/data/local/tmp/oxygenforge/server.dex app_process …
[Android] Video encoder: c2.qti.avc.encoder (H.264), 720x1600 @ 60fps, 8 Mbps
[Android] Virtual display created: 720x1600 @300dpi (mirroring default display)
[Video] Video decoder: Media Foundation H.264 (720x1600)
[Session] Streaming started
```

Then **Applications → Load → Chrome → Launch on phone**.

## 4. Using the stream

| Input | Result |
|---|---|
| Left click | tap |
| Left drag | drag (ADB mode is live; consent mode replays on release) |
| Wheel | scroll |
| Right click | Back |
| Middle click | Home |
| Recents button (toolbar) | App switcher |
| Keyboard | text and shortcuts |

Click the video surface once to give it focus before typing.

## 5. Consent mode (optional)

The default mode runs `server.dex` through `app_process` and needs **no** Android runtime
permissions at all. Use consent mode only if you prefer an ordinary installed app, for example on a
device where `app_process` is restricted.

```bash
adb install -r artifacts/android/OxygenForge.PhoneLink.apk
```

1. Open **OxygenForge PhoneLink** on the phone, press **Start capture**, approve the system
   screen-capture dialog. The app then listens on `127.0.0.1:27183`.
2. In the desktop app open *Settings* and **uncheck**
   *Run server.dex through app_process (recommended)*, then press **Save**.
3. Press **Start stream**. The desktop only runs `adb forward` and connects to the phone app.

### Accessibility on Android 13 and newer

Android blocks the Accessibility toggle for apps installed outside a store. Settings shows
*"Restricted setting — for your security, this app is not allowed to use accessibility"* and the
toggle stays greyed out. This is an OS policy for sideloaded apps, not a property of this app, and
it cannot be removed by signing differently.

Two legitimate ways to turn the service on:

**A. Allow restricted settings (manual, once per app)**

1. Settings → Apps → **OxygenForge PhoneLink** → three-dot menu → **Allow restricted settings**.
2. Settings → Accessibility → Installed apps → **OxygenForge PhoneLink** → **On**.

On Android 14 the three-dot entry only appears after you first try to enable the service and the
system blocks it, so attempt the toggle once, dismiss the warning, then look for the menu.

**B. Enable it over ADB (script, uses the debugging permission you already granted)**

```powershell
scripts\enable-accessibility.ps1            # Windows PowerShell
```

```bash
scripts/enable-accessibility.sh              # Linux / macOS / Git Bash
```

The shell UID holds `WRITE_SECURE_SETTINGS`, so this sets
`enabled_accessibility_services` directly, preserving any other service already in the list.
Reversible with `-Disable` / `--disable`. No root and no security bypass: it is the same trust
level as `adb shell input`, which the ADB-trusted mode relies on anyway.

**C. Through Shizuku, from the phone (no PC needed)**

Install and start Shizuku, then in the companion app press *Grant Shizuku access* followed by
*Enable accessibility via Shizuku*. The same app can start the phone-side server as the shell user.
See [shizuku.md](shizuku.md).

## 6. Troubleshooting

| Symptom | Cause / fix |
|---|---|
| `adb not found` | Install platform-tools, or set the adb path in Settings. `scripts/install-prerequisites.ps1` reports the exact command. |
| `device unauthorized` | Unlock the phone, accept the RSA prompt. |
| `Android server exited with code …` | Read the log above it. Usually a missing dex (rebuild with `scripts/build-android-server.sh`) or the projection was refused. |
| `Could not connect to 127.0.0.1:27183` | `adb forward` failed or the server died. Check `adb forward --list`. |
| Black window, no error | The app uses `FLAG_SECURE` (banking, DRM). Android blocks capture by design. |
| Choppy video | Lower *Settings → Max frame size* to 1280 or bitrate to 4 Mbps; USB 2 hubs are a common bottleneck. |
| No input, video fine | ADB mode: check the log line `Input injection: InputManager.injectInputEvent ready`. Consent mode: the accessibility service is off — see *Accessibility on Android 13 and newer*. |
| Accessibility toggle is greyed out | Android 13+ restricted settings for sideloaded apps. Allow restricted settings in App info, or run `scripts/enable-accessibility.ps1`. |
| Consent mode: `Could not connect to 127.0.0.1:27183` | The phone app is not capturing yet. Open it, press *Start capture*, accept the prompt, then press *Start stream* again. |
