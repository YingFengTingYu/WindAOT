#!/usr/bin/env python3
"""Install local WindAOT archives into fresh Linux x64 directories and exercise the SDK."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import shutil
import stat
import subprocess
import sys
import tarfile
import zipfile


CORELIB = "framework/System.Private.CoreLib.dll"
RUNTIME = "windaot-runtime.zip"
SDK_FILES = (
    "LICENSE", "TOOL.md", "WindAOT.targets", RUNTIME, "Mono.Cecil.LICENSE.txt",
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
ANDROID_SDK_FILES = (
    "templates/android-sdk/BUILD.md", "templates/android-sdk/settings.gradle",
    "templates/android-sdk/build.gradle", "templates/android-sdk/gradle/wrapper/gradle-wrapper.properties",
)
CAPTURE_FILES = (
    "tools/AndroidSdk/capture_project.py", "tools/AndroidSdk/capture.py",
    "tools/AndroidSdk/Capture.targets", "tools/AndroidSdk/Inspect.cs",
    "tools/AndroidSdk/verify_project.py", "tools/AndroidSdk/PROJECT.md", "tools/AndroidSdk/README.md",
)
LEGACY_FILES = (
    "templates/AndroidLegacy.cmake", "templates/android-legacy/BUILD.md",
    "templates/android-legacy/settings.gradle", "templates/android-legacy/build.gradle",
)
CONSOLE_STYLES = ("templates/android/app/src/main/res/values/styles.xml",
                  "templates/android/app/src/main/res/values-v21/styles.xml")
RUNTIME_CMAKE = "runtime/CMakeLists.txt"
APPLE_FILES = (
    "templates/build-apple.md", "templates/AppleSdk.targets", "templates/AppleSdk.cmake",
    "templates/AppleSdkEmbed.cmake",
    "templates/apple/Apple.cmake", "templates/apple/AppleTarget.cmake", "templates/apple/CheckMachO.cmake",
    "templates/apple/ManagedMain.m", "templates/apple/UIKitConsole.m",
    "templates/apple/PackageIPA.cmake", "templates/apple/SyncResources.cmake",
    "templates/apple/StaticLibrary.cmake",
)
APPLE_RUNTIME_FILES = (
    "runtime/cmake/dn2cpp_apple_pal.cmake",
    "runtime/core/dn2cpp_objc_marshal.h", "runtime/core/dn2cpp_objc_marshal.inc",
    "runtime/core/platform/posix/dn2cpp_setattrlist.cpp",
)
JAVA_MARSHAL_FILES = ("runtime/core/dn2cpp_java_marshal.h", "runtime/core/dn2cpp_java_marshal.cpp")
GC_MODULE = "runtime/cmake/dn2cpp_gc.cmake"
BUILD_MODULES = ("runtime/cmake/WindConfiguration.cmake", "runtime/cmake/WindSymbols.cmake", GC_MODULE)
SPARC_FILES = ("third_party/bdwgc/sparc_mach_dep.S", "third_party/bdwgc-upstream/sparc_mach_dep.S")
RUNTIME_HEADERS = {
    "runtime/core/dn2cpp_core.h": "runtime/core/dn2cpp_thread_local.h",
    "runtime/core/platform/posix/dn2cpp_system_native.cpp": "runtime/core/platform/posix/dn2cpp_futex_linux.h",
    "runtime/core/dn2cpp_marshal.cpp": "runtime/core/platform/posix/dn2cpp_library_names.h",
}
RUNTIME_FILES = (RUNTIME_CMAKE, *JAVA_MARSHAL_FILES, *APPLE_RUNTIME_FILES, *BUILD_MODULES, *SPARC_FILES,
                 *RUNTIME_HEADERS, *RUNTIME_HEADERS.values())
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


def android_runtime(source):
    # The Windows and Linux packers can spell ZIP paths with different separators.
    # Only read the build rules and their selected dependencies, without extraction.
    files = {}
    try:
        with zipfile.ZipFile(source) as payload:
            for entry in payload.infolist():
                name = entry.filename.replace("\\", "/")
                if name not in RUNTIME_FILES:
                    continue
                require(name not in files, f"Duplicate runtime file {name}")
                require(stat.S_IFMT(entry.external_attr >> 16) in (0, stat.S_IFREG)
                        and not entry.external_attr & (stat.FILE_ATTRIBUTE_DIRECTORY | stat.FILE_ATTRIBUTE_REPARSE_POINT),
                        f"Not a regular runtime file {name}")
                files[name] = payload.read(entry)
    except zipfile.BadZipFile as error:
        raise RuntimeError(f"Invalid {RUNTIME}: {error}") from error
    return files


def check_sdk(actual, native, android_host, cmake=b"", *, runtime=None):
    # A matching manifest alone cannot detect a file omitted during packaging.
    empty = hashlib.sha256(b"").hexdigest()
    # Older desktop-only archives have no deployment scripts. Once present,
    # the complete host templates must travel with the command line tool.
    # The newer Android entry points share the earlier host templates.
    # The SDK host uses the existing library template. Its opt-in switch
    # lives inside the runtime ZIP, so even omission of all four SDK templates
    # can be detected without rejecting older packages that predate the host.
    runtime = runtime or {}
    build = runtime.get(RUNTIME_CMAKE, b"")
    sdk = (any(k.startswith("templates/android-sdk/") for k in actual)
           or any(k in runtime for k in JAVA_MARSHAL_FILES) or b"DN2CPP_JAVA_MARSHAL" in build)
    deployment = ANDROID_SDK_FILES if sdk else ()
    # Earlier development packages used the wrapper from a separate checkout.
    if any(k.startswith("tools/AndroidSdk/") for k in actual):
        require(sdk, "Android SDK capture tools require the SDK exporter")
        deployment += CAPTURE_FILES
    # Legacy reuses the console and library hosts. The themed console also
    # shipped independently, so styles alone do not imply the r16b exporter.
    legacy = b"@ANDROID_LEGACY@" in cmake or any(k in actual for k in LEGACY_FILES)
    if legacy:
        deployment += LEGACY_FILES
    if legacy or any(k in actual for k in CONSOLE_STYLES):
        deployment += CONSOLE_STYLES
    required = sdk or legacy or b"@ANDROID_LIBRARY@" in cmake or any(k in actual for k in LIBRARY_FILES)
    if required:
        deployment += LIBRARY_FILES
    required = required or b'"AndroidHost.h"' in android_host
    for group in (("templates/AndroidHost.h",), ENTRY_FILES, ACTIVITY_FILES, (ARGUMENTS,), DEPLOYMENT_FILES):
        if required or any(k in actual for k in group):
            deployment += group
            required = True
    # A package built on another host can still export Apple CMake sources.
    # Older packages predate the Apple PAL and all of these templates.
    apple = (b"WINDAOT_LOCKED_APPLE_PAL" in cmake or b"dn2cpp_apple_pal.cmake" in build
             or any(name in actual for name in APPLE_FILES))
    if apple:
        deployment += APPLE_FILES
    for name in SDK_FILES + deployment + (FRAMEWORK_FILES if native else ()):
        require(name in actual, f"Missing SDK file {name}")
        require(actual[name] != empty, f"Empty SDK file {name}")

    def check_runtime(*names):
        for name in names:
            require(name in runtime, f"Missing runtime file {name}")
            require(runtime[name], f"Empty runtime file {name}")

    if sdk:
        check_runtime(RUNTIME_CMAKE, *JAVA_MARSHAL_FILES)
        require(b"DN2CPP_JAVA_MARSHAL" in build and b"dn2cpp_java_marshal.cpp" in build,
                f"Missing JavaMarshal build rules in {RUNTIME_CMAKE}")
    if apple:
        check_runtime(RUNTIME_CMAKE, *APPLE_RUNTIME_FILES)
        require(b"dn2cpp_apple_pal.cmake" in build and b"WINDAOT_LOCKED_APPLE_PAL" in cmake,
                "Missing Apple PAL build rules")
    # The same source ZIP serves all targets on both hosts. Follow the
    # packaged rules and includes, independently of the compiler version.
    for module in BUILD_MODULES:
        dependency = Path(module).name.encode()
        if dependency in build or dependency in cmake:
            check_runtime(module)
    # Older packages kept the collector rules in runtime/CMakeLists.txt.
    collector = runtime[GC_MODULE] if Path(GC_MODULE).name.encode() in build else build
    if b"sparc_mach_dep.S" in collector:
        for assembly in SPARC_FILES:
            if assembly.encode() in collector or Path(assembly).parent.as_posix().encode() + b'"' in collector:
                check_runtime(assembly)
    for source, header in RUNTIME_HEADERS.items():
        if header in runtime or Path(header).name.encode() in runtime.get(source, b""):
            check_runtime(source, header)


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
        runtime = android_runtime(path / RUNTIME) if RUNTIME in actual else None
        check_sdk(actual, "windaot.dll" not in actual, host, cmake, runtime=runtime)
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
