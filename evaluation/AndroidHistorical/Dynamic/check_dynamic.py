"""Load the native shared object from Managed/native.py in a real Bionic linker under QEMU."""
import argparse
import json
import os
from pathlib import Path
import re
import shutil
import struct
import subprocess
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
from check import ABIS, ARCH_IDS, digest, require, save
from Managed.native import options, verify_elf


def build(ndk, out):
    version = (ndk / "source.properties").read_text().strip()
    require("16.1.4479499" in version, f"Expected NDK r16b, got {version}")
    out.mkdir(parents=True)
    source = HERE / "launch.c"
    info = {"ndk": version, "source": digest(source), "targets": {}}
    for abi, (triple, _, api, *_) in ABIS.items():
        folder = out / abi
        folder.mkdir()
        driver, *_, toolchain, platform = options(ndk, abi)
        cc = [*driver, "--sysroot=" + str(ndk / "sysroot"), "-isystem", ndk / "sysroot/usr/include" / triple,
              "-D__ANDROID_API__=" + str(api), "-std=c11", "-O2", "-fPIE", "-c", source, "-o", "launch.o"]
        ld = [*driver, "--sysroot=" + str(platform), "-pie", "-Wl,--hash-style=sysv,--no-undefined"]
        if abi == "armeabi":
            # Gold inherits the ARMv7 attributes of the r16b platform link interfaces.
            ld.append("-fuse-ld=" + str(toolchain / triple / "bin" / ("ld.bfd.exe" if os.name == "nt" else "ld.bfd")))
        ld.extend(["launch.o", "-ldl", "-o", "launch"])
        commands = [list(map(str, cmd)) for cmd in (cc, ld)]
        for cmd in commands:
            subprocess.run(cmd, cwd=folder, check=True)
        info["targets"][abi] = {"commands": commands, "sha256": digest(folder / "launch")}
    save(out / "build.json", info)


def check_image(path, abi, interpreter):
    *_, machine, ptr = ABIS[abi]
    with path.open("rb") as stream:
        header = stream.read(64)
    require(header[:6] == b"\x7fELF" + bytes((ptr // 4, 1)) and
            struct.unpack_from("<HH", header, 16) == (3, machine), f"Bad ELF target in {path}")
    text = subprocess.check_output(["readelf", "-W", "-A", "-d", "-l", path], text=True,
                                   env={**os.environ, "LC_ALL": "C"})
    flags = struct.unpack_from("<I", header, 36 if ptr == 4 else 48)[0]
    if machine == 40:
        require(flags & 0xff000600 == 0x05000200 and "Tag_CPU_arch: v5TE" in text, f"ARM ABI in {path}")
    else:
        expected = 0x50001000 if ptr == 4 else 0xa0000400
        require(flags & 0xf000f420 == expected and "FP ABI: Hard float" in text, f"MIPS ABI in {path}")

    needed = set(re.findall(r"\(NEEDED\).*?\[(.*?)\]", text))
    if path.name == "launch":
        require(f"[Requesting program interpreter: /{interpreter}]" in text and
                needed == {"libc.so", "libdl.so"}, f"Check launcher dependencies in {path}")
    else:
        require("INTERP" not in text and needed <= {"libc.so", "libdl.so"} and
                (not path.name.startswith("linker") or not needed), f"Unexpected dependency in {path}")


def run_abi(abi, native, launchers, sysroots, qemu_dir, out):
    _, _, api, _, emu, cpu, _, ptr = ABIS[abi]
    suffix = "64" if ptr == 8 else ""
    linker = "system/bin/linker" + suffix
    libs = "system/lib" + suffix
    library = "libhistorical.so"
    data = native / abi
    build_info = json.loads((data / "build.json").read_text())
    static = json.loads((data / "report.json").read_text())
    hosts = json.loads((launchers / "build.json").read_text())
    expected = [str(ARCH_IDS[abi]), str(ptr), str(ptr), "True", *(["False"] * 4), "legacy-abi-ok"]
    require(build_info["profile"]["Abi"] == abi and build_info["profile"]["AndroidApi"] == api and
            static["build"] == digest(data / "build.json") and static["abi"] == abi and static["cpu"] == cpu and
            static["status"] == 0 and static["staticRuns"] == 3 and static["output"] == expected,
            f"Missing or mismatched Managed/native.py baseline for {abi}")
    require(hosts["source"] == digest(HERE / "launch.c"), "Rebuild the launchers after changing launch.c")

    folder = out / abi
    root = folder / "root"
    files = {}
    # Copy the required runtime only. Ignore any probe or other programs supplied in the sysroot.
    for name in (linker, libs + "/libc.so", libs + "/libm.so", "system/bin/launch", library):
        src = sysroots / abi / name
        if name == library:
            src = data / name
        if name == "system/bin/launch":
            src = launchers / abi / "launch"
        dst = root / name
        dst.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(src, dst)
        files[name] = digest(dst)
        require(files[name] == digest(src), f"Copy failed for {src}")
        if name == library:
            require(files[name] == build_info["files"][library] and verify_elf(dst, abi)["api"] == api,
                    f"Wrong Managed DSO for {abi}")
        else:
            check_image(dst, abi, linker)
    require(files["system/bin/launch"] == hosts["targets"][abi]["sha256"], "Launcher changed after build")
    (root / "system/bin/launch").chmod(0o755)

    qemu = qemu_dir / ("qemu-" + emu)
    results = {}
    for label in ["run1", "run2", "run3", "trace", "missing"] + (["soft"] if abi == "armeabi" else []):
        model = cpu + (",vfp=off" if label == "soft" else "")
        cmd = [str(qemu), "-cpu", model, "-L", str(root), "-E", "LD_LIBRARY_PATH=/" + libs]
        if label == "trace":
            cmd.append("-strace")
        cmd.append("./system/bin/launch")
        if label == "missing":
            cmd.append("--missing")
        env = {"HOME": str(folder), "TMPDIR": str(folder), "LANG": "C", "TZ": "UTC"}
        p = subprocess.run(cmd, cwd=root, env=env, stdin=subprocess.DEVNULL, capture_output=True, timeout=60)
        (folder / (label + ".stdout")).write_bytes(p.stdout)
        (folder / (label + ".stderr")).write_bytes(p.stderr)
        results[label] = {"command": cmd, "exit": p.returncode}
        if label == "missing":
            require(p.returncode == 98 and not p.stdout and p.stderr.startswith(b"dlopen failed:"),
                    f"Missing library control failed on {abi}")
            continue

        require(p.returncode == 0 and p.stdout == ("\n".join(expected) + "\n").encode(),
                f"Dynamic output differs on {abi} in {label}, see {folder}")
        if label == "trace":
            for file in (library, libs + "/libc.so", libs + "/libm.so"):
                require(re.search(r'\bopen(?:at)?\([^"]*"/' + re.escape(file) + r'",.*\) = \d+',
                                  p.stderr.decode(errors="replace")), f"Missing open of {file} on {abi}")
        else:
            require(re.fullmatch(br"resolved: /?libhistorical\.so\nhistorical_probe returned 0\n", p.stderr),
                    f"Unexpected loader or guest diagnostics on {abi} in {label}")
    require(all(digest(root / name) == sha for name, sha in files.items()), "Changed runtime inputs")
    save(folder / "report.json", {"abi": abi, "build": static["build"], "cpu": cpu,
                                  "files": files, "qemu": digest(qemu), "runs": results, "output": expected})
    print(abi, "dynamic load, output and absent library control passed")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    actions = parser.add_subparsers(dest="action", required=True)
    builder = actions.add_parser("build")
    builder.add_argument("--ndk", type=Path, required=True)
    builder.add_argument("--out", type=Path, required=True)
    runner = actions.add_parser("run")
    for key in ("native", "launchers", "sysroots", "out"):
        runner.add_argument("--" + key, type=Path, required=True)
    runner.add_argument("--qemu-dir", type=Path, default=Path("/usr/bin"))
    args = parser.parse_args()
    if args.action == "build":
        build(args.ndk.resolve(), args.out.resolve())
    else:
        args.out.mkdir(parents=True)
        for target in ABIS:
            run_abi(target, args.native, args.launchers, args.sysroots, args.qemu_dir.resolve(), args.out.resolve())
