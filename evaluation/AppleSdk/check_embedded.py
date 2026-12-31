#!/usr/bin/env python3
"""Build SDK bindings against real, relocatable dynamic Apple frameworks."""
import argparse
from pathlib import Path
import plistlib
import subprocess
import tempfile
import zipfile

from check import JOBS, ROOT, call, require_booted
from check_references import SLICES

IDENTIFIER = "org.windaot.bindings.embedded"


def frameworks(root, target):
    sdk, triple, number = SLICES[target]
    versioned = target == "macos"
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
        (resources / "Info.plist").write_bytes(plistlib.dumps({
            "CFBundleExecutable": name, "CFBundleName": name, "CFBundleIdentifier": IDENTIFIER + "." + name,
            "CFBundlePackageType": "FMWK", "CFBundleShortVersionString": "1.0", "CFBundleVersion": "1",
            "DTPlatformName": sdk}))
        (resources / "delta.txt").write_text("5")
        source = folder / (name + ".m")
        source.write_text(body)
        install_id = "/opt/vendor/Origin.framework/Origin" if name == "Origin" else "@rpath/Relay.framework/Relay"
        arches = ["arm64"] if target == "device" else ["arm64", "x86_64"]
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
    # All three libraries include the same symbols on ARM64. Only the
    # selected ABI has the expected return value and Mach-O platform.
    inputs = {key: frameworks(work, key) for key in SLICES}
    binding = work / "Binding"
    app = work / "App"
    binding.mkdir()
    app.mkdir()
    items = [item for _, relay in inputs.values() for item in ("-framework", relay)]
    call("xcodebuild", "-create-xcframework", *items, "-output", binding / "Relay.xcframework")
    tfm = "net11.0-macos" if target == "macos" else "net11.0-ios"
    minimum = "14.0" if target == "macos" else "15.0"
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
    (app / "Info.plist").write_bytes(plistlib.dumps({
        "CFBundleIdentifier": IDENTIFIER, "CFBundleVersion": "1", "CFBundleShortVersionString": "1.0",
        "UIDeviceFamily": [1, 2], "UIApplicationSceneManifest": {"UIApplicationSupportsMultipleScenes": False},
        "UISupportedInterfaceOrientations": ["UIInterfaceOrientationPortrait", "UIInterfaceOrientationLandscapeLeft",
                                             "UIInterfaceOrientationLandscapeRight"]}))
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
    wrong = "simulator" if target == "device" else "device"
    image.write_bytes((inputs[wrong][0] / "Origin").read_bytes())
    reject(command, "Expected an MH_DYLIB image")
    image.write_bytes(original)
    resources = origin / "Resources" if target == "macos" else origin
    link = resources / "outside.txt"
    link.symlink_to(origin.parent / "Origin.m")
    reject(command, "Unsupported nested code or link")
    link.unlink()
    info = resources / "Info.plist"
    manifest = plistlib.loads(info.read_bytes())
    manifest["LSMinimumSystemVersion" if target == "macos" else "MinimumOSVersion"] = "99.0"
    info.write_bytes(plistlib.dumps(manifest))
    reject(command, "requires --min-os 99.0")


def check(args, work):
    if args.simulator:
        require_booted(args.simulator)
    inputs = prepare(work, args.target)
    original = (inputs[args.target][0] / "Origin").read_bytes()
    mac = args.target == "macos"
    device = args.target == "device"
    tool = ["dotnet", args.tool] if args.tool.suffix == ".dll" else [args.tool]
    command = [*tool, "--apple-sdk-project", work / "App/Embedded.csproj", "--target", args.arch, "--jobs", JOBS]
    command += ["--platform", "macos"] if mac else ["--platform", "ios", "--abi", args.target]
    if args.pack:
        command += ["--runtime-pack", args.pack]
    project = work / "export"
    call(*command, "--xcode-project" if args.xcode else "-o", project)
    if any(p.is_symlink() for p in (project / "apple-sdk").rglob("*")):
        raise RuntimeError("The source export must not contain symlinks.")
    build = project / ("xcode" if args.xcode else "build")
    if not args.xcode:
        call("cmake", "-G", "Ninja", "-S", project, "-B", build, "-DCMAKE_BUILD_TYPE=Release")
    call("cmake", "--build", build, "--target", "ipa" if device else "app", "--config", "Release", "--parallel", JOBS)
    bundle = build / "bin" / ("Release" if args.xcode else "") / "Embedded.app"
    contents = bundle / "Contents" if mac else bundle
    main = contents / ("MacOS/Embedded" if mac else "Embedded")
    frameworks_dir = contents / "Frameworks"
    relay = frameworks_dir / "Relay.framework/Relay"
    origin = frameworks_dir / "Origin.framework/Origin"
    if original != (inputs[args.target][0] / "Origin").read_bytes():
        raise RuntimeError("An input binary was modified.")
    for binary in (main, relay, origin):
        architecture = subprocess.check_output(["xcrun", "lipo", "-archs", binary], text=True).strip()
        if architecture != ("arm64" if args.arch == "arm64" else "x86_64"):
            raise RuntimeError(f"Wrong architecture in {binary}: {architecture}.")
        commands = subprocess.check_output(["otool", "-l", binary], text=True)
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
            for binary in (main, relay, origin):
                if archive.read("Payload/Embedded.app/" + str(binary.relative_to(bundle))) != binary.read_bytes():
                    raise RuntimeError(f"IPA differs from {binary}.")
    else:
        for package in (origin.parent, relay.parent, bundle):
            call("codesign", "--verify", "--strict", package)
    if args.run or args.simulator:
        run = [main] if mac else ["xcrun", "simctl", "spawn", args.simulator, main]
        status = subprocess.run(run, timeout=30).returncode
        if status != SLICES[args.target][2]:
            raise RuntimeError(f"Unexpected framework result {status}.")
    if args.negative:
        negative_checks(command, inputs, args.target)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("target", choices=list(SLICES))
    parser.add_argument("--tool", type=Path, default=ROOT / "src/WindAOT/bin/Release/net11.0/windaot.dll")
    parser.add_argument("--pack", type=Path)
    parser.add_argument("--arch", choices=["arm64", "x64"], default="arm64")
    parser.add_argument("--xcode", action="store_true")
    parser.add_argument("--run", action="store_true", help="Run the macOS binary.")
    parser.add_argument("--simulator", metavar="UDID", help="Use simctl spawn on this already booted simulator.")
    parser.add_argument("--negative", action="store_true", help="Reject the wrong ABI, a foreign symlink and a newer minimum OS.")
    opts = parser.parse_args()
    if opts.arch == "x64" and (opts.target == "device" or opts.negative):
        parser.error("The iOS device and same-CPU negative checks require arm64.")
    if (opts.run and opts.target != "macos") or (opts.simulator and opts.target != "simulator"):
        parser.error("Use --run for macos or --simulator UDID for simulator.")
    with tempfile.TemporaryDirectory(prefix="WindAOT-Embedded-") as temp:
        check(opts, Path(temp).resolve())
