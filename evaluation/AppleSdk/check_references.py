#!/usr/bin/env python3
"""Verify ABI-specific static native references in one multi-target .NET Apple project."""
import argparse
import json
from pathlib import Path
import plistlib
import subprocess
import tempfile

from check import JOBS, ROOT, call, require_booted

# Each slice has the same CPU and symbol, but a different ABI and return value.
SLICES = {
    "macos": ("macosx", "macos14.0", 53),
    "simulator": ("iphonesimulator", "ios15.0-simulator", 52),
    "device": ("iphoneos", "ios15.0", 51),
}
IDENTIFIER = "org.windaot.bindings.references"


def archive(output, target, function, value):
    sdk, triple, _ = SLICES[target]
    source = output.with_suffix(".c")
    obj = output.with_suffix(".o")
    source.write_text(f"int {function}(void) {{ return {value}; }}\n")
    call("xcrun", "--sdk", sdk, "clang", "-target", "arm64-apple-" + triple, "-c", source, "-o", obj)
    call("xcrun", "--sdk", sdk, "ar", "rcs", output, obj)
    obj.unlink()
    source.unlink()


def prepare(work):
    libraries = []
    archives = {}
    for target, (_, _, result) in SLICES.items():
        directory = work / target
        directory.mkdir()
        path = directory / "libFlavor.a"
        archive(path, target, "get_slice", result)
        libraries.extend(["-library", path])
        archives[target] = path
    call("xcodebuild", "-create-xcframework", *libraries, "-output", work / "Flavor.xcframework")
    framework = work / "Accent.framework"
    framework.mkdir()
    archive(framework / "Accent", "macos", "get_accent", 2)
    (framework / "Info.plist").write_bytes(plistlib.dumps({
        "CFBundleExecutable": "Accent", "CFBundleIdentifier": IDENTIFIER + ".accent",
        "CFBundlePackageType": "FMWK", "CFBundleVersion": "1"}))
    (work / "Info.plist").write_bytes(plistlib.dumps({
        "CFBundleIdentifier": IDENTIFIER, "CFBundleVersion": "1", "CFBundleShortVersionString": "1.0",
        "UIDeviceFamily": [1, 2], "UIApplicationSceneManifest": {"UIApplicationSupportsMultipleScenes": False},
        "UISupportedInterfaceOrientations": ["UIInterfaceOrientationPortrait", "UIInterfaceOrientationLandscapeLeft",
                                            "UIInterfaceOrientationLandscapeRight"]}))
    (work / "Entitlements.plist").write_bytes(plistlib.dumps({}))
    support = work / "Support"
    support.mkdir()
    (support / "Support.csproj").write_text("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
</Project>
""")
    (support / "Variant.cs").write_text("""public static class Variant
{
    public static int Report(string identifier, int value)
    {
        System.Console.WriteLine($"{identifier} slice {value}");
        return value;
    }
}
""")
    (work / "References.csproj").write_text("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFrameworks>net11.0-ios;net11.0-macos</TargetFrameworks>
    <OutputType>Exe</OutputType>
    <SupportedOSPlatformVersion Condition="'$(TargetFramework)' == 'net11.0-macos'">14.0</SupportedOSPlatformVersion>
    <SupportedOSPlatformVersion Condition="'$(TargetFramework)' == 'net11.0-ios'">15.0</SupportedOSPlatformVersion>
  </PropertyGroup>
  <ItemGroup>
    <Compile Remove="Support/**/*.cs" />
    <ProjectReference Include="Support/Support.csproj" />
    <NativeReference Include="Flavor.xcframework" Kind="Static" ForceLoad="true"
                     Frameworks="CoreMedia" WeakFrameworks="WebKit" LinkerFlags="-ObjC -lz" />
  </ItemGroup>
  <ItemGroup Condition="'$(TargetFramework)' == 'net11.0-macos'">
    <NativeReference Include="Accent.framework" Kind="Framework" ForceLoad="true" />
    <CustomEntitlements Include="com.apple.security.network.client" Type="Boolean" Value="true" />
  </ItemGroup>
</Project>
""")
    (work / "Program.cs").write_text("""using System.Runtime.InteropServices;
static class Program
{
    [DllImport("__Internal")] static extern int get_slice();
#if MACOS
    [DllImport("__Internal")] static extern int get_accent();
#endif
    static int Main()
    {
#if MACOS
        if (get_accent() != 2) return 1;
#endif
        return Variant.Report(Foundation.NSBundle.MainBundle.BundleIdentifier, get_slice());
    }
}
""")
    return archives


def check(args, work):
    if args.simulator:
        require_booted(args.simulator)
    mac = args.target == "macos"
    sources = prepare(work)
    project = work / "export"
    tool = ["dotnet", args.tool] if args.tool.suffix == ".dll" else [args.tool]
    options = ["--platform", "macos"] if mac else ["--platform", "ios", "--abi", args.target]
    if args.pack:
        options.extend(["--runtime-pack", args.pack])
    call(*tool, "--apple-sdk-project", work / "References.csproj", *options, "--target", "arm64", "--jobs", JOBS,
         "--xcode-project" if args.xcode else "-o", project)

    target = json.loads((project / "windaot.json").read_text())
    if not target["targetProfile"]["sdkVersion"] or target["apple"]["entitlements"] != mac:
        raise RuntimeError("SDK version or merged entitlement selection failed.")
    if mac and not plistlib.loads((project / "apple/Entitlements.plist").read_bytes())["com.apple.security.network.client"]:
        raise RuntimeError("Missing merged macOS entitlement.")
    sdk = project / "apple-sdk"
    if sources[args.target].read_bytes() not in [f.read_bytes() for f in (sdk / "libraries").glob("force-*.a")]:
        raise RuntimeError("XCFramework variant selection or ForceLoad failed.")
    if "WebKit" not in (sdk / "weak-frameworks.txt").read_text().splitlines():
        raise RuntimeError("Missing weak framework.")
    build = project / ("xcode" if args.xcode else "build")
    if not args.xcode:
        call("cmake", "-S", project, "-B", build, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release")
    call("cmake", "--build", build, "--config", "Release", "--target", "app", "--parallel", JOBS)
    bundle = build / "bin" / ("Release" if args.xcode else "") / "References.app"
    if any(bundle.rglob("*.framework")):
        raise RuntimeError("A static framework was embedded.")
    if args.target != "device":
        call("codesign", "--verify", "--strict", bundle)
    if args.run or args.simulator:
        command = [bundle / "Contents/MacOS/References"] if mac else [
            "xcrun", "simctl", "spawn", args.simulator, bundle / "References"]
        process = subprocess.run(command, timeout=30)
        expected = SLICES[args.target][2]
        if process.returncode != expected:
            raise RuntimeError(f"Wrong static slice result {process.returncode}, expected {expected}.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("target", choices=list(SLICES))
    parser.add_argument("--tool", type=Path, default=ROOT / "src/WindAOT/bin/Release/net11.0/windaot.dll")
    parser.add_argument("--pack", type=Path)
    parser.add_argument("--xcode", action="store_true")
    parser.add_argument("--run", action="store_true", help="Launch the macOS application.")
    parser.add_argument("--simulator", metavar="UDID", help="Run on this already booted simulator.")
    opts = parser.parse_args()
    if (opts.run and opts.target != "macos") or (opts.simulator and opts.target != "simulator"):
        parser.error("Use --run for macos or --simulator UDID for simulator.")
    with tempfile.TemporaryDirectory(prefix="WindAOT-References-") as temp:
        check(opts, Path(temp).resolve())
