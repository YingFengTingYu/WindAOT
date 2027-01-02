"""Validate generated manifests and CLI/MSBuild rejections without Gradle or a device."""
from argparse import ArgumentParser
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[3]
ANDROID = "{http://schemas.android.com/apk/res/android}"
INTERNET = "android.permission.INTERNET"
OTHER = "android.permission.ACCESS_NETWORK_STATE"
PERM = "--android-permission"


def run(command, error=None):
    proc = subprocess.run(command, cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          encoding="utf-8", errors="replace")
    if (proc.returncode == 0) != (error is None) or (error and error not in proc.stdout):
        raise RuntimeError(f"Unexpected exit {proc.returncode} for {command}\n{proc.stdout[-2000:]}")


def check(directory, expected, window=False):
    manifest = ET.parse(directory / "app/src/main/AndroidManifest.xml")
    names = [node.attrib[ANDROID + "name"] for node in manifest.findall("uses-permission")]
    if names != expected:
        raise RuntimeError(f"Wrong permission set {names}")
    activity = manifest.find("application/activity").attrib[ANDROID + "name"]
    desired = "org.windaot.host." + ("WindowActivity" if window else "MainActivity")
    if activity != desired:
        raise RuntimeError(f"Wrong Activity {activity}")
    metadata = json.loads((directory / "windaot.json").read_text(encoding="utf-8"))
    if (("window" in metadata) != window or
            metadata.get("window", metadata).get("permissions", []) != expected):
        raise RuntimeError("Permissions or host differ from windaot.json")


def exercise(tool, pack, work):
    targets = tool.parent / "WindAOT.targets"
    project = work / "Probe.csproj"
    project.write_text("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <InvariantGlobalization>true</InvariantGlobalization>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <WindAOTAbi>x86_64</WindAOTAbi>
    <NuGetAudit>false</NuGetAudit>
    <RestoreSources>$(MSBuildProjectDirectory)</RestoreSources>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="Program.cs" />
    <WindAOTAndroidPermission Include="$(Perm)" Condition="'$(Perm)' != ''" />
  </ItemGroup>
  <Import Project="$(ToolTargets)" />
</Project>
""", encoding="utf-8")
    (work / "Program.cs").write_text("return 0;\n", encoding="utf-8")
    props = [f"-p:ToolTargets={targets}", "-p:Configuration=Release"]
    run(["dotnet", "build", project, *props])
    entry = work / "bin/Release/net11.0/Probe.dll"
    driver = (["dotnet", tool] if tool.suffix.lower() == ".dll" else [tool])
    if pack:
        driver += ["--runtime-pack", pack]
        props += [f"-p:WindAOTRuntimePack={pack}"]
    msbuild = ["dotnet", "msbuild", project, "-t:WindAOT", *props]

    with TemporaryDirectory(dir=work) as invalid:
        bad = Path(invalid) / "unexpected"
        export = ["--android-project", bad]
        for cmd, expected in (
            ([entry, "--check", "--platform", "android"], PERM),
            ([entry, "-o", bad, "--platform", "android"], PERM),
            ([entry, "-o", bad, "--platform", "linux"], PERM),
            ([entry, *export, PERM, INTERNET], "Duplicate"),
            ([entry, *export, PERM, OTHER], PERM),
            ([entry, *export, "--android-library", "probe"], "--android-library"),
            (["--android-activity", work, *export], PERM),
            (["--android-sdk", work, *export], "--android-sdk"),
        ):
            run([*driver, *cmd, PERM, INTERNET], expected)
        run([*driver, entry, *export, PERM, OTHER], PERM)
        run([*msbuild, f"-p:WindAOTOutput={bad}", f"-p:Perm={INTERNET}"], "WindAOTAndroidPermission")
        run([*msbuild, f"-p:WindAOTAndroidProject={bad}", f"-p:Perm={OTHER}"], "WindAOTAndroidPermission")
        if bad.exists():
            raise RuntimeError("A rejected option created an output directory")
        print("PASS invalid CLI and MSBuild combinations", flush=True)

    for label, permissions, flags in (
        ("default", [], []),
        ("console", [INTERNET], []),
        ("legacy", [INTERNET], ["--ndk-version", "16.1.4479499"]),
        ("window", [INTERNET, OTHER], ["--android-window"]),
        ("msbuild", [INTERNET], []),
    ):
        with TemporaryDirectory(dir=work) as case:
            out = Path(case) / "project"
            if label == "msbuild":
                run([*msbuild, f"-p:WindAOTAndroidProject={out}", f"-p:Perm={INTERNET}"])
            else:
                args = [arg for permission in permissions for arg in (PERM, permission)]
                run([*driver, entry, "--abi", "x86_64", "--android-project", out, *flags, *args])
            check(out, permissions, label == "window")
            print("PASS", label, flush=True)


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--tool", type=Path, required=True, help="WindAOT executable or DLL next to WindAOT.targets")
    parser.add_argument("--runtime-pack", type=Path, help="Android x64 pack or multi-target bundle")
    args = parser.parse_args()
    with TemporaryDirectory(prefix="wind-net-permissions-") as temp:
        exercise(args.tool.resolve(), args.runtime_pack and args.runtime_pack.resolve(), Path(temp))
