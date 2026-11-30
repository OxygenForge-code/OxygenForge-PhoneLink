# Shizuku support (optional)

Shizuku is a small app that keeps a process running as the **shell user** and lends it to apps the
user explicitly approves. PhoneLink uses it for two things:

1. **Granting the accessibility service** on Android 13+, where the toggle is greyed out for
   sideloaded apps ("restricted settings").
2. **Starting the phone-side server as the shell user** without a PC running `adb shell`.

It is optional. The default path (desktop runs `server.dex` through `adb shell app_process`) needs
no Shizuku and no Android permissions at all.

## What Shizuku does and does not change

Shizuku is bootstrapped by ADB once (or by pairing with wireless debugging on Android 11+). It does
not grant anything ADB cannot; it makes that power available to apps later, without a cable.

| Need | ADB shell (default) | Shizuku |
|---|---|---|
| Run code as shell UID | `app_process` from the PC | same, started by the phone |
| Grant `WRITE_SECURE_SETTINGS`-level settings | `settings put secure …` | same, from the phone |
| Works with no PC connected | no | yes |
| Needs the phone to be reachable by `adb forward` | yes | yes (see limits) |

## Setup

1. Install **Shizuku** from the Play Store or its GitHub releases.
2. Start it once:
   - Android 11+: open Shizuku → *Pairing* → wireless debugging pairing, or
   - `adb shell sh /sdcard/Android/data/moe.shizuku.privileged.api/start.sh`
3. Install `OxygenForge.PhoneLink.apk` and open it.
4. Press **Grant Shizuku access** and accept the dialog.

## In the app

| Button | What it runs (shell UID) |
|---|---|
| Grant Shizuku access | `Shizuku.requestPermission` |
| Start server as shell | `CLASSPATH=<apk> app_process /system/bin --nice-name=oxygenforge-server org.oxygenforge.phonelink.server.Server --port=27183 …` |
| Stop shell server | destroys that process |
| Enable accessibility via Shizuku | `settings put secure enabled_accessibility_services '<merged list>'` then `accessibility_enabled 1` |

The server classes are compiled into the APK, so nothing is copied to `/data/local/tmp`; the APK's
own path is used as the classpath. `scripts/verify-shizuku-commands.sh` checks those exact strings
on a desktop JVM.

## On the PC

The phone-side server listens on `127.0.0.1:27183`, so the PC still reaches it through
`adb forward`. Tell the desktop not to start its own server:

*Settings* → uncheck **Run server.dex through app_process** → **Save** → **Start stream**.

If the connection times out, the log now says: *"on the phone press Start capture or, with Shizuku,
Start server as shell"*.

## Manifest requirements

This project links the manifest by hand with `aapt2` instead of merging AAR manifests, so four
pieces that Gradle would normally merge have to be declared explicitly in
`src/PhoneLink.Android/src/main/AndroidManifest.xml`:

| Entry | Why |
|---|---|
| `uses-permission moe.shizuku.manager.permission.API_V23` | Shizuku only answers apps holding it |
| `<queries><package android:name="moe.shizuku.privileged.api"/>` | targetSdk 30+ hides other packages; without it `getPackageInfo` throws and the app reports "not installed" |
| `meta-data moe.shizuku.client.V3_SUPPORT = true` | selects the V3 binder handover; ships in the provider AAR's manifest |
| `provider rikka.shizuku.ShizukuProvider` with authority + `INTERACT_ACROSS_USERS_FULL` | receives the binder |

Each of the first three was missing at some point and each failure is silent on the phone, so
`scripts/build-apk.sh` now greps the packaged manifest and fails the build if one disappears.

## Troubleshooting

| What the app says | What it means |
|---|---|
| *not installed, or hidden from this app* | The binder never arrived and the package is not visible. Press **Shizuku diagnostics**. |
| *installed, but its service is not running* | The package is there, the binder is not. Open Shizuku and press **Start**, or run `adb shell sh /sdcard/Android/data/moe.shizuku.privileged.api/start.sh`. |
| *running, access not granted yet* | Working. Press **Grant Shizuku access**. |
| *ready* | Everything is in place. |

**Shizuku diagnostics** prints the live facts: whether the binder answers, the self-permission, the
Shizuku version and the uid — so a failure names itself instead of showing a generic message.

## Build note

The Shizuku client needs **four** Maven artifacts at runtime: `api`, `provider`, `aidl` and
`shared`. `api` declares the other two as dependencies; leaving them out produces an APK that
installs and launches but dies with `NoClassDefFoundError` as soon as the Shizuku provider
initialises — Android shows that as *"app has a bug and was closed"*. `scripts/fetch-shizuku.sh`
pulls all four, and `scripts/verify-dex-references.py` fails the build if the dex ever references a
class it does not contain.

## Limits

- The server still binds loopback only. Removing `adb forward` needs a LAN listener plus a pairing
  token on the wire; that is not implemented, because exposing an unauthenticated control channel to
  the local network would be worse than the cable.
- The Shizuku client is pinned to **13.0.0**, the last release where `Shizuku.newProcess` is public
  (13.1.x made it private). It talks to a 13.x Shizuku server; if a future server drops the remote
  process transaction, the app reports the failure instead of silently doing nothing.
- Shizuku access is per-app and revocable in the Shizuku app at any time.

## Security

No root, no bootloader unlock, no security bypass. The accessibility service is switched on with the
same `settings put secure` call the PC script performs over the debugging connection you already
authorised, and it leaves any other accessibility service in the list untouched.
