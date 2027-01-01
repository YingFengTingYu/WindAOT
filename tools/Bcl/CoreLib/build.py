"""Build pinned, target-specific CoreCLR CoreLib IL without building a runtime."""
import argparse
import difflib
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
import xml.etree.ElementTree as ET

HERE = Path(__file__).resolve().parent
REV = "ee358105ac01d75539f3b08a5afd8230664af4ff"
VMR = "d203efbcc95e6e682202de9bfe890a1bfd20a3f9"
NAME = "System.Private.CoreLib"
DLL = NAME + ".dll"
NOTICES = ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT")
# Order the initial smoke targets before the rest of the matrix.
PRIVATE = "windaot-experimental-android-"
TARGETS = (
    "android-arm64", "android-x86", PRIVATE + "riscv64", "linux-s390x", "linux-x86",
    "win-x86", "win-x64", "linux-x64", "win-arm64", "android-arm", "android-x64",
    PRIVATE + "armeabi", PRIVATE + "mips", PRIVATE + "mips64",
    "linux-arm", "linux-arm64", "linux-riscv64", "linux-loongarch64", "linux-armv6",
    "linux-ppc64le", "linux-ppc64", "linux-riscv32", "linux-ppc32", "linux-mips32",
    "linux-mips32le", "linux-sparc64", "linux-armv5", "linux-mips64",
    "linux-mips64le", "linux-sh4", "linux-loongarch32", "win-arm",
    "osx-x64", "osx-arm64", "ios-arm64", "iossimulator-arm64", "iossimulator-x64",
    "osx-x86", "ios-arm", "ios-armv6",
    "maccatalyst-x64", "maccatalyst-arm64", "tvos-arm64", "tvossimulator-arm64", "tvossimulator-x64",
    "visionos-arm64", "visionossimulator-arm64",
    "watchos-armv7k", "watchos-arm64_32", "watchos-arm64", "watchossimulator-arm64", "watchossimulator-x64", "watchossimulator-x86",
    "linux-musl-x64", "linux-musl-arm64", "linux-musl-x86", "linux-musl-arm", "linux-musl-riscv64", "linux-musl-s390x", "linux-musl-ppc64le", "linux-musl-ppc64", "linux-musl-loongarch64", "linux-musl-armv5", "linux-musl-armv6", "linux-musl-mips64", "linux-musl-mips64le", "linux-musl-mips32le", "linux-musl-mips32", "linux-musl-riscv32", "linux-musl-ppc32", "linux-musl-sh4",
    "linux-bionic-x64", "linux-bionic-arm64", "linux-bionic-x86", "linux-bionic-arm",
)
# CPU -> (pointer bits, System.Runtime.InteropServices.Architecture member, value).
# -1 is WindAOT's unknown Architecture, never substituted with a different CPU.
ARCH = {
    "x86": (32, "X86", 0), "x64": (64, "X64", 1),
    "arm": (32, "Arm", 2), "arm64": (64, "Arm64", 3),
    "armv7k": (32, "Arm", 2), "arm64_32": (32, "Arm64", 3),
    "s390x": (64, "S390x", 5), "loongarch64": (64, "LoongArch64", 6),
    "armv6": (32, "Armv6", 7), "ppc64le": (64, "Ppc64le", 8), "riscv64": (64, "RiscV64", 9),
    "armv5te": (32, "WindArmV5TE", 100), "mipsel": (32, "WindMipsO32", 101),
    "mips64el": (64, "WindMipsN64", 102),
    "ppc64": (64, "", -1), "ppc32": (32, "", -1), "riscv32": (32, "", -1),
    "mips32": (32, "", -1), "mips32le": (32, "", -1), "sparc64": (64, "", -1),
    "armv5": (32, "Arm", 2), "mips64": (64, "", -1), "mips64le": (64, "", -1),
    "sh4": (32, "", -1), "loongarch32": (32, "", -1),
}
BIG_ENDIAN = {"s390x", "ppc64", "ppc32", "mips32", "mips64", "sparc64"}
CORECLR_CPU = {"x86", "x64", "arm", "arm64", "loongarch64", "riscv64"}
# CoreCLR VM-only exception unwinding depends on native CONTEXT offsets. Never
# guess them on unported architectures. Keep public/shared exception handling.
VM_EH = (
    "src/coreclr/System.Private.CoreLib/src/System/Runtime/ExceptionServices/AsmOffsets.cs",
    "src/coreclr/System.Private.CoreLib/src/System/Runtime/ExceptionServices/InternalCalls.cs",
    "src/coreclr/nativeaot/Runtime.Base/src/System/Runtime/ExceptionHandling.cs",
    "src/coreclr/nativeaot/Runtime.Base/src/System/Runtime/StackFrameIterator.cs",
)
VM_ROOTS = ("System.Runtime.EH", "System.Runtime.EH/ExInfo",
            "System.Runtime.ExceptionServices.InternalCalls", "System.Runtime.StackFrameIterator")
HEADERS = ("src/coreclr/vm/namespace.h", "src/coreclr/vm/corelib.h", "src/coreclr/vm/rexcep.h",
           "src/coreclr/inc/cortypeinfo.h")
EXTRA = (*HEADERS, "src/coreclr/vm/ClrEtwAll.man", "src/coreclr/clr.featuredefines.props",
         "eng/ILLink.Substitutions.Resources.template", "eng/RuntimeIdentifier.props", "eng/illink.targets")


def require(ok, message):
    if not ok:
        raise ValueError(message)


def sha256(stream):
    h = hashlib.sha256()
    for block in iter(lambda: stream.read(1024 * 1024), b""):
        h.update(block)
    return h.hexdigest()


def sha(path):
    with path.open("rb") as stream:
        return sha256(stream)


def inventory(root, files):
    h = hashlib.sha256()
    for name in sorted({path.relative_to(root).as_posix() for path in files}):
        h.update(name.encode() + b"\0" + bytes.fromhex(sha(root / name)))
    return h.hexdigest()


def write_json(path, value):
    path.write_bytes((json.dumps(value, sort_keys=True, indent=2) + "\n").encode())


def write_xml(path, root):
    # Preserve the CRLF used by the original Windows build, including on Unix.
    # ElementTree.write() would pass through a host-dependent text stream.
    path.write_bytes(ET.tostring(root, encoding="utf-8").replace(b"\n", b"\r\n"))


def extract(archive, src, digest):
    prefix = "runtime-" + REV + "/"
    dirs = ("src/libraries/System.Private.CoreLib/", "src/libraries/Common/src/",
            "src/libraries/System.Reflection.Metadata/src/System/Reflection/Metadata/",
            "src/coreclr/System.Private.CoreLib/")
    files = {*NOTICES, *EXTRA, *VM_EH,
             "src/coreclr/nativeaot/Common/src/System/Runtime/RhFailFastReason.cs",
             "src/coreclr/nativeaot/Runtime.Base/src/System/Runtime/ExceptionIDs.cs"}
    print("Checking and unpacking dotnet/runtime", REV, flush=True)
    with archive.open("rb") as stream:
        require(sha256(stream) == digest, f"Unexpected archive: {archive}")
        stream.seek(0)
        with tarfile.open(fileobj=stream, mode="r|gz") as tar:
            for member in tar:
                if not (member.isfile() and member.name.startswith(prefix)):
                    continue
                name = member.name[len(prefix):]
                if name in files or name.startswith(dirs):
                    require(".." not in name.split("/") and "\\" not in name and ":" not in name, name)
                    target = src / name
                    target.parent.mkdir(parents=True, exist_ok=True)
                    with tar.extractfile(member) as contents, target.open("xb") as f:
                        shutil.copyfileobj(contents, f)


def architecture_key(target):
    # Only the historical Android ABIs use private Architecture members.
    # Linux mips64 is big-endian N64. Android mips64 is little-endian r6.
    cpu = target.split("-")[-1]
    return ({"armeabi": "armv5te", "mips": "mipsel", "mips64": "mips64el"}.get(cpu, cpu)
            if target.startswith(PRIVATE) else cpu)


def needs_overlay(cpu):
    code = ARCH[cpu][2]
    return code < 0 or code >= 100 or cpu == "armv5"


def apple_overlay(src, sources, work, os_name):
    # Select the mobile Apple sources using the upstream project, then give
    # them their own OS predicate. Keep the shared Foundation/ICU branches,
    # without making OperatingSystem.IsIOS() true on a watch or a headset.
    symbol = "TARGET_" + os_name.upper()
    patch = []
    for i, path in enumerate(sources):
        if b"TARGET_IOS" not in path.read_bytes():
            continue
        text = path.read_text(encoding="utf-8-sig")
        updated = text.replace("TARGET_IOS || TARGET_TVOS", symbol + " || TARGET_TVOS")
        updated = updated.replace("!TARGET_IOS && !TARGET_TVOS", "!" + symbol + " && !TARGET_TVOS")
        if path.name == "OperatingSystem.cs":
            updated = updated.replace('#elif TARGET_IOS\n        "IOS"', f'#elif {symbol}\n        "{os_name.upper()}"')
        if path.name == "RuntimeInformation.Unix.cs" and os_name == "visionos":
            updated = updated.replace('#elif TARGET_IOS\n            $"iOS ', '#elif TARGET_VISIONOS\n            $"visionOS ')
        if updated == text:
            continue
        rel = path.relative_to(src)
        copy = work / "apple" / rel
        copy.parent.mkdir(parents=True, exist_ok=True)
        copy.write_bytes(updated.encode())
        sources[i] = copy
        patch.extend(difflib.unified_diff(text.splitlines(True), updated.splitlines(True),
                                          "a/" + rel.as_posix(), "b/" + rel.as_posix()))
    require(patch, "Review the mobile Apple branches in the pinned CoreLib")
    output = work / "apple.patch"
    output.write_bytes("".join(patch).encode())
    return sha(output)


def overlay(src, sources, work, symbol, name, number):
    # Retain the private ABI enum values used by the historical Android packs.
    code = "Architecture." + name if name else "(Architecture)(-1)"
    changes = {"RuntimeInformation.cs": ("#if TARGET_X86", f"#if {symbol}\n            => {code}\n#elif TARGET_X86")}
    if number >= 100:
        changes["Architecture.cs"] = ("        RiscV64,", f"        RiscV64,\n        {name} = {number},")
    patch = []
    for filename, (old, new) in changes.items():
        path = src / "src/libraries/System.Private.CoreLib/src/System/Runtime/InteropServices" / filename
        original = path.read_text(encoding="utf-8-sig")
        require(original.count(old) == 1, f"Unexpected upstream source {path}")
        modified = original.replace(old, new)
        (work / filename).write_bytes(modified.encode())
        sources[sources.index(path)] = work / filename
        rel = path.relative_to(src).as_posix()
        patch.extend(difflib.unified_diff(original.splitlines(True), modified.splitlines(True), "a/" + rel, "b/" + rel))
    path = work / "architecture.patch"
    path.write_bytes("".join(patch).encode())
    return sha(path)


def descriptor(msbuild, work, project, core, linker, windows, defines, exclusions):
    # Execute upstream's descriptor target against the VM headers, without building the VM.
    path = work / "ILLink.Descriptors.xml"
    props = dict(IntermediateOutputPath=str(work) + "/", Configuration="Release",
                 ILLinkDescriptorsXml=str(path), TargetsWindows=str(windows).lower(),
                 CoreLibSharedDir=str(core) + "/", ILLinkDirectory=str(project.parent / "src/ILLink") + "/",
                 ILLinkTasksAssembly=str(linker / "ILLink.Tasks.dll"), DefineConstants=";".join(defines))
    root = ET.Element("Project")
    group = ET.SubElement(root, "PropertyGroup")
    for k, v in props.items():
        ET.SubElement(group, k).text = v
    ET.SubElement(root, "Target", Name="ResolveProjectReferences")
    # The offline build uses the locked, host-compatible ILLink.Tasks.dll.
    # On Linux the standalone MSBuild task host can fail to connect (MSB4216);
    # use the same tasks in-process without changing their rooted inputs or XML.
    if os.name != "nt":
        for name in ("CombineLinkerXmlFiles", "CreateRuntimeRootILLinkDescriptorFile"):
            ET.SubElement(root, "UsingTask", TaskName=name,
                          AssemblyFile="$(ILLinkTasksAssembly)", Override="true")
    ET.SubElement(root, "Import", Project=str(project.parent / "CreateRuntimeRootILLinkDescriptorFile.targets"))
    proj = work / "descriptor.proj"
    ET.ElementTree(root).write(proj, encoding="utf-8")
    msbuild(work, "descriptor.log", proj, "-t:_CreateILLinkRuntimeRootDescriptorFile")
    tree = ET.parse(path)
    for name in exclusions:
        matches = [(group, node) for group in tree.iter("assembly") for node in group.findall("type")
                   if node.get("fullname") == name]
        require(len(matches) == 1, f"Missing or duplicate VM-only descriptor {name}")
        group, node = matches[0]
        group.remove(node)
    write_xml(path, tree.getroot())
    return path


def identity(work, metadata):
    # SemVer labels exclude underscores. Preserve the exact RID in metadata.
    version = f"11.0.1-windaot.coreclr.{metadata['Target'].replace('_', '-')}+{VMR}"
    path = work / "Identity.g.cs"
    path.write_bytes(('using System.Reflection;\n[assembly: AssemblyVersion("11.0.0.0")]\n'
                      '[assembly: AssemblyFileVersion("11.0.1.0")]\n[assembly: AssemblyConfiguration("Release")]\n'
                      '[assembly: AssemblyProduct("WindAOT CoreCLR CoreLib")]\n'
                      '[assembly: System.Runtime.Versioning.TargetFramework(".NETCoreApp,Version=v11.0")]\n'
                      f'[assembly: AssemblyInformationalVersion("{version}")]\n' +
                      "".join(f'[assembly: AssemblyMetadata("WindAOT.{k}", "{v}")]\n'
                              for k, v in metadata.items())).encode())
    config = work / "context.globalconfig"
    config.write_bytes((f"is_global = true\nbuild_property.InformationalVersion = {version}\n"
                        "build_property.TargetFramework = net11.0\nbuild_property.AllowUnsafeBlocks = true\n").encode())
    return path, config


def build(args):
    archive, host, linker, base = (p.resolve() for p in (args.runtime_source, args.dotnet_root, args.illink_dir, args.out))
    require(not any(base.is_relative_to(p) for p in (host, linker, HERE)), "Use a separate output directory")
    require(not any(any(c in str(p) for c in '",;=%\r\n') for p in (host, linker, base, HERE)),
            "Choose paths compatible with C# response files and MSBuild properties")
    dotnet = host / ("dotnet.exe" if os.name == "nt" else "dotnet")
    sdk = host / "sdk/11.0.101"
    roslyn = sdk / "Roslyn/bincore"
    pack = host / "packs/Microsoft.NETCore.App.Ref/11.0.1"
    ref = pack / "ref/net11.0"
    il = linker / "illink.dll"
    lock_data = (HERE / "toolchain.json").read_bytes()
    lock = json.loads(lock_data)
    host_id = "win-x64" if os.name == "nt" else "osx-arm64" if sys.platform == "darwin" else "linux-x64"
    for root, files in [(sdk, lock[host_id]), (linker, lock["linker"]), (pack, lock["refPack"][host_id])]:
        for name, expected in files.items():
            require(sha(root / name) == expected, f"Unexpected toolchain file: {root / name}")
    references = sorted(ref.glob("*.dll"), key=lambda p: p.name)
    require(inventory(ref, references) == lock["references"][host_id], "Unexpected .NET reference pack")
    base.mkdir(parents=True)
    src = base / "src"
    extract(archive, src, lock["archive"])
    libraries = src / "src/libraries"
    core = libraries / NAME / "src"
    project = src / "src/coreclr" / NAME / (NAME + ".csproj")
    shared = core / (NAME + ".Shared.projitems")
    tools = base / "tools"
    tools.mkdir()
    temp = base / "tmp"
    temp.mkdir()
    env = {k: v for k, v in os.environ.items() if k.upper() in
           ("SYSTEMROOT", "WINDIR", "SYSTEMDRIVE", "COMSPEC", "PATH", "PATHEXT", "HOME", "USERPROFILE", "LANG")}
    env.update(DOTNET_ROOT=str(host), DOTNET_HOST_PATH=str(dotnet), DOTNET_PROCESSOR_COUNT="2",
               DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true",
               DOTNET_CLI_HOME=str(temp), NUGET_PACKAGES=str(temp / "packages"), DOTNET_MULTILEVEL_LOOKUP="0",
               TMP=str(temp), TEMP=str(temp), TMPDIR=str(temp), MSBuildEnableWorkloadResolver="false")

    def run(folder, log, *command):
        with (folder / log).open("wb") as stream:
            result = subprocess.run([dotnet, "exec", "--fx-version", "11.0.1", *command], cwd=folder,
                                    env=env, stdout=stream, stderr=subprocess.STDOUT)
        if result.returncode:
            raise RuntimeError(f"Exit {result.returncode}, see {folder / log}")

    def msbuild(folder, log, proj, *opts):
        run(folder, log, sdk / "MSBuild.dll", proj, "-nologo", "-nr:false", "-m:1", "-noAutoResponse", *opts)

    def compile_cs(folder, name, opts):
        rsp = folder / (name + ".rsp")
        flags = ["-nostdlib+", "-nologo", "-langversion:preview", "-deterministic+", "-optimize+", "-unsafe+",
                 "-nullable:enable", "-utf8output", f"-pathmap:{src}=/_/runtime,{base}=/_/work,{HERE}=/_/test",
                 f"-out:{folder / name}.dll", *opts]
        rsp.write_bytes("".join(f'"{x}"\n' for x in flags).encode())
        run(folder, name + ".log", roslyn / "csc.dll", "-noconfig", "@" + str(rsp))

    refs = ["-r:" + str(dll) for dll in references]
    generators = sorted((libraries / NAME / "gen").glob("*.cs"), key=lambda p: p.name)
    generators.extend(libraries / "Common/src/System/Collections/Generic" / f
                      for f in ("ValueListBuilder.cs", "ValueListBuilder.Pop.cs"))
    helper = tools / "CoreLibTools.dll"
    cecil = tools / "Mono.Cecil.dll"
    shutil.copyfile(linker / cecil.name, cecil)
    compile_cs(tools, "CoreLibTools", ["-target:exe", *refs, f"-r:{cecil}", HERE / "CoreLibTools.cs"])
    write_json(tools / "CoreLibTools.runtimeconfig.json", {"runtimeOptions": {
        "tfm": "net11.0", "rollForward": "Disable", "framework": {"name": "Microsoft.NETCore.App", "version": "11.0.1"}}})
    run(tools, "resources.log", helper, "prepare", core / "Resources/Strings.resx", il)
    require(sha(tools / "identity.public.snk") == lock["publicKey"], "Unexpected CoreLib public key")
    compile_cs(tools, "CoreLibGenerators", ["-target:library", "-define:STABILIZE_PACKAGE_VERSION", *refs,
               f"-r:{roslyn / 'Microsoft.CodeAnalysis.dll'}", f"-r:{roslyn / 'Microsoft.CodeAnalysis.CSharp.dll'}",
               *generators])
    strings = tools / (NAME + ".Strings.resources")
    template = src / "eng/ILLink.Substitutions.Resources.template"
    library_roots = core / "ILLink/ILLink.Descriptors.LibraryBuild.xml"
    suppressions = core / "ILLink/ILLink.Suppressions.LibraryBuild.xml"
    analyzers = [tools / "CoreLibGenerators.dll", *(pack / "analyzers/dotnet/cs" / f"Microsoft.Interop.{n}.dll"
                 for n in ("SourceGeneration", "LibraryImportGenerator"))]
    for license_name in NOTICES:
        shutil.copyfile(src / license_name, base / license_name)

    for target in args.targets or TARGETS:
        platform = target.removeprefix("windaot-experimental-").split("-")[0]
        cpu = architecture_key(target)
        bits, name, number = ARCH[cpu]
        windows = platform == "win"
        android = platform == "android"
        osx = platform == "osx"
        apple_os = platform.removesuffix("simulator")
        overlay_os = apple_os in ("visionos", "watchos")
        ios = apple_os == "ios" or overlay_os
        mobile = ios or apple_os in ("tvos", "maccatalyst")
        linux = platform == "linux" or android
        big = cpu in BIG_ENDIAN
        metadata = dict(Target=target, PointerBits=bits, ByteOrder="big" if big else "little",
                        DataModel="ILP32" if bits == 32 else "LLP64" if windows else "LP64",
                        ArchitectureCode=number, RuntimeCommit=REV, VmrCommit=VMR)
        print(f"Evaluating {target} ({metadata['DataModel']} {metadata['ByteOrder']})", flush=True)
        work = base / "build" / target
        work.mkdir(parents=True)
        final = base / target
        # Match eng/RuntimeIdentifier.props. Android enables both OS conditions.
        props = dict(ImportDirectoryBuildProps=False, ImportDirectoryBuildTargets=False, NetCoreAppCurrent="net11.0",
                     TargetOS="windows" if windows else platform, TargetsWindows=windows, TargetsAndroid=android,
                     TargetsLinux=linux, TargetsOSX=osx, TargetsiOS=ios, TargetsiOSSimulator=platform == "iossimulator",
                     TargetsMacCatalyst=apple_os == "maccatalyst", TargetstvOS=apple_os == "tvos",
                     TargetstvOSSimulator=platform == "tvossimulator",
                     TargetsUnix=not windows, FeatureMono=False, FeatureDynamicCodeCompiled=not mobile,
                     Configuration="Release", Platform=cpu, TargetArchitecture=cpu, RuntimeFlavor="CoreCLR",
                     Is64Bit=bits == 64, IsBigEndian=big, LibrariesProjectRoot=str(libraries) + "/",
                     CoreClrProjectRoot=str(src / "src/coreclr") + "/", CoreLibSharedDir=str(core) + "/",
                     RuntimeBinDir=str(work) + "/", BaseIntermediateOutputPath=str(work / "obj") + "/")
        # AArch64 instructions with ILP32 pointers. Do not select the LP64
        # VM unwind context, 64-bit substitutions or 64-bit MethodTable layout.
        if cpu == "arm64_32":
            props["SupportsArmIntrinsics"] = True
        xml_names = ("Substitutions", "LinkAttributes")
        groups = ["Compile", "EmbeddedResource", "AdditionalFiles"] + ["ILLink" + key + "Xmls" for key in xml_names]
        msbuild(work, "plan.json", project, "-t:AddImplicitDefineConstants", "-getProperty:DefineConstants",
                "-getItem:" + ",".join(groups), *(f"-p:{key}={v}" for key, v in props.items()))
        plan = json.loads((work / "plan.json").read_bytes())
        items = {g: [Path(x["FullPath"]) for x in plan["Items"][g]] for g in groups}
        require(items["EmbeddedResource"] == [core / "Resources/Strings.resx"], "Unexpected embedded resources")
        inputs = [project, shared, library_roots, suppressions, *(src / p for p in EXTRA),
                  project.parent / "CreateRuntimeRootILLinkDescriptorFile.targets",
                  project.parent / "src/ILLink/ILLink.Descriptors.Shared.xml", core / "ILLink/ILLink.Descriptors.Shared.xml",
                  *generators, *(f for files in items.values() for f in files)]
        if windows:
            inputs.append(project.parent / "src/ILLink/ILLink.Descriptors.Windows.xml")
        digest = inventory(src, inputs)
        defines = plan["Properties"]["DefineConstants"].split(";")
        symbol = "TARGET_" + {"x64": "AMD64", "ppc64le": "POWERPC64",
                              "armv7k": "ARM", "arm64_32": "ARM64"}.get(cpu, cpu.upper())
        expected = {"TARGET_WINDOWS"} if windows else {"TARGET_UNIX"}
        if linux:
            expected.add("TARGET_LINUX")
        if osx or mobile:
            expected.update(("TARGET_APPLE", "TARGET_IOS" if ios else "TARGET_" + apple_os.upper()))
        if android:
            expected.add("TARGET_ANDROID")
        expected.add(f"TARGET_{bits}BIT")
        if cpu in CORECLR_CPU:
            expected.add(symbol)
        require({s for s in defines if s.startswith("TARGET_")} == expected and ("BIGENDIAN" in defines) == big
                and ("FEATURE_DYNAMIC_CODE_COMPILED" in defines) == (not mobile)
                and "CORECLR" in defines and "MONO" not in defines, f"Unexpected platform definitions {defines}")
        sources = items["Compile"]
        exclusions = () if cpu in CORECLR_CPU else VM_EH
        roots = () if cpu in CORECLR_CPU else VM_ROOTS
        if exclusions:
            defines.append(symbol)
            for path in exclusions:
                sources.remove(src / path)
        patch = overlay(src, sources, work, symbol, name, number) if needs_overlay(cpu) else None
        if overlay_os:
            defines[defines.index("TARGET_IOS")] = "TARGET_" + apple_os.upper()
            apple_patch = apple_overlay(src, sources, work, apple_os)
        assembly, config = identity(work, metadata)
        resources = [strings, descriptor(msbuild, work, project, core, linker, windows, defines, roots)]
        for key in xml_names:
            root = ET.Element("linker")
            for xml in items["ILLink" + key + "Xmls"]:
                root.extend(ET.parse(xml).getroot())
            if key == "Substitutions":
                root.extend(ET.fromstring(template.read_text(encoding="utf-8").replace("{AssemblyName}", NAME)
                                          .replace("{StringResourcesName}", strings.stem)))
            path = work / f"ILLink.{key}.xml"
            write_xml(path, root)
            resources.append(path)
        print(f"Compiling {target} from {len(sources)} CoreCLR CoreLib files", flush=True)
        compile_cs(work, NAME, ["-features:runtime-async=on", "-target:library", "-platform:anycpu",
                   "-runtimeMetadataVersion:v4.0.30319", "-delaysign+", f"-keyfile:{tools / 'identity.public.snk'}",
                   "-define:" + ";".join(defines), "-nowarn:0419,0649,9368,0618,0067,8500", f"-analyzerconfig:{config}",
                   *(f"-analyzer:{p}" for p in analyzers), *(f"-additionalfile:{p}" for p in items["AdditionalFiles"]),
                   *(f"-resource:{p},{p.name},public" for p in resources), tools / "SR.g.cs", assembly, *sources])
        stage = work / "stage"
        run(work, "link.log", il, "-a", NAME, "library", "-reference", work / DLL, "-out", stage,
            "--ignore-link-attributes", "true", "--skip-unresolved", "true", "--trim-mode", "skip",
            "--action", "skip", "--action", "link", NAME, "-x", library_roots, "--link-attributes", suppressions,
            "--deterministic")
        run(stage, "audit.log", helper, "audit", stage / DLL, target, platform, name, str(number), str(bits),
            metadata["ByteOrder"], metadata["DataModel"])
        record = dict(target=target, version="11.0.1", runtimeCommit=REV, vmrCommit=VMR, sdk="11.0.101",
                      sourceArchiveSha256=lock["archive"], sourcesSha256=digest, defines=defines,
                      toolchainSha256=hashlib.sha256(lock_data).hexdigest(), delaySigned=True, excludedSources=exclusions,
                      excludedDescriptorRoots=roots, patchSha256=patch, rawSha256=sha(work / DLL),
                      sha256=sha(stage / DLL), auditSha256=sha(stage / "audit.json"))
        if overlay_os:
            record["applePatchSha256"] = apple_patch
        write_json(stage / "corelib.json", record)
        stage.rename(final)
        print(target, record["sha256"], flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for option in ("runtime-source", "dotnet-root", "illink-dir", "out"):
        parser.add_argument("--" + option, type=Path, required=True)
    targets = parser.add_mutually_exclusive_group(required=True)
    targets.add_argument("--all", action="store_true")
    targets.add_argument("--targets", nargs="+", choices=TARGETS)
    args = parser.parse_args()
    if args.targets and len(args.targets) != len(set(args.targets)):
        parser.error("Duplicate target")
    build(args)
