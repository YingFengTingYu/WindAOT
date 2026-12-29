#!/usr/bin/env python3
r"""Cross-build and run Linux ABI, text, collection and socket probes on x64 Linux.

The CMake toolchain selects the cross compiler. Pass the guest root containing
lib/ and the dynamic loader to QEMU. For Ubuntu cross packages, run

  python3 evaluation/check_linux_targets.py --tool ./windaot --out ./le-check \
    --target ppc64le --toolchain-file evaluation/linux-gnu.cmake \
    --emulator qemu-ppc64le --sysroot /usr/powerpc64le-linux-gnu --cpu power9
"""
import argparse
import json
import os
from pathlib import Path
import platform
import re
import shutil
import sys

from check_linux import ROOT, check_archive, check_run, digest, require, run


CASES = ("UnalignedVariants", "BitCastContracts", "RuntimePlatform", "Utf8Words", "StringComparers", "HashSeeds", "LoadMessages",
         "StreamApm", "AsyncFiles", "RuntimeAsyncAwaiters", "UnixSockets", "UnixLinks", "FileWatch")
OPTIONAL_CASES = ("ArchiveFiles", "CancellationEvents", "SocketEvents", "Accessors")


# ELF width, byte order, e_machine, .NET Architecture display name, RID suffix.
# Big-endian PPC64 has no corresponding .NET 11 Architecture enum member.
TARGETS = {
    "x86": (32, "little", 3, "X86", "x86"),
    "arm32": (32, "little", 40, "Arm", "arm"),
    "arm64": (64, "little", 183, "Arm64", "arm64"),
    "ppc64": (64, "big", 21, "-1", "ppc64"),
    "ppc64le": (64, "little", 21, "Ppc64le", "ppc64le"),
    "riscv64": (64, "little", 243, "RiscV64", "riscv64"),
    "riscv32": (32, "little", 243, "-1", "riscv32"),
    "ppc32": (32, "big", 20, "-1", "ppc32"),
    "mips32": (32, "big", 8, "-1", "mips32"),
    "mips32le": (32, "little", 8, "-1", "mips32le"),
    "loongarch64": (64, "little", 258, "LoongArch64", "loongarch64"),
    "sparc64": (64, "big", 43, "-1", "sparc64"),
    "s390x": (64, "big", 22, "S390x", "s390x"),
    "armv6": (32, "little", 40, "Armv6", "armv6"),
}


def platform_output(bits, arch, suffix):
    return (f"process={arch}\nos={arch}\nprocess64={bits == 64}\nsystem64={bits == 64}\n"
            f"ridData=linux-{suffix}\nrid=linux-{suffix}\nwidth={bits // 8}\ntarget=linux\n").encode()


def inspect_elf(directory, image, target, emulator):
    bits, order, machine, _, _ = TARGETS[target]
    with image.open("rb") as stream:
        header = stream.read(20)
    require(len(header) == 20 and header[:4] == b"\x7fELF"
            and header[4] == bits // 32 and header[5] == (1 if order == "little" else 2)
            and int.from_bytes(header[18:20], order) == machine, f"Unexpected ELF for {target}: {image}")
    run(directory, "elf", ["readelf", "-W", "-h", "-l", "-d", image])
    info = (directory / "elf.log").read_text(encoding="utf-8")
    needed = re.findall(r"\(NEEDED\).*?\[(.*?)\]", info)
    if needed:
        trace = check_run(directory, "loader", [*emulator, "-E", "LD_TRACE_LOADED_OBJECTS=1", image])
        require(b"not found" not in trace and all(lib.encode() in trace for lib in needed),
                f"Unresolved dynamic dependencies in {directory}")
        info += trace.decode()
    require(not re.search(r"lib(?:coreclr|hostfxr|hostpolicy|clrjit|System\.)", info, re.I),
            f"Managed runtime dependency in {directory}")
    return {"bits": bits, "byteOrder": order, "machine": machine, "needed": needed}


def probe(options, name, runtime):
    print("Checking", options.target, name, flush=True)
    directory = options.out / name
    directory.mkdir()
    app = directory / "input" / (name + ".dll")
    run(directory, "managed", ["dotnet", "build", ROOT / name / (name + ".csproj"), "-c", "Release",
                               "--disable-build-servers", "-m:1", "-nr:false", "-p:UseSharedCompilation=false",
                               "-p:UseAppHost=false", "-p:NuGetAudit=false", "-p:DebugType=None",
                               "-p:DebugSymbols=false", "--artifacts-path", directory / "il", "-o", app.parent])
    before = digest(app)
    reference = check_run(directory, "CoreCLR", ["dotnet", app])
    expected = reference
    if name == "RuntimePlatform":
        require(reference == platform_output(64, "X64", "x64"), "Expected an x64 Linux CoreCLR baseline")
        bits, _, _, arch, suffix = TARGETS[options.target]
        expected = platform_output(bits, arch, suffix)
    project = directory / "project"
    tool = ["dotnet", options.tool] if options.tool.suffix == ".dll" else [options.tool]
    run(directory, "export", [*tool, app, "--platform", "linux", "--target", options.target,
                              "--jobs", str(options.jobs), "-o", project])
    manifest = json.loads((project / "windaot.json").read_text(encoding="utf-8"))
    require(manifest["app"] == name and manifest["platform"] == "linux" and manifest["target"] == options.target
            and manifest["standard"] == "c++11" and manifest["ilDiet"] and not manifest["interpreter"]
            and len(manifest["assemblies"]) == 1 and manifest["assemblies"][0]["Sha256"].lower() == before,
            f"Unexpected export at {project}")
    build = directory / "native"
    flags = ["-DCMAKE_BUILD_TYPE=Release", "-DDN2CPP_PORTABLE_WIDE=ON",
             f"-DCMAKE_TOOLCHAIN_FILE={options.toolchain_file}"]
    if options.target in ("loongarch64", "sparc64"):
        flags.append("-DDN2CPP_GC_BACKEND=upstream")
    if runtime:
        flags.append(f"-DDN2CPP_RUNTIME_EXPORT={runtime}")
    run(directory, "configure", ["cmake", "-S", project, "-B", build, "-G", "Ninja", *flags])
    run(directory, "compile", ["cmake", "--build", build, "--target", "app", "--parallel", str(options.jobs)],
        timeout=1800)
    image = build / "bin" / name
    emulator = [options.emulator, "-L", options.sysroot, "-U", "LD_LIBRARY_PATH", "-U", "DOTNET_ROOT",
                "-E", "PATH=/nonexistent"]
    if options.cpu:
        emulator += ["-cpu", options.cpu]
    elf = inspect_elf(directory, image, options.target, emulator)
    for i in range(options.repeat):
        check_run(directory, f"WindAOT-{i}", [*emulator, image], expected)
    if name == "ArchiveFiles":
        check_archive(directory, [*emulator, image], expected)
    require(digest(app) == before, f"Input changed for {name}")
    print("PASS", options.target, name, before, flush=True)
    runtime = runtime or (build / "dn2cpp-targets.cmake").resolve(strict=True)
    return runtime, {
        "name": name, "input": before, "tool": manifest["version"], "framework": manifest["framework"],
        "manifest": digest(project / "SHA256SUMS"), "image": digest(image), "elf": elf,
        "coreclr": digest(directory / "CoreCLR.out"), "stdout": digest(directory / "WindAOT-0.out")}


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--tool", required=True, type=Path)
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--target", required=True, choices=TARGETS)
    parser.add_argument("--toolchain-file", required=True, type=Path)
    parser.add_argument("--emulator", required=True, help="QEMU user-mode binary on PATH or absolute path")
    parser.add_argument("--sysroot", required=True, type=Path, help="Guest loader prefix for qemu -L")
    parser.add_argument("--runtime-export", type=Path, help="Matching Release runtime for this target and tool")
    parser.add_argument("--cpu", help="Optional QEMU CPU model")
    parser.add_argument("--cases", nargs="+", choices=(*CASES, *OPTIONAL_CASES), default=CASES)
    parser.add_argument("--jobs", default=2, type=int, choices=range(1, 17), metavar="N",
                        help="Build jobs (1 to 16, default 2)")
    parser.add_argument("--repeat", default=3, type=int, choices=range(1, 65), metavar="N",
                        help="Runs per image (1 to 64, default 3)")
    options = parser.parse_args()
    require(len(set(options.cases)) == len(options.cases), "Duplicate test case")
    require(sys.platform == "linux" and platform.machine() == "x86_64", "Run on x64 Linux")
    runtime = options.runtime_export.resolve(strict=True) if options.runtime_export else None
    options.tool = options.tool.resolve(strict=True)
    options.toolchain_file = options.toolchain_file.resolve(strict=True)
    options.sysroot = options.sysroot.resolve(strict=True)
    emulator = shutil.which(options.emulator)
    require(options.sysroot.is_dir() and emulator, "Check --sysroot and --emulator")
    options.emulator = Path(emulator).resolve(strict=True)
    require(not options.out.is_symlink(), "Use a fresh output directory")
    options.out = options.out.resolve()
    options.out.mkdir(parents=True)
    os.environ["WINDAOT_TARGET"] = options.target
    os.environ["LC_ALL"] = "C.UTF-8"
    os.environ["CXXFLAGS"] = os.environ.get("CXXFLAGS", "") + " -pedantic-errors"
    results = []
    for name in options.cases:
        runtime, info = probe(options, name, runtime)
        results.append(info)
    require(len({(r["tool"], r["framework"]) for r in results}) == 1, "Tool or framework changed during test")
    report = {"target": options.target, "tool": digest(options.tool), "toolchain": digest(options.toolchain_file),
              "runtimeExport": digest(runtime), "externalRuntime": bool(options.runtime_export),
              "emulator": digest(options.emulator), "cpu": options.cpu, "repeat": options.repeat, "results": results}
    (options.out / "targets.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
