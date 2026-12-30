"""Verify Android cryptography imports, APK inputs and independent pack capabilities."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import zipfile

from check import digest, require


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("tool", "producer", "source", "probe", "out"):
        parser.add_argument("--" + name, type=Path, required=True)
    args = parser.parse_args()
    out = args.out.resolve()
    out.mkdir(parents=True)
    cli = ["dotnet", args.tool.resolve(strict=True), args.probe.resolve(strict=True),
           "--invariant-globalization", "true", "--jobs", "2", "--tls-provider", "mbedtls", "--min-os", "24"]
    producer = ["dotnet", args.producer.resolve(strict=True)]
    source = args.source.resolve(strict=True)
    library = "libSystem.Security.Cryptography.Native.Android.so"
    jar = library[:-3] + ".jar"

    def run(name, command, error=None):
        logfile = out / (name + ".log")
        with logfile.open("xb") as log:
            result = subprocess.run(command, stdout=log, stderr=subprocess.STDOUT, cwd=out, timeout=480)
        text = logfile.read_text(encoding="utf-8", errors="replace")
        require((result.returncode == 0 if error is None else result.returncode == 2 and error in text),
                f"{name} unexpected exit {result.returncode}\n{text[-700:]}")
        print("PASS", name, flush=True)

    profiles = {"x86_64": "android-x64", "armeabi-v7a": "android-arm", "arm64-v8a": "android-arm64"}
    project = out / "app"
    run("locked", [*cli, "--runtime-pack", source, "--abi", ",".join(profiles), "--android-project", project])
    classes = []
    policies = {}
    for abi, rid in profiles.items():
        native = project / "native" / abi
        policy = json.loads((native / "windaot.json").read_bytes())["cryptoPolicy"]
        policies[abi] = policy
        require(policy["provider"] == "platform" and
                policy["chainPal"] == policy["sslStreamPal"] == policy["nativeTls"] == "mbedtls",
                f"Wrong Android crypto route for {abi}")
        for name in (jar, library):
            require(digest(native / "pal" / name) == digest(source / "targets" / rid / "native" / name),
                    f"Wrong Android PAL {name} for {abi}")
        with zipfile.ZipFile(native / "pal" / jar) as archive:
            classes.append({p: hashlib.sha256(archive.read(p)).digest() for p in archive.namelist() if p.endswith(".class")})
        generated = native / "generated"
        imports = set((generated / "android-crypto-imports.txt").read_text(encoding="utf-8").splitlines())
        actual = set()
        for file in (*generated.glob("*.cpp"), *generated.glob("*.h")):
            actual.update(re.findall(r'dn2cpp_pinvoke_resolve\("(?:lib)?System\.Security\.Cryptography\.Native\.Android", "([^"]+)"',
                                     file.read_text(encoding="utf-8")))
        require(imports == actual and "AndroidCryptoNative_X509Decode" in imports, f"Wrong Android imports for {abi}")
    require(all(items == classes[0] for items in classes), "Cross-ABI Java class mismatch")
    gradle = (project / "app/build.gradle").read_text(encoding="utf-8")
    host = (project / "app/src/main/java/org/windaot/host/MainActivity.java").read_text(encoding="utf-8")
    require(gradle.count(jar) == 1 and host.index('"System.Security.Cryptography.Native.Android"') <
            host.index('"windaot_app"'), "Expected one Java dependency and JNI initialization")
    print("PASS exact lazy imports, locked ELF, unique Java support and load order", flush=True)

    root = out / "external"
    run("stage", [*producer, "stage", source, root, "android-x64"])
    run("seal", [*producer, "seal", root, "example.android", "11.0.1"])
    moved = out / "moved pack"
    root.rename(moved)
    check = [*cli, "--external-runtime-pack", moved, "--platform", "android", "--abi", "x86_64", "--check"]
    run("external", [*check, "--no-ildiet", "--report", out / "report"])
    require(json.loads((out / "report/summary.json").read_bytes())["cryptoPolicy"] == policies["x86_64"],
            "Moved external pack changed the Android crypto route")
    pal = moved / "targets/android-x64/native"
    (pal / jar).rename(out / "held.jar")
    run("missing-jar", check, jar)
    (moved / "windaot-runtime.json").rename(out / "full.json")
    (pal / library).rename(out / "held.so")
    run("seal-subset", [*producer, "seal", moved, "example.android", "11.0.1"])
    run("no-crypto", check, "lacks the Android cryptography PAL")
    run("unsupported-abi", [*cli, "--runtime-pack", source, "--platform", "android", "--abi", "x86", "--check"],
        "lacks the Android cryptography PAL")


if __name__ == "__main__":
    main()
