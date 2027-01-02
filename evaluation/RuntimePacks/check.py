"""Run one unchanged managed input against an installed, locked or external bundle."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess


APPLE = {
    "osx": ("macosx", 1), "ios": ("iphoneos", 2), "iossimulator": ("iphonesimulator", 7),
    "maccatalyst": ("macosx", 6), "tvos": ("appletvos", 3), "tvossimulator": ("appletvsimulator", 8),
    "visionos": ("xros", 11), "visionossimulator": ("xrsimulator", 12),
    "watchos": ("watchos", 4), "watchossimulator": ("watchsimulator", 9),
}


def flags(rid):
    if rid.startswith("windaot-experimental-android-"):
        abi = rid.removeprefix("windaot-experimental-android-")
        sdk = ["--min-os", "35"] if abi == "riscv64" else ["--ndk-version", "16.1.4479499", "--min-os", "21"]
        return ["--platform", "android", "--abi", abi, *sdk]
    os_name, cpu = rid.rsplit("-", 1)
    if os_name in ("linux-musl", "linux-bionic"):
        return ["--platform", "linux", "--linux-libc", os_name.removeprefix("linux-"),
                "--target", "arm32" if cpu == "arm" else cpu]
    if os_name in APPLE:
        return ["--platform", os_name, "--abi", rid]
    return ["--platform", "windows" if os_name == "win" else os_name,
            "--target", "arm32" if cpu == "arm" else cpu]


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("tool", "input", "out"):
        parser.add_argument("--" + key, type=Path, required=True)
    explicit = parser.add_mutually_exclusive_group()
    explicit.add_argument("--runtime-pack", type=Path)
    explicit.add_argument("--external-runtime-pack", type=Path)
    parser.add_argument("--target", action="append", help="One or more implementation IDs, default entire matrix")
    parser.add_argument("--no-ildiet", action="store_true")
    args = parser.parse_args()
    tool = args.tool.resolve(strict=True)
    image = args.input.resolve(strict=True)
    external = args.external_runtime_pack is not None
    bundle = (args.runtime_pack or args.external_runtime_pack or tool.parent / "packs").resolve(strict=True)
    out = args.out.resolve()
    lock = json.loads((Path(__file__).resolve().parents[2] / "src/WindAOT/Targets/net11.0.lock.json").read_bytes())
    catalogue = bundle / "windaot-runtime.json"
    stamp = digest(catalogue)
    manifest = json.loads(catalogue.read_bytes())
    targets = manifest["targets"]
    if external:
        require(manifest["format"] == "windaot-external-v1", "Wrong external catalogue")
        origin = "external"
        expected = {rid: p["coreLibSha256"].lower() for rid, p in targets.items()}
    else:
        origin = next(iter(targets.values()))["origin"]
        expected = lock["coreLibs"] if origin == "source" else {
            rid: p["coreLib"] for rid, p in lock["packages"].items() if "coreLib" in p}
    selected = args.target or sorted(expected)
    require(selected and len(set(selected)) == len(selected) and set(selected) <= set(expected) & set(targets),
            "Missing, unknown or duplicate target")
    out.mkdir(parents=True)
    command = ["dotnet", tool] if tool.suffix == ".dll" else [tool]
    common = ["--check", "--invariant-globalization", "true", "--portable-http",
              "--jobs", os.environ.get("CMAKE_BUILD_PARALLEL_LEVEL") or "2"]
    if external or args.runtime_pack:
        common.extend(["--external-runtime-pack" if external else "--runtime-pack", bundle])
    if args.no_ildiet:
        common.append("--no-ildiet")
    before = digest(image)
    env = dict(os.environ, NUGET_PACKAGES=str(out / "empty-cache"))
    results = []
    missing_pal = []
    for rid in selected:
        directory = out / rid
        with (out / (rid + ".log")).open("xb") as log:
            result = subprocess.run([*command, image, *common, *flags(rid), "--report", directory],
                                    cwd=out, env=env, stdout=log, stderr=subprocess.STDOUT, timeout=180)
        # A source-built CoreLib can be audited before an independently
        # compiled PAL is attached. The CLI must reject native imports.
        os_name = rid.split("-")[0]
        if os_name in APPLE and ((origin == "source" and "nativeaot." + rid not in lock["packages"]) or
                                 (external and "libSystem.Native.a" not in targets[rid]["native"])):
            text = (out / (rid + ".log")).read_text(encoding="utf-8", errors="replace")
            reason = f"The selected {rid} pack lacks libSystem.Native.a"
            require(result.returncode == 2 and reason in text and digest(image) == before,
                    f"Expected explicit missing Apple PAL for {rid}, see {rid}.log")
            missing_pal.append(rid)
            print("NO PAL", rid, "verified missing archive diagnostic", flush=True)
            continue
        require(result.returncode == 0, f"Conversion failed for {rid}, see {rid}.log")
        report = json.loads((directory / "summary.json").read_bytes())
        pack, profile = report["runtimePack"], report["targetProfile"]
        route = report["cryptoPolicy"]
        require(report["cryptoBackend"] == "auto" and route["provider"] == "platform"
                and route["chainPal"] == route["sslStreamPal"] == "framework"
                and route["nativeTls"] == "system", f"Wrong default provider for {rid}")
        require(pack["origin"] == origin and pack["flavor"] == "CoreCLR" and pack["manifestSha256"].lower() == stamp
                and pack["rid"] == profile["runtimeIdentifier"] == rid and pack["contract"] == lock["contract"]
                and pack["coreLibSha256"].lower() == expected[rid], f"Selection drift for {rid}")
        if external:
            entry = targets[rid]
            require(pack["baseVersion"] == manifest["version"] and pack["source"] == manifest["source"]
                    and "runtimeCommit" not in pack and "vmrCommit" not in pack
                    and pack["version"] == entry["implementationVersion"]
                    and pack["managedSha256"] == entry["managedSha256"].lower()
                    and all(profile[k] == entry[k] for k in ("abi", "dataModel", "libc", "pointerBits", "byteOrder",
                                                             "cLongBits", "nFloatBits", "architectureCode", "instructionSet")),
                    f"External provenance or ABI drift for {rid}")
            native = entry["native"]
            if rid.startswith("linux-"):
                require(pack.get("palSha256", {}) == native, f"Foreign PAL for {rid}")
        else:
            require(pack["baseVersion"] == lock["version"] and pack["availableAssemblies"] == 181
                    and pack["runtimeCommit"] == lock["runtimeCommit"] and pack["vmrCommit"] == lock["vmrCommit"],
                    f"Locked identity drift for {rid}")
            native = lock["packages"].get(rid, {}).get("native", {})
        if os_name in APPLE:
            sdk, platform = APPLE[os_name]
            if not external:
                native = lock["packages"]["nativeaot." + rid]["native"]
            require(pack["palSha256"] == native and profile["libc"] == "libSystem"
                    and profile["sdkName"] == sdk and profile["machPlatform"] == platform
                    and profile["simulator"] == os_name.endswith("simulator"), f"Wrong Apple ABI or PAL for {rid}")
        require(report["passedStaticAnalysis"] and digest(image) == report["inputs"][0]["sha256"].lower() == before
                and report["ilDiet"] != args.no_ildiet, f"Input or analysis drift for {rid}")
        metrics = report["measurement"]
        require(metrics["runStatus"] == "completed" and metrics["symbolAuditStatus"] == "executed"
                and metrics["failedBodyCount"] == metrics["recordedGapCount"] == "0", f"Incomplete check for {rid}")
        if rid.startswith("linux-"):
            libc = rid.split("-")[1] if rid.count("-") == 2 else "glibc"
            require(profile["libc"] == libc, f"Wrong Linux libc for {rid}")
            dynamic = native.get("libSystem.Security.Cryptography.Native.OpenSsl.so")
            require(pack.get("openSslLibrarySha256") == dynamic, f"Unexpected OpenSSL PAL identity for {rid}")
        results.append({"rid": rid, "profile": profile, "pack": pack, "measurement": report["measurement"]})
        print("PASS", rid, profile["dataModel"], profile["byteOrder"], pack["managedSha256"][:12], flush=True)
    require(len({r["pack"]["coreLibSha256"] for r in results}) + len(missing_pal) == len(selected),
            "Reused a foreign CoreLib")
    require(digest(catalogue) == stamp, "Catalogue changed during the matrix")
    (out / "matrix.json").write_text(json.dumps(dict(input=before, results=results, missingPal=missing_pal), indent=2) + "\n",
                                     encoding="utf-8")
    print("PASS", len(results), origin, "static conversions, one input", before)


if __name__ == "__main__":
    main()
