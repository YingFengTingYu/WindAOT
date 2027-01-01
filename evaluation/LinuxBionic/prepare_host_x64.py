"""Fetch the pinned AOSP LinuxBionic host SDK and derive its linker script.

This is a validation fixture, not the Android NDK or a WindAOT runtime pack.
Do not mix CRT/library files from different AOSP revisions.
"""
import argparse
import base64
from collections import Counter
import hashlib
from pathlib import Path
import struct
import subprocess
import tempfile
import urllib.request

REV = '8aeb37cca394ce39c1311744c60960cbd466aa77'  # android-15.0.0_r1
BASE = ('https://android.googlesource.com/platform/prebuilts/runtime/+/' + REV +
        '/mainline/runtime/sdk/linux_bionic/x86_64/lib/')
SHA256 = {
    'libc.so': '9539b0edd09862433cb3179cc104e71de78a3e9adfc929d01618739a44b9ea30',
    'libm.so': 'e51c26f0ec075535f1b2cfe441e487083c855ae949550f75de143e574459fe7a',
    'libdl.so': '84a2cccb9447030c55af9a5b3b82f125adda2daf715bc20fc2b7eac8972a1dd8',
    'libdl_android.so': '3aa268e66e2903c7b33a24c9ec347ad905c3121b689101616ead61747f9e4db5',
    'crtbegin_dynamic.o': 'be464525481c6d13e90a5744ee87e5f8ef31003cd9334cd6e0d64d825304e7ba',
    'crtend_android.o': '4febe7d5d0841d51448cd65b71f6cad67d9094a5a523c1110f30b0ef42cacc7b',
}


def prepare(root, objcopy):
    root.mkdir(parents=True, exist_ok=False)
    for name, expected in SHA256.items():
        with urllib.request.urlopen(BASE + name + '?format=TEXT', timeout=60) as response:
            data = base64.b64decode(response.read())
        if hashlib.sha256(data).hexdigest() != expected:
            raise ValueError(f'Hash mismatch for {name}')
        (root / name).write_bytes(data)
    # Follow AOSP extract_linker's program-header layout. The SDK's CRT
    # contains the embedded linker payload; no Android boot image is needed.
    with tempfile.TemporaryDirectory() as tmp:
        header = Path(tmp) / 'header'
        subprocess.run([objcopy, '--dump-section', f'.linker_r={header}',
                        root / 'crtbegin_dynamic.o', Path(tmp) / 'discard.o'], check=True)
        data = header.read_bytes()
    if data[:7] != b'\x7fELF\x02\x01\x01' or struct.unpack_from('<H', data, 18)[0] != 62:
        raise ValueError('Expected an embedded x86-64 ELF')
    off, = struct.unpack_from('<Q', data, 32)
    size, count = struct.unpack_from('<HH', data, 54)
    if size != 56 or off + size * count > len(data):
        raise ValueError('Invalid embedded ELF program headers')
    names = Counter()
    lines = ['ENTRY(__dlwrap__start)', 'SECTIONS {']
    for i in range(count):
        kind, flags, _, address, _, _, _, _ = struct.unpack_from('<IIQQQQQQ', data, off + size * i)
        if kind != 1:
            continue
        name = ''.join(ch for ch, bit in [('r', 4), ('w', 2), ('x', 1)] if flags & bit)
        names[name] += 1
        suffix = str(names[name]) if names[name] > 1 else ''
        section = '.linker_' + name + suffix
        lines.append(f' {section} 0x{address + 0x1000:x} : {{ KEEP(*({section})); }}')
    lines += [' /DISCARD/ : { *(.interp) }', '}', 'INSERT BEFORE .note.android.embedded_linker;']
    script = ('\n'.join(lines) + '\n').encode()
    if hashlib.sha256(script).hexdigest() != '6c76ec2058b51e80caf71d3e9aaa9a5946b99b6c2d3e4d2f81846fdcf466f449':
        raise ValueError('Unexpected embedded linker script')
    (root / 'embedded.ld').write_bytes(script)
    print(f'PASS AOSP LinuxBionic host SDK x64: {REV}')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--out', type=Path, required=True)
    parser.add_argument('--objcopy', required=True)
    args = parser.parse_args()
    prepare(args.out, args.objcopy)
