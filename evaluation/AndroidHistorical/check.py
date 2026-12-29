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
ARCH_IDS = {"armeabi": 100, "mips": 101, "mips64": 102}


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


def build(ndk, out, gc=False):
    version = (ndk / "source.properties").read_text().strip()
    require("16.1.4479499" in version, f"Expected r16b, got {version}")
    out.mkdir(parents=True)
    host = "windows-x86_64" if os.name == "nt" else "linux-x86_64"
    clang = ndk / "toolchains/llvm/prebuilt" / host / "bin" / ("clang.exe" if os.name == "nt" else "clang")
    stl = ndk / "sources/cxx-stl"
    headers = ndk / "sysroot/usr/include"
    sources = ("collector.cpp",) if gc else ("probe.cpp", "main.cpp", "stat_n64.cpp")
    info = {"ndk": version, "compiler": subprocess.check_output([clang, "--version"], text=True),
            "inputs": {s: digest(HERE / s) for s in sources}, "targets": {}}
    pal = HERE.parents[1] / "runtime/core/platform/posix"
    if not gc:
        for name in ("dn2cpp_wide_product.h", "dn2cpp_process_architecture.h"):
            info["inputs"][name] = digest(pal.parents[1] / name)
        for name in ("dn2cpp_posix_stat.cpp", "dn2cpp_posix_stat.h"):
            info["inputs"][name] = digest(pal / name)
    if gc:
        core = HERE.parents[1] / "runtime/core"
        info["inputs"]["dn2cpp_atomic_word.h"] = digest(core / "dn2cpp_atomic_word.h")
        vendor = HERE.parents[1] / "third_party/bdwgc"
        info["collector"] = {p.relative_to(vendor).as_posix(): digest(p)
                             for p in sorted(vendor.rglob("*")) if p.suffix in (".c", ".h")}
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
        sysheaders = ["--sysroot=" + str(ndk / "sysroot"), "-D__ANDROID_API__=" + str(api)]
        options = []
        if gc:
            # Use the original amalgamation and the runtime's threaded settings.
            options = ["-DGC_THREADS", "-DTHREAD_LOCAL_ALLOC", "-I", vendor / "include"]
            # Unified link.h already declares link_map and r_debug. MIPS64
            # needs compiler register spills due to r16b's setjmp ABI.
            compat = ["-DGC_DONT_DEFINE_LINK_MAP"] if api < 21 else []
            if arm:
                compat.append("-DNO_SIGNALS_UNBLOCK_IN_MAIN")
            if abi == "mips64":
                compat.append("-DHAVE_BUILTIN_UNWIND_INIT")
            invoke("-std=gnu11", "-O2", "-fPIC", "-femulated-tls", "-fstack-protector-strong",
                   "-fdata-sections", "-ffunction-sections", "-fvisibility=hidden",
                   "-DGC_BUILTIN_ATOMIC", "-DNO_EXECUTE_PERMISSION", "-DUSE_SPIN_LOCK",
                   "-DUSE_COMPILER_TLS", "-DANDROID", *options, *compat,
                   *sysheaders,
                   "-isystem", headers / triple, "-c", vendor / "extra/gc.c", "-o", "gc.o")
            options += ["-I", core]
            objects, cpp, startup = ["gc", "collector"], ["collector"], []
        else:
            options = ["-I", pal.parents[1], "-DDN2CPP_EXPERIMENTAL_ANDROID_ARCH=" + str(ARCH_IDS[abi])]
            objects = ["probe"]
            if abi == "mips64":
                objects += ["stat_n64", "dn2cpp_posix_stat"]
                options += ["-I", pal]
            cpp, startup = [*objects, "main"], ["main.o"]
        for name in cpp:
            source_dir = pal if name == "dn2cpp_posix_stat" else HERE
            invoke("-std=c++11", "-O2", "-fPIC", "-fexceptions", "-femulated-tls",
                   "-pedantic-errors", "-Wall", "-Wextra", "-Werror",
                   *sysheaders,
                   "-nostdinc++", "-isystem", cxx / "include", "-isystem", other,
                   "-isystem", ndk / "sources/android/support/include", "-isystem", headers / triple,
                   *options, "-c", source_dir / (name + ".cpp"), "-o", name + ".o")

        sysroot = ndk / "platforms" / f"android-{api}" / ("arch-arm" if arm else "arch-" + abi)
        runtime = ["-lgnustl_static"] if arm else ["-lc++_static", "-lc++abi", "-landroid_support"]
        common = ["--sysroot=" + str(sysroot), "-Wl,--no-undefined,--gc-sections,--fatal-warnings",
                  *(name + ".o" for name in objects), "-L" + str(libs), "-Wl,--start-group",
                  *runtime, "-latomic", "-lm", "-Wl,--end-group"]
        if abi == "mips":
            common.insert(0, "-L" + str(toolchain / "lib/gcc/mips64el-linux-android/4.9.x/32/mips-r1"))

        entry = "historical_gc_probe" if gc else "historical_probe"
        (work / "exports.map").write_text("{ global: " + entry + "; local: *; };\n", encoding="ascii")
        dso = []
        if arm:
            # Gold imports the v7 attributes of the shared platform stubs.
            linker = toolchain / triple / "bin" / ("ld.bfd.exe" if os.name == "nt" else "ld.bfd")
            dso = ["-fuse-ld=" + str(linker)]
        invoke("-shared", "-Wl,-soname,libhistorical.so,--version-script,exports.map", *common,
               *dso, "-ldl", "-o", "libhistorical.so")
        static_unwind = [] if arm else ["-Wl,--eh-frame-hdr"]
        invoke("-static", *startup, *common, *static_unwind, "-o", "probe")
        info["targets"][abi] = {"commands": commands, "files": {
            name: digest(work / name) for name in ("probe", "libhistorical.so")}}
    save(out / "build.json", info)


def inspect(path, machine, ptr, shared, gc=False):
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
        entry = "historical_gc_probe" if gc else "historical_probe"
        require(re.search(rf"GLOBAL\s+DEFAULT\s+\d+\s+{entry}\b", output),
                f"Missing Bionic import or entry point in {path}")
    else:
        require(not needed and "INTERP" not in output, f"Dynamic dependency in {path}")
    return {"needed": needed, "flags": re.search(r"Flags:\s+(.+)", output)[1],
            "attributes": [line.strip() for line in output.splitlines()
                           if "Tag_CPU_arch:" in line or "FP ABI:" in line or "ISA:" in line]}


def run_three(work, command, statuses=(0,)):
    previous = None
    for _ in range(3):
        p = subprocess.run(command, cwd=work, stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=30)
        require(p.returncode in statuses and not p.stderr, f"{work.name} exited {p.returncode}: {p.stderr} {p.stdout}")
        result = (p.returncode, p.stdout)
        require(previous is None or previous == result, f"Unstable output on {work.name}")
        previous = result
    return previous


def run(qemu_dir, out, check_stat):
    build_info = json.loads((out / "build.json").read_text())
    gc = "collector" in build_info
    if gc and check_stat:
        raise SystemExit("--stat requires the standard ABI probe")
    report = {"host": platform.platform(), "checkStat": check_stat, "tests": {}}
    failed = []
    for abi, (_, _, api, _, emu, cpu, machine, ptr) in ABIS.items():
        work = out / abi
        emulator = qemu_dir / ("qemu-" + emu)
        test = {"cpu": cpu, "qemu": subprocess.check_output([emulator, "--version"], text=True).splitlines()[0]}
        for name in ("probe", "libhistorical.so"):
            require(digest(work / name) == build_info["targets"][abi]["files"][name], f"Changed {name}")
            test[name] = inspect(work / name, machine, ptr, name.endswith(".so"), gc)
        command = [emulator, "-cpu", cpu, "-U", "LD_LIBRARY_PATH", "./probe"]
        if gc:
            for mode, flags in (("full", []), ("incremental", ["--incremental"])):
                expected = f"PASS gc {mode} ptr={ptr} thread tls weak roots finalized=48+1+1\n"
                _, output = run_three(work, command + flags)
                require(output == expected, f"{abi} {mode}: {output}")
                print(abi, output, end="")
                test[mode] = {"runs": 3, "output": output.splitlines()}
            report["tests"][abi] = test
            continue
        if check_stat:
            command.append("--stat")
        status, output = run_three(work, command, (0, 2) if check_stat else (0,))
        require(("FAIL fstat" in output) == (status == 2), "Unexpected probe result")
        require(f"abi={abi} api={api} ptr={ptr} " in output and
                "PASS thread stack tls exception atomics clock file seek64\n" in output, f"{abi}: {output}")
        if status:
            failed.append(abi)
        elif check_stat:
            require("PASS fstat expected=2 observed=2" in output, f"{abi}: fstat was not checked")
        elif abi == "mips64":
            require("PASS N64 PAL fstat stat lstat symlink EBADF ENOENT" in output, "N64 kernel layout was not checked")
        print(output, end="")
        report["tests"][abi] = {**test, "runs": 3, "status": status, "output": output.splitlines()}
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
            task.add_argument("--gc", action="store_true", help="build the separate bundled GC probe")
        else:
            task.add_argument("--qemu-dir", type=Path, default=Path("/usr/bin"))
            task.add_argument("--stat", action="store_true", help="separately test Bionic fstat without conversion")
    args = parser.parse_args()
    if args.mode == "build":
        build(args.ndk.resolve(), args.out.resolve(), args.gc)
    else:
        run(args.qemu_dir.resolve(), args.out.resolve(), args.stat)
