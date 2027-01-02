#!/usr/bin/env python3
"""Build the actual Flipside replay against clean origin/main snapshots of both repositories."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import plistlib
import subprocess
import sys
import xml.etree.ElementTree as ET


def snapshot(source, root, name):
    # Read the committed tree only. A developer may have unrelated local edits.
    subprocess.run(["git", "-C", source, "fetch", "origin", "main"], check=True)
    revision = subprocess.check_output(["git", "-C", source, "rev-parse", "origin/main"], text=True).strip()
    target = root / name
    target.mkdir()
    with subprocess.Popen(["git", "-C", source, "archive", revision], stdout=subprocess.PIPE) as proc:
        subprocess.run(["tar", "-xf", "-", "-C", target], stdin=proc.stdout, check=True)
        if proc.wait():
            raise RuntimeError(f"Cannot export {name} at {revision}")
    return revision


def prepare(root):
    game = root / "FlipsideReloaded"
    engine = root / "WindEngine"
    # Consume WindEngine.Pack and its actual MSBuild targets from the same
    # commit as the engine. No local feed, package publishing or version bump.
    props = game / "Directory.Build.props"
    text = props.read_text().replace("</PropertyGroup>", """    <WindSource>$(FlipsideRoot)../WindEngine/</WindSource>
    <WindEnginePackDll>$(WindSource)tools/WindEngine.Pack/bin/Release/net10.0/WindEngine.Pack.dll</WindEnginePackDll>
    <WindEngineResourceJobs>1</WindEngineResourceJobs>
    <FlipsideSwitchReplay>true</FlipsideSwitchReplay>
    <DefineConstants>$(DefineConstants);WINDENGINE_RENDER_TARGET_POOL</DefineConstants>
  </PropertyGroup>""")
    props.write_text(text)
    for name in ("Flipside.Client", "Flipside.Game"):
        path = game / "src" / name / (name + ".csproj")
        doc = ET.parse(path)
        item = doc.find(".//PackageReference[@Include='WindEngine']")
        if item is None:
            raise ValueError(f"Check the engine reference in {path}")
        item.clear()
        item.tag = "ProjectReference"
        item.set("Include", "$(WindSource)src/WindEngine/WindEngine.csproj")
        doc.write(path, encoding="utf-8")
    path = game / "Directory.Build.targets"
    doc = ET.parse(path)
    group = doc.find(".//PackageReference[@Include='WindEngine.Build']/..")
    group.remove(group.find("PackageReference[@Include='WindEngine.Build']"))
    ET.SubElement(doc.getroot(), "Import", Project="$(WindSource)tools/WindEngine.Build/buildTransitive/WindEngine.Build.targets",
                  Condition="'$(MSBuildProjectName)' == 'Flipside.Game'")
    doc.write(path, encoding="utf-8")

    platforms = game / "platforms"
    (platforms / "Directory.Build.targets").write_text("""<Project>
  <PropertyGroup>
    <DisableTransitiveProjectReferences>true</DisableTransitiveProjectReferences>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="$(WindSource)src/WindEngine/WindEngine.csproj" />
    <ProjectReference Include="$(WindSource)src/platforms/WindEngine.Platforms.$(FlipsidePlatform)/WindEngine.Platforms.$(FlipsidePlatform).csproj" />
  </ItemGroup>
  <Import Project="$(WindSource)build/AssetFiles.targets" />
  <Import Project="$(WindSource)tools/WindEngine.Build/buildTransitive/WindEngine.Build.targets" />
  <Import Project="$(WindSource)src/platforms/WindEngine.Platforms.tvOS/buildTransitive/WindEngine.Platforms.tvOS.targets"
          Condition="'$(FlipsidePlatform)' == 'tvOS'" />
</Project>
""")
    template = platforms / "Flipside.iOS"
    for name, host, family in [("MacCatalyst", "MacCatalyst", 2), ("tvOS", "TVOS", 3)]:
        # Use the game's own iOS UIApplication entry with the matching native
        # delegate. Its unmodified replay drives actual menus and draw frames.
        platform = name.lower()
        directory = platforms / ("Flipside." + name)
        directory.mkdir()
        proj = directory / ("Flipside." + name + ".csproj")
        proj.write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <WindEngineAppPlatform>{platform}</WindEngineAppPlatform>
    <FlipsidePlatform>{name}</FlipsidePlatform>
    <TargetFramework>net11.0-{platform}</TargetFramework>
    <SupportedOSPlatformVersion>17.0</SupportedOSPlatformVersion>
    <OutputType>Exe</OutputType>
    <ApplicationId>org.windaot.replay.{platform}</ApplicationId>
  </PropertyGroup>
</Project>
""")
        entry = (template / "Program.cs").read_text().replace(".iOS", "." + name)
        entry = entry.replace("IOSAppDelegate", host + "AppDelegate").replace("IOSHostOptions", host + "HostOptions")
        (directory / "Program.cs").write_text(entry)
        info = plistlib.loads((template / "Info.plist").read_bytes())
        for key in ("CADisableMinimumFrameDurationOnPhone", "UISupportedInterfaceOrientations", "UILaunchScreen"):
            info.pop(key, None)
        info["UIDeviceFamily"] = [family]
        (directory / "Info.plist").write_bytes(plistlib.dumps(info))
        # Some .NET installations only have the matching .NET 11 tvOS SDK.
        csproj = engine / "src/platforms" / ("WindEngine.Platforms." + name) / ("WindEngine.Platforms." + name + ".csproj")
        csproj.write_text(csproj.read_text().replace("net10.0-" + platform, "net11.0-" + platform))


def inspect_game(project, output, rid, host):
    sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Apple"))
    from check_probe import inspect_product

    report, bundle, resources = inspect_product(project, output, rid, host)
    assets = resources / "wind-assets"
    for filename in ("Flipside.catalog", "engine.catalog"):
        if not (assets / filename).stat().st_size:
            raise RuntimeError(f"Empty game asset catalog: {filename}")
    hashes = {}
    for path in sorted(assets.glob("*.bundle")):
        data = path.read_bytes()
        if not data or hashlib.sha256(data).hexdigest() != path.stem:
            raise RuntimeError(f"Damaged game asset: {path.name}")
        hashes[path.name] = len(data)
    if not hashes:
        raise RuntimeError("No packed game assets")
    report["assetBytes"] = hashes
    return report, bundle


def build(root, args, rid):
    name = "MacCatalyst" if rid.startswith("maccatalyst-") else "tvOS"
    platform = name.lower()
    host = "Flipside." + name
    entry = root / "FlipsideReloaded/platforms" / host / (host + ".csproj")
    project = root / "projects" / rid
    output = root / "build" / rid
    env = dict(os.environ, DOTNET_PROCESSOR_COUNT=str(args.jobs), WindEngineResourcePlatform=platform)
    command = [args.tool, "--apple-sdk-project", entry, "--apple-tfm", "net11.0-" + platform,
               "--platform", rid.rsplit("-", 1)[0], "--abi", rid, "--runtime-pack", args.pack, "-o", project]
    if args.sdk:
        command += ["--apple-sdk", args.sdk]
    subprocess.run(command, env=env, check=True)
    subprocess.run(["cmake", "-S", project, "-B", output, "-G", args.generator,
                    "-DCMAKE_BUILD_TYPE=Release"], env=env, check=True)
    subprocess.run(["cmake", "--build", output, "--config", "Release", "--parallel", str(args.jobs),
                    "--target", "ipa" if rid == "tvos-arm64" else "app"], env=env, check=True)
    report, bundle = inspect_game(project, output, rid, host)
    if args.run:
        runner = Path(__file__).resolve().parents[1] / "Apple/run_app.py"
        subprocess.run([sys.executable, runner, rid, bundle, "--work", root / "evidence", "--flipside"], check=True)
        report["ran"] = True
    report["generator"] = args.generator
    evidence = root / "evidence"
    evidence.mkdir(exist_ok=True)
    (evidence / f"{rid}.json").write_text(json.dumps(report, indent=2) + "\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ("game", "engine", "work"):
        parser.add_argument("--" + arg, required=True, type=Path)
    parser.add_argument("--tool", required=True, type=Path)
    parser.add_argument("--pack", required=True, type=Path)
    parser.add_argument("--rid", required=True, action="append", choices=[
        "maccatalyst-arm64", "maccatalyst-x64", "tvossimulator-arm64", "tvossimulator-x64", "tvos-arm64"])
    parser.add_argument("--generator", default="Ninja", choices=["Ninja", "Xcode"])
    parser.add_argument("--jobs", type=int, default=2)
    parser.add_argument("--run", action="store_true")
    parser.add_argument("--sdk")
    args = parser.parse_args()
    if args.run and "tvos-arm64" in args.rid:
        parser.error("tvos-arm64 produces an unsigned device IPA. Use --run only for Catalyst and simulators.")
    if args.jobs < 1:
        parser.error("--jobs must be positive")
    root = args.work.resolve()
    root.mkdir(parents=True)
    refs = {name: snapshot(source, root, name) for name, source in
            [("FlipsideReloaded", args.game), ("WindEngine", args.engine)]}
    (root / "revisions.json").write_text(json.dumps(refs, indent=2) + "\n")
    prepare(root)
    subprocess.run(["dotnet", "build", "tools/WindEngine.Pack", "-m:1", "-c", "Release"],
                   env=dict(os.environ, DOTNET_PROCESSOR_COUNT="2"), cwd=root / "WindEngine", check=True)
    print(json.dumps(refs), flush=True)
    for rid in args.rid:
        build(root, args, rid)


if __name__ == "__main__":
    main()
