"""Offline System.Runtime.Numerics candidates. Writes only to a fresh lab directory."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
import xml.etree.ElementTree as ET

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "CoreLib"))
from build import PACK_TARGETS, REV, VMR, TARGETS, sha, source_digest, write_json

NAME = "System.Runtime.Numerics"
CORE = "System.Private.CoreLib.dll"
VERSION = "11.0.1"
INPUTS = "33c447b457c258bb53d824162f48919f26d429ccd0fd66a2083b1261f112e12a"
# Exact signed Android Mono controls, ordered with the MONO source variant first.
CONTROLS = {
    "android-x86": "6915257df6ef8fe48b8392ceb3bcdf4d7da625bd1e5da66412abf7afd9cc05a4",
    "android-arm": "9a61a51035e8fe801d27c516e7217fd53c80bda543953aef8e6e891acc39c1a6",
    "android-arm64": "447a189cdf12fe2b48427d9f1564f1d44b9325c25acb14269707002d1819109a",
    "android-x64": "799b279c0837f98eed524a26c77d7bcd3a684ec1eb3fe1d5d72f35c7141b0af1",
}
LIB = "src/libraries/"
PROJECT = LIB + NAME + "/src/"
COMMON = LIB + "Common/src/"
SHARED = LIB + "System.Private.CoreLib/src/"
NOTICES = ["LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"]


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def inputs(src, out):
    if src.is_file():
        # Read the small source subset only. Never unpack archive links or arbitrary paths.
        require(sha(src) == "ff91e86727a1ce1cf744b25797ef7ae2046dc4c652ff8211647022d1e254fa86",
                f"Expected the runtime-{REV} source tar.gz, or use a source directory")
        dest = out / "sources"
        extra = [COMMON + path for path in ("SkipLocalsInit.cs", "System/SR.cs", "System/Text/ValueStringBuilder_1.cs",
                 "System/Collections/Generic/ValueListBuilder.cs", "System/Number.Formatting.Common.cs",
                 "System/Number.NumberBuffer.cs", "System/Number.Parsing.Common.cs")]
        extra.extend([SHARED + "System/Buffers/Text/FormattingHelpers.CountDigits.cs",
                      SHARED + "System/Numerics/BigIntegerCalculator.Shared.cs"])
        with tarfile.open(src, "r:gz") as archive:
            for entry in archive:
                path = entry.name.removeprefix("runtime-" + REV + "/")
                if not entry.isfile() or not (path.startswith(PROJECT) or path in extra or path in NOTICES):
                    continue
                file = (dest / path).resolve()
                require(file.is_relative_to(dest), path)
                file.parent.mkdir(parents=True, exist_ok=True)
                with file.open("xb") as stream:
                    shutil.copyfileobj(archive.extractfile(entry), stream)
        src = dest
    project = src / PROJECT / (NAME + ".csproj")
    resx = project.parent / "Resources/Strings.resx"
    files = []
    for item in ET.parse(project).iter("Compile"):
        rel = item.attrib["Include"].replace("\\", "/")
        for macro, directory in [("$(CoreLibSharedDir)", SHARED), ("$(CommonPath)", COMMON)]:
            if rel.startswith(macro):
                file = src / directory / rel[len(macro):]
                break
        else:
            file = project.parent / rel
        files.append(file)
    files.extend([src / COMMON / "System/SR.cs", src / COMMON / "SkipLocalsInit.cs"])
    notices = [src / name for name in NOTICES]
    require(len(files) == 26 and source_digest(src, [project, resx, *files, *notices]) == INPUTS,
            f"Expected dotnet/runtime {REV} sources")
    for file in notices:
        shutil.copyfile(file, out / file.name)
    return src, files, resx


def build(args):
    host, linker, frameworks, src, out = (p.resolve() for p in (
        args.dotnet_root, args.illink_dir, args.frameworks, args.runtime_source, args.out))
    packs = (args.packs or host / "packs").resolve()
    for base in (host, linker, frameworks, src, packs, HERE):
        require(not out.is_relative_to(base), "Keep the output outside the inputs")
        require(not any(c in str(base) + str(out) for c in '",;=\r\n'), "Choose paths compatible with csc response files")
    dotnet = host / ("dotnet.exe" if os.name == "nt" else "dotnet")
    compiler = host / "sdk/11.0.101/Roslyn/bincore/csc.dll"
    il = linker / "illink.dll"
    cecil = linker / "Mono.Cecil.dll"
    require(sha(compiler) == "92fb38c7fb870452872733c4a52e99bc8541a31645db47966b3f7d3533c78cb5", "Expected SDK 11.0.101")
    require(sha(il) == "b1f338e117031f53e7e1a3f4dc436a316e95de7418c1b7fc701426d4910375ed" and
            sha(cecil) == "424817707aeb05e07bd9291218ea1969562c759d0213dcbac29af860c1a718f2", "Expected ILLink 11.0.1")
    controls = []
    for rid, digest in CONTROLS.items():
        file = packs / ("Microsoft.NETCore.App.Runtime.Mono." + rid) / VERSION / "runtimes" / rid / "lib/net11.0" / (NAME + ".dll")
        require(sha(file) == digest, f"Wrong {rid} Numerics implementation")
        controls.append(file)
    out.mkdir(parents=True)
    src, files, resx = inputs(src, out)
    tools = out / "tools"
    tools.mkdir()
    env = dict(os.environ, DOTNET_ROOT=str(host), DOTNET_CLI_HOME=str(tools), DOTNET_PROCESSOR_COUNT="2",
               DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1", DOTNET_MULTILEVEL_LOOKUP="0",
               TMP=str(tools), TEMP=str(tools), TMPDIR=str(tools))

    def run(folder, log, *argv):
        with (folder / log).open("wb") as stream:
            done = subprocess.run([dotnet, *argv], cwd=folder, env=env, stdout=stream, stderr=subprocess.STDOUT)
        if done.returncode:
            raise RuntimeError(f"Exit {done.returncode}, see {folder / log}")

    def compile_cs(folder, name, *flags):
        response = folder / (name + ".rsp")
        options = ["-nologo", "-nostdlib+", "-optimize+", "-deterministic+", "-parallel-", "-nullable:enable",
                   "-langversion:preview", "-utf8output", f"-out:{name}.dll",
                   f"-pathmap:{src}=/_/runtime,{out}=/_/work,{HERE}=/_/test", *flags]
        response.write_text("".join(f'"{arg}"\n' for arg in options), encoding="utf-8")
        run(folder, name + ".log", compiler, "-noconfig", "@" + str(response))
        return folder / (name + ".dll")

    config = {"runtimeOptions": {"tfm": "net11.0", "rollForward": "Disable",
              "framework": {"name": "Microsoft.NETCore.App", "version": VERSION}}}
    shutil.copyfile(cecil, tools / cecil.name)
    references = host / "packs/Microsoft.NETCore.App.Ref" / VERSION / "ref/net11.0"
    refs = ["-r:" + str(p) for p in sorted(references.glob("*.dll"))]
    for path in [HERE / "NumericsTools.cs", HERE.parent / "CoreLib/CoreLibTools.cs"]:
        compile_cs(tools, path.stem, *refs, "-r:Mono.Cecil.dll", path)
        write_json(tools / (path.stem + ".runtimeconfig.json"), config)
    helper = tools / "NumericsTools.dll"
    run(tools, "prepare.log", helper, "prepare", resx, *controls)
    probe = compile_cs(out, "IntegerProbe", *(f"-r:{references / ('System.' + n + '.dll')}"
                       for n in ("Runtime", "Runtime.Numerics", "Console")), HERE / "IntegerProbe.cs")
    write_json(out / "IntegerProbe.runtimeconfig.json", config)
    run(out, "host.txt", probe)
    run(out, "control.txt", helper, "execute", controls[0], probe)
    expected = (out / "host.txt").read_bytes()
    require((out / "control.txt").read_bytes() == expected, "Official Mono and CoreCLR host checks disagree")

    records = []
    for abi in ([args.abi] if args.abi else TARGETS):
        cpu, bits, arch, number, isa, fp = PACK_TARGETS[abi]
        rid = "windaot-experimental-android-" + abi
        framework = frameworks / abi / "framework"
        core = framework / CORE
        meta = json.loads((framework / "windaot-pack.json").read_bytes())
        fields = dict(schemaVersion=1, version=VERSION, targetOS="android", abi=abi, runtimeIdentifier=rid,
                      pointerBits=bits, byteOrder="little", architectureCode=number, isa=isa, floatAbi=fp,
                      runtimeCommit=REV, vmrCommit=VMR, coreLibDelaySigned=True)
        require(all(meta.get(k) == v for k, v in fields.items()) and sha(core) == meta["files"][CORE],
                f"Unexpected CoreLib manifest for {abi}")
        final = out / abi
        work = final / "build"
        work.mkdir(parents=True)
        run(work, "core.log", tools / "CoreLibTools.dll", "audit", core, abi, str(number), str(bits // 8))
        facts = json.loads((work / "audit.json").read_bytes())["metadata"]
        identity = dict(AndroidABI=abi, Architecture=arch, ArchitectureCode=number, PointerBits=bits,
                        ByteOrder="little", ISA=isa, FloatABI=fp, RuntimeIdentifier=rid, RuntimeCommit=REV, VmrCommit=VMR)
        require(all(facts["WindAOT." + k] == str(v) for k, v in identity.items()), "Incorrect CoreLib target")
        identity["CoreLibSHA256"] = sha(core)
        identity["Experimental"] = "true"
        attributes = work / "Identity.g.cs"
        attributes.write_text('using System.Reflection;\n[assembly: AssemblyVersion("11.0.0.0")]\n'
                              '[assembly: AssemblyFileVersion("11.0.1.0")]\n[assembly: System.CLSCompliant(true)]\n'
                              '[assembly: System.Resources.NeutralResourcesLanguage("en-US")]\n'
                              '[assembly: System.Runtime.Versioning.TargetFramework(".NETCoreApp,Version=v11.0")]\n'
                              '[assembly: AssemblyProduct("WindAOT experimental Mono Numerics")]\n' +
                              "".join(f'[assembly: AssemblyMetadata("WindAOT.{k}", "{v}")]\n'
                                      for k, v in identity.items()), encoding="utf-8")
        defines = ["MONO", "NET", "NET11_0", "TARGET_ANDROID", "TARGET_UNIX",
                   f"TARGET_{bits}BIT", "TARGET_" + cpu.upper()]
        resources = ["FxResources.System.Runtime.Numerics.SR.resources", "ILLink.Substitutions.xml"]
        raw = compile_cs(work, NAME, "-target:library", "-platform:anycpu", "-unsafe+", "-features:nullablePublicOnly",
                         "-delaysign+", f"-keyfile:{tools / 'identity.public.snk'}", "-define:" + ";".join(defines),
                         f"-r:{core}", *(f"-resource:{tools / key},{key},public" for key in resources),
                         *files, tools / "SR.g.cs", attributes)
        # Keep all original branches. In particular, do not specialize at the
        # library boundary using constants from this ABI's concrete CoreLib.
        run(work, "link.log", il, "-a", NAME, "library", "-reference", raw, "-reference", core, "-out", final,
            "--ignore-link-attributes", "true", "--disable-opt", "ipconstprop", "--trim-mode", "skip",
            "--action", "skip", "--action", "link", NAME, "--deterministic")
        dll = final / raw.name
        run(final, "audit.json", helper, "audit", controls[0], core, dll, sha(core))
        run(final, "host.txt", helper, "execute", dll, probe)
        require((final / "host.txt").read_bytes() == expected, f"Host semantic mismatch for {abi}")
        records.append(dict(**fields, core=sha(core), defines=defines, raw=sha(raw), sha256=sha(dll),
                            audit=sha(final / "audit.json")))
        print(abi, sha(dll))
    write_json(out / "numerics.json", dict(runtime=REV, vmr=VMR, sources=INPUTS, controls=CONTROLS, delaySigned=True,
               compiler=sha(compiler), linker=sha(il), probe=sha(probe), hostOutput=sha(out / "host.txt"), targets=records))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for option in ("dotnet-root", "illink-dir", "frameworks", "runtime-source", "out"):
        parser.add_argument("--" + option, type=Path, required=True)
    parser.add_argument("--packs", type=Path)
    parser.add_argument("--abi", choices=PACK_TARGETS)
    build(parser.parse_args())
