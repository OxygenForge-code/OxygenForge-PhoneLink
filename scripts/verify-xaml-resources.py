#!/usr/bin/env python3
"""Fails when a XAML file references a StaticResource that the theme does not define.

A missing key does not fail the build: it throws at runtime, when the window is created, and the
app dies before it can report anything. That happened once with PageTitle; this check makes it a
build-time error instead.
"""
import pathlib
import re
import sys

root = pathlib.Path(__file__).resolve().parent.parent
desktop = root / "src" / "PhoneLink.Desktop"
theme = desktop / "Themes" / "OxygenForge.xaml"

defined = set(re.findall(r'x:Key="([^"]+)"', theme.read_text(encoding="utf-8")))

used = {}
for path in desktop.rglob("*.xaml"):
    if "obj" in path.parts or "bin" in path.parts:
        continue
    for key in re.findall(r"\{StaticResource ([^}\s,]+)\}", path.read_text(encoding="utf-8")):
        used.setdefault(key, set()).add(path.name)

missing = {key: files for key, files in used.items() if key not in defined}
if missing:
    print("XAML references resources that do not exist:", file=sys.stderr)
    for key, files in sorted(missing.items()):
        print(f"  {key}  <- {', '.join(sorted(files))}", file=sys.stderr)
    sys.exit(1)

print(f"XAML resources: {len(used)} keys used, all defined in {theme.name}")
