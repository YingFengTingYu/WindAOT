"""Build private Android Mono CoreLib IL. RISC-V is opt-in and uses upstream platform selection."""
import argparse
import difflib
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import xml.etree.ElementTree as ET

HERE = Path(__file__).resolve().parent
REV = "ee358105ac01d75539f3b08a5afd8230664af4ff"
VMR = "d203efbcc95e6e682202de9bfe890a1bfd20a3f9"
NAME = "System.Private.CoreLib"
# Private identifiers. None is a Microsoft RID or an official Architecture value.
TARGETS = {
    "armeabi": ("armv5te", 32, "WindArmV5TE", 100, "ARMv5TE AAPCS", "soft"),
    "mips": ("mipsel", 32, "WindMipsO32", 101, "MIPS32r1 O32", "hard"),
    "mips64": ("mips64el", 64, "WindMipsN64", 102, "MIPS64r6 N64 NaN2008", "hard"),
}
# Keep TARGETS as the legacy overlay and the default for the r16b tools.
PACK_TARGETS = {**TARGETS, "riscv64": ("riscv64", 64, "RiscV64", 9, "RV64GC LP64D", "hard")}
# SHA-256 over sorted repository paths and their LF-normalized content digests.
INPUTS = {
    32: "83eea0c566a7663e448e7fefead147ac7c0bf81e753f93d51ef406ef18235b10",
    64: "e99f052959ed6ba84b7c9f0944f737bf7e549f65b6944f11d500051d5ab98bb2",
}


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def source_digest(src, files):
    h = hashlib.sha256()
    paths = sorted(set(f.resolve().relative_to(src).as_posix() for f in files))
    for p in paths:
        data = (src / p).read_bytes().replace(b"\r\n", b"\n")
        h.update((p + "\0").encode() + hashlib.sha256(data).digest())
    return h.hexdigest()


def write_json(path, data):
    path.write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def overlay(src, sources, out):
    # Only the enum and the process CPU selection differ from upstream sources.
    code = "\n".join(f"        {name} = {value}," for _, _, name, value, _, _ in TARGETS.values())
    branches = "".join(("#if" if i == 0 else "#elif") +
                       f" TARGET_{cpu.upper()}\n            => Architecture.{name}\n"
                       for i, (cpu, _, name, *_) in enumerate(TARGETS.values()))
    changes = {
        "Architecture.cs": ("        RiscV64,", "        RiscV64,\n        // WindAOT experimental values\n" + code),
        "RuntimeInformation.cs": ("#if TARGET_X86", branches + "#elif TARGET_X86"),
    }
    patch = []
    for file, (old, new) in changes.items():
        path = src / "src/libraries/System.Private.CoreLib/src/System/Runtime/InteropServices" / file
        original = path.read_text(encoding="utf-8-sig")
        if original.count(old) != 1:
            raise ValueError(f"Unexpected upstream source {path}")
        modified = original.replace(old, new)
        (out / file).write_text(modified, encoding="utf-8")
        sources[sources.index(path)] = out / file
        rel = path.relative_to(src).as_posix()
        patch.extend(difflib.unified_diff(original.splitlines(True), modified.splitlines(True), "a/" + rel, "b/" + rel))
    (out / "historical.patch").write_bytes("".join(patch).encode())


def build(args):
    src, host, linker, base = (p.resolve() for p in (args.runtime_source, args.dotnet_root, args.illink_dir, args.out))
    if any(base.is_relative_to(p) for p in (src, host, linker)):
        raise ValueError("Use a new output directory outside the source tree and tool installations")
    if any(any(c in str(p) for c in '",;=%\r\n') for p in (src, host, linker, base, HERE)):
        raise ValueError("Choose paths compatible with C# response files and MSBuild properties")
    dotnet = host / ("dotnet.exe" if os.name == "nt" else "dotnet")
    sdk = host / "sdk/11.0.101"
    roslyn = sdk / "Roslyn/bincore"
    pack = host / "packs/Microsoft.NETCore.App.Ref/11.0.1"
    ref = pack / "ref/net11.0"
    libraries = src / "src/libraries"
    core = libraries / NAME / "src"
    project = src / "src/mono" / NAME / (NAME + ".csproj")
    shared = core / (NAME + ".Shared.projitems")
    if source_digest(src, [project, shared]) != "f9b20b355b30db0c05475c8e121f0a063bf5bc78b9c150238619d58c998290ce":
        raise ValueError(f"Expected dotnet/runtime {REV}")
    il = linker / "illink.dll"
    if sha(il) != "b1f338e117031f53e7e1a3f4dc436a316e95de7418c1b7fc701426d4910375ed":
        raise ValueError("Expected Microsoft.NET.ILLink.Tasks 11.0.1 tools/net")
    base.mkdir(parents=True)
    tools = base / "tools"
    tools.mkdir()
    temp = base / "tmp"
    temp.mkdir()
    env = dict(os.environ, DOTNET_ROOT=str(host), DOTNET_PROCESSOR_COUNT="2", DOTNET_NOLOGO="1",
               DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true",
               DOTNET_CLI_HOME=str(temp), NUGET_PACKAGES=str(temp / "packages"), DOTNET_MULTILEVEL_LOOKUP="0",
               TMP=str(temp), TEMP=str(temp), TMPDIR=str(temp), PYTHONDONTWRITEBYTECODE="1")

    def run(folder, log, *command):
        with (folder / log).open("wb") as stream:
            result = subprocess.run([dotnet, *command], cwd=folder, env=env, stdout=stream, stderr=subprocess.STDOUT)
        if result.returncode:
            raise RuntimeError(f"Exit {result.returncode}, see {folder / log}")

    def compile_cs(folder, name, opts):
        rsp = folder / (name + ".rsp")
        flags = ["-nostdlib+", "-nologo", "-langversion:preview", "-deterministic+", "-optimize+", "-unsafe+",
                 "-nullable:enable", "-utf8output", "-parallel-", f"-pathmap:{src}=/_/runtime,{base}=/_/work,{HERE}=/_/test",
                 f"-out:{folder / name}.dll", *opts]
        rsp.write_text("".join(f'"{x}"\n' for x in flags), encoding="utf-8")
        run(folder, name + ".log", roslyn / "csc.dll", "-noconfig", "@" + str(rsp))

    refs = ["-r:" + str(dll) for dll in sorted(ref.glob("*.dll"))]
    generators = sorted((libraries / NAME / "gen").glob("*.cs"))
    generators.extend(libraries / "Common/src/System/Collections/Generic" / f
                      for f in ("ValueListBuilder.cs", "ValueListBuilder.Pop.cs"))
    helper = tools / "CoreLibTools.dll"
    cecil = tools / "Mono.Cecil.dll"
    shutil.copyfile(linker / cecil.name, cecil)
    compile_cs(tools, "CoreLibTools", ["-target:exe", *refs, f"-r:{cecil}", HERE / "CoreLibTools.cs"])
    write_json(tools / "CoreLibTools.runtimeconfig.json", {"runtimeOptions": {
        "tfm": "net11.0", "rollForward": "Disable", "framework": {"name": "Microsoft.NETCore.App", "version": "11.0.1"}}})
    run(tools, "resources.log", helper, "prepare", core / "Resources/Strings.resx", il)
    strings = tools / (NAME + ".Strings.resources")
    template = src / "eng/ILLink.Substitutions.Resources.template"
    library_roots = core / "ILLink/ILLink.Descriptors.LibraryBuild.xml"
    suppressions = core / "ILLink/ILLink.Suppressions.LibraryBuild.xml"
    probe_refs = [f"-r:{ref / ('System.' + n + '.dll')}" for n in
                  ("Runtime", "Console", "Runtime.Intrinsics", "Runtime.InteropServices", "Threading")]
    probes = {}
    if any(abi in TARGETS for abi in args.abi):
        probes["probe"] = "LegacyAbiProbe"
    if "riscv64" in args.abi:
        probes["riscv64Probe"] = "RiscV64AbiProbe"
    for probe in probes.values():
        compile_cs(base, probe, ["-target:exe", *probe_refs, HERE / (probe + ".cs")])
    records = []
    for abi in args.abi:
        cpu, bits, name, number, isa, fp = PACK_TARGETS[abi]
        print(f"Evaluating {abi} ({bits}-bit little-endian)", flush=True)
        final = base / abi
        work = final / "build"
        work.mkdir(parents=True)
        # Match eng/RuntimeIdentifier.props. Android enables both OS conditions.
        props = dict(ImportDirectoryBuildProps="false", ImportDirectoryBuildTargets="false", NetCoreAppCurrent="net11.0",
                     TargetOS="android", TargetsAndroid="true", TargetsLinux="true", TargetsUnix="true", FeatureMono="true",
                     Configuration="Release", Platform=cpu, TargetArchitecture=cpu, RuntimeFlavor="Mono",
                     Is64Bit=str(bits == 64).lower(), IsBigEndian="false", LibrariesProjectRoot=str(libraries) + "/",
                     CoreClrProjectRoot=str(src / "src/coreclr") + "/", CoreLibSharedDir=str(core) + "/",
                     RuntimeBinDir=str(work) + "/", BaseIntermediateOutputPath=str(work / "obj") + "/")
        xml_names = ("Descriptors", "Substitutions", "LinkAttributes")
        groups = ["Compile", "EmbeddedResource", "AdditionalFiles"] + ["ILLink" + key + "Xmls" for key in xml_names]
        run(work, "plan.json", sdk / "MSBuild.dll", project, "-nologo", "-nr:false", "-m:1", "-noAutoResponse",
            "-t:AddImplicitDefineConstants", "-getProperty:DefineConstants,TargetOS,TargetArchitecture,Is64Bit",
            "-getItem:" + ",".join(groups), *(f"-p:{key}={v}" for key, v in props.items()))
        plan = json.loads((work / "plan.json").read_text(encoding="utf-8-sig"))
        items = {g: [Path(x["FullPath"]) for x in plan["Items"][g]] for g in groups}
        inputs = [project, shared, library_roots, suppressions, template, src / "eng/illink.targets",
                  src / "eng/RuntimeIdentifier.props", *generators, *(f for files in items.values() for f in files)]
        digest = source_digest(src, inputs)
        if digest != INPUTS[bits]:
            raise ValueError(f"{abi} source set differs from {REV}, got {digest}")
        defines = plan["Properties"]["DefineConstants"].split(";")
        expected = {"TARGET_UNIX", "TARGET_LINUX", "TARGET_ANDROID", f"TARGET_{bits}BIT"}
        if abi == "riscv64":
            # The pinned Mono project must select the CPU itself.
            expected.add("TARGET_RISCV64")
        if {s for s in defines if s.startswith("TARGET_")} != expected or "BIGENDIAN" in defines:
            raise ValueError(f"Unexpected platform definitions {defines}")
        if not records:
            compile_cs(tools, "CoreLibGenerators", ["-target:library", "-define:STABILIZE_PACKAGE_VERSION", *refs,
                       f"-r:{roslyn / 'Microsoft.CodeAnalysis.dll'}", f"-r:{roslyn / 'Microsoft.CodeAnalysis.CSharp.dll'}",
                       *generators])
        sources = items["Compile"]
        patch = None
        if abi in TARGETS:
            defines.append("TARGET_" + cpu.upper())
            overlay(src, sources, work)
            patch = sha(work / "historical.patch")
        version = f"11.0.1-windaot.experimental.{abi}+{VMR}"
        metadata = dict(Experimental="true", RuntimeIdentifier=f"windaot-experimental-android-{abi}", AndroidABI=abi,
                        PointerBits=bits, ByteOrder="little", ISA=isa, FloatABI=fp, Architecture=name,
                        ArchitectureCode=number, RuntimeCommit=REV, VmrCommit=VMR)
        identity = work / "Identity.g.cs"
        identity.write_text('using System.Reflection;\n[assembly: AssemblyVersion("11.0.0.0")]\n'
                            '[assembly: AssemblyFileVersion("11.0.1.0")]\n[assembly: AssemblyConfiguration("Release")]\n'
                            '[assembly: AssemblyProduct("WindAOT experimental Mono CoreLib")]\n'
                            '[assembly: System.Runtime.Versioning.TargetFramework(".NETCoreApp,Version=v11.0")]\n'
                            f'[assembly: AssemblyInformationalVersion("{version}")]\n' +
                            "".join(f'[assembly: AssemblyMetadata("WindAOT.{k}", "{v}")]\n'
                                    for k, v in metadata.items()), encoding="utf-8")
        config = work / "context.globalconfig"
        config.write_text(f"is_global = true\nbuild_property.InformationalVersion = {version}\n"
                          "build_property.TargetFramework = net11.0\nbuild_property.AllowUnsafeBlocks = true\n")
        resources = [strings]
        for key in xml_names:
            root = ET.Element("linker")
            for xml in items["ILLink" + key + "Xmls"]:
                root.extend(ET.parse(xml).getroot())
            if key == "Substitutions":
                root.extend(ET.fromstring(template.read_text().replace("{AssemblyName}", NAME)
                                          .replace("{StringResourcesName}", strings.stem)))
            path = work / f"ILLink.{key}.xml"
            ET.ElementTree(root).write(path, encoding="utf-8")
            resources.append(path)
        analyzers = [tools / "CoreLibGenerators.dll", *(pack / "analyzers/dotnet/cs" / f"Microsoft.Interop.{n}.dll"
                     for n in ("SourceGeneration", "LibraryImportGenerator"))]
        print(f"Compiling {abi} from {len(sources)} Mono CoreLib files", flush=True)
        compile_cs(work, NAME, ["-target:library", "-platform:anycpu", "-runtimeMetadataVersion:v4.0.30319",
                   "-delaysign+", f"-keyfile:{tools / 'identity.public.snk'}", "-define:" + ";".join(defines),
                   "-nowarn:0419,0649,9368,0618,0067", f"-analyzerconfig:{config}",
                   *(f"-analyzer:{p}" for p in analyzers), *(f"-additionalfile:{p}" for p in items["AdditionalFiles"]),
                   *(f"-resource:{p},{p.name},public" for p in resources), tools / "SR.g.cs", identity, *sources])
        dll = NAME + ".dll"
        # Match the upstream library build, retaining all warnings in link.log.
        run(work, "link.log", il, "-a", NAME, "library", "-reference", work / dll, "-out", final,
            "--ignore-link-attributes", "true", "--skip-unresolved", "true", "--trim-mode", "skip",
            "--action", "skip", "--action", "link", NAME, "-x", library_roots, "--link-attributes", suppressions,
            "--deterministic")
        run(final, "audit.log", helper, "audit", final / dll, abi, str(number), str(bits // 8))
        records.append(dict(abi=abi, sources=digest, patch=patch, defines=defines,
                            raw=sha(work / dll), sha256=sha(final / dll), imports=sha(final / "imports.txt"),
                            audit=sha(final / "audit.json")))
        print(abi, records[-1]["sha256"], flush=True)
    for license_name in ["LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"]:
        shutil.copyfile(src / license_name, base / license_name)
    write_json(base / "experimental.json", dict(runtime=REV, vmr=VMR, delaySigned=True, sdk="11.0.101",
               compiler=sha(roslyn / "csc.dll"), illink=sha(il), targets=records,
               **{key: sha(base / (name + ".dll")) for key, name in probes.items()}))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for option in ("runtime-source", "dotnet-root", "illink-dir", "out"):
        parser.add_argument("--" + option, type=Path, required=True)
    parser.add_argument("--abi", nargs="+", choices=PACK_TARGETS, default=list(TARGETS))
    build(parser.parse_args())
