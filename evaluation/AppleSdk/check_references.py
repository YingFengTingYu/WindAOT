#!/usr/bin/env python3
"""Verify ABI-specific static native references in one multi-target .NET Apple project."""
import argparse
import hashlib
import json
from pathlib import Path
import plistlib
import re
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
EXPORTED_ID = IDENTIFIER + ".exported"
DOMAINS = ["applinks:*.example.invalid", "webcredentials:example.invalid"]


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
    (work / "Entitlements.plist").write_bytes(plistlib.dumps({
        "com.apple.security.network.client": False,
        "com.apple.security.network.server": True,
        "com.apple.application-identifier": "",
        "application-identifier": "$(AppIdentifierPrefix)org.windaot.*",
        "keychain-access-groups": ["$(AppIdentifierPrefix)$(CFBundleIdentifier)"],
        "com.apple.developer.associated-domains": ["applinks:obsolete.invalid"]}, fmt=plistlib.FMT_BINARY))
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
    (work / "reflection roots.xml").write_text("""<linker>
  <assembly fullname="References">
    <type fullname="Program"><method name="Lookup" /></type>
  </assembly>
</linker>
""")
    (work / "rd.xml").write_text("""<Directives>
  <Application>
    <Assembly Name="References">
      <Type Name="Program"><Method Name="Lookup" /></Type>
    </Assembly>
  </Application>
</Directives>
""")
    (work / "References.csproj").write_text("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFrameworks>net11.0-ios;net11.0-macos</TargetFrameworks>
    <OutputType>Exe</OutputType>
    <CodesignEntitlements>Entitlements.plist</CodesignEntitlements>
    <SupportedOSPlatformVersion Condition="'$(TargetFramework)' == 'net11.0-macos'">14.0</SupportedOSPlatformVersion>
    <SupportedOSPlatformVersion Condition="'$(TargetFramework)' == 'net11.0-ios'">15.0</SupportedOSPlatformVersion>
  </PropertyGroup>
  <ItemGroup>
    <Compile Remove="Support/**/*.cs" />
    <ProjectReference Include="Support/Support.csproj" />
    <RdXmlFile Include="rd.xml" />
    <TrimmerRootDescriptor Include="reflection roots.xml" />
    <CustomEntitlements Include="com.apple.security.network.server" Type="Remove" />
    <NativeReference Include="Flavor.xcframework" Kind="Static" ForceLoad="true"
                     Frameworks="CoreMedia" WeakFrameworks="WebKit" LinkerFlags="-ObjC -lz" />
  </ItemGroup>
  <ItemGroup Condition="'$(TargetFramework)' == 'net11.0-macos'">
    <NativeReference Include="Accent.framework" Kind="Framework" ForceLoad="true" />
    <CustomEntitlements Include="com.apple.security.network.client" Type="Boolean" Value="true" />
    <CustomEntitlements Include="application-identifier" Type="Remove" />
    <CustomEntitlements Include="keychain-access-groups" Type="Remove" />
    <CustomEntitlements Include="com.apple.developer.associated-domains" Type="Remove" />
  </ItemGroup>
  <ItemGroup Condition="'$(TargetFramework)' == 'net11.0-ios'">
    <CustomEntitlements Include="com.apple.security.network.client" Type="Remove" />
    <CustomEntitlements Include="com.apple.application-identifier" Type="Remove" />
    <CustomEntitlements Include="com.apple.developer.associated-domains" type="StringArray" arrayseparator="|"
                        value="applinks:*.example.invalid|webcredentials:example.invalid" />
  </ItemGroup>
</Project>
""")
    (work / "Program.cs").write_text("""using System.Runtime.InteropServices;
static class Program
{
    public static int Lookup() => 42;
    [DllImport("__Internal")] static extern int get_slice();
#if MACOS
    [DllImport("__Internal")] static extern int get_accent();
#endif
    static int Main()
    {
        var method = typeof(Program).GetMethod(System.Environment.GetEnvironmentVariable("WIND_LOOKUP") ?? "Lookup");
        if ((int)method.Invoke(null, null) != 42) return 2;
#if MACOS
        if (get_accent() != 2) return 1;
#endif
        return Variant.Report(Foundation.NSBundle.MainBundle.BundleIdentifier, get_slice());
    }
}
""")
    return archives


def check_signing(work, bundle, target, expected):
    mac = target == "macos"
    info = bundle / ("Contents" if mac else "") / "Info.plist"
    if plistlib.loads(info.read_bytes())["CFBundleIdentifier"] != EXPORTED_ID:
        raise RuntimeError("Bundle identifier override was lost.")
    if target == "device":
        image = subprocess.check_output(["xcrun", "otool", "-l", bundle / "References"], text=True)
        if (bundle / "embedded.mobileprovision").exists() or (bundle / "_CodeSignature").exists() or \
                "LC_CODE_SIGNATURE" in image:
            raise RuntimeError("Device export unexpectedly received a signature or profile.")
        return
    call("codesign", "--verify", "--strict", bundle)
    signature = subprocess.check_output(["codesign", "--display", "--entitlements", "-", "--xml", bundle])
    permissions = plistlib.loads(signature) if signature else {}
    if mac:
        if any(permissions.get(key) != value for key, value in expected.items()):
            raise RuntimeError("macOS signature did not receive merged entitlements.")
        return
    if permissions.keys() & expected.keys():
        raise RuntimeError("Simulator app permissions leaked into the host signature.")
    binary = bundle / "References"
    commands = subprocess.check_output(["xcrun", "otool", "-l", binary], text=True)

    def section(name):
        match = re.search(rf"sectname {name}\s+segname __TEXT\s+addr \S+\s+size (0x\w+)\s+offset (\d+)", commands)
        if not match:
            raise RuntimeError(f"Missing simulator {name} section.")
        with binary.open("rb") as image:
            image.seek(int(match[2]))
            return image.read(int(match[1], 16))

    xml, der = work / "actual.xcent", work / "expected.der"
    xml.write_bytes(section("__entitlements").rstrip(b"\0"))
    actual = plistlib.loads(xml.read_bytes())
    # Xcode may assign its own simulated team prefix to the app identifier.
    if not actual.get("application-identifier", "").endswith(EXPORTED_ID) or any(
            actual.get(key) != value for key, value in expected.items() if key != "application-identifier"):
        raise RuntimeError("Simulator executable does not contain the requested entitlements.")
    call("xcrun", "derq", "query", "-f", "xml", "-i", xml, "-o", der, "--raw")
    if der.read_bytes() != section("__ents_der"):
        raise RuntimeError("Simulator XML and DER permissions differ.")


def check_roots(report, work):
    for key, file in [("runtimeDirectives", "rd.xml"), ("trimmerRootDescriptors", "reflection roots.xml")]:
        digest = hashlib.sha256((work / file).read_bytes()).hexdigest()
        if [item["name"] for item in report.get(key, []) if item["sha256"] == digest] != [file]:
            raise RuntimeError(f"Missing or repeated SDK reflection input {file}.")


def check_diagnostics(command, work):
    # The custom linker steps can refer to conditionally removed types. Their
    # IL2008 exemption must not hide a mistake in the application's own file.
    roots = work / "reflection roots.xml"
    original = roots.read_text()
    report = work / "diagnostics"
    try:
        roots.write_text(original.replace("</assembly>", '<type fullname="MissingLookup" required="false" /></assembly>'))
        result = subprocess.run([*command, "--rdxml", work / "rd.xml", "--descriptor", roots,
                                 "--check", "--report", report], text=True, stdout=subprocess.PIPE,
                                stderr=subprocess.STDOUT, timeout=600)
        if result.returncode:
            raise RuntimeError(result.stdout)
        check_roots(json.loads((report / "summary.json").read_text()), work)
        warnings = [line for line in result.stdout.splitlines() if line.startswith("warning: ") and ": link.xml: type " in line]
        if not warnings or any("MissingLookup" not in line or roots.name not in line for line in warnings):
            raise RuntimeError(f"Unexpected descriptor diagnostics: {warnings}")
    finally:
        roots.write_text(original)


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
    command = [*tool, "--apple-sdk-project", work / "References.csproj", *options, "--target", "arm64", "--jobs", JOBS,
               "--application-id", EXPORTED_ID]
    if args.negative:
        check_diagnostics(command, work)
    call(*command, "--xcode-project" if args.xcode else "-o", project)

    target = json.loads((project / "windaot.json").read_text())
    check_roots(target, work)
    if not target["targetProfile"]["sdkVersion"] or not target["apple"]["entitlements"]:
        raise RuntimeError("SDK version or merged entitlement selection failed.")
    prefix = "$(AppIdentifierPrefix)" if args.target == "device" else ""
    expected = {"com.apple.security.network.client": True} if mac else {
        "application-identifier": prefix + EXPORTED_ID,
        "keychain-access-groups": [prefix + EXPORTED_ID], "com.apple.developer.associated-domains": DOMAINS}
    if plistlib.loads((project / "apple/Entitlements.plist").read_bytes()) != expected:
        raise RuntimeError("Entitlement override, removal or identifier expansion failed.")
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
    check_signing(work, bundle, args.target, expected)
    if mac and not args.xcode:
        # An edit to just the entitlement file must regenerate the signature.
        # Both binary plists and the XML spelling <true /> are valid inputs.
        template = project / "apple/Entitlements.plist"
        original = template.read_bytes()
        updated = {"com.apple.security.network.client": False}
        for contents, permissions in ((plistlib.dumps(updated, fmt=plistlib.FMT_BINARY), updated),
                                      (original, expected)):
            template.write_bytes(contents)
            call("cmake", "--build", build, "--target", "app", "--parallel", JOBS)
            if template.read_bytes() != contents:
                raise RuntimeError("Signing overwrote the entitlement template.")
            check_signing(work, bundle, args.target, permissions)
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
    parser.add_argument("--negative", action="store_true", help="Check root deduplication and missing type diagnostics.")
    parser.add_argument("--run", action="store_true", help="Launch the macOS application.")
    parser.add_argument("--simulator", metavar="UDID", help="Run on this already booted simulator.")
    opts = parser.parse_args()
    if (opts.run and opts.target != "macos") or (opts.simulator and opts.target != "simulator"):
        parser.error("Use --run for macos or --simulator UDID for simulator.")
    with tempfile.TemporaryDirectory(prefix="WindAOT-References-") as temp:
        check(opts, Path(temp).resolve())
