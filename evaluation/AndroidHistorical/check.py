#!/usr/bin/env python3
"""Build with an existing Android NDK r16b and run static Bionic probes under Linux QEMU."""
import argparse
import hashlib
import json
import os
import platform
import re
import struct
import subprocess
from pathlib import Path

HERE = Path(__file__).resolve().parent
# Triple, GCC prebuilt directory, API, flags, QEMU name, CPU model, e_machine, pointer bytes.
ABIS = {
    "armeabi": ("arm-linux-androideabi", "arm-linux-androideabi", 16,
                ["-march=armv5te", "-marm", "-mfloat-abi=soft"], "arm", "arm926", 40, 4),
    "mips": ("mipsel-linux-android", "mips64el-linux-android", 16,
             ["-march=mips32", "-mabi=32", "-mhard-float"], "mipsel", "24Kf", 8, 4),
    "mips64": ("mips64el-linux-android", "mips64el-linux-android", 21,
               ["-march=mips64r6", "-mabi=64", "-mhard-float"], "mips64el", "I6400", 8, 8),
}


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def digest(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def save(path, data):
    with path.open("x", encoding="utf-8") as f:
        json.dump(data, f, indent=2)
        f.write("\n")


def build(ndk, out):
    version = (ndk / "source.properties").read_text().strip()
    require("16.1.4479499" in version, f"Expected r16b, got {version}")
    out.mkdir(parents=True)
    host = "windows-x86_64" if os.name == "nt" else "linux-x86_64"
    clang = ndk / "toolchains/llvm/prebuilt" / host / "bin" / ("clang.exe" if os.name == "nt" else "clang")
    stl = ndk / "sources/cxx-stl"
    headers = ndk / "sysroot/usr/include"
    info = {"ndk": version, "compiler": subprocess.check_output([clang, "--version"], text=True),
            "inputs": {s: digest(HERE / s) for s in ("probe.cpp", "main.cpp", "stat_n64.cpp")}, "targets": {}}
    for abi, (triple, gcc, api, flags, _, _, _, _) in ABIS.items():
        work = out / abi
        work.mkdir()
        toolchain = ndk / "toolchains" / (gcc + "-4.9/prebuilt") / host
        args = [str(clang), "--target=" + triple, "--gcc-toolchain=" + str(toolchain), *flags]
        commands = []

        def invoke(*options):
            command = args + list(map(str, options))
            commands.append(command)
            subprocess.run(command, cwd=work, check=True)

        # r16b's ARM libunwind needs dladdr. There is no static libdl.
        # Use the matching GNU C++ headers and runtime on ARM.
        arm = abi == "armeabi"
        cxx = stl / ("gnu-libstdc++/4.9" if arm else "llvm-libc++")
        libs = cxx / "libs" / abi
        other = libs / "include" if arm else stl / "llvm-libc++abi/include"
        objects = ["probe", "stat_n64"] if abi == "mips64" else ["probe"]
        for name in [*objects, "main"]:
            invoke("-std=c++11", "-O2", "-fPIC", "-fexceptions", "-femulated-tls",
                   "-pedantic-errors", "-Wall", "-Wextra", "-Werror",
                   "--sysroot=" + str(ndk / "sysroot"), "-D__ANDROID_API__=" + str(api),
                   "-nostdinc++", "-isystem", cxx / "include", "-isystem", other,
                   "-isystem", ndk / "sources/android/support/include", "-isystem", headers / triple,
                   "-c", HERE / (name + ".cpp"), "-o", name + ".o")

        sysroot = ndk / "platforms" / f"android-{api}" / ("arch-arm" if arm else "arch-" + abi)
        runtime = ["-lgnustl_static"] if arm else ["-lc++_static", "-lc++abi", "-landroid_support"]
        common = ["--sysroot=" + str(sysroot), "-Wl,--no-undefined,--gc-sections,--fatal-warnings",
                  *(name + ".o" for name in objects), "-L" + str(libs), "-Wl,--start-group",
                  *runtime, "-latomic", "-lm", "-Wl,--end-group"]
        if abi == "mips":
            common.insert(0, "-L" + str(toolchain / "lib/gcc/mips64el-linux-android/4.9.x/32/mips-r1"))

        (work / "exports.map").write_text("{ global: historical_probe; local: *; };\n", encoding="ascii")
        dso = []
        if arm:
            # Gold imports the v7 attributes of the shared platform stubs.
            linker = toolchain / triple / "bin" / ("ld.bfd.exe" if os.name == "nt" else "ld.bfd")
            dso = ["-fuse-ld=" + str(linker)]
        invoke("-shared", "-Wl,-soname,libhistorical.so,--version-script,exports.map", *common,
               *dso, "-ldl", "-o", "libhistorical.so")
        static_unwind = [] if arm else ["-Wl,--eh-frame-hdr"]
        invoke("-static", "main.o", *common, *static_unwind, "-o", "probe")
        info["targets"][abi] = {"commands": commands, "files": {
            name: digest(work / name) for name in ("probe", "libhistorical.so")}}
    save(out / "build.json", info)


def inspect(path, machine, ptr, shared):
    with path.open("rb") as f:
        header = f.read(64)
    require(header[:6] == b"\x7fELF" + bytes((ptr // 4, 1)), f"Bad ELF class or byte order in {path}")
    require(struct.unpack_from("<HH", header, 16) == (3 if shared else 2, machine), f"Bad ELF target in {path}")
    output = subprocess.check_output(["readelf", "-W", "-h", "-A", "-l", "-d", "--dyn-syms", path],
                                     text=True, env={**os.environ, "LC_ALL": "C"})
    flags = struct.unpack_from("<I", header, 36 if ptr == 4 else 48)[0]
    if machine == 40:
        require(flags & 0xff000600 == 0x05000200 and "Tag_CPU_arch: v5TE" in output, f"ARM ABI in {path}")
    else:
        expected = 0x50001000 if ptr == 4 else 0xa0000400  # MIPS32 O32 or MIPS64r6 N64 NaN2008
        require(flags & 0xf000f420 == expected and "FP ABI: Hard float" in output, f"MIPS ABI in {path}")
    needed = re.findall(r"\(NEEDED\).*?\[(.*?)\]", output)
    if shared:
        require("libc.so" in needed and set(needed) <= {"libc.so", "libm.so", "libdl.so"}, str(needed))
        require(re.search(r"GLOBAL\s+DEFAULT\s+\d+\s+historical_probe\b", output),
                f"Missing Bionic import or entry point in {path}")
    else:
        require(not needed and "INTERP" not in output, f"Dynamic dependency in {path}")
    return {"needed": needed, "flags": re.search(r"Flags:\s+(.+)", output)[1],
            "attributes": [line.strip() for line in output.splitlines()
                           if "Tag_CPU_arch:" in line or "FP ABI:" in line or "ISA:" in line]}


def run(qemu_dir, out, check_stat):
    build_info = json.loads((out / "build.json").read_text())
    report = {"host": platform.platform(), "checkStat": check_stat, "tests": {}}
    failed = []
    for abi, (_, _, api, _, emu, cpu, machine, ptr) in ABIS.items():
        work = out / abi
        emulator = qemu_dir / ("qemu-" + emu)
        test = {"cpu": cpu, "qemu": subprocess.check_output([emulator, "--version"], text=True).splitlines()[0]}
        for name in ("probe", "libhistorical.so"):
            require(digest(work / name) == build_info["targets"][abi]["files"][name], f"Changed {name}")
            test[name] = inspect(work / name, machine, ptr, name.endswith(".so"))
        command = [emulator, "-cpu", cpu, "-U", "LD_LIBRARY_PATH", "./probe"]
        if check_stat:
            command.append("--stat")
        output = None
        for _ in range(3):
            p = subprocess.run(command, cwd=work, stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=30)
            require((p.returncode == 0 or check_stat and p.returncode == 2) and not p.stderr,
                    f"{abi} exited {p.returncode}: {p.stderr} {p.stdout}")
            require(("FAIL fstat" in p.stdout) == (p.returncode == 2), "Unexpected probe result")
            require(output is None or output == p.stdout, f"Unstable output on {abi}")
            output = p.stdout
        require(f"abi={abi} api={api} ptr={ptr} " in output and
                "PASS thread stack tls exception atomics clock file seek64\n" in output, f"{abi}: {output}")
        if p.returncode:
            failed.append(abi)
        elif check_stat:
            require("PASS fstat expected=2 observed=2" in output, f"{abi}: fstat was not checked")
        elif abi == "mips64":
            require("PASS N64 fstat newfstatat EBADF" in output, "N64 kernel layout was not checked")
        print(output, end="")
        report["tests"][abi] = {**test, "runs": 3, "status": p.returncode, "output": output.splitlines()}
    if check_stat:
        report["failedFstat"] = failed
    save(out / ("stat.json" if check_stat else "report.json"), report)
    if failed:
        raise SystemExit("fstat layout mismatch on " + ", ".join(failed))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    tasks = parser.add_subparsers(dest="mode", required=True)
    for mode in ("build", "run"):
        task = tasks.add_parser(mode)
        task.add_argument("--out", type=Path, required=True)
        if mode == "build":
            task.add_argument("--ndk", type=Path, required=True)
        else:
            task.add_argument("--qemu-dir", type=Path, default=Path("/usr/bin"))
            task.add_argument("--stat", action="store_true", help="separately test Bionic fstat without conversion")
    args = parser.parse_args()
    if args.mode == "build":
        build(args.ndk.resolve(), args.out.resolve())
    else:
        run(args.qemu_dir.resolve(), args.out.resolve(), args.stat)
