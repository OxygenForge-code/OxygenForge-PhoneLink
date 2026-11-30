# Limitations, and what was implemented instead

Everything below is a real Android platform restriction, not a shortcut. For each one the closest
legitimate implementation is described, and what the code actually does today.

## 1. Audio capture — not possible for third-party apps

`AudioPlaybackCapture` only receives audio from apps whose media attributes opt in
(`ALLOW_CAPTURE_BY_ALL`), and it needs a `MediaProjection`. Chrome, YouTube, Spotify and most
players set `ALLOW_CAPTURE_BY_NONE`. A shell-UID process can create an `AudioRecord` on the
`REMOTE_SUBMIX` source, but on retail devices that source is reserved for the system and returns
silence or throws.

**Implemented:** the protocol reserves the audio flag and the handshake advertises it, so the
transport is ready. **Not implemented:** no audio is captured, and the app does not pretend
otherwise. The Settings/UI never claim audio works. To get audio you need a rooted device with an
`audio.r_submix` sink, or the app itself must cooperate — both outside this project's rules.

## 2. Two independent live app surfaces — not possible without a system app

`am start --display <id>` only works with a **public** display, and only the system may create one.
`DisplayManager.createVirtualDisplay` from an app creates a private display that other apps cannot be
launched onto. `ActivityOptions.setLaunchDisplayId` from an app is likewise restricted.

**Implemented:** one stream per device, with a per-window crop rectangle and per-window input mapping
(the architecture in `RemoteDisplayController` already separates device size from frame size for
this). App switching raises the target app on the phone.

**Not implemented:** true simultaneous independent surfaces. That would require a system-signed
build, a rooted helper, or Shizuku-assisted `am` — all explicitly out of scope for v1.

## 3. MediaProjection mirrors the whole display, not one app

The consent dialog is all-or-nothing. There is no "capture just Chrome".

**Implemented:** the desktop window crops to the app you launched, and input is scaled to the full
display, so the experience is app-like even though the capture is full-screen.

## 4. Input injection differs by mode

| Capability | ADB-trusted (`app_process`) | Consent APK (Accessibility) |
|---|---|---|
| Tap / click | ✅ real `MotionEvent` | ✅ `dispatchGesture` |
| Live drag / hover | ✅ continuous events | ⚠️ replayed as one gesture on release |
| Two-finger scroll | ✅ | ⚠️ approximated with a vertical swipe |
| Typing | ✅ real `KeyEvent` / `commitText` | ✅ `ACTION_SET_TEXT` on the focused field |
| Gamepad / multitouch chords | ✅ | ❌ |

`InputManager.injectInputEvent` is a hidden API. It works from the shell UID on Android 13 and is the
same mechanism `adb shell input` uses. If reflection is blocked on a future release, the server logs
that it fell back to the `input` shell command, which is slower (a process per event) but correct.

## 5. Accessibility is blocked for sideloaded apps (Android 13+)

Android treats APKs installed outside a store as untrusted and greys out the Accessibility toggle
until the user explicitly allows "restricted settings" for that app. This is an OS policy, and
bypassing it would mean defeating a security control, which this project does not do.

What is implemented instead:

- The default mode does not use Accessibility at all. `server.dex` runs as the shell UID and injects
  input with `InputManager.injectInputEvent`.
- For the consented APK the user has two legitimate routes: allow restricted settings in App info,
  or run `scripts/enable-accessibility.ps1`, which sets `enabled_accessibility_services` over the
  USB debugging connection the user already authorised.

## 6. Shizuku cannot remove `adb forward`

With Shizuku the phone starts the server itself, but the server binds `127.0.0.1` and the PC still
needs `adb forward` to reach it. Listening on the LAN would require a pairing token in the protocol
before the first frame, which is not implemented: an unauthenticated control channel on the local
network would be a worse trade than the cable.

The Shizuku client is also pinned to 13.0.0 because 13.1.x made `Shizuku.newProcess` private.

## 7. Screen rotation and resolution changes

Rotating the phone changes the display size; MediaCodec would need a new surface and the decoder a
new output type. **Implemented:** a key frame is requested after a resize and the decoder
renegotiates its output type on `MF_E_TRANSFORM_STREAM_CHANGE`. **Not implemented:** seamless
rotation mid-stream is not guaranteed; the session may need a restart. Locking the app to portrait
on the phone avoids it entirely.

## 8. `FLAG_SECURE` windows stay black

Banking apps, DRM video and some password fields set `FLAG_SECURE`, which makes SurfaceFlinger
exclude them from any capture. This is intentional OS protection; PhoneLink does not attempt to
defeat it, and never will.

## 9. H.265 is advertised but H.264 is used

The protocol carries a codec field and the phone server can encode HEVC when the device exposes an
encoder, but the Windows decoder path is wired for H.264 (`MFVideoFormat_H264`). HEVC decoding on
Windows needs the HEVC Video Extensions package, which is not guaranteed to be installed.

**Implemented:** H.264 with the in-box Media Foundation decoder — no extra package, hardware
accelerated on every supported GPU.

## 10. No audio/video for the lock screen or during a secure app switch

The virtual display mirror cannot capture the secure keyguard. Expect a black frame while the phone
is locked.

## 11. Wi-Fi transport

`adb connect` / `adb tcpip` would work unchanged because the transport is a loopback TCP socket, but
the first version ships USB only, as requested. The `ConnectionTransport` enum already distinguishes
`Usb`, `TcpIp` and `Emulator`, and the device monitor reports it, so the Wi-Fi toggle is additive.

## 12. The app_process server bootstraps its own Context

A bare `app_process` has no `ActivityThread`, and `ActivityThread.getSystemContext()` is an
instance method, so the server calls the hidden `ActivityThread.systemMain()` first to get a real
system Context for `MediaProjection` and `DisplayManager`. This is the same bootstrap other
app_process tools use and needs no root, but it is the one step that cannot be exercised without a
device: if a vendor build refuses it, the server prints the real exception and exits, and consent
mode (the installed app) remains the supported path.

## 13. Not tested on real hardware in this environment

The build machine had no Windows host and no Android device with `/dev/kvm`, so:

* the Media Foundation decoder compiled and its interop was checked against the Windows SDK headers,
  but it has not been run against a real `IMFTransform`;
* the phone server compiled and dexed, but has not streamed from a real Galaxy M52.

Both paths fail loudly with the actual HRESULT or the actual adb/Android error rather than silently,
and `scripts/run-server-on-device.sh` exists specifically to watch the phone side directly.
