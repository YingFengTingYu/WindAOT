#!/usr/bin/env python3
"""Reproduce the upstream SingleFileTestRunner pilot, without changing runner/test source.

Uses a candidate xUnit v2 runner dependency set, paired with the pinned assertion
package from pilot.py. Exact upstream Arcade dependency resolution is a separate
step. XML tests discovered by the runner, not exit status alone, are the denominator.
"""
import argparse
import json
from pathlib import Path
import tarfile
from xml.etree import ElementTree as ET
from zipfile import ZipFile
from pilot import HERE, MANIFEST, checked, invoke

CONFIG = json.loads((HERE / "official-runner.json").read_text(encoding="utf-8"))


def stage(source, packages, assertion_packages, work, invariant):
    src, deps = work / "src", work / "deps"
    src.mkdir(parents=True)
    deps.mkdir()
    (work / "empty-feed").mkdir()
    entries = {**CONFIG["files"], **{item["path"]: item["sha256"] for item in MANIFEST["sources"]}}
    if source.is_dir():
        blobs = {p: (source / p).read_bytes() for p in entries}
    else:
        blobs = {}
        with tarfile.open(source, "r|*") as archive:
            for m in archive:
                path = m.name.partition("/")[2]
                if m.isfile() and path in entries:
                    blobs[path] = archive.extractfile(m).read()
    for path, sha in entries.items():
        # Keep the upstream .targets and descriptors as inert, original data.
        dest = (src if path.endswith(".cs") else work / "upstream") / Path(path).name
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(checked(blobs[path], sha, path))
    references = []
    pack_list = [(packages, p) for p in CONFIG["packages"]]
    pack_list.append((assertion_packages, MANIFEST["packages"][0]))
    for root, package in pack_list:
        file = root / package["name"]
        checked(file.read_bytes(), package["sha256"], file.name)
        with ZipFile(file) as z:
            name = Path(package["entry"]).name
            (deps / name).write_bytes(z.read(package["entry"]))
        references.append(f'<Reference Include="{Path(name).stem}"><HintPath>../deps/{name}</HintPath></Reference>')
    project = '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework><InvariantGlobalization>' + str(invariant).lower() + '</InvariantGlobalization><ImplicitUsings>enable</ImplicitUsings><DefineConstants>SINGLE_FILE_TEST_RUNNER</DefineConstants></PropertyGroup><ItemGroup>' + "".join(references) + '</ItemGroup></Project>\n'
    (src / "OfficialBclRunner.csproj").write_text(project, encoding="utf-8")


def preserve_test_types(path):
    """Match the upstream partial-trimming intent for the selected test classes.

    Reflection roots retain type/metadata, not necessarily executable bodies.
    Preserve each staged test class's methods and constructors, without changing
    the upstream runner or test source/assertions. Discovery still runs normally.
    """
    linker = ET.Element("linker")
    assembly = ET.SubElement(linker, "assembly", fullname="OfficialBclRunner")
    for name in sorted({c["type"] for c in MANIFEST["cases"]}):
        ET.SubElement(assembly, "type", fullname=name, preserve="all")
    # xUnit resolves the discoverer named by TheoryAttribute through reflection.
    # NativeAOT's upstream descriptor roots FactDiscoverer but WindAOT's
    # conservative analysis does not retain the string-named TheoryDiscoverer.
    execution = ET.SubElement(linker, "assembly", fullname="xunit.execution.dotnet")
    ET.SubElement(execution, "type", fullname="Xunit.Sdk.TheoryDiscoverer", preserve="all")
    ET.indent(linker)
    ET.ElementTree(linker).write(path, encoding="utf-8", xml_declaration=True)


def read_xml(path):
    if not path.is_file():
        return {"xml_present": False, "cases": []}
    root = ET.parse(path).getroot()
    cases = [{"name": t.get("name"), "result": t.get("result")} for t in root.findall(".//test")]
    counts = {status: sum(t["result"] == status for t in cases) for status in ("Pass", "Fail", "Skip")}
    expected = {f'{c["type"]}.{c["id"]}' for c in MANIFEST["cases"]}
    seen = {c["name"] for c in cases}
    return {"xml_present": True, "cases": cases, "counts": counts,
            "expected_facts": len(expected), "missing": sorted(expected - seen),
            "unexpected": sorted(seen - expected), "errors": sum(int(a.get("errors", "0")) for a in ([root] if root.tag == "assembly" else root.findall(".//assembly")))}


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--source", type=Path, required=True)
    p.add_argument("--packages", type=Path, required=True)
    p.add_argument("--assert-packages", type=Path, required=True)
    p.add_argument("--work", type=Path, required=True)
    p.add_argument("--dotnet", default="dotnet")
    p.add_argument("--tool", type=Path)
    p.add_argument("--runtime-pack", type=Path)
    p.add_argument("--jobs", type=int, default=2)
    p.add_argument("--invariant", action="store_true")
    p.add_argument("--stage-only", action="store_true")
    a = p.parse_args()
    work = a.work.resolve()
    if work.exists():
        raise ValueError(f"work directory must not exist: {work}")
    stage(a.source, a.packages, a.assert_packages, work, a.invariant)
    report = {"schema": 1, "upstream_revision": CONFIG["revision"], "adapter": "upstream-unmodified-single-file-runner", "runner_package_note": CONFIG["dependency_note"], "invariant": a.invariant}
    def save():
        (work / "report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    save()
    if a.stage_only:
        return
    report["managed_build"] = invoke([a.dotnet, "build", work / "src/OfficialBclRunner.csproj", "-c", "Release", "--source", work / "empty-feed", "-o", work / "managed"], work, "managed-build", 300)
    save()
    if report["managed_build"]["exit_code"] != 0:
        return
    dll = work / "managed/OfficialBclRunner.dll"
    report["reference"] = invoke([a.dotnet, dll, "-parallel", "none", "-xml", work / "reference.xml"], work, "reference", 120)
    report["reference"]["discovery"] = read_xml(work / "reference.xml")
    save()
    if not a.tool:
        return
    if not a.runtime_pack:
        p.error("--runtime-pack is required for WindAOT")
    cmd = [a.dotnet, a.tool, dll, "-o", work / "export", "--platform", "linux", "--target", "x64", "--runtime-pack", a.runtime_pack, "--invariant-globalization", str(a.invariant).lower(), "--jobs", a.jobs, "--descriptor", work / "upstream/ILLink.Descriptor.xunit.xml", "--rdxml", work / "upstream/default.rd.xml"]
    test_descriptor = work / "test-type-roots.xml"
    preserve_test_types(test_descriptor)
    cmd += ["--descriptor", test_descriptor]
    report["test_retention"] = {"kind": "generated-linker-descriptor", "preserve": "all",
                                "types": sorted({c["type"] for c in MANIFEST["cases"]})}
    report["export"] = invoke(cmd, work, "wind-export", 900)
    save()
    if report["export"]["exit_code"] != 0:
        return
    report["configure"] = invoke(["cmake", "-S", work / "export", "-B", work / "build", "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release"], work, "wind-configure", 300)
    save()
    if report["configure"]["exit_code"] != 0:
        return
    report["build"] = invoke(["cmake", "--build", work / "build", "-j", a.jobs], work, "wind-build", 1800)
    save()
    if report["build"]["exit_code"] != 0:
        return
    report["native"] = invoke([work / "build/bin/OfficialBclRunner", "-parallel", "none", "-xml", work / "native.xml"], work, "native", 120)
    report["native"]["discovery"] = read_xml(work / "native.xml")
    save()


if __name__ == "__main__":
    main()
