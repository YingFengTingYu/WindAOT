#!/usr/bin/env python3
"""Export, cross-link and execute real dynamic musl Linux programs on x64 Linux.

Set CC and CXX to matching musl compilers. QEMU user mode plus the target
sysroot executes the actual ELF; x64 can additionally be run directly through
its musl loader. No host libc or .NET runtime is linked into the target.
"""
import argparse
import json
import os
from pathlib import Path
import re
import shutil
import subprocess

from check_linux import ROOT, check_run, digest, require, run
from check_linux_targets import (TARGETS, check_gc_modes, check_runtime, elf_target,
                                 expected_output, input_files, prepare_input)

MUSL = {"x64": "x86_64", "x86": "i386", "arm64": "aarch64", "arm32": "armhf", "riscv64": "riscv64", "s390x": "s390x", "ppc64le": "powerpc64le", "ppc64": "powerpc64", "loongarch64": "loongarch64", "armv5": "arm", "armv6": "arm", "mips64": "mips64", "mips64le": "mips64el", "mips32le": "mipsel", "mips32": "mips", "riscv32": "riscv32", "ppc32": "powerpc", "sh4": "sh"}
DEFAULTS = ("RuntimePlatform", "BclAbi", "Portability", "LinuxFileTime64", "LoadMessages", "ThreadLocalValues", "UnixLibrary", "UnixSockets")


def glibc_imports(elf, target=None):
    """Find actual libc version dependencies; libgcc frame aliases are not glibc."""
    needs = elf.partition("Version needs section")[2]
    provider = None
    imports = []
    gcc_frame_alias = "GLIBC_2.2" if target in ("s390x", "sh4") else "GLIBC_2.0"
    for line in needs.splitlines():
        match = re.search(r"File:\s+(\S+)", line)
        if match:
            provider = match[1]
        match = re.search(r"Name:\s+(GLIBC_\S+)", line)
        if match and (provider, match[1]) != ("libgcc_s.so.1", gcc_frame_alias):
            imports.append((provider, match[1]))
    return imports


def dependency_closure(options, directory, image, interpreter, needed):
    """Resolve each ELF SONAME in the chosen target root, not the host root.

    musl permits libc.so to bind its already-loaded interpreter even when the
    installed filename is libc.musl-<arch>.so.1 (e.g. Alpine).
    """
    pending = list(needed)
    loader = (options.sysroot / interpreter.lstrip("/")).resolve(strict=True)
    require(loader.is_relative_to(options.sysroot), "Loader escapes the target root")
    result = {}
    for path in [loader]:
        info = subprocess.check_output([options.readelf, "-W", "-d", "-V", path], text=True)
        require(not glibc_imports(info, options.target), "Target loader imports glibc")
    while pending:
        name = pending.pop()
        if name in result:
            continue
        require(re.fullmatch(r"[A-Za-z0-9_.+\-]+", name) and name != "libc.so.6", f"Unexpected dependency {name}")
        if name in ("libc.so", f"libc.musl-{MUSL[options.target]}.so.1", Path(interpreter).name):
            path = loader
        else:
            paths = [options.sysroot / d / name for d in ("lib", "usr/lib")]
            path = next((p.resolve(strict=True) for p in paths if p.is_file()), None)
            require(path is not None and path.is_relative_to(options.sysroot), f"Missing target root dependency {name}")
        output = subprocess.check_output([options.readelf, "-W", "-d", "-V", path], text=True)
        require(not glibc_imports(output, options.target), f"glibc imports in {path}")
        children = re.findall(r"\(NEEDED\).*?\[(.*?)\]", output)
        pending.extend(children)
        result[name] = {"path": str(path.relative_to(options.sysroot)), "sha256": digest(path), "needed": children}
    return result


def probe(options, case, runtime):
    directory = options.out / case
    directory.mkdir()
    source = options.inputs if options.inputs and (options.inputs / case / "input").is_dir() else None
    files = prepare_input(source, case, directory)
    app = directory / "input" / (case + ".dll")
    oracle = check_run(directory, "CoreCLR", ["dotnet", app])
    expected = expected_output(case, options.target, oracle)
    if case == "RuntimePlatform":
        # The app and all its assertions are unchanged. Only the declared RID
        # is target-specific; ProcessArchitecture/IsLinux/etc stay Linux.
        suffix = TARGETS[options.target][4]
        expected = expected.replace(f"linux-{suffix}".encode(), f"linux-musl-{suffix}".encode())
    (directory / "expected.out").write_bytes(expected)
    project = directory / "project"
    tool = ["dotnet", options.tool] if options.tool.suffix == ".dll" else [options.tool]
    globalization = ["--invariant-globalization", "true"] if options.invariant_globalization else []
    crypto = ["--crypto-backend", options.crypto_backend] if options.crypto_backend else []
    run(directory, "export", [*tool, app, "--platform", "linux", "--linux-libc", "musl", "--target", options.target,
        "--runtime-pack", options.runtime_pack, *globalization, *crypto, "--jobs", str(options.jobs), "-o", project], timeout=options.timeout)
    manifest = json.loads((project / "windaot.json").read_text())
    profile = manifest["targetProfile"]
    bits, order, machine, _, suffix = TARGETS[options.target]
    rid = f"linux-musl-{suffix}"
    require(profile["runtimeIdentifier"] == manifest["runtimePack"]["rid"] == rid and profile["libc"] == "musl"
        and profile["baseline"] == "musl" and profile["minOS"] is None and profile["pointerBits"] == bits
        and profile["byteOrder"] == order, f"Unexpected musl profile {profile}")
    require(manifest["assemblies"][0]["Sha256"].lower() == files[app.name] and not manifest["interpreter"], "Changed IL or interpreter enabled")
    if options.wrong_pack and case == options.cases[0]:
        rejected = subprocess.run([*tool, app, "--platform", "linux", "--linux-libc", "musl", "--target", options.target,
            "--runtime-pack", options.wrong_pack, *globalization, "--check"], cwd=directory, capture_output=True, timeout=120)
        diagnostic = rejected.stdout + rejected.stderr
        (directory / "wrong-pack.log").write_bytes(diagnostic)
        require(rejected.returncode != 0 and rid.encode() in diagnostic, "An incompatible target BCL pack was accepted")
    build = directory / "native"
    flags = ["-DCMAKE_BUILD_TYPE=Release", "-DDN2CPP_PORTABLE_WIDE=ON", f"-DCMAKE_TOOLCHAIN_FILE={options.toolchain_file}",
             "-DWINDAOT_SYMBOLS=strip"]
    if runtime:
        flags.append(f"-DDN2CPP_RUNTIME_EXPORT={runtime}")
    run(directory, "configure", ["cmake", "-S", project, "-B", build, "-G", "Ninja", *flags], timeout=options.timeout)
    runtime = runtime or (build / "dn2cpp-targets.cmake").resolve(strict=True)
    check_runtime(runtime, "unity")
    require('DN2CPP_RUNTIME_LIBC "musl"' in runtime.read_text(), "Missing native runtime libc identity")
    run(directory, "compile", ["cmake", "--build", build, "--target", "app", "--parallel", str(options.jobs)], timeout=options.timeout)
    image = build / "bin" / case
    with image.open("rb") as stream:
        header = stream.read(64)
    run(directory, "elf", [options.readelf, "-W", "-h", "-l", "-d", "-V", "-S", "-A", image])
    elf = (directory / "elf.log").read_text()
    actual, flags = elf_target(header, elf)
    require(actual == options.target, f"Wrong ELF architecture {actual}")
    if actual in ("ppc64", "ppc64le"):
        require(flags & 3 == 2, "Musl PPC64 requires ELFv2")
    loader = re.search(r"Requesting program interpreter: ([^]]+)\]", elf)
    needed = re.findall(r"\(NEEDED\).*?\[(.*?)\]", elf)
    require(loader and loader[1] == f"/lib/ld-musl-{MUSL[options.target]}.so.1" and "libc.so.6" not in needed
        and not glibc_imports(elf, options.target) and not any(re.search(r"lib(?:coreclr|hostfxr|hostpolicy|clrjit|System\.)", n) for n in needed),
        f"Wrong libc/dependencies in {image}: {needed}")
    require([line.split()[-2] for line in elf.splitlines() if line.lstrip().startswith("GNU_STACK ")] == ["RW"], "Executable stack")
    require(".debug_info" not in elf and ".gnu_debuglink" not in elf, "Expected stripped Release")
    require(f"WindAOT ELF: Linux {options.target}, musl interpreter" in (directory / "compile.log").read_text(), "Missing post-link libc admission")
    prefix = [options.emulator, "-L", options.sysroot, "-U", "DOTNET_ROOT", "-E", "PATH=/nonexistent",
              "-E", "LD_LIBRARY_PATH=/lib:/usr/lib"]
    if options.cpu:
        prefix += ["-cpu", options.cpu]
    list_command = [*prefix, options.sysroot / loader[1].lstrip("/"), "--list", image]
    trace = check_run(directory, "loader", list_command)
    require(all(n.encode() in trace for n in needed) and b"not found" not in trace, "Unresolved target dependencies")
    closure = dependency_closure(options, directory, image, loader[1], needed)
    info = {"case": case, "inputFiles": files, "expected": digest(directory / "expected.out"), "runtimePack": manifest["runtimePack"],
            "profile": profile, "elf": {"bits": bits, "byteOrder": order, "machine": machine, "flags": flags, "loader": loader[1], "needed": needed,
                "sha256": digest(image), "bytes": image.stat().st_size, "dependencyClosure": closure}, "runs": 0}
    if options.link_only:
        # User-mode emulation can fail inside libc itself on 32-bit targets.
        # Preserve native link and loader evidence, never mark execution passed.
        require(input_files(directory / "input") == files, "Managed inputs changed")
        info["linkOnly"] = True
        (directory / "link-result.json").write_text(json.dumps(info, indent=2) + "\n")
        print(f"LINKED musl {options.target} {case} (execution unverified)", flush=True)
        if options.cleanup_objects:
            shutil.rmtree(build / "native/runtime/CMakeFiles/program.dir", ignore_errors=True)
        return runtime, info
    for n in range(options.repeat):
        check_run(directory, f"WindAOT-{n}", [*prefix, image], expected)
    info["runs"] = options.repeat
    if case == "Portability":
        info["gcModes"] = check_gc_modes(directory, [*prefix, image], expected)
    if options.target == "x64":
        # Native CPU run using the target loader, not a glibc compatibility shim.
        native = [options.sysroot / loader[1].lstrip("/"), "--library-path", f"{options.sysroot}/lib:{options.sysroot}/usr/lib"]
        native_trace = check_run(directory, "native-loader", [*native, "--list", image])
        for name, entry in closure.items():
            if name in ("libc.so", f"libc.musl-{MUSL[options.target]}.so.1", Path(loader[1]).name):
                continue
            resolved = re.search(rb"(?m)^\s*" + re.escape(name.encode()) + rb"\s*=>\s*(\S+)", native_trace)
            require(resolved and Path(os.fsdecode(resolved[1])).resolve().is_relative_to(options.sysroot)
                and digest(Path(os.fsdecode(resolved[1])).resolve()) == entry["sha256"],
                f"Native loader did not resolve {name} in target root")
        check_run(directory, "WindAOT-native", [*native, image], expected)
        info["nativeCpuRun"] = True
    require(input_files(directory / "input") == files, "Managed inputs changed")
    (directory / "result.json").write_text(json.dumps(info, indent=2) + "\n")
    print(f"PASS musl {options.target} {case} ({options.repeat} guest executions)", flush=True)
    if options.cleanup_objects:
        # This is only the completed application's reproducible object/PCH
        # cache. Retain the ELF, runtime archives, generated sources and logs.
        shutil.rmtree(build / "native/runtime/CMakeFiles/program.dir", ignore_errors=True)
    return runtime, info


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tool", type=Path, required=True)
    parser.add_argument("--runtime-pack", type=Path, required=True)
    parser.add_argument("--wrong-pack", type=Path, help="A mismatched locked pack which must be rejected")
    parser.add_argument("--target", choices=MUSL, required=True)
    parser.add_argument("--sysroot", type=Path, required=True)
    parser.add_argument("--emulator", type=Path, required=True)
    parser.add_argument("--readelf", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--toolchain-file", type=Path, default=ROOT / "linux-musl.cmake")
    parser.add_argument("--runtime-export", type=Path)
    parser.add_argument("--inputs", type=Path)
    parser.add_argument("--cases", nargs="+", default=DEFAULTS)
    parser.add_argument("--invariant-globalization", action="store_true")
    parser.add_argument("--crypto-backend", choices=("auto", "portable", "disabled", "openssl"))
    parser.add_argument("--cpu")
    parser.add_argument("--jobs", type=int, default=4, choices=range(1, 17))
    parser.add_argument("--repeat", type=int, default=2, choices=range(1, 65))
    parser.add_argument("--timeout", type=int, default=1800)
    parser.add_argument("--cleanup-objects", action="store_true", help="Delete each completed app object/PCH cache, retaining evidence")
    parser.add_argument("--link-only", action="store_true", help="Verify ELF and loader closure without claiming app execution")
    options = parser.parse_args()
    for key in ("tool", "runtime_pack", "wrong_pack", "sysroot", "emulator", "readelf", "toolchain_file", "runtime_export", "inputs", "out"):
        path = getattr(options, key)
        if path is not None:
            setattr(options, key, path.resolve(strict=key != "out"))
    require(len(set(options.cases)) == len(options.cases) and options.timeout > 0, "Duplicate case or invalid timeout")
    require(all(re.fullmatch(r"[A-Za-z0-9]+", c) and (ROOT / c / f"{c}.csproj").is_file() for c in options.cases), "Unknown evaluation case")
    options.out.mkdir(parents=True)
    os.environ["WINDAOT_TARGET"] = options.target
    os.environ["LC_ALL"] = "C.UTF-8"
    os.environ["CXXFLAGS"] = os.environ.get("CXXFLAGS", "") + " -pedantic-errors"
    results = []
    runtime = options.runtime_export
    for case in options.cases:
        runtime, info = probe(options, case, runtime)
        results.append(info)
        (options.out / "targets.json").write_text(json.dumps({"target": options.target, "tool": digest(options.tool),
            "runtimeExport": digest(runtime), "toolchain": digest(options.toolchain_file), "results": results}, indent=2) + "\n")


if __name__ == "__main__":
    main()
