#!/usr/bin/env python3
"""Run the portable JNI probe on a desktop JDK. Optionally link its four Android DSOs."""
import argparse
import hashlib
import json
import os
import re
import struct
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
CORE = HERE.parents[1] / "runtime/core"
HEADER = CORE / "platform/android/dn2cpp_android_jni.h"
EXPECTED = "PASS JNI local global weak frame pending worker daemon detach"
ANDROID = {
    "armeabi-v7a": ("armv7a-linux-androideabi", 1, 40),
    "arm64-v8a": ("aarch64-linux-android", 2, 183),
    "x86": ("i686-linux-android", 1, 3),
    "x86_64": ("x86_64-linux-android", 2, 62),
}


def digest(path):
    with path.open("rb") as file:
        return hashlib.file_digest(file, "sha256").hexdigest()


def verify(jdk, ndk, out):
    windows = os.name == "nt"
    if not windows and sys.platform != "linux":
        raise SystemExit("This check supports Windows and Linux hosts")
    out.mkdir(parents=True)
    suffix = ".exe" if windows else ""
    env = dict(os.environ, TEMP=str(out), TMP=str(out), TMPDIR=str(out))
    for name in ("_JAVA_OPTIONS", "JAVA_TOOL_OPTIONS", "JDK_JAVA_OPTIONS", "JDK_JAVAC_OPTIONS", "CLASSPATH"):
        env.pop(name, None)

    def run(*args):
        result = subprocess.run(list(map(str, args)), cwd=out, env=env, timeout=60, stdin=subprocess.DEVNULL,
                                capture_output=True, encoding="utf-8", errors="replace")
        if result.returncode:
            raise RuntimeError(f"{args[0]} exited {result.returncode}\n{result.stdout}{result.stderr}")
        return result.stdout, result.stderr

    source = HERE / "probe.cpp"
    test = HERE / "JniProbe.java"
    includes = (CORE, jdk / "include", jdk / "include" / ("win32" if windows else "linux"))
    native = out / ("probe.dll" if windows else "libprobe.so")
    if windows:
        run("cl", "/nologo", "/LD", "/MD", "/EHsc", "/std:c++14", "/permissive-", "/utf-8", "/W4", "/WX",
            *("/I" + str(p) for p in includes), source, "/Fe:" + str(native))
    else:
        run("c++", "-std=c++11", "-pedantic-errors", "-fPIC", "-shared", "-pthread", "-Wall", "-Wextra", "-Werror",
            *("-I" + str(p) for p in includes), source, "-o", native)
    java = jdk / "bin" / ("java" + suffix)
    javac = jdk / "bin" / ("javac" + suffix)
    props = ["-XX:-UsePerfData", "-XX:ActiveProcessorCount=2", f"-Duser.home={out}", f"-Djava.io.tmpdir={out}"]
    run(javac, *("-J" + arg for arg in props), "-proc:none", "-encoding", "UTF-8", "-d", out, test)
    report = {"sources": {p.name: digest(p) for p in (HEADER, source, test)},
              "jdk": run(java, *props, "--version")[0].splitlines()[0], "hostLibrary": digest(native)}
    output, error = run(java, *props, "--enable-native-access=ALL-UNNAMED", "-Xcheck:jni", "-Xint", "-Xms16m",
                        "-Xmx32m", "-XX:+UseSerialGC", "-cp", out, "JniProbe", native)
    if error or output.splitlines() != [EXPECTED]:
        raise RuntimeError(f"Unexpected CheckJNI output\n{output}{error}")
    print(output, end="")
    report["checkJni"] = output.strip()

    if ndk:
        host = "windows-x86_64" if windows else "linux-x86_64"
        tools = ndk / "toolchains/llvm/prebuilt" / host / "bin"
        clang = tools / ("clang++" + suffix)
        readelf = tools / ("llvm-readelf" + suffix)
        report["ndk"] = (ndk / "source.properties").read_text().splitlines()
        report["linked"] = {}
        for abi, (triple, elf_class, machine) in ANDROID.items():
            so = out / f"libprobe-{abi}.so"
            run(clang, "--target=" + triple + "24", "-std=c++11", "-pedantic-errors", "-Wall", "-Wextra", "-Werror",
                "-O2", "-shared", "-fPIC", "-fvisibility=hidden", "-static-libstdc++", "-Wl,--no-undefined",
                "-I", CORE, source, "-o", so)
            with so.open("rb") as file:
                header = file.read(20)
            symbols, _ = run(readelf, "-W", "--dyn-syms", so)
            exports = sorted(re.findall(r"GLOBAL\s+DEFAULT\s+\d+\s+Java_JniProbe_(\w+)", symbols))
            if (header[:6] != b"\x7fELF" + bytes([elf_class, 1]) or
                    struct.unpack_from("<HH", header, 16) != (3, machine) or exports != ["pending", "refs", "worker"]):
                raise RuntimeError(f"Unexpected JNI ABI or exports for {abi}")
            report["linked"][abi] = {"sha256": digest(so), "exports": exports}
            print(f"{abi} API 24 linked")
    (out / "report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--jdk", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--ndk", type=Path, help="also link four Android API 24 libraries")
    args = parser.parse_args()
    verify(args.jdk.resolve(), args.ndk.resolve() if args.ndk else None, args.out.resolve())
