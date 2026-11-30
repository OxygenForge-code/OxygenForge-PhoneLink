# Windows applications on the phone

This document covers the second, harder direction: running **Windows** applications on the
phone's own hardware and presenting them on the PC.

## What is not possible

There is no "headless Windows" to download that makes this work.

* Windows 11 ARM64 is licensed, several gigabytes, and still needs its own x86 emulation layer.
* The phone is ARMv8; a Windows `.exe` is x86 or x64. **Something must translate instructions.**
  There is no way around that: the CPU cannot execute the wrong instruction set.

So the honest statement is: a Windows application can run on the phone **through translation**,
not natively. Anyone claiming otherwise is selling an emulator.

## What is possible

Two cooperating pieces:

```
Windows .exe (x86)
      │  Box64      — translates x86/x64 instructions to ARM64
      │  Wine       — reimplements the Win32 API on POSIX
      ▼
Android process → renders its window into a Surface
      ▼
MediaCodec H.264 → USB → PC decoder → a normal desktop window
      ▼
PC mouse/keyboard → injected back into the Wine window
```

The lower half is exactly the pipeline PhoneLink already uses for Android applications. The only
new part is the runtime on the phone.

**Licensing:** Wine is LGPL-2.1, Box64 is MIT, DXVK is zlib. No Microsoft code or licence is
involved, and nothing needs to be redistributed with this project — the runtime is downloaded by
the user.

## What runs on a Galaxy M52 (Snapdragon 778G, 8 GB)

| Class | Examples | Verdict |
|---|---|---|
| Small Win32 tools | 7-Zip, PuTTY, Notepad++, small utilities | Works, near-native speed |
| CPU-heavy tools | WinRAR, IrfanView batch conversion | Works, several times slower than x86 |
| Old games (D3D9/OpenGL) | pre-2010 titles | Works on some devices via DXVK + Turnip |
| Modern browsers | Chrome, Edge, Firefox | Not viable — sandbox and GPU stack |
| Office suites | Microsoft Office, LibreOffice | Not viable — .NET/COM and licensing |
| Creative suites, modern games | Photoshop, AAA titles | Not viable on this SoC |

The list is versioned in `src/PhoneLink.Core/windows-apps.json` and rendered on the **Windows
apps** page. Entries carry a support level:

* `verified` — confirmed running on a real device by this project (currently none);
* `likely` — no GPU path, no sandbox, no .NET stack;
* `experimental` — plausible, unproven;
* `unsupported` — known not to work, with the reason recorded.

## Download policy

The catalog never mirrors vendor binaries. Each entry points at the vendor's own page, and
automatic download requires **both** a pinned `DownloadUrl` and a `Sha256`. An entry without both
is listed but not fetched: downloading an unpinned executable and running it on the user's phone
is not something this project does.

## Status

* Catalog, validation and the PC page: **done**.
* Runtime integration (download, Wine prefix, display server, launching the `.exe`): **not built
  yet**. It needs a real device to iterate on, and it depends on the video pipeline below it
  working first.
