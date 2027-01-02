"""Check fresh local CoreLib builds, optional reproducibility and official controls."""
import argparse
import json
import os
from pathlib import Path
import subprocess

from build import (ARCH, BIG_ENDIAN, CORECLR_CPU, DLL, HERE, REV, TARGETS, VMR, VM_EH, VM_ROOTS,
                   architecture_key, needs_overlay, require, sha)


def read(path):
    return json.loads(path.read_bytes())


def verify(root, rid):
    folder = root / rid
    record = read(folder / "corelib.json")
    audit = read(folder / "audit.json")
    cpu = architecture_key(rid)
    bits, _, arch = ARCH[cpu]
    model = "ILP32" if bits == 32 else "LLP64" if rid.startswith("win-") else "LP64"
    require(record["target"] == rid and record["runtimeCommit"] == REV and record["vmrCommit"] == VMR
            and record["toolchainSha256"] == sha(HERE / "toolchain.json")
            and record["sourceArchiveSha256"] == read(HERE / "toolchain.json")["archive"], f"{rid}: inputs")
    require(record["sha256"] == sha(folder / DLL) and record["auditSha256"] == sha(folder / "audit.json"),
            f"{rid}: artifact hash")
    require(audit["metadata"]["WindAOT.Target"] == rid and audit["metadata"]["WindAOT.DataModel"] == model
            and audit["architecture"] == arch and audit["pointerBytes"] * 8 == bits
            and audit["littleEndian"] == (cpu not in BIG_ENDIAN), f"{rid}: target profile")
    require(record["excludedSources"] == ([] if cpu in CORECLR_CPU else list(VM_EH))
            and record["excludedDescriptorRoots"] == ([] if cpu in CORECLR_CPU else list(VM_ROOTS)),
            f"{rid}: VM context exclusions")
    work = root / "build" / rid
    require(record["rawSha256"] == sha(work / DLL), f"{rid}: raw IL")
    patch = sha(work / "architecture.patch") if needs_overlay(cpu) else None
    require(record["patchSha256"] == patch, f"{rid}: architecture overlay")
    if rid.startswith(("watchos", "visionos")):
        require(record["applePatchSha256"] == sha(work / "apple.patch"), f"{rid}: Apple OS overlay")
    for file, key in [("signatures", "signatures"), ("imports", "imports"), ("icalls", "internalCalls")]:
        require(audit[key + "Sha256"] == sha(folder / (file + ".txt")), f"{rid}: {file}")
    return record


def check(args):
    controls = read(args.official / "windaot-runtime.json")["targets"] if args.official else {}
    checked = 0
    mismatches = []
    for rid in args.targets:
        candidate = verify(args.out, rid)
        if args.repeat:
            require(candidate == verify(args.repeat, rid), f"{rid}: non-reproducible build")
        if rid in controls:
            info = controls[rid]
            require(info["origin"] == "official" and len(info["layers"]) == 1, f"{rid}: expected official control")
            reference = args.official / "layers" / info["layers"][0] / DLL
            require(sha(reference) == info["coreLib"], f"{rid}: corrupt official reference")
            dotnet = args.dotnet_root / ("dotnet.exe" if os.name == "nt" else "dotnet")
            result = subprocess.run([dotnet, "exec", "--fx-version", "11.0.1", args.out / "tools/CoreLibTools.dll",
                                     "compare", args.out / rid / DLL, reference])
            checked += 1
            # Record every independent control, without counting a declaration
            # mismatch as a successful verification or ignoring the failure.
            if result.returncode:
                mismatches.append(rid)
                print("FAIL", rid, "official comparison", result.returncode, flush=True)
                continue
        print("PASS", rid, candidate["sha256"], flush=True)
    require(not args.official or checked, "No matching official controls")
    summary = f", {checked - len(mismatches)}/{checked} official controls matched" if checked else ""
    print(f"Checked {len(args.targets)} builds{summary}", flush=True)
    require(not mismatches, "Failed official CoreLib comparisons: " + ", ".join(mismatches))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--targets", nargs="+", choices=TARGETS, default=TARGETS)
    parser.add_argument("--repeat", type=Path)
    parser.add_argument("--official", type=Path)
    parser.add_argument("--dotnet-root", type=Path)
    args = parser.parse_args()
    if args.official and not args.dotnet_root:
        parser.error("--official requires --dotnet-root")
    if args.repeat and args.repeat.resolve() == args.out.resolve():
        parser.error("--repeat requires a second output directory")
    if len(set(args.targets)) != len(args.targets):
        parser.error("Duplicate target")
    check(args)
