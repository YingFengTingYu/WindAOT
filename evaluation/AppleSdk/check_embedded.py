#!/usr/bin/env python3
"""Build SDK bindings against real, relocatable dynamic Apple frameworks."""
import argparse
import hashlib
import os
from pathlib import Path
import plistlib
import re
import subprocess
import tempfile
import zipfile

from check import JOBS, ROOT, call
from check_references import SLICES, app_info, check_destination, check_result, variants

IDENTIFIER = "org.windaot.bindings.embedded"


def frameworks(root, target):
    selected = SLICES[target]
    sdk, triple, number = selected.sdk, selected.triple, selected.result
    versioned = selected.mac
    folder = root / target
    names = ["Origin", "Relay"]
    sources = [f"int origin(void) {{ return {number}; }}\n", """#import <Foundation/Foundation.h>
extern int origin(void);
int relay(void) { return origin() + 17; }
@interface BoundSample : NSObject
+ (int)readValue;
@end
@implementation BoundSample
+ (int)readValue {
    NSBundle *bundle = [NSBundle bundleForClass:self];
    NSString *path = [bundle pathForResource:@"delta" ofType:@"txt"];
    NSString *delta = [NSString stringWithContentsOfFile:path encoding:NSUTF8StringEncoding error:NULL];
    return relay() + [delta intValue];
}
@end
"""]
    dependencies = []
    items = []
    for name, body in zip(names, sources):
        package = folder / (name + ".framework")
        base = package / "Versions/A" if versioned else package
        resources = base / "Resources" if versioned else base
        resources.mkdir(parents=True)
        if versioned:
            (package / "Versions/Current").symlink_to("A")
            (package / name).symlink_to("Versions/Current/" + name)
            (package / "Resources").symlink_to("Versions/Current/Resources")
        info = {
            "CFBundleExecutable": name, "CFBundleName": name, "CFBundleIdentifier": IDENTIFIER + "." + name,
            "CFBundlePackageType": "FMWK", "CFBundleShortVersionString": "1.0", "CFBundleVersion": "1",
            "DTPlatformName": sdk}
        if target == "maccatalyst":
            # The framework's plist describes macOS, its LC_BUILD_VERSION
            # and application's deployment target describe Mac Catalyst.
            info["LSMinimumSystemVersion"] = "14.0"
        (resources / "Info.plist").write_bytes(plistlib.dumps(info))
        (resources / "delta.txt").write_text("5")
        source = folder / (name + ".m")
        source.write_text(body)
        install_id = "/opt/vendor/Origin.framework/Origin" if name == "Origin" else "@rpath/Relay.framework/Relay"
        arches = ["arm64"] if selected.device else ["arm64", "x86_64"]
        slices = []
        for arch in arches:
            image = folder / (name + "." + arch)
            call("xcrun", "--sdk", sdk, "clang", "-target", arch + "-apple-" + triple, "-dynamiclib", source,
                 "-o", image, "-install_name", install_id, "-Wl,-headerpad_max_install_names",
                 "-Wl,-rpath,/opt/vendor", "-framework", "Foundation", *dependencies)
            slices.append(image)
        if len(slices) == 1:
            slices[0].rename(base / name)
        else:
            call("xcrun", "lipo", "-create", *slices, "-output", base / name)
        dependencies.append(package / name)
        items.append(package)
    return items


def prepare(work, target):
    # All variants include the same symbols on ARM64. Only the
    # selected ABI has the expected return value and Mach-O platform.
    inputs = {key: frameworks(work, key) for key in variants(target)}
    binding = work / "Binding"
    app = work / "App"
    binding.mkdir()
    app.mkdir()
    items = [item for _, relay in inputs.values() for item in ("-framework", relay)]
    call("xcodebuild", "-create-xcframework", *items, "-output", binding / "Relay.xcframework")
    tfm = "net11.0-" + SLICES[target].platform
    minimum = SLICES[target].minimum
    (binding / "Binding.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>{tfm}</TargetFramework>
    <IsBindingProject>true</IsBindingProject>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ObjcBindingApiDefinition Include="ApiDefinition.cs" />
    <NativeReference Include="Relay.xcframework" Kind="Framework" />
  </ItemGroup>
</Project>
""")
    (binding / "ApiDefinition.cs").write_text("""using Foundation;
using ObjCRuntime;
namespace Binding {
    [BaseType(typeof(NSObject))]
    interface BoundSample {
        [Static, Export("readValue")]
        int ReadValue();
    }
}
""")
    (app / "Embedded.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>{tfm}</TargetFramework>
    <OutputType>Exe</OutputType>
    <SupportedOSPlatformVersion>{minimum}</SupportedOSPlatformVersion>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../Binding/Binding.csproj" />
    <NativeReference Include="../{target}/Origin.framework" Kind="Framework" />
  </ItemGroup>
</Project>
""")
    (app / "Info.plist").write_bytes(app_info(IDENTIFIER, target))
    (app / "Main.cs").write_text("""using System;
using System.Runtime.InteropServices;
static class Program
{
    [DllImport("__Internal", EntryPoint="origin")] static extern int Origin();
    [DllImport("@rpath/Relay.framework/Relay", EntryPoint="relay")] static extern int Relay();
    static int Main()
    {
        int start = Origin();
        int result = Binding.BoundSample.ReadValue();
        Console.WriteLine($"Framework results {start} {Relay()} {result}");
        return Relay() == start + 17 && result == start + 22 ? start : 1;
    }
}
""")
    return inputs


def reject(command, message):
    result = subprocess.run([*command, "--check"], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    if not result.returncode or message not in result.stdout:
        raise RuntimeError(f"Expected rejection containing {message!r}.\n" + result.stdout[-1500:])
    print("Rejected:", message, flush=True)


def negative_checks(command, inputs, target):
    origin = inputs[target][0]
    image = origin / "Origin"
    original = image.read_bytes()
    wrong = {"device": "simulator", "tvos-simulator": "tvos-device",
             "tvos-device": "tvos-simulator", "maccatalyst": "macos"}.get(target, "device")
    image.write_bytes((inputs[wrong][0] / "Origin").read_bytes())
    reject(command, "Expected an MH_DYLIB image")
    image.write_bytes(original)
    resources = origin / "Resources" if SLICES[target].mac else origin
    link = resources / "outside.txt"
    link.symlink_to(origin.parent / "Origin.m")
    reject(command, "Unsupported nested code or link")
    link.unlink()
    info = resources / "Info.plist"
    manifest = plistlib.loads(info.read_bytes())
    manifest["LSMinimumSystemVersion" if SLICES[target].mac else "MinimumOSVersion"] = "99.0"
    info.write_bytes(plistlib.dumps(manifest))
    reject(command, "No Mac Catalyst target for macOS 99.0" if target == "maccatalyst" else "requires --min-os 99.0")


def check_staging(project, mac):
    # Replacing an old framework must never follow a symlink at an
    # intermediate destination, even after a successful export.
    sdk = project / "apple-sdk"
    source = sdk / "embedded/Origin"
    app = project.parent / "previous.app"
    layout = "Contents/Frameworks" if mac else "Frameworks"
    outside = project.parent / "outside"
    marker = outside / "Origin.framework/keep"
    marker.parent.mkdir(parents=True)
    marker.write_bytes(b"unrelated")
    folder = app / layout
    folder.parent.mkdir(parents=True)
    folder.symlink_to(outside, target_is_directory=True)
    digest = hashlib.sha256((source / "Origin").read_bytes()).hexdigest()
    command = ["cmake", f"-Dapp={app}", f"-Dlayout={layout}", f"-Dsource={source}",
               "-Dname=Origin", f"-Ddigest={digest}", "-Dxcode=1"]
    script = ["-P", sdk / "AppleSdkEmbed.cmake"]
    result = subprocess.run([*command, "-Dsign=off", *script], capture_output=True, text=True)
    if (result.returncode == 0 or "Expected a framework directory" not in result.stderr
            or marker.read_bytes() != b"unrelated"):
        raise RuntimeError("Embedded framework replacement followed a destination symlink.")
    folder.unlink()
    if mac:
        folder.parent.rmdir()
        folder.parent.symlink_to(outside, target_is_directory=True)
        result = subprocess.run([*command, "-Dsign=off", *script], capture_output=True, text=True)
        if result.returncode == 0 or "Unexpected macOS application layout" not in result.stderr:
            raise RuntimeError("Embedded framework replacement followed Contents.")
        return
    # Changing the Xcode settings after export must also affect the nested
    # signature. Use a separate staging directory and no signing identity.
    framework = folder / "Origin.framework"
    for default, allowed in (("off", "YES"), ("-", "NO")):
        env = dict(os.environ, CODE_SIGNING_ALLOWED=allowed, EXPANDED_CODE_SIGN_IDENTITY="-")
        subprocess.run([*command, f"-Dsign={default}", *script], env=env, check=True)
        if allowed == "YES":
            call("codesign", "--verify", "--strict", framework)
        elif (framework / "_CodeSignature").exists():
            raise RuntimeError("Framework retained a signature after disabling signing in Xcode.")


def check_catalyst_signing(build):
    # Evaluate changes in the generated project without selecting a developer
    # team or using a certificate. Only the local identity should be special.
    for identity, expected in ((None, "NO"), ("Apple Development", "YES"), ("Apple Distribution", "YES")):
        command = ["xcodebuild", "-project", build / "WindApplication.xcodeproj",
                   "-target", "program", "-configuration", "Release", "-showBuildSettings"]
        if identity:
            command.append("CODE_SIGN_IDENTITY=" + identity)
        settings = subprocess.check_output(command, text=True)
        actual = re.findall(r"^\s*ENABLE_HARDENED_RUNTIME = (\w+)\s*$", settings, re.MULTILINE)
        if actual != [expected]:
            raise RuntimeError(f"Unexpected Catalyst signing settings for {identity or 'ad hoc'}: {actual}")
        print(f"Verified Catalyst build setting for {identity or 'ad hoc'}: Hardened Runtime {expected}.", flush=True)


def check(args, work):
    inputs = prepare(work, args.target)
    original = (inputs[args.target][0] / "Origin").read_bytes()
    selected = SLICES[args.target]
    mac = selected.mac
    device = selected.device
    tool = ["dotnet", args.tool] if args.tool.suffix == ".dll" else [args.tool]
    command = [*tool, "--apple-sdk-project", work / "App/Embedded.csproj", "--target", args.arch, "--jobs", JOBS]
    command += selected.options
    if args.pack:
        command += ["--runtime-pack", args.pack]
    project = work / "export"
    call(*command, "--xcode-project" if args.xcode else "-o", project)
    if any(p.is_symlink() for p in (project / "apple-sdk").rglob("*")):
        raise RuntimeError("The source export must not contain symlinks.")
    build = project / ("xcode" if args.xcode else "build")
    if not args.xcode:
        call("cmake", "-G", "Ninja", "-S", project, "-B", build, "-DCMAKE_BUILD_TYPE=Release")
    elif args.target == "maccatalyst":
        check_catalyst_signing(build)
    rebuild = ["cmake", "--build", build, "--target", "ipa" if device else "app",
               "--config", "Release", "--parallel", JOBS]
    resource = Path("Resources/delta.txt" if mac else "delta.txt")
    call(*rebuild)
    verify_product(args, build, resource, removed=False)
    # Origin and Relay start with identically named resources. Delete just
    # Origin's copy in the export, without touching any other link input.
    (project / "apple-sdk/embedded/Origin" / resource).unlink()
    call(*rebuild)
    main = verify_product(args, build, resource, removed=True)
    if original != (inputs[args.target][0] / "Origin").read_bytes():
        raise RuntimeError("An input binary was modified.")
    if args.run or args.simulator:
        check_result(args, main)
    if args.negative:
        check_staging(project, mac)
        negative_checks(command, inputs, args.target)


def verify_product(args, build, resource, removed):
    selected = SLICES[args.target]
    mac = selected.mac
    device = selected.device
    bundle = build / "bin" / ("Release" if args.xcode else "") / "Embedded.app"
    contents = bundle / "Contents" if mac else bundle
    main = contents / ("MacOS/Embedded" if mac else "Embedded")
    frameworks_dir = contents / "Frameworks"
    relay = frameworks_dir / "Relay.framework/Relay"
    origin = frameworks_dir / "Origin.framework/Origin"
    for directory in (bundle, contents, frameworks_dir, origin.parent, relay.parent):
        if not directory.is_dir() or directory.is_symlink():
            raise RuntimeError(f"Expected an ordinary directory: {directory}")
    obsolete = origin.parent / resource
    retained = relay.parent / resource
    if removed and obsolete.exists():
        raise RuntimeError("Deleted resource still present in Origin.framework.")
    if retained.read_bytes() != b"5" or (not removed and obsolete.read_bytes() != b"5"):
        raise RuntimeError("Missing or corrupt framework resource.")
    for binary in (main, relay, origin):
        architecture = subprocess.check_output(["xcrun", "lipo", "-archs", binary], text=True).strip()
        if architecture != ("arm64" if args.arch == "arm64" else "x86_64"):
            raise RuntimeError(f"Wrong architecture in {binary}: {architecture}.")
        commands = subprocess.check_output(["otool", "-l", binary], text=True)
        platforms = re.findall(r"^\s*platform\s+(\d+)\s*$", commands, re.MULTILINE)
        if platforms != [str(selected.mach)]:
            raise RuntimeError(f"Wrong Mach-O platform in {binary}: {platforms}.")
        if "/opt/vendor" in commands or (device and "LC_CODE_SIGNATURE" in commands):
            raise RuntimeError(f"Unexpected install name, rpath or signature in {binary}.")
        if mac and binary != main:
            if (binary.readlink() != Path("Versions/Current") / binary.name or
                    (binary.parent / "Versions/Current").readlink() != Path("A") or
                    (binary.parent / "Resources").readlink() != Path("Versions/Current/Resources")):
                raise RuntimeError(f"Invalid framework links: {binary.parent}")
        if binary != origin:
            name = "@rpath/Origin.framework/" + ("Versions/A/" if mac else "") + "Origin"
            if name not in commands:
                raise RuntimeError(f"Missing relocated dependency in {binary}.")
    if device:
        with zipfile.ZipFile(build / "ipa/Release/Embedded.ipa") as archive:
            if any("_CodeSignature/" in f or f.endswith(".mobileprovision") for f in archive.namelist()):
                raise RuntimeError("Unexpected device signing material.")
            prefix = "Payload/Embedded.app/"
            expected = [main, relay, origin, retained]
            if not removed:
                expected.append(obsolete)
            elif prefix + str(obsolete.relative_to(bundle)) in archive.namelist():
                raise RuntimeError("Deleted framework resource still present in IPA.")
            for item in expected:
                if archive.read(prefix + str(item.relative_to(bundle))) != item.read_bytes():
                    raise RuntimeError(f"IPA differs from {item}.")
    else:
        for package in (origin.parent, relay.parent, bundle):
            call("codesign", "--verify", "--strict", package)
    return main


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("target", choices=list(SLICES))
    parser.add_argument("--tool", type=Path, default=ROOT / "src/WindAOT/bin/Release/net11.0/windaot.dll")
    parser.add_argument("--pack", type=Path)
    parser.add_argument("--arch", choices=["arm64", "x64"], default="arm64")
    parser.add_argument("--xcode", action="store_true")
    parser.add_argument("--run", action="store_true", help="Run the macOS or Mac Catalyst binary.")
    parser.add_argument("--simulator", metavar="auto|UDID", help="Use a temporary simulator or the only booted one.")
    parser.add_argument("--negative", action="store_true", help="Reject the wrong ABI, a foreign symlink and a newer minimum OS.")
    opts = parser.parse_args()
    if opts.arch == "x64" and (SLICES[opts.target].device or opts.negative):
        parser.error("Devices and same-CPU negative checks require arm64.")
    check_destination(parser, opts)
    with tempfile.TemporaryDirectory(prefix="WindAOT-Embedded-") as temp:
        check(opts, Path(temp).resolve())
