#!/usr/bin/env python3
r"""Build and run Linux ABI, text, collection and socket probes on x64 Linux.

The CMake toolchain selects the cross compiler. Pass the guest root containing
lib/ and the dynamic loader to QEMU. For Ubuntu cross packages, run

  python3 evaluation/check_linux_targets.py --tool ./windaot --out ./le-check \
    --target ppc64le --toolchain-file evaluation/linux-gnu.cmake \
    --emulator qemu-ppc64le --sysroot /usr/powerpc64le-linux-gnu --cpu power9

For unpacked cross packages, set CC and CXX to the target drivers, put the
matching binutils on PATH and pass --compiler-sysroot <prefix> in addition
to --sysroot <prefix>/usr/<triplet>. A quick export-only check needs neither:

  python3 evaluation/check_linux_targets.py --tool ./windaot --out ./sparc \
    --target sparc64 --min-os 2.39 --cases RuntimePlatform Portability --export-only

To compare another target or GC against identical IL, pass --inputs ./sparc
and the same --cases (or a subset) with a fresh --out directory.

Use --cases Endian BrotliIo to check native layout and exchange Brotli frames
between CoreCLR and the target in both directions.
"""
import argparse
import json
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import sys
import zlib

from check_linux import ROOT, check_archive, check_run, digest, require, run


CASES = ("UnalignedVariants", "BitCastContracts", "RuntimePlatform", "Utf8Words", "StringComparers", "HashSeeds", "LoadMessages",
         "StreamApm", "AsyncFiles", "RuntimeAsyncAwaiters", "UnixSockets", "UnixLinks", "FileWatch")
OPTIONAL_CASES = ("ArchiveFiles", "CancellationEvents", "SocketEvents", "Accessors", "Portability",
                  "LinuxFileTime64", "BclAbi", "Endian", "BrotliIo")


# ELF width, byte order, e_machine, .NET Architecture display name, RID suffix.
# -1 denotes an ISA without a corresponding .NET 11 Architecture member.
TARGETS = {
    "x64": (64, "little", 62, "X64", "x64"),
    "x86": (32, "little", 3, "X86", "x86"),
    "arm32": (32, "little", 40, "Arm", "arm"),
    "arm64": (64, "little", 183, "Arm64", "arm64"),
    "ppc64": (64, "big", 21, "-1", "ppc64"),
    "ppc64le": (64, "little", 21, "Ppc64le", "ppc64le"),
    "armv5": (32, "little", 40, "Arm", "armv5"),
    "armv6": (32, "little", 40, "Armv6", "armv6"),
    "riscv32": (32, "little", 243, "-1", "riscv32"),
    "riscv64": (64, "little", 243, "RiscV64", "riscv64"),
    "ppc32": (32, "big", 20, "-1", "ppc32"),
    "mips32": (32, "big", 8, "-1", "mips32"),
    "mips32le": (32, "little", 8, "-1", "mips32le"),
    "mips64": (64, "big", 8, "-1", "mips64"),
    "mips64le": (64, "little", 8, "-1", "mips64le"),
    "s390x": (64, "big", 22, "S390x", "s390x"),
    "loongarch32": (32, "little", 258, "-1", "loongarch32"),
    "loongarch64": (64, "little", 258, "LoongArch64", "loongarch64"),
    "sh4": (32, "little", 42, "-1", "sh4"),
    "sparc64": (64, "big", 43, "-1", "sparc64"),
}
ABIS = {"x64": "sysv-amd64", "x86": "sysv-i386", "arm32": "aapcs32", "arm64": "aapcs64", "ppc64": "ppc64", "ppc64le": "ppc64le"}
EXPERIMENTAL = {"armv5": ("aapcs32-soft", "armv5te"), "armv6": ("aapcs32-soft", "armv6"), "riscv32": ("ilp32d", "riscv32"), "riscv64": ("lp64d", "riscv64"),
                "ppc32": ("ppc32", "powerpc"), "mips32": ("o32", "mips32"), "mips32le": ("o32", "mips32"),
                "mips64": ("n64", "mips64"), "mips64le": ("n64", "mips64"),
                "s390x": ("s390x", "z/Architecture"), "loongarch32": ("ilp32d", "loongarch32"), "loongarch64": ("lp64d", "loongarch64"),
                "sparc64": ("sparcv9", "sparcv9"), "sh4": ("sh4-linux", "sh4")}


def platform_output(bits, arch, suffix):
    return (f"process={arch}\nos={arch}\nprocess64={bits == 64}\nsystem64={bits == 64}\n"
            f"ridData=linux-{suffix}\nrid=linux-{suffix}\nwidth={bits // 8}\ntarget=linux\n").encode()


def expected_output(name, target, reference):
    bits, order, _, arch, suffix = TARGETS[target]
    if name == "RuntimePlatform":
        require(reference == platform_output(64, "X64", "x64"), "Expected an x64 Linux CoreCLR baseline")
        return platform_output(bits, arch, suffix)
    if name == "BclAbi":
        require(reference == b"abi ptr=8 long=8 nfloat=8 little=True\nPASS BCL ABI\n", "Unexpected CoreCLR ABI")
        size = bits // 8
        return f"abi ptr={size} long={size} nfloat={size} little={order == 'little'}\nPASS BCL ABI\n".encode()
    if name == "Endian":
        # Only the memory-order banner changes. All layout checks must still pass.
        require(reference.startswith(b"memory LE\n"), "Unexpected CoreCLR byte order")
        return reference if order == "little" else reference.replace(b"memory LE\n", b"memory BE\n", 1)
    if name == "Portability":
        # Only the packed pointer and first byte of the two integer fields vary.
        # Keep RVA data, generic dispatch, collections, motion and wide arithmetic exact.
        prefix = b"layout\n8\n15\n7\n68\n120\nTrue\nrva\n"
        require(reference.startswith(prefix) and reference.endswith(b"end\n"), "Unexpected CoreCLR layout probe")
        little = order == "little"
        width = bits // 8
        return (f"layout\n{width}\n{7 + width}\n7\n{0x44 if little else 0x11}\n"
                f"{0x78 if little else 0x12}\n{little}\nrva\n").encode() + reference[len(prefix):]
    return reference


ARCH = {name: spec[:3] for name, spec in TARGETS.items()}
ARCH["x64"] = (64, "little", 62)


def elf_target(header, attributes):
    """Resolve the Linux ABI without guessing between CPUs that share e_machine."""
    require(header[:4] == b"\x7fELF" and len(header) >= 52 and header[4] in (1, 2)
            and header[5] in (1, 2) and header[6] == 1, "Invalid ELF header")
    order = "little" if header[5] == 1 else "big"
    bits = header[4] * 32
    require(bits == 32 or len(header) >= 64, "Short ELF64 header")
    require(int.from_bytes(header[16:18], order) in (2, 3), "Expected an executable or shared object")
    machine = int.from_bytes(header[18:20], order)
    offset = 36 if bits == 32 else 48
    flags = int.from_bytes(header[offset:offset + 4], order)
    matches = [name for name, spec in ARCH.items() if spec == (bits, order, machine)]
    if "arm32" in matches:
        require(flags >> 24 == 5, "Expected ARM EABI5")
        if flags & 0x600 == 0x200 and re.search(r"Tag_CPU_arch:\s+v5TEJ?\b", attributes):
            return "armv5", flags
        if flags & 0x600 == 0x200 and re.search(r"Tag_CPU_arch:\s+v6(?:KZ?|T2)?\b", attributes):
            return "armv6", flags
        require(flags & 0x600 == 0x400 and re.search(r"Tag_CPU_arch:\s+v[78]\b", attributes),
                "Expected ARMv5TE/ARMv6 soft-float or ARMv7+ hard-float CPU attributes")
        return "arm32", flags
    require(len(matches) == 1, f"Unsupported ELF machine {machine} ({bits}-bit {order}-endian)")
    target = matches[0]
    if target in ("loongarch32", "loongarch64"):
        require(flags & 7 == 3, "Expected the LoongArch double-float ABI")
    elif target.startswith("riscv"):
        require(flags & 6 == 4, "Expected the RISC-V double-float ABI")
    elif target.startswith("mips32"):
        require(flags & 0xf060 == 0x1000, "Expected MIPS O32")
    elif target.startswith("mips64"):
        require(flags & 0xf060 == 0, "Expected MIPS N64")
        require(re.search(r"FP ABI:\s+Hard float", attributes), "Expected MIPS N64 hard float")
    return target, flags


def check_debuglink(image, sections, debug, order):
    # A .dbg from another build may have the right name and DWARF sections.
    # GDB interprets the stored checksum in the target's byte order.
    section = re.search(r"\.gnu_debuglink\s+PROGBITS\s+\w+\s+(\w+)\s+(\w+)", sections)
    require(section, f"Missing debug link in {image}")
    offset, size = (int(field, 16) for field in section.groups())
    with image.open("rb") as stream:
        stream.seek(offset)
        link = stream.read(size)
    name = debug.name.encode() + b"\0"
    checksum = 0
    with debug.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            checksum = zlib.crc32(chunk, checksum)
    require(len(link) == size == (len(name) + 3) // 4 * 4 + 4 and link.startswith(name)
            and int.from_bytes(link[-4:], order) == checksum, f"Debug link mismatch for {debug}")


def inspect_elf(directory, image, target, emulator, readelf, symbols):
    bits, order, machine, _, _ = TARGETS[target]
    with image.open("rb") as stream:
        header = stream.read(64)
    run(directory, "elf", [readelf, "-W", "-h", "-l", "-d", "-S", "-A", image])
    info = (directory / "elf.log").read_text(encoding="utf-8")
    stacks = [row.split()[-2] for row in info.splitlines() if row.lstrip().startswith("GNU_STACK ")]
    require(stacks == ["RW"], f"Expected one non-executable GNU_STACK on {image}, found {stacks}")
    actual, flags = elf_target(header, info)
    require(actual == target, f"Expected {target} ELF, found {actual} in {image}")
    debug = image.parents[1] / "symbols" / (image.name + ".dbg")
    require((".debug_info" in info) == (symbols == "keep")
            and (".gnu_debuglink" in info) == debug.is_file() == (symbols == "separate"),
            f"Unexpected {symbols} symbol layout for {image}")
    if symbols == "separate":
        check_debuglink(image, info, debug, order)
        run(directory, "symbols", [readelf, "-W", "-S", debug])
        require(".debug_info" in (directory / "symbols.log").read_text(), f"Missing debug data in {debug}")
    needed = re.findall(r"\(NEEDED\).*?\[(.*?)\]", info)
    if needed:
        loader = [*emulator, "LD_TRACE_LOADED_OBJECTS=1", image] if target == "x64" else [*emulator, "-E", "LD_TRACE_LOADED_OBJECTS=1", image]
        trace = check_run(directory, "loader", loader)
        require(b"not found" not in trace and all(lib.encode() in trace for lib in needed),
                f"Unresolved dynamic dependencies in {directory}")
        info += trace.decode()
    require(not re.search(r"lib(?:coreclr|hostfxr|hostpolicy|clrjit|System\.)", info, re.I),
            f"Managed runtime dependency in {directory}")
    return {"bits": bits, "byteOrder": order, "machine": machine, "flags": flags, "stack": stacks[0], "needed": needed,
            "debug": digest(debug) if debug.is_file() else None}


def check_arm_mismatch(directory, image, target, readelf):
    # EM_ARM is shared. Every other ARM profile must fail
    # on the CPU attribute even when there is no glibc version ceiling.
    for other, diagnostic in (("armv5", "Expected ARMv5TE"), ("armv6", "Expected ARMv6"), ("arm32", "Expected ARMv7")):
        if target == other:
            continue
        result = subprocess.run(["cmake", "-DWINDAOT_PLATFORM=linux", f"-DWINDAOT_CPU={other}",
                             f"-DWINDAOT_READELF={readelf}", f"-DWINDAOT_IMAGE={image}",
                             "-P", directory / "project/CheckElf.cmake"], cwd=directory, text=True,
                            stdin=subprocess.DEVNULL, capture_output=True, timeout=30)
        (directory / f"arm-mismatch-{other}.log").write_text(result.stdout + result.stderr, encoding="utf-8")
        require(result.returncode != 0 and diagnostic in result.stderr, f"Expected rejection of {target} as {other}")


def check_gc_modes(directory, command, expected):
    """Portability holds an interior pointer and a generic list across five collections."""
    runs = []
    for value, mode in (("0", "stop-the-world"), ("1", "incremental")):
        result = subprocess.run(command, cwd=directory, input=b"", capture_output=True, timeout=60,
                                env={**os.environ, "DN2CPP_GC_STATS": "1", "DN2CPP_GC_INCREMENTAL": value})
        (directory / f"GC-{mode}.out").write_bytes(result.stdout)
        (directory / f"GC-{mode}.err").write_bytes(result.stderr)
        require(result.returncode == 0 and result.stdout == expected, f"GC {mode} output mismatch in {directory}")
        stats = result.stderr.decode()
        version = re.search(r"^\[dn2cpp\] GC version: ([0-9.]+)$", stats, re.M)
        active = re.findall(r"^\[dn2cpp\] GC mode: ([a-z-]+)\b", stats, re.M)
        count = re.search(r"^collections \(GC_no\): (\d+)$", stats, re.M)
        require(version and active == [mode] and count and int(count[1]) >= 5,
                f"Missing GC {mode} evidence in {directory}")
        runs.append(dict(mode=mode, version=version[1], collections=int(count[1])))
    return runs


def check_runtime(runtime, backend):
    # -D alone cannot change the collector in an imported static library.
    trees = set(re.findall(r"/(bdwgc(?:-upstream)?)/include\b", runtime.read_text(encoding="utf-8")))
    require(trees == {"bdwgc" if backend == "unity" else "bdwgc-upstream"},
            f"Cannot verify {backend} GC in {runtime}, found {sorted(trees)}")


def input_files(folder):
    files = {}
    for path in sorted(folder.rglob("*")):
        require(not path.is_symlink() and (path.is_dir() or path.is_file()), f"Unexpected input entry: {path}")
        if path.is_file():
            files[path.relative_to(folder).as_posix()] = digest(path)
    return files


def prepare_input(inputs, name, directory):
    dest = directory / "input"
    if inputs:
        source = inputs / name / "input"
        require(source.is_dir() and source.resolve() == source, f"Missing or linked input directory: {source}")
        files = input_files(source)
        for suffix in (".dll", ".deps.json", ".runtimeconfig.json"):
            require(name + suffix in files, f"Missing {source / (name + suffix)}")
        # Older reports pinned the entry DLL only. New runs pin the whole input tree.
        report = inputs / "targets.json"
        if report.is_file():
            rows = [r for r in json.loads(report.read_text(encoding="utf-8"))["results"] if r.get("name", r.get("case")) == name]
            # The musl report format stores all input files rather than a
            # duplicate standalone entry-DLL digest. Require the same exact
            # input inventory before reusing either kind of report.
            require(len(rows) == 1 and rows[0].get("input", rows[0].get("inputFiles", {}).get(name + ".dll")) == files[name + ".dll"]
                    and rows[0].get("inputFiles", files) == files, f"Inputs differ from {report} for {name}")
        shutil.copytree(source, dest, symlinks=True)
        require(input_files(dest) == files, f"Input copy differs for {name}")
        print("Reusing", source, flush=True)
        return files

    # The package sample also targets .NET 10. Use the same installed .NET 11
    # SDK, reference pack and CoreCLR as all other probes, without editing it.
    tfm = ["-p:TargetFramework=net11.0", "-p:TargetFrameworks=net11.0"] if name == "Portability" else []
    run(directory, "managed", ["dotnet", "build", ROOT / name / (name + ".csproj"), "-c", "Release",
                               "--disable-build-servers", "-m:1", "-nr:false", "-p:UseSharedCompilation=false",
                               "-p:UseAppHost=false", "-p:NuGetAudit=false", "-p:DebugType=None",
                               "-p:DebugSymbols=false", *tfm, "--artifacts-path", directory / "il", "-o", dest])
    return input_files(dest)


def run_case(directory, name, stage, command, expected=None):
    if name != "BrotliIo":
        return check_run(directory, stage, command, expected)

    # Different encoders can produce different valid streams. Compare the
    # bytes after decoding each stream with the other implementation.
    data = bytes(range(256)) * 257 + b"WindAOT"
    source = directory / "plain.bin"
    frame = directory / (stage + ".br")
    if stage == "CoreCLR":
        source.write_bytes(data)
    size = check_run(directory, stage + "-encode", [*command, "encode", source, frame, "6"])
    require(int(size) == frame.stat().st_size, f"Incorrect Brotli frame size for {stage}")

    def decode(label, reader, compressed):
        output = directory / (label + ".bin")
        result = check_run(directory, label, [*reader, "decode", compressed, output, str(len(data))], expected)
        require(int(result) == len(data) and output.read_bytes() == data, f"Brotli mismatch for {label}")
        return result

    if stage != "CoreCLR":
        decode(stage + "-to-CoreCLR", ["dotnet", directory / "input/BrotliIo.dll"], frame)
    return decode(stage, command, directory / "CoreCLR.br")


def probe(options, name, runtime):
    print("Checking", options.target, name, flush=True)
    directory = options.out / name
    directory.mkdir()
    app = directory / "input" / (name + ".dll")
    files = prepare_input(options.inputs, name, directory)
    before = files[app.name]
    reference = run_case(directory, name, "CoreCLR", ["dotnet", app])
    expected = expected_output(name, options.target, reference)
    (directory / "expected.out").write_bytes(expected)
    project = directory / "project"
    tool = ["dotnet", options.tool] if options.tool.suffix == ".dll" else [options.tool]
    minimum = ["--min-os", options.min_os] if options.min_os else []
    pack = ["--runtime-pack", options.runtime_pack] if options.runtime_pack else []
    globalization = ["--invariant-globalization", "true"] if options.invariant_globalization else []
    run(directory, "export", [*tool, app, "--platform", "linux", "--target", options.target,
                              *minimum, *pack, *globalization, "--jobs", str(options.jobs), "-o", project], timeout=options.export_timeout)
    manifest = json.loads((project / "windaot.json").read_text(encoding="utf-8"))
    bits, order, _, _, suffix = TARGETS[options.target]
    profile = manifest["targetProfile"]
    if options.target in EXPERIMENTAL:
        require(profile["experimental"] and (profile["abi"], profile["instructionSet"]) == EXPERIMENTAL[options.target],
                f"Unexpected experimental ABI: {profile}")
    else:
        require(not profile["experimental"] and profile["abi"] == ABIS[options.target], f"Unexpected ABI: {profile}")
    require(manifest["runtimePack"]["rid"] == "linux-" + suffix and profile["pointerBits"] == bits
            and profile["byteOrder"] == order and profile["runtimeIdentifier"] == "linux-" + suffix
            and profile["baseline"] == "glibc" and profile["minOS"] == options.min_os,
            f"Unexpected Linux target profile: {profile}")
    require(manifest["app"] == name and manifest["platform"] == "linux" and manifest["target"] == options.target
            and manifest["standard"] == "c++11" and manifest["ilDiet"] and not manifest["interpreter"]
            and len(manifest["assemblies"]) == 1 and manifest["assemblies"][0]["Sha256"].lower() == before,
            f"Unexpected export at {project}")
    if options.runtime_pack:
        catalogue = json.loads((options.runtime_pack / "windaot-runtime.json").read_text(encoding="utf-8"))
        selected = catalogue["targets"]["linux-" + suffix]
        actual_pack = manifest["runtimePack"]
        require(bytes.fromhex(actual_pack["manifestSha256"]) == bytes.fromhex(digest(options.runtime_pack / "windaot-runtime.json"))
                and actual_pack["origin"] == selected["origin"]
                and bytes.fromhex(actual_pack["coreLibSha256"]) == bytes.fromhex(selected["coreLib"]),
                f"Unexpected CoreLib provenance: {actual_pack}")
    require(digest(app) == before and (project / "CMakeLists.txt").is_file()
            and (project / "generated/generated.cpp").is_file(), f"Incomplete export for {name}")
    info = {"name": name, "input": before, "inputFiles": files,
            "tool": manifest["version"], "framework": manifest["framework"],
            "manifest": digest(project / "SHA256SUMS"), "profile": profile,
            "coreclr": digest(directory / "CoreCLR.out"), "expected": digest(directory / "expected.out"), "runtimePack": manifest["runtimePack"]}
    if options.export_only:
        print("EXPORTED", options.target, name, before, flush=True)
        return None, info
    build = directory / "native"
    flags = ["-DCMAKE_BUILD_TYPE=Release", "-DDN2CPP_PORTABLE_WIDE=ON",
             f"-DDN2CPP_GC_BACKEND={options.gc_backend}", f"-DWINDAOT_SYMBOLS={options.symbols}"]
    if options.target != "x64":
        flags.append(f"-DCMAKE_TOOLCHAIN_FILE={options.toolchain_file}")
    if options.compiler_sysroot:
        flags.append(f"-DCMAKE_SYSROOT={options.compiler_sysroot}")
    if runtime:
        flags.append(f"-DDN2CPP_RUNTIME_EXPORT={runtime}")
    elif options.gc_backend == "upstream":
        require((project / "native/third_party/bdwgc-upstream/extra/gc.c").is_file(),
                "This export does not bundle upstream GC. Use a matching development --runtime-export.")
    run(directory, "configure", ["cmake", "-S", project, "-B", build, "-G", "Ninja", *flags], timeout=options.configure_timeout)
    runtime = runtime or (build / "dn2cpp-targets.cmake").resolve(strict=True)
    check_runtime(runtime, options.gc_backend)
    cache = dict(re.findall(r"^(CMAKE_\w+):\w+=(.+)$", (build / "CMakeCache.txt").read_text(), re.M))
    run(directory, "compile", ["cmake", "--build", build, "--target", "app", "--parallel", str(options.jobs)],
        timeout=options.compile_timeout)
    if options.min_os:
        # Use the export's deployment check, including nonnumeric GLIBC_ABI_DT_RELR.
        result = re.search(r"WindAOT ELF: Linux (\w+), highest direct requirement GLIBC_([\d.]+), requested ([\d.]+)",
                           (directory / "compile.log").read_text())
        require(result and result[1] == options.target and result[3] == options.min_os,
                "No matching glibc deployment check in compile.log")
        info["directGlibc"] = result[2]
    image = build / "bin" / name
    emulator = ["/usr/bin/env", "-u", "LD_LIBRARY_PATH", "-u", "DOTNET_ROOT", "PATH=/nonexistent"] if options.target == "x64" else [options.emulator, "-L", options.sysroot, "-U", "LD_LIBRARY_PATH", "-U", "DOTNET_ROOT",
                "-E", "PATH=/nonexistent"]
    if options.guest_library_path:
        emulator += ["-E", "LD_LIBRARY_PATH=" + options.guest_library_path]
        info["guestLibraryPath"] = options.guest_library_path
    if options.cpu:
        emulator += ["-cpu", options.cpu]
    readelf = cache.get("CMAKE_READELF", "readelf")
    elf = inspect_elf(directory, image, options.target, emulator, readelf, options.symbols)
    if options.target in ("armv5", "armv6", "arm32") and name == "RuntimePlatform":
        check_arm_mismatch(directory, image, options.target, readelf)
    for i in range(options.repeat):
        run_case(directory, name, f"WindAOT-{i}", [*emulator, image], expected)
    if name == "Portability":
        info["gcModes"] = check_gc_modes(directory, [*emulator, image], expected)
    if name == "ArchiveFiles":
        check_archive(directory, [*emulator, image], expected)
    require(digest(app) == before, f"Input changed for {name}")
    print("PASS", options.target, name, before, flush=True)
    info.update(image=digest(image), elf=elf, stdout=digest(directory / "WindAOT-0.out"))
    return runtime, info


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--tool", required=True, type=Path)
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--inputs", type=Path, help="Copy <case>/input from a prior output root instead of rebuilding")
    parser.add_argument("--target", required=True, choices=TARGETS)
    parser.add_argument("--export-only", action="store_true", help="Check IL, CoreCLR and generated project only")
    parser.add_argument("--min-os", help="Direct glibc requirement ceiling passed to the exporter, e.g. 2.39")
    parser.add_argument("--toolchain-file", type=Path, default=ROOT / "linux-gnu.cmake")
    parser.add_argument("--compiler-sysroot", type=Path, help="CMAKE_SYSROOT for an unpacked cross toolchain")
    parser.add_argument("--emulator", help="QEMU user-mode binary on PATH or absolute path")
    parser.add_argument("--sysroot", type=Path, help="Guest loader prefix for qemu -L")
    parser.add_argument("--guest-library-path", help="Explicit colon-separated guest absolute library paths for cross sysroots with nonstandard layout")
    parser.add_argument("--gc-backend", choices=("unity", "upstream"), default="unity")
    parser.add_argument("--symbols", choices=("strip", "keep", "separate"), default="strip")
    parser.add_argument("--runtime-export", type=Path, help="Matching Release runtime for this target and tool")
    parser.add_argument("--runtime-pack", type=Path, help="Locked target bundle for conversion")
    parser.add_argument("--invariant-globalization", action="store_true", help="Exercise the invariant-only contract explicitly")
    parser.add_argument("--cpu", help="Optional QEMU CPU model")
    parser.add_argument("--cases", nargs="+", choices=(*CASES, *OPTIONAL_CASES), default=CASES)
    parser.add_argument("--jobs", default=2, type=int, choices=range(1, 17), metavar="N",
                        help="Build jobs (1 to 16, default 2)")
    parser.add_argument("--repeat", default=3, type=int, choices=range(1, 65), metavar="N",
                        help="Runs per image (1 to 64, default 3)")
    parser.add_argument("--export-timeout", type=int, default=600, metavar="SECONDS", help="Maximum export duration for each probe")
    parser.add_argument("--configure-timeout", type=int, default=600, metavar="SECONDS", help="Maximum CMake configure duration for each probe")
    parser.add_argument("--compile-timeout", type=int, default=1800, metavar="SECONDS", help="Maximum native compile duration for each probe")
    options = parser.parse_args()
    require(min(options.export_timeout, options.configure_timeout, options.compile_timeout) > 0, "Stage timeouts must be positive")
    require(len(set(options.cases)) == len(options.cases), "Duplicate test case")
    require(sys.platform == "linux" and platform.machine() == "x86_64", "Run on x64 Linux")
    runtime = None
    options.tool = options.tool.resolve(strict=True)
    if options.runtime_pack:
        options.runtime_pack = options.runtime_pack.resolve(strict=True)
    if options.export_only:
        require(not options.runtime_export, "--runtime-export needs a native build")
    elif options.target == "x64":
        if options.emulator or options.sysroot or options.cpu or options.compiler_sysroot:
            parser.error("x64 runs directly; omit emulator, CPU and sysroot options")
        if options.runtime_export:
            runtime = options.runtime_export.resolve(strict=True)
            check_runtime(runtime, options.gc_backend)
    else:
        if not options.emulator or not options.sysroot:
            parser.error("--emulator and --sysroot are required unless --export-only is set")
        options.toolchain_file = options.toolchain_file.resolve(strict=True)
        if options.compiler_sysroot:
            options.compiler_sysroot = options.compiler_sysroot.resolve(strict=True)
            require(options.compiler_sysroot.is_dir(), "Expected a directory for --compiler-sysroot")
        options.sysroot = options.sysroot.resolve(strict=True)
        emulator = shutil.which(options.emulator)
        require(options.sysroot.is_dir() and emulator, "Check --sysroot and --emulator")
        options.emulator = Path(emulator).resolve(strict=True)
        if options.target == "armv5" and not options.cpu:
            options.cpu = "arm926"
        if options.target == "armv6" and not options.cpu:
            # A newer default CPU can expose an ARMv7 uname to RuntimePlatform.
            options.cpu = "arm1176"
        if options.runtime_export:
            runtime = options.runtime_export.resolve(strict=True)
            check_runtime(runtime, options.gc_backend)
    if options.guest_library_path:
        require(options.target != "x64" and not options.export_only and all(p.startswith("/") and ".." not in p.split("/") for p in options.guest_library_path.split(":")),
                "Guest library paths require cross execution and absolute guest directories")
    require(not options.out.is_symlink(), "Use a fresh output directory")
    options.out = options.out.resolve()
    if options.inputs:
        options.inputs = options.inputs.resolve(strict=True)
        require(options.inputs.is_dir() and not options.out.is_relative_to(options.inputs),
                "Use a previous output root for --inputs and place --out outside it")
    options.out.mkdir(parents=True)
    os.environ["WINDAOT_TARGET"] = options.target
    os.environ["LC_ALL"] = "C.UTF-8"
    os.environ["CXXFLAGS"] = os.environ.get("CXXFLAGS", "") + " -pedantic-errors"
    results = []
    for name in options.cases:
        runtime, info = probe(options, name, runtime)
        if options.inputs:
            require(input_files(options.inputs / name / "input") == info["inputFiles"]
                    == input_files(options.out / name / "input"), f"Frozen inputs changed for {name}")
        results.append(info)
        # Preserve each completed probe when a later probe fails or the host restarts.
        (options.out / name / "result.json").write_text(json.dumps(info, indent=2) + "\n", encoding="utf-8")
    require(len({(r["tool"], r["framework"]) for r in results}) == 1, "Tool or framework changed during test")
    report = {"target": options.target, "tool": digest(options.tool), "exportOnly": options.export_only,
              "inputsFrom": str(options.inputs) if options.inputs else None, "minOS": options.min_os, "results": results}
    if not options.export_only:
        report.update(toolchain=digest(options.toolchain_file) if options.target != "x64" else None, runtimeExport=digest(runtime),
                      externalRuntime=bool(options.runtime_export), gcBackend=options.gc_backend, symbols=options.symbols,
                      emulator=digest(options.emulator) if options.emulator else None, cpu=options.cpu, repeat=options.repeat, direct=options.target == "x64")
    (options.out / "targets.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
