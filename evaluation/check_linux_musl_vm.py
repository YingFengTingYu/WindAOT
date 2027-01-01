#!/usr/bin/env python3
"""Run already linked musl 32-bit probes under a real offline Linux guest.

Use check_linux_musl.py --link-only to produce cases. Supply a checksum/signature
verified Alpine rootfs or minimal static-shell root (with matching musl
libgcc/libstdc++), guest kernel, and QEMU system binary/data. Nothing is
installed on the host; no NIC is attached.
The guest captures the unchanged executable's status, stdout and stderr.
"""
import argparse
import base64
import gzip
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import subprocess

from check_linux import digest, require
from check_linux_musl import MUSL, dependency_closure, glibc_imports
from check_linux_targets import TARGETS, elf_target, input_files


def write_initramfs(root, out, entries):
    """Create a deterministic newc archive without privileged host device nodes."""
    offset = 0
    ino = 0
    with out.open("wb") as raw, gzip.GzipFile(fileobj=raw, mode="wb", compresslevel=3, mtime=0, filename="") as stream:
        def put(name, data, mode, major=0, minor=0):
            nonlocal offset, ino
            ino += 1
            n = name.encode() + b"\0"
            fields = [ino, mode, 0, 0, 1, 0, len(data), 0, 0,
                      major, minor, len(n), 0]
            for piece in (b"070701" + b"".join(f"{v:08x}".encode() for v in fields) + n, data):
                stream.write(piece)
                offset += len(piece)
                pad = (-offset) % 4
                stream.write(b"\0" * pad)
                offset += pad

        for p in sorted(root.rglob("*")):
            name = p.relative_to(root).as_posix()
            if name == "init" or name == "probes" or name.startswith("probes/"):
                continue
            mode = p.lstat().st_mode
            if stat.S_ISDIR(mode):
                data = b""
            elif stat.S_ISLNK(mode):
                data = os.readlink(p).encode()
            elif stat.S_ISREG(mode):
                data = p.read_bytes()
            else:
                continue
            put(name, data, mode)
        put("dev/console", b"", stat.S_IFCHR | 0o600, 5, 1)
        put("dev/null", b"", stat.S_IFCHR | 0o666, 1, 3)
        put("probes", b"", stat.S_IFDIR | 0o755)
        for name, data in entries.items():
            put(name, data, stat.S_IFREG | 0o755)
        put("TRAILER!!!", b"", 0)


def case_info(options, directory):
    case = directory.name
    require(re.fullmatch(r"[A-Za-z0-9]+", case), "Unexpected case name")
    image = directory / "native/bin" / case
    manifest = json.loads((directory / "project/windaot.json").read_text())
    profile = manifest["targetProfile"]
    bits, order, machine, _, suffix = TARGETS[options.target]
    require(profile["runtimeIdentifier"] == manifest["runtimePack"]["rid"] == "linux-musl-" + suffix
            and profile["libc"] == "musl", "Wrong target manifest")
    files = input_files(directory / "input")
    require(manifest["assemblies"][0]["Sha256"].lower() == files[case + ".dll"]
            and not manifest["interpreter"], "Changed IL or interpreter enabled")
    elf = subprocess.check_output([options.readelf, "-W", "-h", "-l", "-d", "-V", "-S", "-A", image], text=True)
    with image.open("rb") as f:
        actual, flags = elf_target(f.read(64), elf)
    loader = re.search(r"Requesting program interpreter: ([^]]+)\]", elf)
    needed = re.findall(r"\(NEEDED\).*?\[(.*?)\]", elf)
    require(actual == options.target and loader and loader[1] == f"/lib/ld-musl-{MUSL[options.target]}.so.1"
            and not glibc_imports(elf, options.target) and "libc.so.6" not in needed, "Wrong target ELF")
    require([x.split()[-2] for x in elf.splitlines() if x.lstrip().startswith("GNU_STACK ")] == ["RW"]
            and ".debug_info" not in elf and ".gnu_debuglink" not in elf, "Non-release or executable stack")
    expected = (directory / "expected.out").read_bytes()
    link_report = directory / "link-result.json"
    if link_report.exists():
        prior = json.loads(link_report.read_text())
        require(prior["linkOnly"] and prior["elf"]["sha256"] == digest(image)
                and prior["inputFiles"] == files and prior["expected"] == digest(directory / "expected.out"),
                "Linked image or IL changed after link-only evidence")
    closure = dependency_closure(options, directory, image, loader[1], needed)
    info = {"case": case, "inputFiles": files, "expected": digest(directory / "expected.out"), "runtimePack": manifest["runtimePack"],
            "profile": profile, "elf": {"bits": bits, "byteOrder": order, "machine": machine, "flags": flags, "loader": loader[1],
            "needed": needed, "sha256": digest(image), "bytes": image.stat().st_size, "dependencyClosure": closure}}
    return image, expected, info


def init_script(cases, repeat, stack_probe):
    lines = ['#!/bin/sh', 'mount -t proc proc /proc', 'mount -t sysfs sysfs /sys',
             'mount -t devtmpfs devtmpfs /dev', 'mkdir -p /tmp', 'cd /probes',
             'echo WINDAOT-GUEST-START', 'uname -m', 'uname -r', 'if [ -r /etc/alpine-release ]; then cat /etc/alpine-release; fi',
             'capture() {', '  tag="$1"; shift',
             '  "$@" > /tmp/wind-stdout 2> /tmp/wind-stderr',
             '  rc=$?', '  echo "WIND $tag $rc"',
             '  printf "OUT="; base64 /tmp/wind-stdout | tr -d "\\n"; echo',
             '  printf "ERR="; base64 /tmp/wind-stderr | tr -d "\\n"; echo', '}']
    if stack_probe:
        lines.append('capture stack-control /probes/stack-probe')
    for case, _, info in cases:
        loader = info["elf"]["loader"]
        lines.append(f'capture {case}-loader {loader} --list /probes/{case}')
        for n in range(repeat):
            lines.append(f'capture {case}-{n} env PATH=/nonexistent LD_LIBRARY_PATH=/lib:/usr/lib /probes/{case}')
        if case == "Portability":
            for mode, value in (("stop-the-world", 0), ("incremental", 1)):
                lines.append(f'capture {case}-{mode} env PATH=/nonexistent LD_LIBRARY_PATH=/lib:/usr/lib DN2CPP_GC_STATS=1 DN2CPP_GC_INCREMENTAL={value} /probes/{case}')
    lines.extend(['echo WINDAOT-GUEST-END', 'poweroff -f'])
    return ("\n".join(lines) + "\n").encode()


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--target", choices=("arm32", "armv5", "armv6", "x86", "mips32le", "mips32", "riscv32", "ppc32", "sh4"), required=True)
    ap.add_argument("--sysroot", type=Path, required=True, help="Verified guest root; Alpine or a minimal static-shell root with exact target musl DSOs")
    ap.add_argument("--kernel", type=Path, required=True)
    ap.add_argument("--qemu", type=Path, required=True)
    ap.add_argument("--qemu-data", type=Path, required=True)
    ap.add_argument("--bios", type=Path)
    ap.add_argument("--x86-noapic", action="store_true", help="Use legacy interrupt routing if the emulated PC timer prevents kernel boot")
    ap.add_argument("--readelf", type=Path, required=True)
    ap.add_argument("--case-dir", type=Path, nargs="+", required=True)
    ap.add_argument("--stack-probe", type=Path)
    ap.add_argument("--out", type=Path, required=True)
    ap.add_argument("--repeat", type=int, default=2, choices=range(1, 9))
    ap.add_argument("--timeout", type=int, default=180)
    args = ap.parse_args()
    require(not args.x86_noapic or args.target == "x86", "noapic is an x86 guest option")
    for key in ("sysroot", "kernel", "qemu", "qemu_data", "readelf", "bios", "stack_probe", "out"):
        value = getattr(args, key)
        if value is not None:
            setattr(args, key, value.resolve(strict=key != "out"))
    args.case_dir = [p.resolve(strict=True) for p in args.case_dir]
    require(len({p.name for p in args.case_dir}) == len(args.case_dir), "Duplicate case")
    inventory_path = args.sysroot / "lib/apk/db/installed"
    if (not inventory_path.is_file() or args.target.startswith("mips32")
            or args.target in ("riscv32", "ppc32", "sh4")):
        # Minimal guest uses a verified static BusyBox strictly for
        # orchestration. Managed processes use only the verified target
        # musl loader/closure; no dynamic host shell libc is installed.
        shell = subprocess.check_output([args.readelf, "-W", "-l", "-d", args.sysroot / "bin/busybox"], text=True)
        require("Requesting program interpreter" not in shell and "(NEEDED)" not in shell,
                "Minimal guest requires a static control shell")
        require(not any((args.sysroot / directory / "libc.so.6").exists()
                        for directory in ("lib", "usr/lib")), "glibc in minimal target root")
    else:
        inventory = inventory_path.read_text()
        require(not re.search(r"(?m)^P:(?:gcompat|libc6-compat)$", inventory), "glibc compatibility package installed")
    args.out.mkdir(parents=True, exist_ok=False)
    cases = []
    entries = {}
    for directory in args.case_dir:
        image, expected, info = case_info(args, directory)
        # The fixed ARM full-system machine boots an ARMv7 Linux kernel on a
        # Cortex-A15 even for older soft-float process ISAs. The declared
        # process oracle remains the ELF/BCL target; OSArchitecture is the
        # guest kernel, not necessarily the application's CPU contract.
        if args.target in ("arm32", "armv5", "armv6"):
            info["guestKernelArchitecture"] = "armv7l"
        if args.target == "armv6" and directory.name == "RuntimePlatform":
            require(expected.count(b"\nos=Armv6\n") == 1, "Unexpected linked process oracle")
            info["linkExpected"] = info["expected"]
            expected = expected.replace(b"\nos=Armv6\n", b"\nos=Arm\n")
            info["expected"] = hashlib.sha256(expected).hexdigest()
        entries["probes/" + directory.name] = image.read_bytes()
        cases.append((directory.name, expected, info))
    if args.stack_probe:
        entries["probes/stack-probe"] = args.stack_probe.read_bytes()
    entries["init"] = init_script(cases, args.repeat, bool(args.stack_probe))
    initrd = args.out / "guest.cpio.gz"
    write_initramfs(args.sysroot, initrd, entries)
    command = [args.qemu, "-L", args.qemu_data, "-accel", "tcg,thread=single" if args.target in ("ppc32", "sh4") else "tcg,thread=multi",
               "-m", "64M" if args.target == "sh4" else "256M" if args.target.startswith("mips32") else "512M",
               "-smp", "1" if args.target.startswith("mips32") or args.target in ("ppc32", "sh4") else "2",
               "-display", "none", "-serial", "null" if args.target == "sh4" else "stdio",
               "-monitor", "none", "-nic", "none", "-no-reboot",
               "-kernel", args.kernel, "-initrd", initrd]
    if args.target in ("arm32", "armv5", "armv6"):
        command += ["-M", "virt", "-cpu", "cortex-a15", "-append", "console=ttyAMA0 rdinit=/init panic=1 loglevel=4"]
    elif args.target.startswith("mips32"):
        command += ["-M", "malta", "-cpu", "24Kf", "-vga", "none", "-append", "console=ttyS0 rdinit=/init panic=1 loglevel=4"]
    elif args.target == "riscv32":
        require(args.bios is not None, "Provide the verified RV32 OpenSBI firmware")
        command += ["-M", "virt", "-cpu", "rv32", "-append", "console=ttyS0 rdinit=/init panic=1 loglevel=4"]
    elif args.target == "ppc32":
        command += ["-M", "mac99", "-cpu", "750", "-serial", "null", "-prom-env", "output-device=ttya",
                    "-append", "console=ttyS0 rdinit=/init panic=1 loglevel=4"]
    elif args.target == "sh4":
        command += ["-M", "r2d", "-cpu", "sh7751r", "-serial", "stdio",
                    "-append", "console=ttySC1,115200 rdinit=/init panic=1 loglevel=4"]
    else:
        command += ["-M", "pc", "-cpu", "max", "-vga", "none", "-append",
                    "console=ttyS0 rdinit=/init panic=1 loglevel=4" + (" noapic" if args.x86_noapic else "")]
    if args.bios:
        command += ["-bios", args.bios]
    with (args.out / "serial.log").open("wb") as log:
        result = subprocess.run(command, stdout=log, stderr=subprocess.STDOUT,
                                stdin=subprocess.DEVNULL, timeout=args.timeout)
    serial = (args.out / "serial.log").read_bytes().replace(b"\r\n", b"\n")
    require(result.returncode == 0 and b"WINDAOT-GUEST-START" in serial and b"WINDAOT-GUEST-END" in serial,
            f"Guest did not complete, inspect {args.out / 'serial.log'}")
    if args.target in ("arm32", "armv5", "armv6"):
        require(b"WINDAOT-GUEST-START\narmv7l\n" in serial, "Unexpected ARM guest kernel architecture")
    if args.target.startswith("mips32"):
        require(b"WINDAOT-GUEST-START\nmips\n" in serial, "Unexpected MIPS guest kernel architecture")
    if args.target == "riscv32":
        require(b"WINDAOT-GUEST-START\nriscv32\n" in serial, "Unexpected RV32 guest kernel architecture")
    if args.target == "ppc32":
        require(b"WINDAOT-GUEST-START\nppc\n" in serial, "Unexpected PPC32 guest kernel architecture")
    if args.target == "sh4":
        require(b"WINDAOT-GUEST-START\nsh4\n" in serial, "Unexpected SH4 guest kernel architecture")
    captures = {}
    for tag, rc, out, err in re.findall(rb"(?m)^WIND ([A-Za-z0-9-]+) (\d+)\nOUT=([A-Za-z0-9+/=]*)\nERR=([A-Za-z0-9+/=]*)$", serial):
        name = tag.decode()
        require(name not in captures, "Duplicate guest capture")
        captures[name] = (int(rc), base64.b64decode(out, validate=True), base64.b64decode(err, validate=True))
        (args.out / (name + ".out")).write_bytes(captures[name][1])
        (args.out / (name + ".err")).write_bytes(captures[name][2])
    if args.stack_probe:
        require(captures.get("stack-control", (1, b"", b""))[0] == 0, "Standalone stack control failed")
    results = []
    for case, expected, info in cases:
        rc, trace, err = captures[case + "-loader"]
        require(not rc and not err and b"not found" not in trace
                and all(n.encode() in trace for n in info["elf"]["needed"]), f"{case}: guest loader failure")
        for n in range(args.repeat):
            rc, out, err = captures[f"{case}-{n}"]
            require(not rc and not err and out == expected, f"{case}: guest result mismatch")
        info["runs"] = args.repeat
        info["execution"] = "qemu-system-linux-kernel"
        if case == "Portability":
            info["gcModes"] = []
            for mode in ("stop-the-world", "incremental"):
                rc, out, stats = captures[case + "-" + mode]
                version = re.search(rb"(?m)^\[dn2cpp\] GC version: ([0-9.]+)$", stats)
                active = re.findall(rb"(?m)^\[dn2cpp\] GC mode: ([a-z-]+)\b", stats)
                count = re.search(rb"(?m)^collections \(GC_no\): (\d+)$", stats)
                require(not rc and out == expected and version and active == [mode.encode()]
                        and count and int(count[1]) >= 5, f"{case}: {mode} evidence mismatch")
                info["gcModes"].append(dict(mode=mode, version=version[1].decode(), collections=int(count[1])))
        (args.out / (case + ".json")).write_text(json.dumps(info, indent=2) + "\n")
        results.append(info)
        print(f"PASS {args.target} {case} in real guest kernel ({args.repeat} runs)", flush=True)
    report = {"target": args.target, "kernelSha256": digest(args.kernel), "initramfsSha256": digest(initrd),
              "qemuSha256": digest(args.qemu), "x86Noapic": args.x86_noapic, "results": results}
    (args.out / "results.json").write_text(json.dumps(report, indent=2) + "\n")
    initrd.unlink()  # deterministic/reproducible guest archive, evidence retained


if __name__ == "__main__":
    main()
