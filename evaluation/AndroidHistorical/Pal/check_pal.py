#!/usr/bin/env python3
"""Compile the historical Android POSIX units and run a static Bionic PAL test under QEMU."""
import argparse
import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
sys.path.insert(0, str(HERE.parent))
from check import ABIS, digest, inspect, require, run_three, save


def build(ndk, out):
    version = (ndk / "source.properties").read_text().strip()
    require("16.1.4479499" in version, f"Expected NDK r16b, got {version}")
    out.mkdir(parents=True)
    host = "windows-x86_64" if os.name == "nt" else "linux-x86_64"
    suffix = ".exe" if os.name == "nt" else ""
    clang = ndk / "toolchains/llvm/prebuilt" / host / "bin" / ("clang" + suffix)
    stl = ndk / "sources/cxx-stl"
    core = ROOT / "runtime/core"
    pal = core / "platform/posix"
    probe = HERE / "probe.cpp"
    sources = [probe, core / "dn2cpp_exceptions.cpp", *sorted(pal.glob("*.cpp"))]
    info = {"ndk": version, "compiler": subprocess.check_output([clang, "--version"], text=True),
            "inputs": {p.relative_to(ROOT).as_posix(): digest(p) for p in
                       [*sources, core / "dn2cpp_gc.cpp", *sorted(pal.glob("*.h"))]}, "targets": {}}
    for abi, (triple, gcc, api, flags, _, _, _, ptr) in ABIS.items():
        work = out / abi
        work.mkdir()
        tools = ndk / "toolchains" / (gcc + "-4.9/prebuilt") / host
        commands = []

        def invoke(*options):
            command = [str(clang), "--target=" + triple, "--gcc-toolchain=" + str(tools),
                       *flags, *map(str, options)]
            commands.append(command)
            subprocess.run(command, cwd=work, check=True)

        arm = abi == "armeabi"
        objects = []
        for path in sources:
            # Inline the fixed alignment arguments before dropping unreferenced managed helpers.
            opt = ["-O3", "-mllvm", "-inline-threshold=1600"] if path == probe else ["-O2"]
            objects.append(path.stem + ".o")
            invoke("-std=c++11", "-pedantic-errors", *opt, "-fPIC", "-fexceptions", "-femulated-tls",
                   "-pthread", "-funwind-tables", "-ffunction-sections", "-fdata-sections",
                   "-fstack-protector-strong", "-fvisibility=hidden", "-fvisibility-inlines-hidden",
                   "-D_FORTIFY_SOURCE=2", "-DANDROID", "-DDN2CPP_AOT_ONLY", "-DDN2CPP_ANDROID_JNI",
                   "-DDN2CPP_INVARIANT_GLOBALIZATION", "-DDN2CPP_PREDEFINED_CULTURES_ONLY",
                   "-DDN2CPP_USE_BOEHM_GC", "-DGC_THREADS", "-DTHREAD_LOCAL_ALLOC", "-DNDEBUG",
                   *(["-D_FILE_OFFSET_BITS=64"] if ptr == 4 else []),
                   "--sysroot=" + str(ndk / "sysroot"), f"-D__ANDROID_API__={api}",
                   "-isystem", ndk / "sysroot/usr/include" / triple,
                   "-I", core, "-I", pal, "-I", ROOT / "third_party/bdwgc/include", "-nostdinc++",
                   "-isystem", stl / "llvm-libc++/include", "-isystem", stl / "llvm-libc++abi/include",
                   "-isystem", ndk / "sources/android/support/include", "-c", path, "-o", objects[-1])

        arch = "arm" if arm else abi
        sysroot = ndk / "platforms" / f"android-{api}/arch-{arch}"
        # Only the mount-table input is redirected to the isolated fixture.
        wrap = "fopen" if api < 23 else "setmntent"
        common = ["--sysroot=" + str(sysroot), "-Wl,--no-undefined,--gc-sections,--fatal-warnings,--wrap=" + wrap,
                  *objects, "-L" + str(stl / "llvm-libc++/libs" / abi), "-Wl,--start-group"]
        if abi == "mips":
            common.insert(0, "-L" + str(tools / "lib/gcc/mips64el-linux-android/4.9.x/32/mips-r1"))
        libs = ["-lc++_static", "-lc++abi"]
        if api < 21:
            libs.append("-landroid_support")
        end = ["-latomic", "-lm", "-Wl,--end-group"]
        (work / "exports.map").write_text("{ global: historical_probe; local: *; };\n", encoding="ascii")
        # ARM gold imports ARMv7 attributes from platform stubs. Static ARM libunwind
        # requires dladdr, so use the matching GCC archive for this non-throwing probe.
        linker = ["-fuse-ld=" + str(tools / triple / "bin" / ("ld.bfd" + suffix))] if arm else []
        invoke("-shared", *linker, "-Wl,-soname,libhistorical.so,--version-script,exports.map",
               *common, *libs, *(["-lunwind"] if arm else []), *end, "-ldl", "-o", "libhistorical.so")
        invoke("-static", *common, *(["-lgcc"] if arm else ["-Wl,--eh-frame-hdr"]), *libs, *end, "-o", "probe")
        info["targets"][abi] = {"commands": commands, "files": {
            name: digest(work / name) for name in ("probe", "libhistorical.so")}}
    save(out / "build.json", info)


def run(qemu_dir, out):
    info = json.loads((out / "build.json").read_text())
    tests = {}
    for abi, (_, _, api, _, emu, cpu, machine, ptr) in ABIS.items():
        work = out / abi
        emulator = qemu_dir / ("qemu-" + emu)
        test = {"cpu": cpu, "qemu": subprocess.check_output([emulator, "--version"], text=True).splitlines()[0]}
        for name in ("probe", "libhistorical.so"):
            require(digest(work / name) == info["targets"][abi]["files"][name], f"Changed {abi}/{name}")
            test[name] = inspect(work / name, machine, ptr, name.endswith(".so"))
        # Use a native Linux filesystem with inotify and fallocate(KEEP_SIZE), even if out is on a Windows drive.
        with tempfile.TemporaryDirectory(prefix="pal-") as folder:
            _, output = run_three(Path(folder), [emulator, "-cpu", cpu, "-U", "LD_LIBRARY_PATH", work / "probe"])
        advice = "ENOTSUP" if abi == "mips" and api < 21 else "OK"
        expected = (f"PASS api={api} ptr={ptr} aligned sid mount inotify accept epoll copy "
                    f"sendfile64 fallocate fadvise={advice} SIGPIPE\n")
        require(output == expected, f"{abi}: {output}")
        print(abi, output, end="")
        tests[abi] = {**test, "runs": 3, "output": output.strip()}
    save(out / "report.json", tests)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    tasks = parser.add_subparsers(dest="mode", required=True)
    for op in ("build", "run"):
        task = tasks.add_parser(op)
        task.add_argument("--out", type=Path, required=True)
        if op == "build":
            task.add_argument("--ndk", type=Path, required=True)
        else:
            task.add_argument("--qemu-dir", type=Path, default=Path("/usr/bin"))
    args = parser.parse_args()
    if args.mode == "build":
        build(args.ndk.resolve(), args.out.resolve())
    else:
        run(args.qemu_dir.resolve(), args.out.resolve())
