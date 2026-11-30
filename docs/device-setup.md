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

```bash
adb install -r artifacts/android/OxygenForge.PhoneLink.apk
adb forward tcp:27183 tcp:27183
```

1. Open **OxygenForge PhoneLink** on the phone, press **Start capture**, approve the system dialog.
2. Enable the accessibility service: **Accessibility settings → Installed services →
   OxygenForge PhoneLink → On**.
3. In the desktop app set *Settings → Server dex path* to a nonexistent file so it does not try to
   start the app_process server, or simply use `adb forward` and point the app at the same port.

> The desktop app currently drives the ADB-trusted mode end-to-end. The consent-mode APK is built
> and signed and speaks the identical protocol; wiring a UI toggle for it is the next step.

## 6. Troubleshooting

| Symptom | Cause / fix |
|---|---|
| `adb not found` | Install platform-tools, or set the adb path in Settings. `scripts/install-prerequisites.ps1` reports the exact command. |
| `device unauthorized` | Unlock the phone, accept the RSA prompt. |
| `Android server exited with code …` | Read the log above it. Usually a missing dex (rebuild with `scripts/build-android-server.sh`) or the projection was refused. |
| `Could not connect to 127.0.0.1:27183` | `adb forward` failed or the server died. Check `adb forward --list`. |
| Black window, no error | The app uses `FLAG_SECURE` (banking, DRM). Android blocks capture by design. |
| Choppy video | Lower *Settings → Max frame size* to 1280 or bitrate to 4 Mbps; USB 2 hubs are a common bottleneck. |
| No input, video fine | ADB mode: check the log line `Input injection: InputManager.injectInputEvent ready`. Consent mode: the accessibility service is off. |
