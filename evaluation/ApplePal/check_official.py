#!/usr/bin/env python3
"""Compare a pinned, unmodified dotnet/runtime subset on CoreCLR and a native Apple target."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import sys
import tempfile
from xml.etree import ElementTree as ET

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE.parent / directory) for directory in ("Apple", "BclTests")]
from check import JOBS, require, run
from check_probe import digest, inspect_product
from run_app import PLATFORMS, simulator
import official_runner as upstream

SUITE = json.loads((HERE / "official.json").read_bytes())
NAME = "OfficialBclRunner"


def stage(source, packages, work):
    require(SUITE["revision"] == upstream.CONFIG["revision"] == upstream.MANIFEST["revision"],
            "Apple, runner and pilot source revisions differ")
    upstream.stage(source, packages, packages, work, False)
    roots = work / "test-types.xml"
    upstream.preserve_test_types(roots)
    tree = ET.parse(roots)
    assembly = tree.find(f"./assembly[@fullname='{NAME}']")
    for path, spec in SUITE["sources"].items():
        dest = work / "src" / Path(path).name
        require(not dest.exists(), f"Test file collision: {path}")
        dest.write_bytes(upstream.checked((source / path).read_bytes(), spec["sha256"], path))
        ET.SubElement(assembly, "type", fullname=spec["type"], preserve="all")
    ET.indent(tree)
    tree.write(roots, encoding="utf-8", xml_declaration=True)
    run("dotnet", "build", work / f"src/{NAME}.csproj", "-c", "Release", "--source", work / "empty-feed",
        "-o", work / "managed", "-m:1", "-nr:false")
    return work / f"managed/{NAME}.dll", roots


def check_xml(path):
    assembly = ET.parse(path).getroot()
    tests = assembly.findall(".//test")
    names = sorted(case.attrib["name"] for case in tests)
    digest_names = hashlib.sha256(("\n".join(names) + "\n").encode()).hexdigest()
    require(assembly.tag == "assembly" and all(int(assembly.attrib[attr]) == 0
            for attr in ("errors", "failed", "skipped")) and not assembly.findall(".//error"),
            f"Expected one assembly without errors, failures or skips: {path}")
    require(int(assembly.attrib["passed"]) == int(assembly.attrib["total"]) == len(tests) == SUITE["count"]
            and all(case.get("result") == "Pass" for case in tests), f"Test result mismatch: {path}")
    require(digest_names == SUITE["namesSha256"] and len(names) == len(set(names)),
            f"Unexpected test discovery: {path} ({digest_names})")
    return names


def check(args, work, output):
    family, cpu = args.rid.split("-")
    dll, roots = stage(args.source, args.packages, work)
    reference = output / "reference.xml"
    native = output / "native.xml"
    run("dotnet", dll, "-parallel", "none", "-xml", reference)
    expected = check_xml(reference)
    project, build = work / "export", work / "build"
    run(args.tool, dll, "--platform", family, "--abi", args.rid, "--apple-output", "app",
        "--apple-entry", "managed", "--runtime-pack" if args.pack else "--external-runtime-pack",
        args.pack or args.external, "--rdxml", work / "upstream/default.rd.xml", "--descriptor",
        work / "upstream/ILLink.Descriptor.xunit.xml", "--descriptor", roots, "--jobs", JOBS, "-o", project)
    run("cmake", "-G", "Ninja", "-S", project, "-B", build, "-DCMAKE_BUILD_TYPE=Release")
    run("cmake", "--build", build, "--target", "app", "--parallel", JOBS)
    report, bundle, _ = inspect_product(project, build, args.rid, NAME)
    if family.endswith("simulator"):
        with simulator(PLATFORMS[family], cpu, None, None) as udid:
            run("xcrun", "simctl", "spawn", udid, bundle / NAME, "-parallel", "none", "-xml", native)
    else:
        run(bundle / "Contents/MacOS" / NAME, "-parallel", "none", "-xml", native)
    require(check_xml(native) == expected, "CoreCLR and native case names differ")
    report.update(ran=True, inputSha256=digest(dll), revision=SUITE["revision"], passed=len(expected),
                  namesSha256=SUITE["namesSha256"], runnerPackages=upstream.CONFIG["dependency_note"])
    (output / "report.json").write_text(json.dumps(report, indent=2) + "\n")
    print(f"PASS {args.rid} {len(expected)} matching upstream cases, zero errors/failures/skips")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, required=True, help="Extracted dotnet/runtime source root")
    parser.add_argument("--packages", type=Path, required=True, help="Directory with runner and assert nupkgs")
    parser.add_argument("--tool", type=Path, required=True)
    packs = parser.add_mutually_exclusive_group(required=True)
    packs.add_argument("--pack", type=Path)
    packs.add_argument("--external", type=Path)
    parser.add_argument("--rid", default="osx-arm64")
    parser.add_argument("--results", type=Path, required=True, help="New directory for both XML files and report")
    args = parser.parse_args()
    if args.rid.partition("-")[0] not in PLATFORMS or not args.source.is_dir():
        parser.error("Choose an Apple desktop/simulator RID and a source directory")
    os.environ.setdefault("DOTNET_PROCESSOR_COUNT", "2")
    output = args.results.resolve()
    output.mkdir(parents=True)
    with tempfile.TemporaryDirectory(prefix="WindAOT-AppleBcl-") as tmp:
        check(args, Path(tmp).resolve(), output)


if __name__ == "__main__":
    main()
