# Architecture

## The constraint that shapes everything

Android does not let one app draw another app's UI into a private surface, and it does not let a
normal app inject input events. There are exactly two legitimate doors into those capabilities:

1. **ADB shell privileges** — what `adb shell screencap` and `adb shell input` use. Available to any
   process started with `app_process` under `adb shell`, because that process runs as the shell UID.
2. **User-granted consent** — `MediaProjection` for the screen, `AccessibilityService` for input.

PhoneLink implements both, behind one protocol, so the desktop side is identical either way.

```
                     ┌──────────────────────────────────────────────┐
                     │            PhoneLink.Protocol (v1)           │
                     │  framing + messages, shared byte-for-byte    │
                     └───────────────┬──────────────┬───────────────┘
                                     │              │
                    ┌────────────────▼───┐   ┌──────▼──────────────────┐
                    │  Windows (C#/.NET) │   │  Android (Kotlin)       │
                    │  PhoneLink.Desktop │   │  AndroidCommon          │
                    └────────────────────┘   └──────┬──────────────────┘
                                                    │
                              ┌─────────────────────┴─────────────────────┐
                              │                                           │
                   ┌──────────▼──────────┐                    ┌───────────▼───────────┐
                   │ AndroidServer        │                    │ Android (APK)         │
                   │ app_process, shell   │                    │ MediaProjection       │
                   │ MediaProjection      │                    │ consent + Accessib.   │
                   │ InputManager inject  │                    │ gestures              │
                   └─────────────────────┘                    └───────────────────────┘
```

## Shizuku: optional, and why it is not the default

Shizuku is a broker, not a new capability. It is itself started by running a shell script over
`adb shell` (or by pairing with wireless debugging) and then keeps a shell-UID process alive and
exposes it to ordinary apps as a binder. Everything it can do, `adb shell` can already do; it makes
that power *convenient for apps that have no PC attached*.

For this project the PC is always attached, and it already speaks ADB, so Shizuku would add an
install step, a bootstrap step that uses ADB anyway, and a dependency — while granting nothing the
desktop cannot do with `app_process` directly. Concretely:

| Need | ADB shell (current) | Shizuku |
|---|---|---|
| Run code as shell UID | `app_process` from the PC | same thing, but started by Shizuku |
| Grant `WRITE_SECURE_SETTINGS` | `settings put secure …` (see `scripts/enable-accessibility.ps1`) | `pm grant …` from the Shizuku shell |
| Screen capture without a consent dialog | `MediaProjection` from the shell UID | identical |
| Works with no PC connected | no | yes |

So Shizuku would not have removed the "restricted settings" wall the user hit: that wall is Android
13's policy for sideloaded apps, and Shizuku's own answer to it (`pm grant`) needs the same one-time
ADB authorisation.

Where it becomes worth the dependency:

- **Phone-side autonomy.** The companion APK could start the shell-privileged server itself with
  `Shizuku.newProcess()`, so the PC only needs a TCP connection and never runs `adb shell`.
- **Wi-Fi without ADB.** Today Wi-Fi transport still needs `adb connect` first, because
  `adb forward` is the only path to the loopback listener. A Shizuku-started server could listen on
  the LAN directly, which then requires a pairing token on the wire.
- **Surviving reboots** without re-running anything from the PC.

None of those change the streaming core: the protocol, the encoder, the decoder and the input path
are transport-agnostic.

**Implemented.** The companion APK can start the server as shell UID through Shizuku
(`ShizukuCommand` + `ShizukuBridge`) and enable its accessibility service without a PC. The server
classes are bundled into the APK so the APK path itself is the classpath; see
[shizuku.md](shizuku.md). From the desktop it is indistinguishable from consent mode, because the
phone-side server is just another process listening on the forwarded port.

## Session lifecycle

```
PC                                                     Phone
│ adb forward tcp:27183 tcp:27183                       │
│ adb shell mkdir + adb push server.dex                 │
│ adb shell CLASSPATH=… app_process / …Server ─────────►│ ServerSocket(127.0.0.1:27183)
│                                                       │ accept()
│ TCP connect 127.0.0.1:27183 ─────────────────────────►│
│ Handshake{version, wantVideo, wantAudio} ────────────►│ validate version
│◄───────────────────────────── HandshakeAck{accepted}  │
│◄────────────────────────────── DeviceInfo{display…}   │
│                                                       │ create MediaProjection
│                                                       │ create VirtualDisplay → encoder surface
│                                                       │ MediaCodec.start()
│◄────────────────────────────── VideoPacket (key frame)│
│◄────────────────────────────── VideoPacket …          │
│ TouchInput / KeyInput / TextInput / ScrollInput ─────►│ InputManager.injectInputEvent
│◄────────────────────────────── Stats{fps, bytes}      │ once per second
│ Control{Shutdown} ───────────────────────────────────►│ stop encoder, release projection, exit
```

A session is one process and one socket. When the PC disconnects, the server exits; a new session
starts a fresh process, which keeps the hardware encoder and the projection token cleanly scoped.

## Wire protocol (v1)

Little-endian, binary, one framing header per message:

```
u16 magic = 0x504C ("LP")   u8 type   u8 flags   u32 payloadLength
```

| Type | Direction | Payload |
|---|---|---|
| `0x30` Handshake | PC → phone | `u32 version, u8 video, u8 audio, u16 reserved` |
| `0x31` HandshakeAck | phone → PC | `u32 version, u8 accepted, u8 reserved, string message` |
| `0x01` DeviceInfo | phone → PC | `u32 version, i32 w, i32 h, i32 dpi, u8 codec, i32 maxFps, u32 bitrate, i32 displayId, string model, string release, i32 sdk, string device` |
| `0x02` VideoPacket | phone → PC | `i64 ptsUs, u32 flags, u32 length, bytes(Annex-B)` |
| `0x10` TouchInput | PC → phone | `u8 action, u8 pointer, u16 buttons, i32 x, i32 y, u16 pressure, u16 reserved` |
| `0x11` KeyInput | PC → phone | `u8 action, u8 repeat, u16 meta, i32 keyCode` |
| `0x12` TextInput | PC → phone | `u16 len, utf8` |
| `0x13` ScrollInput | PC → phone | `i32 x, i32 y, f32 h, f32 v, u32 reserved` |
| `0x14` Control | PC → phone | `u8 command, u8 hasText, string text` |
| `0x20` Log | both | `u16 len, utf8` |
| `0x21` Stats | phone → PC | `u16 fps, u16 reserved, i32 encodeUs, i64 bytes, i32 dropped` |
| `0x7F` Error | phone → PC | `i32 code, string message` |

`flags` mirrors the video flags (`1` key frame, `2` codec config, `4` end of stream) so a reader can
classify a frame without parsing the payload. Strings are `u16` byte length + UTF-8.

`tests/fixtures/protocol_vectors.txt` pins 17 frames. The .NET tests rebuild each frame and compare
bytes; the Kotlin checker decodes the same file and re-encodes it. A change to either implementation
fails on both sides.

## Video path (zero-copy on the phone)

```
SurfaceFlinger → VirtualDisplay surface → MediaCodec (surface input, hardware)
                                        → output buffer (Annex-B) → socket
```

No pixel ever enters the Kotlin heap: the encoder reads directly from the display surface. Only the
compressed bitstream is copied out of the codec buffer to write it to the socket.

On Windows:

```
socket → ArrayPool buffer → Annex-B → AVCC conversion → IMFTransform (H.264 MFT) → NV12 → BGRA
        → WriteableBitmap.WritePixels
```

`VideoFrameQueue` is a bounded queue (3 frames) with two rules that keep latency flat without
breaking the decoder: the oldest frame is evicted when full, and a key frame is never evicted while
a non-key frame is queued (losing one would stall decoding until the next key frame, which is
requested every second).

Rendering is decoupled by a two-buffer hand-off: the decoder writes into buffer A while WPF presents
buffer B. If the UI has not finished the previous frame, the new frame is dropped rather than queued,
so a slow PC degrades frame rate instead of adding latency.

## Input path

Windows virtual keys are mapped to Android key codes (`InputMapper`, unit-tested). Printable
characters go through the text channel so the Android IME and layout decide how they land;
navigation and modifier keys go through the key channel so shortcuts keep their meaning.

Mouse → touch mapping is letterbox-aware (`StreamGeometry`): a click in the black bars is ignored,
and a click on the picture is converted to phone pixels using the device resolution reported in
`DeviceInfo`, not the (downscaled) video resolution.

Injection on the phone:

* **ADB mode** — `InputManager.injectInputEvent` with real `MotionEvent`/`KeyEvent` objects, so
  hover, drag and high-rate movement all work. Falls back to the `input` shell command if the
  reflection path is unavailable, and says so in the log.
* **Consent mode** — `AccessibilityService.dispatchGesture` for taps and (delayed) drags, global
  actions for Back/Home/Recents, `ACTION_SET_TEXT` for typing.

## Multi-app windows (extension path)

Android cannot give a third-party app two independent live app surfaces: `am start --display N`
requires a *public* display, which only the system may create, and MediaProjection mirrors one
display at a time. The honest near-term design, which the code already supports, is:

* one stream per device, many windows;
* each `StreamWindow` owns a crop rectangle in device pixels plus its own input mapping;
* switching an app raises it on the phone (`am start`), and the window keeps its crop.

`RemoteDisplayController` is already sized for this: it exposes `DeviceSize`/`FrameSize` separately,
so a future per-window `CropRect` only changes the presentation and the coordinate mapping. True
parallel app surfaces would need a system-signed app or a rooted/Shizuku-assisted display — that is
documented as out of scope rather than faked.

## Threading model

| Where | What |
|---|---|
| PC: socket reader task | decodes frames, pushes video into the bounded queue |
| PC: socket writer task | drains an unbounded channel of encoded input messages |
| PC: decode task | `Take` → `Submit` → Media Foundation |
| PC: UI thread | `WritePixels`, input capture, bindings |
| Phone: `phonelink-main` looper | server accept loop, MediaCodec callbacks |
| Phone: `phonelink-encoder` looper | MediaCodec output callbacks |
| Phone: session thread | blocking input reads, injection |
| Phone: `phonelink-stats` | 1 Hz stats |

Input never blocks the UI thread: `Send` writes into a channel and returns.

## Component boundaries

| Interface | Purpose |
|---|---|
| `IDeviceLink` | forward / push / shell / launch / start server — implemented by adb, faked in tests |
| `IServerProcess` | long-lived phone-side process with streamed stdout |
| `ProjectionSource` | attach an encoder surface to a virtual display (shell or consent implementation) |
| `InputInjector` | inject touch/key/text/scroll (InputManager or Accessibility implementation) |
| `IProtocolMessage` | one message type, encode/decode in both languages |
