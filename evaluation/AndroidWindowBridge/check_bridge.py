#!/usr/bin/env python3
"""Compile the original window bridge against a desktop JDK and a mock native window."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
CORE = ROOT / "runtime/core"
TEMPLATE = ROOT / "src/WindAOT/templates/window/AndroidWindow.cpp"
EXPECTED = "PASS window utf16 retry overflow token permission callback surface retire gc"


def check(out, jdk):
    windows = os.name == "nt"
    if not windows and sys.platform != "linux":
        raise SystemExit("Run this check on Windows or Linux")
    out.mkdir(parents=True)
    env = dict(os.environ, TEMP=str(out), TMP=str(out), TMPDIR=str(out))
    for key in ("CLASSPATH", "_JAVA_OPTIONS", "JAVA_TOOL_OPTIONS", "JDK_JAVA_OPTIONS", "JDK_JAVAC_OPTIONS"):
        env.pop(key, None)

    def run(*args):
        result = subprocess.run(list(map(str, args)), cwd=out, env=env, timeout=60, stdin=subprocess.DEVNULL,
                                capture_output=True, encoding="utf-8", errors="replace")
        if result.returncode:
            raise RuntimeError(f"{args[0]} exited {result.returncode}\n{result.stdout}{result.stderr}")
        return result.stdout, result.stderr

    sources = [TEMPLATE, HERE / "bridge.cpp"]
    classes = [HERE / "WindowActivity.java", HERE / "Surface.java"]
    inputs = sources + classes + [CORE / f"platform/android/dn2cpp_android_{kind}.h" for kind in ("jni", "surface")]
    inputs += [path / "mock/android/native_window_jni.h" for path in (HERE, HERE.parent / "AndroidWindowSurface")]
    report = {"sources": {p.relative_to(ROOT).as_posix(): hashlib.sha256(p.read_bytes()).hexdigest() for p in inputs}}
    includes = (HERE / "mock", CORE, jdk / "include", jdk / "include" / ("win32" if windows else "linux"))
    lib = out / ("bridge.dll" if windows else "libbridge.so")
    if windows:
        run("cl", "/nologo", "/LD", "/MD", "/EHsc", "/std:c++14", "/permissive-", "/utf-8", "/W4", "/WX",
            "/UNDEBUG", *("/I" + str(i) for i in includes), *sources, "/Fe:" + str(lib))
    else:
        run(os.environ.get("CXX", "c++"), "-std=c++11", "-pedantic-errors", "-Wall", "-Wextra", "-Werror",
            "-UNDEBUG", "-O2", "-fPIC", "-shared", "-pthread", "-Wl,--no-undefined",
            *("-I" + str(i) for i in includes), *sources, "-o", lib)
    report["library"] = hashlib.sha256(lib.read_bytes()).hexdigest()
    ext = ".exe" if windows else ""
    java = jdk / "bin" / ("java" + ext)
    props = ["-XX:-UsePerfData", "-XX:ActiveProcessorCount=2", f"-Duser.home={out}", f"-Djava.io.tmpdir={out}"]
    report["jdk"] = run(java, *props, "--version")[0].splitlines()[0]
    run(jdk / "bin" / ("javac" + ext), *("-J" + p for p in props), "-encoding", "UTF-8", "-proc:none",
        "-d", out, *classes)
    output, error = run(java, *props, "--enable-native-access=ALL-UNNAMED", "-Xcheck:jni", "-Xint", "-Xms16m",
                        "-Xmx32m", "-XX:+UseSerialGC", "-cp", out, "org.windaot.host.WindowActivity", lib)
    if error or output.splitlines() != [EXPECTED]:
        raise RuntimeError(f"Unexpected CheckJNI output\n{output}{error}")
    report["checkJni"] = output.strip()
    (out / "report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(output, end="")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--jdk", type=Path, required=True)
    args = parser.parse_args()
    check(args.out.resolve(), args.jdk.resolve())
