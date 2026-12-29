#!/usr/bin/env python3
"""Build API 24 probes with a local NDK, then run the same ELFs on Linux QEMU user mode."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import struct
import subprocess

HERE = Path(__file__).resolve().parent
# clang triple, QEMU suffix, e_machine, pointer size, sizeof(stat), record layout.
ABIS = {
    "armeabi-v7a": ("armv7a-linux-androideabi", "arm", 40, 4, 104, (24, 8, 8, 16, 20)),
    "arm64-v8a": ("aarch64-linux-android", "aarch64", 183, 8, 128, (32, 8, 8, 16, 24)),
    "x86": ("i686-linux-android", "i386", 3, 4, 96, (20, 4, 4, 12, 16)),
    "x86_64": ("x86_64-linux-android", "x86_64", 62, 8, 144, (32, 8, 8, 16, 24)),
}


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def digest(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def write(path, obj):
    with path.open("x", encoding="utf-8") as f:
        json.dump(obj, f, indent=2, sort_keys=True)
        f.write("\n")


def header(path, abi, dynamic):
    with path.open("rb") as f:
        data = f.read(64)
    _, _, machine, pointer, _, _ = ABIS[abi]
    require(data[:6] == b"\x7fELF" + bytes([pointer // 4, 1]), f"Bad ELF class or endianness: {path}")
    require(struct.unpack_from("<HH", data, 16) == (3 if dynamic else 2, machine), f"Bad ELF type or machine: {path}")
    if abi == "armeabi-v7a":
        require(struct.unpack_from("<I", data, 36)[0] & 0x600 == 0x200, f"Expected ARM softfp ABI: {path}")


def build(args):
    out = args.out.resolve()
    out.mkdir(parents=True)
    host = "windows-x86_64" if os.name == "nt" else "linux-x86_64"
    tools = args.ndk.resolve() / "toolchains" / "llvm" / "prebuilt" / host / "bin"
    suffix = ".exe" if os.name == "nt" else ""
    clang = tools / ("clang++" + suffix)
    readelf = tools / ("llvm-readelf" + suffix)
    meta = {"compiler": subprocess.check_output([clang, "--version"], text=True).splitlines()[0],
            "ndk": (args.ndk / "source.properties").read_text(encoding="utf-8").splitlines(),
            "inputs": {s: digest(HERE / s) for s in ("probe.cpp", "module.cpp", "record.h", "static_tls.S")},
            "dynamic": args.dynamic, "targets": {}}
    for abi, (triple, cpu, machine, ptr, _, _) in ABIS.items():
        work = out / abi
        work.mkdir()
        commands = []

        def invoke(tool, *options):
            argv = list(map(str, (tool, *options)))
            commands.append(argv)
            subprocess.run(argv, cwd=work, check=True)

        target = "--target=" + triple + "24"
        flags = [target, "-std=c++11", "-O2", "-pedantic-errors", "-Wall", "-Wextra", "-Werror",
                 "-fexceptions", "-pthread"]
        extra = []
        if cpu in ("arm", "aarch64"):
            invoke(tools / ("clang" + suffix), target, "-c", HERE / "static_tls.S", "-o", "tls.o")
            extra.append("tls.o")
        invoke(clang, *flags, "-static", HERE / "probe.cpp", *extra, "-o", "probe")
        if args.dynamic:
            invoke(clang, *flags, "-shared", "-fPIC", "-static-libstdc++", "-Wl,-z,defs",
                   HERE / "module.cpp", "-o", "librecord.so")
            invoke(clang, *flags, "-DCHECK_DSO", "-static-libstdc++", HERE / "probe.cpp", "-ldl", "-o", "dynamic")
        hashes = {}
        for name in (["probe", "dynamic", "librecord.so"] if args.dynamic else ["probe"]):
            elf = work / name
            header(elf, abi, name != "probe")
            details = subprocess.check_output([readelf, "-Wlnd", elf], text=True)
            (work / (name + ".elf.txt")).write_text(details, encoding="utf-8")
            require("NT_ANDROID_TYPE_IDENT" in details and "description data: 18 00 00 00" in details,
                    f"Missing API 24 ELF note in {elf}")
            require(("INTERP" in details) == (name == "dynamic"), f"Unexpected interpreter in {elf}")
            if name == "probe":
                require("NEEDED" not in details, f"Non-static binary: {elf}")
                if extra:
                    tls = next(line for line in details.splitlines() if line.lstrip().startswith("TLS "))
                    require(int(tls.split()[-1], 16) >= 8 * ptr, f"Under-aligned Bionic PT_TLS in {elf}")
            else:
                require("Shared library: [libc.so]" in details, f"No Bionic dependency in {elf}")
            hashes[name] = digest(elf)
        meta["targets"][abi] = {"machine": machine, "pointer": ptr, "commands": commands, "sha256": hashes}
        print(f"{abi} built", flush=True)
    write(out / "build.json", meta)


def run(args):
    import resource
    require(platform.system() == "Linux", "Run the ELF checks on Linux")
    out = args.out.resolve()
    require(not (out / "passed.json").exists(), f"Already tested: {out}")
    meta = json.loads((out / "build.json").read_text(encoding="utf-8"))
    require(meta["dynamic"] == bool(args.runtime), "Pass --runtime exactly when built with --dynamic")
    report = {"hostKernel": platform.release(), "hostMachine": platform.machine(),
              "build": digest(out / "build.json"), "targets": {}}
    for abi, (_, cpu, _, ptr, stat_size, layout) in ABIS.items():
        work = out / abi
        qemu = args.qemu_dir.resolve() / ("qemu-" + cpu)
        results = {"qemu": subprocess.check_output([qemu, "--version"], text=True).splitlines()[0],
                   "qemuSha256": digest(qemu)}
        outputs = meta["targets"][abi]["sha256"]
        names = ["probe", "dynamic", "librecord.so"] if args.runtime else ["probe"]
        for name in names:
            require(digest(work / name) == outputs[name], f"Changed artifact: {abi}/{name}")
            header(work / name, abi, name != "probe")
        for name in names[:2]:
            cmd = [str(qemu)]
            if name == "dynamic":
                runtime = args.runtime.resolve() / abi
                loader = "linker64" if ptr == 8 else "linker"
                libraries = [runtime / k for k in (loader, "libc.so", "libm.so", "libdl.so")]
                for lib in libraries:
                    header(lib, abi, True)
                results["runtime"] = {lib.name: digest(lib) for lib in libraries}
                cmd.extend(["-E", "LD_LIBRARY_PATH=" + str(runtime), str(runtime / loader)])
            cmd.append(str(work / name))
            child = subprocess.run(cmd, cwd=work, env={"LANG": "C"}, capture_output=True, text=True, timeout=30,
                                   preexec_fn=lambda: resource.setrlimit(resource.RLIMIT_CORE, (0, 0)))
            (work / (name + ".stdout")).write_text(child.stdout, encoding="utf-8")
            (work / (name + ".stderr")).write_text(child.stderr, encoding="utf-8")
            require(child.returncode == 0, f"{abi}/{name} failed ({child.returncode}): {child.stderr}")
            lines = child.stdout.splitlines()
            if name == "dynamic":
                require(lines[:2] == ["libc=" + str(runtime / "libc.so"), "PASS dlopen dlsym callback struct-return dlclose"],
                        f"Unexpected libc or DSO result: {lines}")
                lines = lines[2:]
                require(lines == results["probe"]["output"], f"Static/dynamic output mismatch: {abi}")
            require(len(lines) == 3 and lines[-1] == "PASS pthread barrier tls exception allocation file monotonic", lines)
            fields = dict(kv.split("=") for kv in lines[0].split())
            expected = dict(zip(("record", "align", "value", "address", "tail"), layout))
            expected.update(abi=abi, targetApi=24, pointer=ptr, long=ptr, longDouble=ptr * 2, time=ptr,
                            off=ptr, stat=stat_size, endian="little")
            require(all(fields[k] == str(v) for k, v in expected.items()), f"ABI mismatch: {fields}")
            require(re.fullmatch(r"uname=Linux machine=\S+ release=\S+", lines[1]), lines[1])
            results[name] = {"command": cmd, "output": child.stdout.splitlines(), "stderr": child.stderr}
            print(abi, name, *lines[:2], flush=True)
        report["targets"][abi] = results
    write(out / "passed.json", report)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    actions = parser.add_subparsers(required=True)
    compile_cmd = actions.add_parser("build")
    compile_cmd.add_argument("--ndk", type=Path, required=True)
    compile_cmd.add_argument("--dynamic", action="store_true", help="Also build a loader and test .so")
    compile_cmd.set_defaults(func=build)
    run_cmd = actions.add_parser("run")
    run_cmd.add_argument("--qemu-dir", type=Path, required=True)
    run_cmd.add_argument("--runtime", type=Path, help="Local Android Bionic and linker directories, one per ABI")
    run_cmd.set_defaults(func=run)
    for action in (compile_cmd, run_cmd):
        action.add_argument("--out", type=Path, required=True)
    options = parser.parse_args()
    options.func(options)
