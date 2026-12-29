"""Build and inspect C++ emitted by export.py. The compiler and emulator run separately."""
from pathlib import Path
import argparse
import json
import os
import re
import subprocess
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
sys.path.insert(0, str(HERE.parent / "CoreLib"))
from check import ABIS, digest, inspect, require, run_three, save
from build import TARGETS

ROOT = HERE.parents[2]
CORE = ROOT / "runtime/core"
BDW = ROOT / "third_party/bdwgc"


def options(ndk, abi):
    triple, gcc, api, flags, _, _, _, ptr = ABIS[abi]
    arm = abi == "armeabi"
    host = "windows-x86_64" if os.name == "nt" else "linux-x86_64"
    stl = ndk / "sources/cxx-stl"
    cxx = stl / "llvm-libc++"
    libs = cxx / "libs" / abi
    other = stl / "llvm-libc++abi/include"
    gcc_root = ndk / "toolchains" / (gcc + "-4.9/prebuilt") / host
    clang = ndk / "toolchains/llvm/prebuilt" / host / "bin" / ("clang.exe" if os.name == "nt" else "clang")
    driver = [clang, "--target=" + triple, "--gcc-toolchain=" + str(gcc_root), *flags]
    common = ["--sysroot=" + str(ndk / "sysroot"), "-D__ANDROID_API__=" + str(api), "-DANDROID",
              "-DNDEBUG", "-O2", "-fPIC", "-femulated-tls", "-fdata-sections", "-ffunction-sections",
              "-fvisibility=hidden", "-funwind-tables", "-fstack-protector-strong", "-DGC_THREADS",
              "-I", BDW / "include", "-isystem", ndk / "sysroot/usr/include" / triple]
    gc = ["-std=gnu11", *common, "-DTHREAD_LOCAL_ALLOC", "-DGC_BUILTIN_ATOMIC", "-DNO_EXECUTE_PERMISSION",
          "-DUSE_SPIN_LOCK", "-DUSE_COMPILER_TLS"]
    if api < 21:
        gc.append("-DGC_DONT_DEFINE_LINK_MAP")
    if arm:
        gc.append("-DNO_SIGNALS_UNBLOCK_IN_MAIN")
    if abi == "mips64":
        gc.append("-DHAVE_BUILTIN_UNWIND_INIT")
    cpp = ["-std=c++11", "-pedantic-errors", "-fexceptions", "-fno-strict-aliasing",
           "-nostdinc++", "-isystem", cxx / "include", "-isystem", other,
           "-isystem", ndk / "sources/android/support/include", *common, "-I", CORE, "-I", ROOT / "third_party",
           "-DDN2CPP_AOT_ONLY", "-DDN2CPP_INVARIANT_GLOBALIZATION", "-DDN2CPP_PREDEFINED_CULTURES_ONLY",
           "-DDN2CPP_USE_BOEHM_GC", "-DDN2CPP_EXPERIMENTAL_ANDROID_ARCH=" + str(TARGETS[abi][3])]
    sysroot = ndk / "platforms" / f"android-{api}" / ("arch-arm" if arm else "arch-" + abi)
    link = ["--sysroot=" + str(sysroot), "-Wl,--no-undefined,--gc-sections,--fatal-warnings", "-L" + str(libs)]
    if abi == "mips":
        link.append("-L" + str(gcc_root / "lib/gcc/mips64el-linux-android/4.9.x/32/mips-r1"))
    runtime = ["-lc++_static", "-lc++abi", "-landroid_support"]
    group = ["-Wl,--start-group", *runtime, "-latomic", "-lm", "-Wl,--end-group"]
    dso = ["-shared", "-Wl,-soname,libhistorical.so,--version-script,exports.map"]
    if arm:
        linker = gcc_root / triple / "bin" / ("ld.bfd.exe" if os.name == "nt" else "ld.bfd")
        dso.append("-fuse-ld=" + str(linker))
    static = ["-static"] if arm else ["-static", "-Wl,--eh-frame-hdr"]
    return driver, gc, cpp, link, group, dso, static, gcc_root, sysroot


def unit_flags(src, abi):
    if src.name == "Entry.cpp":
        return ['-DDN2CPP_PROBE_RID="windaot-experimental-android-' + abi + '"']
    if src.name == "dn2cpp_system_io.cpp":
        return ["-DDN2CPP_POSIX_FILE_WRITE"]
    if src.parent.name == "posix" and ABIS[abi][-1] == 4:
        return ["-D_FILE_OFFSET_BITS=64"]
    if src.name.startswith("generated"):
        return ["-DDN2CPP_SHARED", "-DDN2CPP_ANDROID_JNI"]
    return []


def sources(folder):
    generated = sorted(folder.glob("generated*.cpp"))
    runtime = sorted(p for p in CORE.glob("*.cpp") if p.name != "dn2cpp_interp.cpp")
    builtins = sorted(p for p in (CORE / "intrinsics").glob("*.cpp")
                      if p.stem not in ("dn2cpp_cpu_features", "dn2cpp_icu_locale", "dn2cpp_zlib_native",
                                        "dn2cpp_http2_stream", "dn2cpp_apple_crypto_digest", "dn2cpp_openssl_crypto_digest"))
    posix = CORE / "platform/posix"
    runtime += [posix / ("dn2cpp_" + n + ".cpp") for n in ("signals_unix", "pal_posix", "mmap_posix")]
    return [HERE / "Entry.cpp", *generated, BDW / "extra/gc.c", *runtime, *builtins]


def commands(ndk, abi, folder, archiver):
    driver, gc, cpp, link, group, dso, static, gcc_root, sysroot = options(ndk, abi)
    names = []
    for src in sources(folder):
        obj = src.stem + ".o"
        require(obj not in names, f"Duplicate object name {obj}")
        names.append(obj)
        flags = gc if src.suffix == ".c" else cpp
        yield src, [*driver, *flags, *unit_flags(src, abi), "-c", src, "-o", obj]
    # Link LLVM's ARM unwinder against libdl for the shared object. Static
    # Bionic lacks dladdr. The static check only exercises a nonthrowing entry.
    shared_group = list(group)
    if abi == "armeabi":
        shared_group.insert(1, "-lunwind")
        group.insert(1, "-lgcc")
    yield None, [*driver, *dso, *link, *names, *shared_group, "-ldl", "-o", "libhistorical.so"]
    if ABIS[abi][2] < 21:
        # API 16's libc.a(wchar.o) and libandroid_support.a both define ten
        # functions. Keep the wide-character functions required by libc++ that
        # the support library lacks. The shared object uses unmodified NDK stubs.
        arch = ABIS[abi][1]
        exe = ".exe" if os.name == "nt" else ""
        ar = archiver or gcc_root / "bin" / (arch + "-ar" + exe)
        bfd = gcc_root / "bin" / (arch + "-ld.bfd" + exe)
        symbols = "btowc iswalpha iswcntrl iswdigit iswlower iswprint iswpunct iswspace iswupper iswxdigit"
        symbols += " mbrlen towlower towupper wctob"
        if abi == "armeabi":
            symbols += " wcsxfrm"
        mode = "armelf_linux_eabi" if abi == "armeabi" else "elf32ltsmip"
        archive = sysroot / "usr/lib/libc.a"
        yield archive, [ar, "x", archive, "wchar.o"]
        yield None, [bfd, "-m", mode, "-r", "--gc-sections", *["-u" + s for s in symbols.split()],
                     "wchar.o", "-o", "wchar-needed.o"]
        names.append("wchar-needed.o")
    yield None, [*driver, *static, *link, *names, *group, "-o", "probe"]


def build(ndk, inputs, out, archiver):
    version = (ndk / "source.properties").read_text().strip()
    require("16.1.4479499" in version, "Expected Android NDK r16b")
    info = json.loads((inputs / "export.json").read_text())
    profile = inputs / "profile.json"
    require(info["profile"] == digest(profile), "Profile changed after export")
    profile = json.loads(profile.read_text())
    abi = profile["Abi"]
    require(profile["AndroidApi"] == ABIS[abi][2] and profile["PointerBits"] == 8 * ABIS[abi][-1] and
            profile["privateId"] == "windaot-experimental-android-" + abi and profile["InvariantGlobalization"],
            "Incorrect Android target or globalization profile")
    folder = inputs / "generated"
    require(info["generated"] == {p.name: digest(p) for p in folder.iterdir() if p.is_file()},
            "Generated files changed after export")
    require(not any(out.is_relative_to(p) for p in (ROOT, ndk, inputs)), "Use an independent build directory")
    out.mkdir(parents=True)
    (out / "exports.map").write_text("{ global: historical_probe; windaot_main; local: *; };\n", encoding="ascii")
    headers = {f.relative_to(ROOT).as_posix(): digest(f) for base in (CORE, BDW)
               for f in sorted(base.rglob("*")) if f.suffix in (".h", ".inc", ".c")}
    report = {"ndk": version, "profile": profile, "export": info, "commands": [], "inputs": {}, "headers": headers}
    for source, cmd in commands(ndk, abi, folder, archiver):
        command = list(map(str, cmd))
        report["commands"].append(command)
        if source:
            report["inputs"][str(source)] = digest(source)
        print(abi, command[-1], flush=True)
        subprocess.run(command, cwd=out, check=True)
    report["tools"] = {name: digest(Path(name)) for name in sorted({c[0] for c in report["commands"]})}
    report["files"] = {name: digest(out / name) for name in ("libhistorical.so", "probe")}
    save(out / "build.json", report)


def verify_elf(path, abi):
    _, _, api, _, _, _, machine, ptr = ABIS[abi]
    shared = path.suffix == ".so"
    report = inspect(path, machine, ptr, shared)
    text = subprocess.check_output(["readelf", "-W", "-l", "-d", "--dyn-syms", "-x",
                                    ".note.android.ident", path], text=True, env={**os.environ, "LC_ALL": "C"})
    words = re.findall(r"^\s*0x[0-9a-f]+\s+((?:[0-9a-f]{8}\s+){1,4})", text, re.M)
    data = bytes.fromhex(" ".join(words))
    require(data[:20] == bytes.fromhex("08000000 84000000 01000000") + b"Android\0" and
            int.from_bytes(data[20:24], "little") == api and data[24:29] == b"r16b\0" and
            data[88:96] == b"4479499\0", f"Bad NDK/API note in {path}")
    loads = [l.split() for l in text.splitlines() if l.lstrip().startswith("LOAD ")]
    require(loads and all(int(l[-1], 16) >= 4096 and
                          (int(l[1], 16) - int(l[2], 16)) % 4096 == 0 for l in loads), f"ELF alignment in {path}")
    if shared:
        require("(HASH)" in text and not re.search(r"TEXTREL|GLIBC_|ANDROID_REL|\(RELR", text), str(path))
        require(re.search(r"GLOBAL\s+DEFAULT\s+\d+\s+windaot_main\b", text), "No WindAOT entry")
    return {**report, "api": api, "loadAlignment": [int(l[-1], 16) for l in loads]}


def run(qemu_dir, out):
    info = json.loads((out / "build.json").read_text())
    abi = info["profile"]["Abi"]
    _, _, _, _, emu, cpu, _, ptr = ABIS[abi]
    report = {"build": digest(out / "build.json"), "abi": abi, "cpu": cpu}
    for name in ("libhistorical.so", "probe"):
        require(info["files"][name] == digest(out / name), "ELF changed after linking")
        report[name] = verify_elf(out / name, abi)
    emulator = qemu_dir / ("qemu-" + emu)
    report["emulator"] = subprocess.check_output([emulator, "--version"], text=True).splitlines()[0]
    status, output = run_three(out, [emulator, "-cpu", cpu, "-U", "LD_LIBRARY_PATH", "./probe"])
    expected = f"{TARGETS[abi][3]}\n{ptr}\n{ptr}\nTrue\n" + "False\n" * 4 + "legacy-abi-ok\n"
    require(output == expected, f"{abi} unexpected output {output!r}")
    save(out / "report.json", {**report, "staticRuns": 3, "status": status, "output": output.splitlines()})
    print(abi, output, end="")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    action = parser.add_subparsers(dest="action", required=True)
    builder = action.add_parser("build")
    for option in ("ndk", "input", "out"):
        builder.add_argument("--" + option, required=True, type=Path)
    builder.add_argument("--ar", type=Path, help="archive extractor if the NDK copy omits binutils ar")
    runner = action.add_parser("run")
    runner.add_argument("--out", required=True, type=Path)
    runner.add_argument("--qemu-dir", type=Path, default=Path("/usr/bin"))
    args = parser.parse_args()
    if args.action == "build":
        build(args.ndk.resolve(), args.input.resolve(), args.out.resolve(), args.ar.resolve() if args.ar else None)
    else:
        run(args.qemu_dir.resolve(), args.out.resolve())
