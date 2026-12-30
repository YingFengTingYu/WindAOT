"""Export and inspect both Android NDK families without building or installing an APK."""
import argparse
import json
import os
from pathlib import Path
import subprocess

from check import digest, require


MODERN = ("armeabi-v7a", "arm64-v8a", "x86", "x86_64")
RID = dict(zip(MODERN, ("android-arm", "android-arm64", "android-x86", "android-x64")))
RID.update({abi: "windaot-experimental-android-" + abi for abi in ("armeabi", "mips", "mips64", "riscv64")})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("tool", "input", "out"):
        parser.add_argument("--" + name, type=Path, required=True)
    explicit = parser.add_mutually_exclusive_group()
    explicit.add_argument("--runtime-pack", type=Path)
    explicit.add_argument("--external-runtime-pack", type=Path)
    args = parser.parse_args()
    tool = args.tool.resolve(strict=True)
    app = args.input.resolve(strict=True)
    out = args.out.resolve()
    out.mkdir(parents=True)
    external = args.external_runtime_pack is not None
    bundle = (args.runtime_pack or args.external_runtime_pack or tool.parent / "packs").resolve(strict=True)
    catalogue = bundle / "windaot-runtime.json"
    manifest = digest(catalogue)
    targets = json.loads(catalogue.read_bytes())["targets"]
    origin = "external" if external else "source"
    command = (["dotnet", tool] if tool.suffix == ".dll" else [tool]) + [
        app, "--invariant-globalization", "true", "--jobs", "2"]
    if external or args.runtime_pack:
        command.extend(["--external-runtime-pack" if external else "--runtime-pack", bundle])
    before = digest(app)
    env = dict(os.environ, NUGET_PACKAGES=str(out / "empty-cache"))
    verified = {}
    for name, abis, api, ndk in (("modern", (*MODERN, "riscv64"), 35, "27.3.13750724"),
                                 ("legacy", (*MODERN, "armeabi", "mips", "mips64"), 21, "16.1.4479499")):
        folder = out / name
        with (out / (name + ".log")).open("xb") as log:
            result = subprocess.run([*command, "--android-project", folder, "--abi", ",".join(abis),
                                     "--min-os", str(api), "--ndk-version", ndk], env=env, cwd=out,
                                    timeout=720, stdout=log, stderr=subprocess.STDOUT)
        require(result.returncode == 0, f"Export failed. See {name}.log")
        project = json.loads((folder / "windaot.json").read_bytes())
        require(project["inputSha256"].lower() == before == digest(app) and project["minSdk"] == api and
                project["ndkVersion"] == ndk and len(project["targets"]) == len(abis), "Unexpected project")
        for abi, target in zip(abis, project["targets"]):
            rid = RID[abi]
            expected = targets[rid]["coreLibSha256" if external else "coreLib"].lower()
            directory = folder / "native" / abi
            require(target["manifest"] == f"native/{abi}/windaot.json", f"Bad manifest for {abi}")
            report = json.loads((directory / "windaot.json").read_bytes())
            pack, p = report["runtimePack"], report["targetProfile"]
            bits = 64 if abi in ("arm64-v8a", "x86_64", "riscv64", "mips64") else 32
            require(p == target["targetProfile"] and p["abi"] == abi and p["libc"] == "bionic"
                    and p["runtimeIdentifier"] == rid == pack["rid"] and p["byteOrder"] == "little"
                    and p["pointerBits"] == p["cLongBits"] == p["nFloatBits"] == bits, f"ABI mismatch {abi}")
            require(pack["origin"] == target["origin"] == origin and pack["flavor"] == target["flavor"] == "CoreCLR"
                    and pack["manifestSha256"].lower() == manifest and pack["version"] == target["framework"]
                    and pack["coreLibSha256"].lower() == expected == target["coreLibSha256"].lower()
                    and pack["managedSha256"] == target["managedSha256"] and report["invariantGlobalization"]
                    and report["assemblies"][0]["Sha256"].lower() == before, f"Wrong pack for {abi}")
            require(not (directory / "pal").exists() and not any(directory.rglob("*.dll"))
                    and not any(directory.rglob("*.so")), f"Foreign binary for {abi}")
            proof = (expected, pack["managedSha256"])
            require(verified.setdefault(rid, proof) == proof, f"NDK changed managed inputs for {abi}")
        print("PASS", name, len(abis), origin, flush=True)
    require(digest(catalogue) == manifest and len({v[0] for v in verified.values()}) == 8, "Missing distinct CoreLibs")
    (out / "android.json").write_text(json.dumps(dict(input=before, targets=verified), indent=2) + "\n", encoding="utf-8")
    print("PASS 8 Android ABIs, 2 NDKs, one unchanged managed application")


if __name__ == "__main__":
    main()
