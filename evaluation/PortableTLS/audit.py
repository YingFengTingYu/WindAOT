#!/usr/bin/env python3
"""Inventory official OpenSSL PAL declarations; this is not a reachability scan.

Pass the pinned dotnet/runtime's System.Security.Cryptography.Native directory.
Do not equate symbol presence with semantic support (some builtins return
unsupported/null or have deliberately limited error behavior).
"""
from pathlib import Path
import argparse
import re

ROOT = Path(__file__).resolve().parents[2]
BUILTIN = ROOT / "runtime/core/intrinsics/dn2cpp_openssl_crypto_digest.cpp"

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("native_dir", type=Path)
    args = parser.parse_args()
    source = args.native_dir
    reg = set(re.findall(r"\bDllImportEntry\(\s*(CryptoNative_\w+)\s*\)",
                         (source / "entrypoints.c").read_text()))
    if not reg:
        raise SystemExit("no CryptoNative registered entrypoints")
    builtins = set(re.findall(r"^\s*[\w* ]+\s+(CryptoNative_\w+)\s*\(",
                             BUILTIN.read_text(), re.M))
    headers = {}
    for p in sorted(source.glob("pal_*.h")):
        names = set(re.findall(r"\bPALEXPORT\b[^;{}]*?\b(CryptoNative_\w+)\s*\(",
                               p.read_text(), re.S))
        if names:
            headers[p.name] = names
    all_headers = set().union(*headers.values())
    print("header,declared,registered,builtin_name_match")
    for name, names in headers.items():
        print(f"{name},{len(names)},{len(names & reg)},{len(names & builtins)}")
    print("unique registered", len(reg))
    print("unique declared", len(all_headers))
    print("registered builtin name matches", len(reg & builtins))
    print("registered names without builtin", len(reg - builtins))
    print("registered outside pal_*.h", len(reg - all_headers))
    print("declared outside registration", len(all_headers - reg))
    for name in sorted(reg - all_headers):
        print("other registered:", name)
    for name in sorted(builtins - reg):
        print("builtin absent from registration:", name)

if __name__ == "__main__":
    main()
