#!/usr/bin/env python3
"""Fails the build when the dex references a class that is not in it and not in android.jar.

This is the check that would have caught the Shizuku provider crash: rikka.shizuku.Shizuku
references moe.shizuku.server.IShizukuService, which lives in a separate artifact. d8 does not
resolve references, so the APK built fine and the process died at startup with
"NoClassDefFoundError" and Android's "app has a bug and was closed" dialog.
"""
import struct
import sys
import zipfile

ALLOWED_PREFIXES = (
    "Landroid/", "Ljava/", "Ljavax/", "Ljavax/", "Ljdk/", "Lsun/", "Lcom/sun/",
    "Ldalvik/", "Llibcore/", "Lorg/w3c/", "Lorg/xml/", "Lorg/jsan/", "Lorg/apache/",
    "Lorg/jetbrains/", "Lkotlin/", "Lkotlinx/",
)
# Annotation-only: retention CLASS, so a missing one is harmless at runtime.
IGNORABLE_PREFIXES = ("Landroidx/",)


def uleb(data, offset):
    result = 0
    shift = 0
    while True:
        byte = data[offset]
        offset += 1
        result |= (byte & 0x7F) << shift
        if byte & 0x80 == 0:
            return result, offset
        shift += 7


def read_string(data, string_ids_off, index):
    offset = struct.unpack_from("<I", data, string_ids_off + index * 4)[0]
    _, offset = uleb(data, offset)  # utf16 length
    end = data.index(b"\0", offset)
    return data[offset:end].decode("utf-8", "replace")


def type_descriptors(data, string_ids_off, type_ids_off, count):
    result = []
    for i in range(count):
        string_index = struct.unpack_from("<I", data, type_ids_off + i * 4)[0]
        result.append(read_string(data, string_ids_off, string_index))
    return result


def main():
    if len(sys.argv) != 3:
        print("usage: verify-dex-references.py <classes.dex> <android.jar>", file=sys.stderr)
        return 2
    dex_path, android_jar = sys.argv[1], sys.argv[2]
    data = open(dex_path, "rb").read()
    if data[:4] != b"dex\n":
        print("error: %s is not a dex file" % dex_path, file=sys.stderr)
        return 2

    string_ids_size = struct.unpack_from("<I", data, 0x38)[0]
    string_ids_off = struct.unpack_from("<I", data, 0x3C)[0]
    type_ids_size = struct.unpack_from("<I", data, 0x40)[0]
    type_ids_off = struct.unpack_from("<I", data, 0x44)[0]
    class_defs_size = struct.unpack_from("<I", data, 0x60)[0]
    class_defs_off = struct.unpack_from("<I", data, 0x64)[0]
    if string_ids_size == 0:
        print("error: empty dex", file=sys.stderr)
        return 2

    types = type_descriptors(data, string_ids_off, type_ids_off, type_ids_size)
    defined = set()
    for i in range(class_defs_size):
        class_index = struct.unpack_from("<I", data, class_defs_off + i * 32)[0]
        defined.add(types[class_index])

    with zipfile.ZipFile(android_jar) as archive:
        platform = {"L" + name[:-6] + ";" for name in archive.namelist() if name.endswith(".class")}

    def strip_array(descriptor):
        while descriptor.startswith("["):
            descriptor = descriptor[1:]
        return descriptor

    missing = set()
    ignorable = set()
    for raw in types:
        descriptor = strip_array(raw)
        if not descriptor.startswith("L") or descriptor in defined or descriptor in platform:
            continue
        if descriptor.startswith(ALLOWED_PREFIXES):
            continue
        if descriptor.startswith(IGNORABLE_PREFIXES):
            ignorable.add(descriptor)
            continue
        missing.add(descriptor)

    for descriptor in sorted(ignorable):
        print("  note: %s is annotation-only" % descriptor)
    if missing:
        print("error: %d class(es) referenced but neither defined nor in android.jar:" % len(missing))
        for descriptor in sorted(missing)[:30]:
            print("  " + descriptor)
        return 1
    print("Dex references: %d types, %d defined, none unresolved" % (len(types), len(defined)))
    return 0


if __name__ == "__main__":
    sys.exit(main())
