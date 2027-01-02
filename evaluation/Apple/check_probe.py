#!/usr/bin/env python3
"""Build one portable Apple probe, audit the linked product and optionally execute it."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import plistlib
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import zipfile

from check import HERE, JOBS, require, run, version


# Independent expectations. In particular, the CPU is insufficient to
# distinguish device, simulator, macOS and Mac Catalyst products.
SLICES = {
    "osx": ("macosx", 1, None),
    "ios": ("iphoneos", 2, [1, 2]),
    "iossimulator": ("iphonesimulator", 7, [1, 2]),
    "maccatalyst": ("macosx", 6, [2]),
    "tvos": ("appletvos", 3, [3]),
    "tvossimulator": ("appletvsimulator", 8, [3]),
    "visionos": ("xros", 11, [7]),
    "visionossimulator": ("xrsimulator", 12, [7]),
    "watchos": ("watchos", 4, [4]),
    "watchossimulator": ("watchsimulator", 9, [4]),
}
DEVICES = {"ios", "tvos", "watchos", "visionos"}

# CPU type, base subtype, magic of a little-endian single-architecture image.
# AArch64 ILP32 uses MH_MAGIC even though the instruction set is 64-bit.
MACH_CPUS = {
    "x86": (7, 3, 0xfeedface),
    "x64": (0x01000007, 3, 0xfeedfacf),
    "armv7k": (12, 12, 0xfeedface),
    "arm64_32": (0x0200000c, 1, 0xfeedface),
    "arm64": (0x0100000c, 0, 0xfeedfacf),
}


def digest(path):
    with path.open("rb") as source:
        sha = hashlib.sha256()
        for chunk in iter(lambda: source.read(1024 * 1024), b""):
            sha.update(chunk)
        return sha.hexdigest()


def input_digest(manifest, name):
    hashes = [item.get("Sha256") for item in manifest["assemblies"] if item["Name"] == name]
    require(len(hashes) == 1 and isinstance(hashes[0], str) and re.fullmatch(r"[0-9a-fA-F]{64}", hashes[0]),
            f"Missing, invalid or duplicate export digest for {name}")
    return hashes[0].lower()


def check_crypto_abi(project):
    # Linking checks symbol names only. In particular, a C declaration
    # for a throwing Swift function can link and then crash at runtime.
    generated = project / "generated"
    imports = (generated / "apple-pal-imports.txt").read_text().splitlines()
    swift = {line.split("\t")[1].removeprefix("AppleCryptoNative_") for line in imports
             if re.search(r"\tAppleCryptoNative_(Digest|HKDF|X25519|AesGcm|AesKeyWrap|ChaCha20Poly1305|"
                          r"EccExportPublicKeyFromPrivateKey|IsAuthenticationFailure)", line)}
    throwing = {cipher + op for cipher in ("AesGcm", "AesKeyWrap", "ChaCha20Poly1305")
                for op in ("Encrypt", "Decrypt")}
    require(throwing | {"IsAuthenticationFailure", "DigestClone", "HKDFDeriveKey",
                        "X25519DeriveRawSecretAgreement", "X25519DeriveRawSecretAgreementWithBytes"} <= swift,
            "Missing Swift crypto coverage")
    declarations = {}
    for line in (generated / "generated.h").read_text().splitlines():
        symbol = re.search(r'DN2CPP_PINVOKE_ASM\("AppleCryptoNative_(\w+)"\);', line)
        if symbol:
            declarations[symbol[1]] = line
    for symbol in sorted(swift):
        decl = declarations.get(symbol, "")
        require("swiftcall" in decl and ("swift_error_result" in decl) == (symbol in throwing)
                and ("swift_context" in decl) == (symbol in throwing), f"Wrong Swift ABI for {symbol}")
    require(" bool " in declarations["IsAuthenticationFailure"], "Expected Swift Bool")
    for symbol in ("HmacFinal", "HmacCurrent"):
        decl = declarations.get(symbol, "")
        require("(void*, void*)" in decl and "swiftcall" not in decl, f"Wrong C ABI for {symbol}")
    return len(swift)


def inspect_image(image, cpu, platform, minimum, sdk):
    with image.open("rb") as stream:
        magic, kind, subtype, filetype = struct.unpack("<4I", stream.read(16))
    require(filetype == 2 and (kind, subtype & 0xffffff, magic) == MACH_CPUS[cpu],
            f"Expected a {cpu} Mach-O executable, got {magic:#x} cpu={kind:#x}/{subtype:#x} filetype={filetype}")
    arch = {"x64": "x86_64", "x86": "i386"}.get(cpu, cpu)
    require(run("xcrun", "lipo", "-archs", image).stdout.strip() == arch, "Wrong native architecture")
    output = run("xcrun", "otool", "-l", image).stdout
    commands = [part for part in output.split("Load command ") if re.search(r"cmd LC_(BUILD_VERSION|VERSION_MIN_)", part)]
    require(len(commands) == 1, "Expected one Mach-O deployment command")
    command, = commands
    if "LC_BUILD_VERSION" in command:
        require(int(re.search(r"\bplatform\s+(\d+)", command)[1]) == platform, command)
    else:
        legacy = {"MACOSX": 1, "IPHONEOS": 2, "TVOS": 3, "WATCHOS": 4}
        system = legacy[re.search(r"LC_VERSION_MIN_(\w+)", command)[1]]
        if system != 1 and cpu in ("x86", "x64"):
            system += 5
        require(system == platform, command)
    require(version(re.search(r"\b(?:minos|version)\s+([\d.]+)", command)[1]) == version(minimum)
            and version(re.search(r"\bsdk\s+([\d.]+)", command)[1]) == version(sdk), command)
    return dict(magic=f"0x{magic:08x}", cpuType=f"0x{kind:08x}", cpuSubtype=subtype,
                headerBits=32 if magic == 0xfeedface else 64)


def inspect_product(project, build, rid, name, root=None):
    family, cpu = rid.split("-")
    sdk, platform, devices = SLICES[family]
    info = json.loads((project / "windaot.json").read_bytes())
    p = info["targetProfile"]
    bits = 32 if cpu in ("armv7k", "x86", "arm64_32") else 64
    require(info["app"] == name and info["runtimePack"]["rid"] == p["runtimeIdentifier"] == rid and
            p["machPlatform"] == platform and p["sdkName"] == sdk and
            p["simulator"] == family.endswith("simulator") and
            p["pointerBits"] == p["cLongBits"] == p["nFloatBits"] == bits and
            p["dataModel"] == ("ILP32" if bits == 32 else "LP64"), f"Incorrect profile: {p}")
    if cpu == "arm64_32":
        require(p["instructionSet"] == "armv8-a" and p["architectureCode"] == 3, "Expected AArch64 ILP32")
    minimum = p["minOS"]
    mac = platform in (1, 6)
    device = family in DEVICES
    if root is None:
        root = Path(run("xcrun", "--sdk", p["sdk"], "--show-sdk-path").stdout.strip())
    settings_file = root / "SDKSettings.json"
    settings = (json.loads(settings_file.read_bytes()) if settings_file.is_file()
                else plistlib.loads((root / "SDKSettings.plist").read_bytes()))
    actual = settings["Version"]
    require(settings["CanonicalName"] == sdk + actual and
            (not p.get("sdkVersion") or version(p["sdkVersion"]) == version(actual)), "Wrong selected SDK")
    sdk_version, plist_min = actual, minimum
    if platform == 6:
        maps = settings["VersionMap"]
        sdk_version = maps["macOS_iOSMac"][actual]
        plist_min = max((version(k), v) for k, v in maps["iOSMac_macOS"].items()
                        if version(k) <= version(minimum))[1]
    bundle, = (build / "bin").rglob(name + ".app")
    app = bundle / "Contents" if mac else bundle
    manifest = plistlib.loads((app / "Info.plist").read_bytes())
    require(manifest["CFBundleIdentifier"] == info["apple"]["bundleIdentifier"] and
            manifest["CFBundleExecutable"] == name and manifest.get("UIDeviceFamily") == devices and
            version(manifest["LSMinimumSystemVersion" if mac else "MinimumOSVersion"]) == version(plist_min),
            f"Unexpected app metadata: {manifest}")
    if platform in (4, 9) and version(minimum) < (9, 0, 0):
        # Ad-hoc signing rewrites the embedded signature of the app image.
        # Check its architecture separately from the pristine SDK stub.
        arch = {"x86": "i386", "x64": "x86_64"}.get(cpu, cpu)
        require(manifest.get("WKWatchKitApp") and (app / "Interface.storyboardc/Interface.plist").is_file()
                and run("xcrun", "lipo", "-archs", app / name).stdout.strip() == arch
                and run("xcrun", "lipo", "-archs", app / "_WatchKitStub/WK").stdout.strip() == arch,
                "Missing or incompatible WatchKit shell")
        app /= f"PlugIns/{name}.appex"
        extension = plistlib.loads((app / "Info.plist").read_bytes())
        if version(minimum) < (6, 0, 0):
            require(manifest["CFBundleIdentifier"].startswith(manifest["WKCompanionAppBundleIdentifier"] + ".")
                    and "WKWatchOnly" not in extension, "Missing early WatchKit companion identity")
        else:
            require(extension.get("WKWatchOnly") and "WKCompanionAppBundleIdentifier" not in manifest,
                    "Missing watch-only extension settings")
        point = extension["NSExtension"]
        require(extension["CFBundlePackageType"] == "XPC!" and
                point["NSExtensionPointIdentifier"] == "com.apple.watchkit" and
                point["NSExtensionAttributes"]["WKAppBundleIdentifier"] == manifest["CFBundleIdentifier"] and
                "_NSExtensionMain" in run("xcrun", "nm", "-u", app / name).stdout, "Wrong WatchKit extension")
    elif platform in (4, 9):
        require(manifest.get("WKApplication") and manifest.get("WKWatchOnly")
                and "WKCompanionAppBundleIdentifier" not in manifest, "Missing single-target watch-only app")
    image = app / ("MacOS" if mac else "") / name
    header = inspect_image(image, cpu, platform, minimum, sdk_version)
    require(not any(bundle.rglob("*.dll")), "Managed assembly in native bundle")
    pack = info["runtimePack"]
    report = dict(rid=rid, machPlatform=platform, machHeader=header, bits=bits, sdk=actual, minimum=minimum,
                  compiled=True, linked=True, ran=False, ipa=False, imageSha256=digest(image),
                  inputSha256=input_digest(info, name),
                  bcl=pack["origin"], coreLibSha256=pack["coreLibSha256"], palSha256=pack["palSha256"])
    if device:
        apple = info["apple"]
        require(apple["ipa"] and apple["sign"] == "off" and not apple["team"] and not apple["provision"],
                "Device fixture must not use a signing identity or provisioning profile")
        ipa = build / f"ipa/Release/{name}.ipa"
        with zipfile.ZipFile(ipa) as archive:
            names = [n for n in archive.namelist() if not n.endswith("/")]
            files = set(names)
            require(len(names) == len(files), "Duplicate IPA file")
            require(archive.testzip() is None and not any(n.endswith("embedded.mobileprovision")
                    or "/_CodeSignature/" in n for n in files), "Corrupt IPA or unexpected signing data")
            for path in bundle.rglob("*"):
                if path.is_file():
                    member = f"Payload/{name}.app/" + path.relative_to(bundle).as_posix()
                    require(archive.read(member) == path.read_bytes(), f"IPA changed {member}")
                    files.remove(member)
            require(not files, f"Extra IPA files: {files}")
        report.update(ipa=True, ipaSha256=digest(ipa))
    else:
        run("codesign", "--verify", "--strict", "--deep", bundle)
    return report, bundle, app / ("Resources" if mac else "")


def inspect_bundle(project, build, rid, root=None):
    report, bundle, resources = inspect_product(project, build, rid, "Probe", root)
    resource = resources / "Assets/Probe.txt"
    require(resource.read_bytes() == (HERE / "Probe/Assets/Probe.txt").read_bytes(), "Resource changed")
    return report, bundle


def check_probe(args, work):
    project = work / "export"
    build = project / "xcode" if args.xcode else work / "build"
    fixture = HERE.parent / "ApplePal" if args.pal else HERE / "Probe"
    csproj = fixture / (fixture.name + ".csproj")
    platform = args.rid.split("-")[0]
    pack = (args.pack or args.external).resolve(strict=True)
    tool = args.tool.resolve(strict=True)
    if args.msbuild:
        settings = {
            "Configuration": "Release", "NuGetAudit": "false", "ArtifactsPath": work / "msbuild",
            "CustomAfterMicrosoftCommonTargets": tool.with_name("WindAOT.targets"),
            "WindAOTPlatform": platform, "WindAOTAbi": args.rid, "WindAOTAppleOutput": "app",
            "WindAOTXcodeProject" if args.xcode else "WindAOTOutput": project,
            "WindAOTRuntimePack" if args.pack else "WindAOTExternalRuntimePack": pack,
            "WindAOTMinOS": args.min_os, "WindAOTAppleSdk": args.sdk,
            "WindAOTTlsProvider": args.tls_provider,
            "InvariantGlobalization": "true" if args.invariant else None,
        }
        run("dotnet", "msbuild", csproj, "-restore", "-m:1", "-nr:false",
            "-t:WindAOT", *[f"-p:{k}={v}" for k, v in settings.items() if v is not None])
        assembly, = (work / "msbuild/bin").rglob(fixture.name + ".dll")
    else:
        if args.assembly:
            assembly = args.assembly.resolve(strict=True)
        else:
            managed = work / "managed"
            run("dotnet", "build", csproj, "-c", "Release", "-m:1", "-nr:false",
                "-o", managed, "--artifacts-path", work / "msbuild", "-p:NuGetAudit=false")
            assembly = managed / (fixture.name + ".dll")
        flags = ["--runtime-pack" if args.pack else "--external-runtime-pack", pack]
        if not args.pal:
            flags += ["--apple-native", fixture / "Native.m", "--content", fixture / "Assets"]
        if args.sdk:
            flags += ["--apple-sdk", args.sdk]
        if args.min_os:
            flags += ["--min-os", args.min_os]
        if args.invariant:
            flags += ["--invariant-globalization", "true"]
        if args.tls_provider:
            flags += ["--tls-provider", args.tls_provider]
        run(tool, assembly, "--platform", platform, "--abi", args.rid, "--apple-output", "app",
            *flags, "--xcode-project" if args.xcode else "-o", project)
    if not args.xcode:
        extra = ["-DCMAKE_OSX_SYSROOT=" + str(args.sysroot.absolute())] if args.sysroot else []
        run("cmake", "-S", project, "-B", build, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release", *extra)
    else:
        require((build / "WindApplication.xcodeproj/project.pbxproj").is_file(), "No Xcode project")
    run("cmake", "--build", build, "--config", "Release", "--target", "ipa" if platform in DEVICES else "app",
        "--parallel", JOBS)
    if args.pal:
        report, bundle, _ = inspect_product(project, build, args.rid, fixture.name, args.sysroot)
        policy = json.loads((project / "windaot.json").read_bytes())["cryptoPolicy"]
        tls = args.tls_provider or "system"
        pal = "mbedtls" if tls == "mbedtls" else "framework"
        require(policy["provider"] == "platform" and policy["nativeTls"] == tls and
                policy["chainPal"] == policy["sslStreamPal"] == pal, f"Wrong security policy: {policy}")
        report["cryptoPolicy"] = policy
        report["swiftCryptoImports"] = check_crypto_abi(project)
    else:
        report, bundle = inspect_bundle(project, build, args.rid, args.sysroot)
    require(report["inputSha256"] == digest(assembly), "Exported assembly differs from the probe input")
    if args.min_os:
        require(version(report["minimum"]) == version(args.min_os), "Overridden minimum ignored")
    if args.sdk:
        require(version(report["sdk"]) == version(args.sdk), "Overridden SDK ignored")
    if args.save_ipa:
        args.save_ipa.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(build / f"ipa/Release/{fixture.name}.ipa", args.save_ipa)
        require(digest(args.save_ipa) == report["ipaSha256"], "Saved IPA differs from the verified package")
    if args.run:
        logs = args.report.with_suffix(".logs") if args.report else work / "logs"
        variant = "--pal-mbedtls" if args.tls_provider == "mbedtls" else "--pal"
        subprocess.run([sys.executable, HERE / "run_app.py", args.rid, bundle, "--work", logs,
                        "--repeat", str(args.repeat),
                        *([variant] if args.pal else [])], check=True)
        report.update(ran=True, gcModes=[0, 1], runsPerGc=args.repeat)
    report.update(probe=fixture.name, generator="Xcode" if args.xcode else "Ninja", msbuild=args.msbuild)
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tool", type=Path, required=True)
    packs = parser.add_mutually_exclusive_group(required=True)
    packs.add_argument("--pack", type=Path)
    packs.add_argument("--external", type=Path)
    parser.add_argument("--rid", required=True)
    parser.add_argument("--xcode", action="store_true")
    source = parser.add_mutually_exclusive_group()
    source.add_argument("--msbuild", action="store_true")
    source.add_argument("--assembly", type=Path, help="Reuse an already built Probe.dll or ApplePal.dll.")
    parser.add_argument("--pal", action="store_true", help="Exercise ApplePal including globalization and TLS.")
    parser.add_argument("--tls-provider", choices=("system", "mbedtls"), help="Select the ApplePal TLS test.")
    parser.add_argument("--run", action="store_true", help="Launch on macOS or a new temporary simulator.")
    parser.add_argument("--repeat", type=int, default=1, help="Number of --run launches per collector.")
    parser.add_argument("--invariant", action="store_true", help="Use with the minimal historical PAL.")
    parser.add_argument("--sdk")
    parser.add_argument("--min-os")
    parser.add_argument("--sysroot", type=Path)
    parser.add_argument("--report", type=Path)
    parser.add_argument("--save-ipa", type=Path, help="Keep the verified unsigned device IPA at this path.")
    args = parser.parse_args()
    family = args.rid.split("-")[0]
    if family not in SLICES:
        parser.error("Unknown Apple RID")
    if args.assembly and args.assembly.name != ("ApplePal.dll" if args.pal else "Probe.dll"):
        parser.error("--assembly must match the selected probe")
    if args.pal and args.invariant:
        parser.error("ApplePal requires a full PAL including globalization")
    if args.tls_provider and not args.pal:
        parser.error("--tls-provider requires --pal")
    if args.repeat < 1 or (args.repeat > 1 and not args.run):
        parser.error("Use --run with a positive --repeat count")
    if args.run and family in DEVICES:
        parser.error("Physical devices are build-only")
    if args.save_ipa:
        if family not in DEVICES or args.save_ipa.suffix.lower() != ".ipa":
            parser.error("--save-ipa requires an .ipa path and a physical device RID")
        if args.report and args.save_ipa.resolve() == args.report.resolve():
            parser.error("--save-ipa requires a different path from --report")
    if args.sysroot and (not args.sdk or args.xcode):
        parser.error("A standalone SDK requires --sdk and the Ninja generator")
    os.environ.setdefault("DOTNET_PROCESSOR_COUNT", "2")
    with tempfile.TemporaryDirectory(prefix="WindAOT-Probe-") as tmp:
        report = check_probe(args, Path(tmp).resolve())
        text = json.dumps(report, indent=2) + "\n"
        if args.report:
            args.report.parent.mkdir(parents=True, exist_ok=True)
            args.report.write_text(text)
        print(text, end="")


if __name__ == "__main__":
    main()
