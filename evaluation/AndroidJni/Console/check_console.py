#!/usr/bin/env python3
"""Use a minimal native program behind the actual Android console host template."""
import argparse
import json
import os
import re
import struct
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
CORE = ROOT / "runtime/core"
TEMPLATE = ROOT / "src/WindAOT/templates/AndroidHost.cpp"
sys.path.insert(0, str(HERE.parent))
from check import ANDROID, digest

MODES = ("success", "noargs", "foreground", "background", "overlap", "drain",
         "native", "prior", "nul", "null", "relative", "missing")


def check(out, jdk, ndk):
    out.mkdir(parents=True)
    source = out / "AndroidHost.cpp"
    original = TEMPLATE.read_text(encoding="utf-8")
    if original.count("@APP_NAME@") != 1:
        raise RuntimeError("Unexpected AndroidHost template")
    source.write_bytes(original.replace("@APP_NAME@", "ConsoleProbe").encode("utf-8"))
    header = TEMPLATE.with_suffix(".h")
    (out / header.name).write_bytes(header.read_bytes())
    fixture = HERE / "console.cpp"
    activity = HERE / "MainActivity.java"
    embedded = HERE / "Embedded.java"
    inputs = [TEMPLATE, header, source, fixture, activity, embedded, CORE / "platform/android/dn2cpp_android_jni.h"]
    report = {"inputs": {p.relative_to(ROOT).as_posix() if p != source else "expanded": digest(p) for p in inputs}}
    options = ["-std=c++11", "-pedantic-errors", "-Wall", "-Wextra", "-Werror", "-O2", "-fPIC",
               "-fvisibility=hidden", "-shared", "-Wl,--no-undefined", "-I", CORE, "-I", out, source, fixture]
    env = dict(os.environ, TEMP=str(out), TMP=str(out), TMPDIR=str(out))
    for key in ("CLASSPATH", "_JAVA_OPTIONS", "JAVA_TOOL_OPTIONS", "JDK_JAVA_OPTIONS", "JDK_JAVAC_OPTIONS"):
        env.pop(key, None)

    def run(*args):
        p = subprocess.run(list(map(str, args)), cwd=out, env=env, timeout=90, capture_output=True,
                           encoding="utf-8", errors="replace", stdin=subprocess.DEVNULL)
        if p.returncode:
            raise RuntimeError(f"{args[0]} returned {p.returncode}\n{p.stdout}{p.stderr}")
        return p.stdout, p.stderr

    if jdk:
        if sys.platform != "linux":
            raise SystemExit("The console host uses POSIX directories. Run the JDK check on Linux.")
        library = out / "libconsole.so"
        run(os.environ.get("CXX", "c++"), *options, "-pthread", "-I", jdk / "include",
            "-I", jdk / "include/linux", "-o", library)
        java = jdk / "bin/java"
        props = ["-XX:-UsePerfData", "-XX:ActiveProcessorCount=2", f"-Duser.home={out}", f"-Djava.io.tmpdir={out}"]
        app = out / "测试 app"
        app.mkdir()
        report["jdk"] = run(java, *props, "--version")[0].splitlines()[0]
        report["hostLibrary"] = digest(library)
        report["checkJni"] = []
        for label, target, entry, modes in (
                ("console", activity, "org.windaot.host.MainActivity", MODES),
                ("embedded", embedded, "example.embed.Embedded", ("success", "background"))):
            classes = out / label
            run(jdk / "bin/javac", *("-J" + p for p in props), "-encoding", "UTF-8", "-proc:none",
                "-d", classes, target)
            for mode in modes:
                text, error = run(java, *props, "--enable-native-access=ALL-UNNAMED", "-Xcheck:jni", "-Xmx32m",
                                  "-cp", classes, entry, library, mode, app)
                diagnostic = (["WindAOT: existing Java exception takes precedence over console failure"]
                              if mode == "prior" else [])
                if error.splitlines() != diagnostic or text.splitlines() != [f"PASS {label} {mode}"]:
                    raise RuntimeError(f"{label} {mode} unexpected CheckJNI output\n{text}{error}")
                print(text, end="", flush=True)
                report["checkJni"].append(mode if label == "console" else f"{label}.{mode}")

    if ndk:
        host = "windows-x86_64" if os.name == "nt" else "linux-x86_64"
        suffix = ".exe" if os.name == "nt" else ""
        tools = ndk / "toolchains/llvm/prebuilt" / host / "bin"
        report["ndk"] = (ndk / "source.properties").read_text().splitlines()
        report["linked"] = {}
        for abi, (triple, elf_class, machine) in ANDROID.items():
            so = out / f"libconsole-{abi}.so"
            run(tools / ("clang++" + suffix), "--target=" + triple + "24", *options, "-static-libstdc++", "-o", so)
            symbols, _ = run(tools / ("llvm-readelf" + suffix), "-W", "--dyn-syms", so)
            with so.open("rb") as f:
                header = f.read(20)
            if (header[:6] != b"\x7fELF" + bytes([elf_class, 1]) or
                    struct.unpack_from("<HH", header, 16) != (3, machine) or
                    not {"Java_org_windaot_host_MainActivity_nativeMain", "windaot_android_run"}
                    <= set(re.findall(r"FUNC\s+GLOBAL\s+DEFAULT\s+\d+\s+(\w+)", symbols))):
                raise RuntimeError(f"Unexpected ABI or missing JNI entry point for {abi}")
            report["linked"][abi] = digest(so)
            print(f"{abi} API 24 linked", flush=True)
    (out / "report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--jdk", type=Path, help="run a separate Linux JVM for each test")
    parser.add_argument("--ndk", type=Path, help="cross-link the same template and fixture for four Android ABIs")
    args = parser.parse_args()
    if not args.jdk and not args.ndk:
        parser.error("specify --jdk, --ndk or both")
    check(args.out.resolve(), args.jdk.resolve() if args.jdk else None, args.ndk.resolve() if args.ndk else None)
