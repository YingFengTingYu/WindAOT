#!/usr/bin/env python3
"""Test Surface on the host with a controlled window, then optionally link against the real NDK."""
import argparse
import json
import os
import re
import struct
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
CORE = ROOT / "runtime/core"
sys.path.insert(0, str(HERE.parent / "AndroidJni"))
from check import ANDROID, digest

EXPECTED = "PASS surface refs generation stride invalid lock post drain replace"


def verify(out, ndk):
    out.mkdir(parents=True)
    source = HERE / "probe.cpp"
    inputs = [source, HERE / "mock/android/native_window_jni.h", CORE / "platform/android/dn2cpp_android_surface.h"]
    report = {"inputs": {p.relative_to(ROOT).as_posix(): digest(p) for p in inputs}}
    env = dict(os.environ, TEMP=str(out), TMP=str(out), TMPDIR=str(out))

    def run(*args):
        result = subprocess.run(list(map(str, args)), cwd=out, env=env, timeout=90, capture_output=True,
                                text=True, errors="replace", stdin=subprocess.DEVNULL)
        if result.returncode:
            raise RuntimeError(f"{args[0]} exited {result.returncode}\n{result.stdout}{result.stderr}")
        return result.stdout, result.stderr

    windows = os.name == "nt"
    host = out / ("surface.exe" if windows else "surface")
    flags = ["-std=c++11", "-pedantic-errors", "-Wall", "-Wextra", "-Werror", "-O2", "-I", CORE]
    if windows:
        run("cl", "/nologo", "/EHsc", "/std:c++14", "/permissive-", "/W4", "/WX", "/O2",
            "/I" + str(CORE), "/I" + str(HERE / "mock"), source, "/Fe:" + str(host))
    else:
        run(os.environ.get("CXX", "c++"), *flags, "-pthread", "-I", HERE / "mock", source, "-o", host)
    for _ in range(3):
        output, error = run(host)
        if output.splitlines() != [EXPECTED] or error:
            raise RuntimeError(output + error)
    print(EXPECTED, flush=True)
    report["hostFixture"] = {"sha256": digest(host), "runs": 3, "output": EXPECTED}

    if ndk:
        platform = "windows-x86_64" if windows else "linux-x86_64"
        tools = ndk / "toolchains/llvm/prebuilt" / platform / "bin"
        suffix = ".exe" if windows else ""
        report["ndk"] = (ndk / "source.properties").read_text().splitlines()
        report["linked"] = {}
        for abi, (triple, elf_class, machine) in ANDROID.items():
            so = out / f"libsurface-{abi}.so"
            # Never pass mock/ for the Android targets.
            run(tools / ("clang++" + suffix), "--target=" + triple + "24", *flags, "-fPIC", "-shared",
                "-fvisibility=hidden", "-static-libstdc++", "-Wl,--no-undefined", source, "-landroid", "-o", so)
            symbols, _ = run(tools / ("llvm-readelf" + suffix), "-W", "-d", "--dyn-syms", so)
            with so.open("rb") as f:
                header = f.read(20)
            if (header[:6] != b"\x7fELF" + bytes([elf_class, 1]) or
                    struct.unpack_from("<HH", header, 16) != (3, machine) or
                    not re.search(r"GLOBAL\s+DEFAULT\s+\d+\s+surface_probe\b", symbols) or
                    not re.search(r"NEEDED.*\[libandroid\.so\]", symbols)):
                raise RuntimeError(f"Wrong Android link for {abi}")
            imports = sorted(set(re.findall(r"UND\s+ANativeWindow_(\w+)", symbols)))
            if not {"fromSurface", "release", "lock", "unlockAndPost"}.issubset(imports):
                raise RuntimeError(f"Missing ANativeWindow calls for {abi}")
            report["linked"][abi] = {"sha256": digest(so), "imports": imports}
            print(f"{abi} API 24 linked", flush=True)
    (out / "report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True, help="fresh build and report directory")
    parser.add_argument("--ndk", type=Path, help="also link Android API 24 shared libraries with NDK r27d")
    args = parser.parse_args()
    verify(args.out.resolve(), args.ndk.resolve() if args.ndk else None)
