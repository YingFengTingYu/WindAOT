#!/usr/bin/env python3
"""Install local WindAOT archives into fresh Linux x64 directories and exercise the SDK."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import shutil
import subprocess
import sys
import tarfile


CORELIB = "framework/System.Private.CoreLib.dll"
SDK_FILES = (
    "LICENSE", "TOOL.md", "WindAOT.targets", "windaot-runtime.zip", "Mono.Cecil.LICENSE.txt",
    "Dn2Cpp.Runtime.dll", "DnBrotli.dll", "DnHttp.dll", "DnZlib.dll", "DnZstd.dll",
    "DnZlib.NOTICES.txt", "DnZstd.NOTICES.txt", "notices/DOTNET-FOUNDATION-LICENSE.txt",
    "notices/DOTNET-LICENSE.txt", "notices/DOTNET-THIRD-PARTY-NOTICES.txt",
    "templates/BUILD.md", "templates/Build.ps1", "templates/CMakeLists.txt",
    "templates/build-linux.md", "templates/build-windows.md",
    "example/Portability.csproj", "example/Program.cs", "example/Portability.dll",
    "example/Portability.deps.json", "example/Portability.runtimeconfig.json",
)
FRAMEWORK_FILES = (CORELIB, "framework/System.Runtime.dll",
                   "framework/LICENSE.TXT", "framework/THIRD-PARTY-NOTICES.TXT")
ANDROID_HOST = "templates/AndroidHost.cpp"
CMAKE_TEMPLATE = "templates/CMakeLists.txt"
LIBRARY_FILES = (
    "templates/build-android-library.md", "templates/android-library/BUILD.md",
    "templates/android-library/gradle.properties", "templates/android-library/settings.gradle",
    "templates/android-library/build.gradle", "templates/android-library/library/build.gradle",
    "templates/android-library/library/src/main/AndroidManifest.xml",
)
DEPLOYMENT_FILES = (
    "templates/Deployment.cmake", "templates/CheckElf.cmake", "templates/CheckWindows.cmake",
    ANDROID_HOST, "templates/build-android.md", "templates/android/BUILD.md",
    "templates/android/CMakeLists.txt", "templates/android/settings.gradle",
    "templates/android/build.gradle", "templates/android/gradle.properties",
    "templates/android/gradle/wrapper/gradle-wrapper.properties", "templates/android/app/build.gradle",
    "templates/android/app/src/main/AndroidManifest.xml",
    "templates/android/app/src/main/java/org/windaot/host/MainActivity.java",
    "templates/android/app/src/main/res/layout/activity_main.xml",
    "templates/android/app/src/main/res/values/strings.xml",
)
ARGUMENTS = "templates/android/app/src/main/res/raw/windaot_arguments.json"
ACTIVITY_FILES = ("templates/activity/Activity.java", "templates/activity/ActivityBridge.java",
                  "templates/activity/AndroidHost.cpp", "templates/activity/windaot_activity.h")
ENTRY_FILES = ("templates/entry-console.md", "templates/entry-window.md", "templates/entry-activity.md",
               "templates/window/AndroidWindow.cpp", "templates/window/WindowActivity.java")


def require(ok, reason):
    if not ok:
        raise RuntimeError(reason)


def digest(file):
    with file.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def check_sdk(actual, native, android_host, cmake=b""):
    # A matching manifest alone cannot detect a file omitted during packaging.
    empty = hashlib.sha256(b"").hexdigest()
    # Older desktop-only archives have no deployment scripts. Once present,
    # the complete host templates must travel with the command line tool.
    # Each Android capability depends on all groups shipped before it.
    deployment = ()
    required = b"@ANDROID_LIBRARY@" in cmake or any(k in actual for k in LIBRARY_FILES)
    if required:
        deployment += LIBRARY_FILES
    required = required or b'"AndroidHost.h"' in android_host
    for group in (("templates/AndroidHost.h",), ENTRY_FILES, ACTIVITY_FILES, (ARGUMENTS,), DEPLOYMENT_FILES):
        if required or any(k in actual for k in group):
            deployment += group
            required = True
    for name in SDK_FILES + deployment + (FRAMEWORK_FILES if native else ()):
        require(name in actual, f"Missing SDK file {name}")
        require(actual[name] != empty, f"Empty SDK file {name}")


def verify(path, *, sdk=False):
    manifest = path / "SHA256SUMS"
    expected = {}
    for line in manifest.read_text(encoding="utf-8").splitlines():
        checksum, name = line.split("  ", 1)
        require(name not in expected, f"Duplicate file in manifest at {name}")
        expected[name] = checksum
    actual = {f.relative_to(path).as_posix(): digest(f) for f in path.rglob("*")
              if f.is_file() and f != manifest}
    require(actual == expected, f"Incomplete or modified tree at {path}")
    if sdk:
        host = (path / ANDROID_HOST).read_bytes() if ANDROID_HOST in actual else b""
        cmake = (path / CMAKE_TEMPLATE).read_bytes() if CMAKE_TEMPLATE in actual else b""
        check_sdk(actual, "windaot.dll" not in actual, host, cmake)
    return digest(manifest)


def invoke(path, stage, command, env=None, timeout=300):
    with (path / (stage + ".out")).open("xb") as out, (path / (stage + ".err")).open("xb") as err:
        result = subprocess.run(command, cwd=path, env=env, timeout=timeout, stdin=subprocess.DEVNULL,
                                stdout=out, stderr=err)
    require(result.returncode == 0, f"{stage} returned {result.returncode}, inspect {path}")
    return (path / (stage + ".out")).read_bytes()


def private_env(path):
    # No host tool search path or SDK/loader environment for standalone programs.
    return {"PATH": "", "HOME": str(path / "home"), "TMPDIR": str(path / "tmp"), "LANG": "C.UTF-8"}


def install(area, archive):
    package = area / "工具 SDK"
    for child in (package, area / "home", area / "tmp", area / "sample"):
        child.mkdir()
    with tarfile.open(archive, "r:gz") as tar:
        names = set()
        for entry in tar:
            name = Path(entry.name)
            require(entry.isfile() and name not in names and not name.is_absolute() and ".." not in name.parts,
                    f"Invalid archive entry {entry.name}")
            names.add(name)
        tar.extractall(package, filter="data")
    manifest = verify(package, sdk=True)
    launcher = package / "windaot"
    native = not (package / "windaot.dll").exists()
    require(os.access(launcher, os.X_OK), f"Launcher is not executable at {launcher}")
    env = private_env(area) if native else None
    version = invoke(area, "version", [launcher, "--version"], env).decode().strip()
    require(version == (package / "version.txt").read_text().strip(), "Version mismatch")
    dll = package / "example" / "Portability.dll"
    source = area / "sample" / "Portability.csproj"
    for file in ("Portability.csproj", "Program.cs"):
        shutil.copyfile(dll.parent / file, area / "sample" / file)
    project = area / "直接导出 project"
    invoke(area, "direct", [launcher, dll, "--target", "x64", "--jobs", "2", "-o", project], env)
    info = json.loads((project / "windaot.json").read_bytes())
    require(info["version"] == version and info["framework"].startswith("11.") and info["platform"] == "linux"
            and info["target"] == "x64" and info["standard"] == "c++11" and info["ilDiet"]
            and not info["interpreter"] and info["assemblies"][0]["Sha256"].lower() == digest(dll),
            f"Unrecognized export in {project}")
    generated = verify(project)

    via_msbuild = area / "MSBuild project"
    common = ["dotnet", "msbuild", source, "-nologo", "-m:1", "-nr:false", "-p:Configuration=Release",
              "-p:UseSharedCompilation=false", "-p:DebugType=None", "-p:DebugSymbols=false", "-p:NuGetAudit=false",
              f"-p:CustomAfterMicrosoftCommonTargets={package / 'WindAOT.targets'}",
              f"-p:WindAOTOutput={via_msbuild}", "-p:WindAOTTarget=x64"]
    invoke(area, "ordinary", [*common, "-restore", "-t:Build"])
    require(not via_msbuild.exists(), "Ordinary build exported a native project")
    rebuilt = source.parent / "bin/Release/net10.0/Portability.dll"
    require(digest(rebuilt) == digest(dll), "Rebuilt sample differs from the packaged IL")
    invoke(area, "explicit", [*common, "-t:WindAOT"])
    require(verify(via_msbuild) == generated, "MSBuild and direct exports differ")
    require(verify(package) == manifest, f"SDK installation changed at {package}")
    print("PASS", archive.name, version, generated, flush=True)
    return {"archive": archive.name, "sha256": digest(archive), "version": version, "standalone": native,
            "files": len(names), "manifest": manifest, "project": generated, "input": digest(dll)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archives", type=Path, nargs="+", help="Trusted, matching packages from PackWind.ps1")
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--jobs", type=int, choices=range(1, 17), default=2)
    options = parser.parse_args()
    require(sys.platform == "linux" and platform.machine() == "x86_64", "Expected a Linux x64 host")
    out = options.out.resolve()
    out.mkdir(parents=True)
    reports = []
    for index, archive in enumerate(options.archives):
        area = out / str(index)
        area.mkdir()
        report = install(area, archive.resolve(strict=True))
        require(not reports or report["project"] == reports[0]["project"], "Different C++ output between packages")
        reports.append(report)

    area = out / "0"
    reference = invoke(area, "coreclr", ["dotnet", "--roll-forward", "Major",
                                         area / "工具 SDK/example/Portability.dll"])
    require(reference and (area / "coreclr.err").stat().st_size == 0, "Invalid reference output")
    build = area / "native"
    invoke(area, "configure", ["cmake", "-S", area / "MSBuild project", "-B", build, "-G", "Ninja",
          "-DCMAKE_BUILD_TYPE=Release", "-DCMAKE_CXX_STANDARD=11", "-DCMAKE_CXX_FLAGS=-pedantic-errors",
          "-DDN2CPP_PORTABLE_WIDE=ON", "-DDN2CPP_USE_LIBM_CBRT=ON"])
    invoke(area, "compile", ["cmake", "--build", build, "--target", "app", "--parallel", str(options.jobs)],
           timeout=1800)
    image = build / "bin/Portability"
    for name in ("DnZlib.NOTICES.txt", "DnZstd.NOTICES.txt"):
        require(digest(image.parent / "licenses" / name) == digest(area / "工具 SDK" / name),
                f"Deployed notice differs from the SDK: {name}")
    for repeat in range(3):
        stage = f"native-{repeat}"
        actual = invoke(area, stage, [image], private_env(area), timeout=30)
        require(actual == reference and (area / (stage + ".err")).stat().st_size == 0, f"{stage} differs from CoreCLR")
    result = {"packages": reports, "image": digest(image), "output": digest(area / "coreclr.out"), "runs": 3}
    (out / "packages.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    print("PASS standalone sample matches CoreCLR")


if __name__ == "__main__":
    main()
