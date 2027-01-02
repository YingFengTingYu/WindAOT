#!/usr/bin/env python3
"""Inspect Apple host objects, static libraries, linked macOS hosts or unsigned IPAs."""
import argparse
import json
import os
from pathlib import Path
import plistlib
import re
import shlex
import shutil
import struct
import sys
import tempfile
import zipfile

from check import HERE, JOBS, require, run, version
from check_probe import digest, input_digest

IOS = {"armv6": ("ios-armv6", 32), "armv7": ("ios-arm", 32), "arm64": ("ios-arm64", 64)}
MAC = {"i386": ("osx-x86", 32), "arm64": ("osx-arm64", 64), "x86_64": ("osx-x64", 64)}
LEGACY_APPS = {"armv6": "BclARMv6", "armv7": "BclARMv7", "arm64": "BclARM64"}
# Single-slice device images: CPU type and base subtype, independent of the RID.
IOS_CPUS = {"armv6": (12, 6), "armv7": (12, 9), "arm64": (0x0100000c, 0)}
XML_NETWORK = "System.Xml.XmlResolver.IsNetworkingEnabledByDefault"


def check_imports(binary, imports, target, minimum):
    # Older headers may omit availability annotations. Treat weak references
    # separately: they do not require the symbol to be present at load time.
    floors = {
        "3.2": ("pthread_setname_np", "pthread_threadid_np"),
        "4.3": ("arc4random_buf",),
        "8.0": ("openat", "mkdirat", "unlinkat", "fstatat", "renameat", "readlinkat"),
        "9.0": ("connectx", "disconnectx"),
        "10.0": ("clonefile", "clonefileat", "fclonefileat", "clock_gettime", "clock_gettime_nsec_np",
                 "clock_getres"),
        "11.0": ("utimensat", "futimens"),
    }
    forbidden = {"_fork", "_vfork", "_execve", "_sendfile"}
    for floor, names in floors.items():
        if version(minimum) < version(floor):
            forbidden.update("_" + name for name in names)
    suspect = {s for s in imports if s.split("$")[0] in forbidden or
               (target == "armv6" and s.startswith("___atomic_"))}
    if suspect:
        details = run("xcrun", "nm", "-um", binary).stdout
        weak = set(re.findall(r"\(undefined\)\s+weak (?:private )?external\s+(\S+)", details))
        require(not suspect - weak, f"Unsupported imports for {target} iOS {minimum}: {sorted(suspect - weak)}")


def check_https_config(build):
    # The local test server and curl use one copy of Mbed TLS on different
    # threads. A configuration mismatch can change the layout of its contexts.
    commands = json.loads((build / "compile_commands.json").read_text())
    common = None
    for suffix in ("/mbedtls/library/ssl_tls.c", "/vtls/mbedtls.c", "/apple/native/Server.c"):
        entries = [row["command"] for row in commands if row["file"].endswith(suffix)]
        require(len(entries) == 1, f"Expected a single compile command for {suffix}")
        flags = {arg for arg in shlex.split(entries[0]) if arg.startswith(("-DMBEDTLS_", "-UMBEDTLS_"))}
        require({"-DMBEDTLS_THREADING_C", "-DMBEDTLS_THREADING_PTHREAD",
                 "-DMBEDTLS_ENTROPY_HARDWARE_ALT", "-DMBEDTLS_NO_PLATFORM_ENTROPY"} <= flags
                and not any(arg.startswith("-U") for arg in flags),
                f"Missing threading or platform entropy configuration for {suffix}")
        require(common is None or flags == common, f"Mbed TLS configuration mismatch for {suffix}")
        common = flags


def verify_ipa(ipa, app, destination):
    prefix = f"Payload/{app.name}/"
    with zipfile.ZipFile(ipa) as archive:
        names = archive.namelist()
        require(len(names) == len(set(names)) and archive.testzip() is None, "Duplicate or corrupt IPA entry")
        files = {n for n in names if not n.endswith("/")}
        private = (".mobileprovision", ".provisionprofile", ".entitlements", ".p12", ".pfx", ".key", ".pem",
                   ".private", ".dll")
        require(not any("/_codesignature/" in n.lower() or n.lower().endswith(private) for n in names),
                "Unexpected signing data or managed DLL in IPA")
        for path in app.rglob("*"):
            if path.is_file():
                member = prefix + path.relative_to(app).as_posix()
                require(member in files and archive.read(member) == path.read_bytes(), f"IPA changed {member}")
                files.remove(member)
        require(not files, f"Unexpected IPA files: {sorted(files)}")
    if destination:
        destination.parent.mkdir(parents=True, exist_ok=True)
        # Publish only a complete, verified copy. link() also rejects a path
        # created concurrently, including a dangling symbolic link.
        sha = digest(ipa)
        with tempfile.NamedTemporaryFile(dir=destination.parent) as stage:
            with ipa.open("rb") as source:
                shutil.copyfileobj(source, stage)
            stage.flush()
            require(digest(Path(stage.name)) == sha, "Staged IPA differs from verified package")
            os.link(stage.name, destination)
        print(f"Saved unsigned {app.name} IPA {destination} SHA-256 {sha}")


def hosts(opt, root, sdk, sdk_version):
    templates = HERE.parents[1] / "src/WindAOT/templates/apple"
    for name in ("UIKitConsole", "ManagedMain"):
        console = name == "UIKitConsole"
        obj = root / (name + ".o")
        arc = ["-fobjc-arc"] if console and version(opt.min_os) >= (5, 0, 0) else []
        run("xcrun", "clang", "-target", f"{opt.target}-apple-ios{opt.min_os}",
            "-isysroot", sdk, "-Werror=unguarded-availability", *arc, "-c", templates / (name + ".m"), "-o", obj)
        run("cmake", f"-Dimage={obj}", f"-Darch={opt.target}", "-Dplatform=2",
            f"-Dminimum={opt.min_os}", f"-Dsdk={sdk_version}", "-P", templates / "CheckMachO.cmake")
        imports = run("xcrun", "nm", "-uj", obj).stdout.splitlines()
        require("___managed__Main" in imports and ("_UIApplicationMain" in imports) == console,
                f"Wrong entry point in {name}")
        if version(opt.min_os) < (4, 0, 0):
            require(not any(symbol.startswith(("_dispatch_", "__Block_")) for symbol in imports),
                    f"{name} depends on blocks or GCD")
    print(f"PASS {opt.target}, iOS {opt.min_os}, SDK {sdk_version}, both entry objects only")


def check_archive(opt, build, rid, sdk_version, project):
    library = build / "bin" / f"lib{project.name}.a"
    require(run("xcrun", "lipo", "-archs", library).stdout.strip() == opt.target, "Wrong archive CPU")
    exports = set(run("xcrun", "nm", "-gjU", library).stdout.splitlines())
    require({"_Visit", "_VisitCount", "_Echo", "_GC_init", "_SystemNative_CreateAutoreleasePool",
             "_SystemNative_GetCryptographicallySecureRandomBytes"} <= exports, "Incomplete archive")
    imports = set(run("xcrun", "nm", "-uj", library).stdout.splitlines()) - exports
    require("_SystemNative_UninitializeTerminal" not in imports, "Unresolved terminal dependency")
    if rid == "ios-armv6":
        require("_VerifyArmv6Atomics" in exports, "Missing ARMv6 atomic checks")
        helpers = sorted(name for name in imports if name.startswith("___atomic_"))
        require(not helpers, f"Unresolved atomic helpers on early iOS: {helpers}")
    if "_SecRandomCopyBytes" in imports:
        require("-framework Security" in library.with_suffix(".rsp").read_text().splitlines(),
                "Missing framework for the legacy random provider")
    commands = run("xcrun", "otool", "-l", library).stdout
    objects = commands.count("Load command 0\n")
    mac = rid.startswith("osx-")
    system, names = ("MACOSX", "1|MACOS") if mac else ("IPHONEOS", "2|IOS")
    records = re.findall(rf"cmd LC_(?:VERSION_MIN_{system}\s+cmdsize \d+\s+version|"
                         rf"BUILD_VERSION\s+cmdsize \d+\s+platform (?:{names})\s+minos)"
                         r"\s+([\d.]+)\s+sdk (\S+)", commands)
    require(objects and len(records) == objects, "Wrong archive platform")
    # An external PAL can be built for an older deployment with a different
    # SDK. The generated project is checked separately before merging.
    minimum = version(opt.min_os)
    require(all((0, 0, 0) < version(v) <= minimum for v, _ in records),
            "Incorrect minimum in the archive")
    require(any(version(v) == minimum and re.fullmatch(r"[\d.]+", sdk) and version(sdk) == version(sdk_version)
                for v, sdk in records), "No object from the selected SDK and deployment")
    state = "unlinked archive only"
    if opt.run_host or opt.link_host:
        host = build / "native-host"
        includes = ["-nostdinc++", "-isystem", opt.libcxx.resolve()] if opt.libcxx else []
        # Keep the host and CMake's compiler checks on the same toolchain.
        # Newer Apple linkers can no longer produce an i386 executable.
        run("xcrun", "clang++", *shlex.split(os.environ.get("CXXFLAGS", "")),
            "-std=c++11", "-arch", opt.target, "-isysroot", opt.sysroot.absolute(),
            f"-mmacosx-version-min={opt.min_os}", *includes, *shlex.split(os.environ.get("LDFLAGS", "")),
            HERE / "NativeHost.cpp", library, "@" + str(library.with_suffix(".rsp")), "-o", host)
        run("cmake", f"-Dimage={host}", f"-Darch={opt.target}", "-Dplatform=1",
            f"-Dminimum={opt.min_os}", f"-Dsdk={sdk_version}",
            "-P", HERE.parents[1] / "src/WindAOT/templates/apple/CheckMachO.cmake")
        if opt.link_host:
            with opt.link_host.open("xb") as f:
                f.write(host.read_bytes())
            opt.link_host.chmod(0o755)
            state = "linked, saved for execution on another Mac"
    if opt.run_host:
        for gc in ("0", "1"):
            result = run("env", "DN2CPP_GC_INCREMENTAL=" + gc, host, timeout=60)
            require("PASS Apple native library" in result.stdout, "Native host failed")
        state = "linked, native host ran with both GC modes"
    print(f"PASS {rid}, {opt.min_os}, SDK {sdk_version}, {objects} objects, {state}")


def check(opt, root):
    # Some older linkers infer the SDK version from the versioned symlink.
    sdk = opt.sysroot.absolute()
    settings = sdk / "SDKSettings.json"
    metadata = (json.loads(settings.read_text()) if settings.is_file()
                else plistlib.loads((sdk / "SDKSettings.plist").read_bytes()))
    sdk_version = metadata["Version"]
    mac = metadata["CanonicalName"] == "macosx" + sdk_version
    name = "macosx" if mac else "iphoneos"
    targets = MAC if mac else IOS
    require(metadata["CanonicalName"] == name + sdk_version and opt.target in targets,
            f"Unsupported SDK or architecture: {metadata['CanonicalName']} / {opt.target}")
    library = opt.archive_only or opt.run_host or opt.link_host is not None
    require(not mac or library, "macOS requires --archive-only, --link-host or --run-host")
    require(mac or not (opt.run_host or opt.link_host), "A native host requires a macOS SDK")
    if opt.hosts_only:
        return hosts(opt, root, sdk, sdk_version)
    managed, src, build = root / "managed", root / "project", root / "build"
    project = HERE.parent / ("WindowsNativeLibrary" if library else "BclAbi")
    if library and opt.target == "armv6":
        project = HERE / "Armv6Atomics"
    app_name = project.name
    properties, options = [], []
    self_test = opt.legacy_bcl or bool(opt.legacy_suite)
    official = opt.legacy_official or opt.legacy_suite
    crypto = opt.legacy_crypto or bool(opt.legacy_suite)
    if opt.legacy_https:
        project = HERE / "LegacyHttps"
        app_name = project.name
        identifier = "org.windaot.tests.https." + opt.target
        display = LEGACY_APPS[opt.target].replace("Bcl", "Web", 1)
        custom = root / "Info.plist"
        custom.write_bytes(plistlib.dumps({"CFBundleDisplayName": display}))
        properties.append(f"-p:PathMap={root / 'msbuild'}=/_/build")
        options = ["--application-id", identifier, "--apple-entry", "console", "--apple-plist", custom,
                   "--tls-provider", "system", "--portable-http", "--apple-native", project / "Server.c"]
    if self_test:
        project = HERE / "LegacyBcl"
        app_name = LEGACY_APPS[opt.target]
        identifier = "org.windaot.tests.bcl." + opt.target
        network = opt.legacy_network if opt.legacy_network is not None else opt.target != "armv6"
        if opt.legacy_suite:
            app_name = app_name.replace("Bcl", "Run", 1)
            identifier = "org.windaot.tests.suite." + opt.target
            network = True
        properties = [f"-p:AssemblyName={app_name}", f"-p:LegacyNetwork={str(network).lower()}"]
        extended = crypto and version(opt.min_os) >= version("5.0")
        if crypto:
            properties.append("-p:LegacyCrypto=" + ("extended" if extended else "basic"))
        options = ["--application-id", identifier, "--apple-entry", "console", "--tls-provider", "system"]
        if network:
            options.append("--portable-http")
    if official:
        sys.path.insert(0, str(HERE.parent / "ApplePal"))
        from check_official import checked_launcher
        work = checked_launcher(official)
        launcher = work / "launcher"
        if opt.legacy_suite:
            # Keep the temporary PDB path out of the device assembly digest.
            properties.extend([f"-p:LegacyLauncherDir={launcher}", f"-p:PathMap={root / 'msbuild'}=/_/build"])
            display = app_name
        else:
            managed = launcher
            app_name = "LegacyOfficial"
            identifier = "org.windaot.tests.official." + opt.target
            display = LEGACY_APPS[opt.target].replace("Bcl", "Test", 1)
            options = ["--application-id", identifier, "--apple-entry", "console"]
        custom = root / "Info.plist"
        custom.write_bytes(plistlib.dumps({"CFBundleDisplayName": display}))
        options += ["--apple-plist", custom, "--feature", XML_NETWORK, "false",
                    "--rdxml", work / "upstream/default.rd.xml",
                    "--descriptor", work / "upstream/ILLink.Descriptor.xunit.xml",
                    "--descriptor", work / "test-types.xml"]
    if not opt.legacy_official:
        run("dotnet", "build", project, "-c", "Release", "-o", managed,
            "-m:1", "-nr:false", "--artifacts-path", root / "msbuild", "-p:NuGetAudit=false", *properties)
    assembly = managed / (app_name + ".dll")
    if opt.legacy_suite:
        require({p.name: digest(p) for p in managed.glob("*.dll") if p != assembly} ==
                {p.name: digest(p) for p in launcher.glob("*.dll")}, "Combined app changed the verified launcher inputs")
    original = digest(assembly)
    run(opt.tool.resolve(strict=True), assembly, "--platform", "macos" if mac else "ios",
        "--target", opt.target, "--abi", "macos" if mac else "device", "--apple-sdk", sdk_version,
        "--apple-output", "static" if library else "app", *options,
        "--min-os", opt.min_os, "--external-runtime-pack", opt.external.resolve(strict=True),
        "--invariant-globalization", "true", "--apple-sign", "off", "--jobs", JOBS, "-o", src)
    manifest = json.loads((src / "windaot.json").read_text())
    profile = manifest["targetProfile"]
    rid, bits = targets[opt.target]
    require(profile["runtimeIdentifier"] == rid == manifest["runtimePack"]["rid"]
            and manifest["runtimePack"]["origin"] == "external" and profile["pointerBits"] == bits
            and profile["nativeArchitecture"] == opt.target and profile["machPlatform"] == (1 if mac else 2)
            and profile["sdk"] == name + sdk_version and not profile["simulator"],
            f"Wrong Apple ABI: {profile}")
    if not library:
        apple = manifest["apple"]
        require(manifest["app"] == app_name and input_digest(manifest, app_name) == original,
                "Exported assembly differs from the original managed input")
        require(profile["abi"] == "ios-" + opt.target and profile["byteOrder"] == "little"
                and profile["dataModel"] == ("ILP32" if bits == 32 else "LP64")
                and profile["cLongBits"] == profile["nFloatBits"] == bits
                and version(profile["minOS"]) == version(opt.min_os), "Wrong iOS deployment or data model")
        require(apple["product"] == "app" and apple["entry"] == "console" and apple["ipa"]
                and apple["sign"] == "off" and not (apple["team"] or apple["provision"] or apple["entitlements"]),
                "Expected an unsigned iOS console app")
        if official:
            require(apple["bundleIdentifier"] == identifier and manifest["invariantGlobalization"]
                    and manifest["featureSwitches"].get(XML_NETWORK) is False
                    and manifest["cryptoPolicy"]["nativeTls"] == "system", "Wrong official app settings")
            for dll in managed.glob("*.dll"):
                require(input_digest(manifest, dll.stem) == digest(dll), f"Input changed: {dll.name}")
            pal = set((src / "generated/apple-pal-imports.txt").read_text().splitlines())
            require("libSystem.Native\tSystemNative_Socket" in pal and
                    "libSystem.Security.Cryptography.Native.Apple\tAppleCryptoNative_DigestOneShot" in pal,
                    "Missing socket or test-name digest PAL")
        if opt.legacy_https:
            require(apple["bundleIdentifier"] == identifier and manifest["invariantGlobalization"]
                    and manifest["cryptoPolicy"]["nativeTls"] == "system"
                    and manifest["httpTransport"] == "portable", "Wrong HTTPS probe configuration")
            require(digest(src / "apple/native/Server.c") == digest(project / "Server.c"),
                    "Exported test server source differs from input")
        if self_test:
            policy = manifest["cryptoPolicy"]
            require(apple["bundleIdentifier"] == identifier and manifest["invariantGlobalization"]
                    and policy["nativeTls"] == "system" and policy["chainPal"] == policy["sslStreamPal"] == "framework"
                    and manifest["httpTransport"] == ("portable" if network else "framework"),
                    "Wrong LegacyBcl export settings")
            # A stale no-network input can otherwise still produce a successful IPA.
            pal = set((src / "generated/apple-pal-imports.txt").read_text().splitlines())
            for symbol in ("SystemNative_Socket", "SystemNative_GetNativeIPInterfaceStatistics"):
                require((f"libSystem.Native\t{symbol}" in pal) == network, f"Unexpected {symbol} for {rid}")
            for suffix in ("DigestOneShot", "HmacOneShot", "CryptorCreate", "Pbkdf2"):
                expected = extended if suffix in ("CryptorCreate", "Pbkdf2") else crypto
                symbol = "AppleCryptoNative_" + suffix
                require((f"libSystem.Security.Cryptography.Native.Apple\t{symbol}" in pal) == expected,
                        f"Unexpected {symbol} for {rid}")
        print(f"Verified {assembly.name} SHA-256 {original}")
    armv7_link = rid == "ios-arm" and not library
    for name in ("Armv7Init.cpp", "CheckArmv7.cmake"):
        require((src / "apple" / name).is_file() == armv7_link, f"Unexpected export of {name} for {rid}")
    flags = []
    if opt.legacy_https:
        flags += ["-DCMAKE_PROJECT_WindApplication_INCLUDE=" + str(project / "TestServer.cmake"),
                  "-DCMAKE_EXPORT_COMPILE_COMMANDS=ON"]
    if official or opt.legacy_https:
        # Match the native test matrix and keep large test builds inexpensive.
        flags.extend(f"-DCMAKE_{lang}_FLAGS_RELEASE=-O0 -DNDEBUG" for lang in ("C", "CXX"))
    if opt.libcxx:
        headers = opt.libcxx.resolve(strict=True)
        require((headers / "thread").is_file(), "Expected the libc++ include directory")
        cpp = "-nostdinc++ -isystem " + shlex.quote(str(headers))
        flags.extend(f"-DCMAKE_{lang}_FLAGS={os.environ.get(lang + 'FLAGS', '')} {cpp}" for lang in ("CXX", "OBJCXX"))
    if opt.archive_only:
        flags.append("-DCMAKE_TRY_COMPILE_TARGET_TYPE=STATIC_LIBRARY")
    run("cmake", "-S", src, "-B", build, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release",
        "-DCMAKE_OSX_SYSROOT=" + str(sdk), *flags)
    if opt.legacy_https:
        check_https_config(build)
    rules = (build / "build.ninja").read_text()
    require(("wind_armv7_check" in rules) == armv7_link, "Unexpected ARMv7 linker check configuration")
    if library:
        run("cmake", "--build", build, "--target", "app", "--parallel", JOBS)
        return check_archive(opt, build, rid, sdk_version, project)
    run("cmake", "--build", build, "--target", "ipa", "--parallel", JOBS)
    app = build / f"bin/{app_name}.app"
    plist = plistlib.loads((app / "Info.plist").read_bytes())
    require(plist["CFBundleSupportedPlatforms"] == ["iPhoneOS"] and plist["LSRequiresIPhoneOS"]
            and plist["CFBundleIdentifier"] == apple["bundleIdentifier"] and plist["CFBundlePackageType"] == "APPL"
            and plist["CFBundleExecutable"] == plist["CFBundleName"] == app_name
            and plist["UIDeviceFamily"] == [1, 2] and apple["deviceFamily"] == "1,2"
            and version(plist["MinimumOSVersion"]) == version(opt.min_os), "Wrong app or deployment metadata")
    if version(sdk_version) < (13, 0, 0):
        require("UIApplicationSceneManifest" not in plist, "Missing UIScene class was advertised")
    if official or opt.legacy_https:
        require(plist.get("CFBundleDisplayName") == display, "Wrong device test display name")
    binary = app / plist["CFBundleExecutable"]
    arch = run("xcrun", "lipo", "-archs", binary).stdout.strip()
    require(arch == opt.target, f"Unexpected Mach-O architecture: {arch}")
    with binary.open("rb") as stream:
        magic, cpu, subtype, filetype = struct.unpack("<4I", stream.read(16))
    require(magic == (0xfeedface if bits == 32 else 0xfeedfacf) and filetype == 2
            and (cpu, subtype & 0xffffff) == IOS_CPUS[arch], f"Wrong Mach-O header for {arch}: {cpu}/{subtype}")
    commands = run("xcrun", "otool", "-l", binary).stdout
    if armv7_link:
        probe = build / "native/runtime/armv7-check/wind_armv7_probe"
        require(probe.is_file(), "IPA build skipped the ARMv7 linker probe")
        # The section used by the stripped-image check must agree with the
        # compiler's independent Thumb annotation on the original symbol.
        objects = list(build.rglob("Armv7Init.cpp.o"))
        require(len(objects) == 1, "Expected one ARMv7 probe object")
        symbols = run("xcrun", "nm", "-m", objects[0]).stdout.splitlines()
        init = next((line for line in symbols if "wind_init" in line), "")
        section = "__wind_thumb" if "[Thumb]" in init else "__wind_arm"
        require(f"(__TEXT,{section})" in init, f"Wrong ARMv7 probe instruction set: {init}")
        require("sectname __wind_thumb" not in commands and "sectname __wind_arm" not in commands
                and not any(app.rglob(probe.name)), "ARMv7 linker probe leaked into the application")
    imports = run("xcrun", "nm", "-uj", binary).stdout.splitlines()
    require("_UIApplicationMain" in imports, "Missing UIKit entry point")
    if self_test or official or opt.legacy_https:
        check_imports(binary, imports, arch, opt.min_os)
        if opt.legacy_https:
            require({"_SecRandomCopyBytes", "_bind", "_listen", "_accept"}.issubset(imports),
                    "Expected system entropy and a loopback listener")
            sys.path.insert(0, str(HERE.parent / "ApplePal"))
            import check_legacy_http
            check_legacy_http.check(src, build)
        if self_test and version(opt.min_os) < version("8.0"):
            require({"_class_respondsToSelector", "_object_getClass"}.issubset(imports)
                    and b"systemVersion\0" in binary.read_bytes(), "Missing legacy iOS product version fallback")
        if crypto:
            require({"_CC_SHA256_Init", "_CCHmac", "_SecRandomCopyBytes"}.issubset(imports),
                    "Expected CommonCrypto, HMAC and system entropy")
            for symbol in ("_CCCryptorCreateWithMode", "_CCKeyDerivationPBKDF"):
                require((symbol in imports) == extended, f"Unexpected {symbol} on iOS {opt.min_os}")
            require(not any(s.startswith(("_swift", "_$s", "_nw_")) for s in imports),
                    "Unexpected modern framework dependency")
    if "-DDN2CPP_PTHREAD_TLS" in rules:
        require("-DUSE_PTHREAD_SPECIFIC" in rules and "sectname __thread" not in commands and
                all(name in imports for name in ("_pthread_key_create", "_pthread_setspecific",
                                                 "_pthread_getspecific")), "Unexpected thread storage")
    match = re.search(r"cmd LC_VERSION_MIN_IPHONEOS\s+cmdsize \d+\s+version ([\d.]+)\s+sdk ([\d.]+)", commands)
    if not match:
        match = re.search(r"cmd LC_BUILD_VERSION\s+cmdsize \d+\s+platform (?:IOS|2)\s+minos ([\d.]+)\s+sdk ([\d.]+)", commands)
    require(len(re.findall(r"\bcmd LC_(?:BUILD_VERSION|VERSION_MIN_\w+)", commands)) == 1 and match
            and version(match[1]) == version(opt.min_os) and version(match[2]) == version(sdk_version),
            "Incorrect platform, SDK or deployment target")
    if match[0].startswith("cmd LC_VERSION_MIN_") and arch == "arm64":
        # There were no ARM simulators before LC_BUILD_VERSION.
        run("cmake", "-Dimage=" + str(binary), "-Darch=arm64", "-Dplatform=7",
            "-Dminimum=" + opt.min_os, "-Dsdk=" + sdk_version, "-P", src / "apple/CheckMachO.cmake",
            expect_error="Wrong deployment command")
    verify_ipa(build / f"ipa/Release/{app_name}.ipa", app, opt.save_ipa)
    storage = "pthread" if "-DDN2CPP_PTHREAD_TLS" in rules else "native"
    print(f"PASS {rid}, iOS {opt.min_os}, SDK {sdk_version}, {storage} thread storage, unsigned IPA only")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    kind = parser.add_mutually_exclusive_group()
    kind.add_argument("--hosts-only", action="store_true", help="Compile the two Objective-C entries without linking.")
    kind.add_argument("--archive-only", action="store_true", help="Build a static library without a final link.")
    kind.add_argument("--link-host", type=Path, metavar="NEW_FILE", help="Link and save a macOS host without running it.")
    kind.add_argument("--run-host", action="store_true", help="Link and run the static library on this Mac.")
    kind.add_argument("--legacy-bcl", action="store_true",
                      help="Build the LegacyBcl iOS console probe with networking on ARMv7 and ARM64.")
    kind.add_argument("--legacy-https", action="store_true",
                      help="Build the standalone iOS HttpClient and TLS 1.2 loopback probe.")
    kind.add_argument("--legacy-official", type=Path, metavar="RESULTS",
                      help="Use the results directory of check_official.py --invariant --prepare-only.")
    kind.add_argument("--legacy-suite", type=Path, metavar="RESULTS",
                      help="Run LegacyBcl with networking and crypto followed by the prepared official cases in one app.")
    parser.add_argument("--legacy-crypto", action="store_true",
                        help="Test the optional --with-crypto PAL in LegacyBcl.")
    parser.add_argument("--legacy-network", action=argparse.BooleanOptionalAction,
                        help="Override LegacyBcl networking, e.g. enable the iOS 4 packet-info PAL on ARMv6.")
    parser.add_argument("--save-ipa", type=Path, metavar="NEW_FILE", help="Save the verified unsigned iOS IPA.")
    parser.add_argument("--tool", type=Path)
    parser.add_argument("--external", type=Path)
    parser.add_argument("--sysroot", type=Path, required=True)
    parser.add_argument("--libcxx", type=Path, help="Override missing C++ headers, keeping the SDK's own libraries")
    parser.add_argument("--target", choices=IOS.keys() | MAC.keys(), required=True)
    parser.add_argument("--min-os", required=True)
    args = parser.parse_args()
    if args.legacy_crypto and not args.legacy_bcl:
        parser.error("--legacy-crypto requires --legacy-bcl")
    if args.legacy_network is not None and not args.legacy_bcl:
        parser.error("--legacy-network requires --legacy-bcl")
    if args.save_ipa:
        if args.hosts_only or args.archive_only or args.link_host or args.run_host or args.target not in IOS:
            parser.error("--save-ipa requires an iOS app build")
        if os.path.lexists(args.save_ipa):
            parser.error("--save-ipa requires a new output path")
    if not args.hosts_only and not (args.tool and args.external):
        parser.error("Building an IPA or archive requires --tool and --external")
    with tempfile.TemporaryDirectory(prefix="wind-apple-legacy-") as tmp:
        check(args, Path(tmp).resolve())
