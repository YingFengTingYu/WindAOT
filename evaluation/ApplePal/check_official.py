#!/usr/bin/env python3
"""Compare a pinned, unmodified dotnet/runtime subset on CoreCLR and a native Apple target."""
import argparse
from collections import Counter
from contextlib import nullcontext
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


def invariant_suite():
    # Share the mobile/desktop intersection. Omit entire classes which require
    # named cultures. Never turn a failure or skip into a passing XML result.
    profile = json.loads((HERE / "official-invariant.json").read_bytes())
    require(profile["revision"] == SUITE["revision"], "Invariant source revision differs")
    excluded = profile["excluded"]
    sources = {}
    omitted = []
    for path, spec in SUITE["sources"].items():
        if spec["type"] in excluded:
            omitted.append(spec["type"])
        else:
            sources[path] = spec
    require(sorted(omitted) == sorted(excluded), "Unexpected invariant source selection")
    return dict(profile, sources=sources, invariant=True)


def stage(source, packages, work, family, include_watcher, manifest=SUITE):
    require(manifest["revision"] == upstream.CONFIG["revision"] == upstream.MANIFEST["revision"],
            "Apple, runner and pilot source revisions differ")
    upstream.stage(source, packages, packages, work, manifest.get("invariant", False))
    roots = work / "test-types.xml"
    upstream.preserve_test_types(roots)
    tree = ET.parse(roots)
    assembly = tree.find(f"./assembly[@fullname='{NAME}']")
    excluded = []
    for path, spec in manifest["sources"].items():
        if "platforms" in spec and family not in spec["platforms"] and not include_watcher:
            excluded.append(spec["type"])
            continue
        dest = work / "src" / Path(path).name
        require(not dest.exists(), f"Test file collision: {path}")
        dest.write_bytes(upstream.checked((source / path).read_bytes(), spec["sha256"], path))
        ET.SubElement(assembly, "type", fullname=spec["type"], preserve="all")
    # The upstream AssertExtensions and PlatformDetection sources require
    # unsafe interop declarations. Several share the name Interop.Libraries.cs.
    helpers = manifest.get("helpers", {})
    for path, sha in helpers.items():
        require(path.startswith("src/libraries/Common/") and ".." not in Path(path).parts,
                f"Unexpected helper path: {path}")
        dest = work / "src" / path
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(upstream.checked((source / path).read_bytes(), sha, path))
    ET.indent(tree)
    tree.write(roots, encoding="utf-8", xml_declaration=True)
    run("dotnet", "build", work / f"src/{NAME}.csproj", "-c", "Release", "--source", work / "empty-feed",
        "-o", work / "managed", "-m:1", "-nr:false", *(["-p:AllowUnsafeBlocks=true"] if helpers else []))
    return work / f"managed/{NAME}.dll", roots, excluded


def check_xml(path, expected):
    assembly = ET.parse(path).getroot()
    tests = assembly.findall(".//test")
    names = sorted(case.attrib["name"] for case in tests)
    digest_names = hashlib.sha256(("\n".join(names) + "\n").encode()).hexdigest()
    require(assembly.tag == "assembly" and all(int(assembly.attrib[attr]) == 0
            for attr in ("errors", "failed", "skipped")) and not assembly.findall(".//error"),
            f"Expected one assembly without errors, failures or skips: {path}")
    require(int(assembly.attrib["passed"]) == int(assembly.attrib["total"]) == len(tests) == expected["count"]
            and all(case.get("result") == "Pass" for case in tests), f"Test result mismatch: {path}")
    # Some MemberData rows have identical xUnit display names. Pin the exact
    # multiplicity in addition to hashing every row, including repetitions.
    repeated = {name: count for name, count in Counter(names).items() if count > 1}
    require(digest_names == expected["namesSha256"] and repeated == expected.get("repeatedNames", {}),
            f"Unexpected test discovery: {path} ({digest_names})")
    return names


def launcher_files(work):
    paths = [work / "test-types.xml", work / "upstream/default.rd.xml",
             work / "upstream/ILLink.Descriptor.xunit.xml", work / "launcher/LegacyOfficial.dll"]
    runner = sorted((work / "managed").glob("*.dll"))
    require((work / "managed" / (NAME + ".dll")) in runner and
            {p.name for p in (work / "launcher").glob("*.dll")} == {p.name for p in runner} | {"LegacyOfficial.dll"},
            "Unexpected launcher assembly set")
    for dll in runner:
        copy = work / "launcher" / dll.name
        require(digest(copy) == digest(dll), f"Launcher input differs from the reference: {dll.name}")
        paths.append(copy)
    return {p.relative_to(work).as_posix(): digest(p) for p in paths}


def prepare_launcher(work, output, suite, expected):
    # One entry assembly for all legacy slices. Run it without arguments,
    # just as the iOS home screen will. Do not patch the upstream runner.
    launcher = work / "launcher"
    run("dotnet", "build", HERE.parent / "Apple/LegacyOfficial", "-c", "Release", "-m:1", "-nr:false",
        f"-p:RunnerDir={work / 'managed'}", "--source", work / "empty-feed",
        "--artifacts-path", work / "launcher-obj", "-o", launcher)
    result = run("env", f"TEST_RESULTS_DIR={output}", "dotnet", launcher / "LegacyOfficial.dll")
    count = len(expected)
    require(f"BCL {count}/{count} verified" in result.stdout and
            check_xml(output / "LegacyOfficial.xml", suite) == expected, "Launcher differs from CoreCLR")
    (output / "launcher.json").write_text(json.dumps(launcher_files(work), indent=2) + "\n")


def checked_launcher(output):
    suite = invariant_suite()["common"]
    work = output.resolve(strict=True) / "input"
    require(check_xml(output / "LegacyOfficial.xml", suite) == check_xml(output / "reference.xml", suite),
            "Expected matching invariant reference and launcher results")
    require(json.loads((output / "launcher.json").read_bytes()) == launcher_files(work),
            "The prepared launcher or descriptors changed")
    return work


def check_native(bundle, udid, output, suite, expected, mode):
    name = "native-incremental.xml" if mode == 1 else "native.xml"
    command = (["xcrun", "simctl", "spawn", udid, bundle / NAME] if udid
               else [bundle / "Contents/MacOS" / NAME])
    if mode is not None:
        prefix = "SIMCTL_CHILD_" if udid else ""
        command = ["env", f"{prefix}DN2CPP_GC_INCREMENTAL={mode}", f"{prefix}DN2CPP_GC_STATS=1", *command]
    result = run(*command, "-parallel", "none", "-xml", output / name)
    if mode is not None:
        collector = "incremental" if mode else "stop-the-world"
        require(f"GC mode: {collector}" in result.stdout + result.stderr, f"Expected {collector} in {name} run")
    require(check_xml(output / name, suite) == expected, f"CoreCLR and {name} case names differ")


def check(args, work, output):
    family, cpu = args.rid.split("-")
    manifest = invariant_suite() if args.invariant else SUITE
    if args.protocols:
        manifest = json.loads((HERE / "official-protocols.json").read_bytes())
    dll, roots, excluded = stage(args.source, args.packages, work, family, args.include_watcher, manifest)
    suite = manifest["common"] if "common" in manifest else manifest["mobile" if excluded else "desktop"]
    if args.invariant:
        print("Outside the shared invariant profile:", ", ".join(manifest["excluded"]), flush=True)
    if excluded:
        print("Outside upstream target frameworks:", ", ".join(excluded), flush=True)
    reference = output / "reference.xml"
    run("dotnet", dll, "-parallel", "none", "-xml", reference)
    expected = check_xml(reference, suite)
    if args.prepare_only:
        if args.invariant:
            prepare_launcher(work, output, suite, expected)
        print(f"PASS CoreCLR reference for {len(expected)} cases. Staged {dll}")
        return
    project, build = work / "export", work / "build"
    run(args.tool, dll, "--platform", family, "--abi", args.rid, "--apple-output", "app",
        "--apple-entry", "managed", "--runtime-pack" if args.pack else "--external-runtime-pack",
        args.pack or args.external, "--rdxml", work / "upstream/default.rd.xml", "--descriptor",
        work / "upstream/ILLink.Descriptor.xunit.xml", "--descriptor", roots, "--jobs", JOBS,
        *(["--invariant-globalization", "true"] if args.invariant else []),
        *(["--min-os", args.min_os] if args.min_os else []), "-o", project)
    run("cmake", "-G", "Ninja", "-S", project, "-B", build, "-DCMAKE_BUILD_TYPE=Release")
    run("cmake", "--build", build, "--target", "app", "--parallel", JOBS)
    report, bundle, _ = inspect_product(project, build, args.rid, NAME)
    require(report["inputSha256"] == digest(dll), "Exported assembly differs from the CoreCLR test input")
    device = simulator(PLATFORMS[family], cpu, None, None) if family.endswith("simulator") else nullcontext()
    with device as udid:
        for mode in ((0, 1) if args.both_gcs else (None,)):
            check_native(bundle, udid, output, suite, expected, mode)
    if args.both_gcs:
        report["gcModes"] = [0, 1]
    report.update(ran=True, revision=manifest["revision"], passed=len(expected),
                  namesSha256=suite["namesSha256"], outsideTargetFrameworks=excluded,
                  runnerPackages=upstream.CONFIG["dependency_note"])
    if args.invariant:
        report.update(invariantGlobalization=True, outsideInvariantProfile=manifest["excluded"])
    (output / "report.json").write_text(json.dumps(report, indent=2) + "\n")
    print(f"PASS {args.rid} {len(expected)} matching upstream cases, zero errors/failures/skips")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, required=True, help="Extracted dotnet/runtime source root")
    parser.add_argument("--packages", type=Path, required=True, help="Directory with runner and assert nupkgs")
    parser.add_argument("--tool", type=Path)
    packs = parser.add_mutually_exclusive_group()
    packs.add_argument("--pack", type=Path)
    packs.add_argument("--external", type=Path)
    parser.add_argument("--rid", default="osx-arm64")
    parser.add_argument("--min-os", help="Override the deployment version for a native run")
    parser.add_argument("--prepare-only", action="store_true",
                        help="Keep the verified CoreCLR input and descriptors for a separate toolchain or device build.")
    cases = parser.add_mutually_exclusive_group()
    cases.add_argument("--include-watcher", action="store_true",
                       help="Also run the desktop FileSystemWatcher cases on an unsupported mobile BCL.")
    cases.add_argument("--protocols", action="store_true",
                       help="Run the separate SslApplicationProtocol subset with the two pilot classes.")
    cases.add_argument("--invariant", action="store_true",
                       help="Use the shared 230-case invariant profile for minimal Apple packs.")
    parser.add_argument("--both-gcs", action="store_true", help="Run and verify both native collectors in sequence.")
    parser.add_argument("--results", type=Path, required=True, help="New directory for XML files and report")
    args = parser.parse_args()
    if args.prepare_only:
        if args.tool or args.pack or args.external or args.min_os or args.both_gcs:
            parser.error("--prepare-only does not run WindAOT or native collectors")
    elif not args.tool or not (args.pack or args.external):
        parser.error("Native comparisons require --tool and one of --pack or --external")
    if args.rid.partition("-")[0] not in PLATFORMS or not args.source.is_dir():
        parser.error("Choose an Apple desktop/simulator RID and a source directory")
    os.environ.setdefault("DOTNET_PROCESSOR_COUNT", "2")
    output = args.results.resolve()
    output.mkdir(parents=True)
    if args.prepare_only:
        check(args, output / "input", output)
        return
    with tempfile.TemporaryDirectory(prefix="WindAOT-AppleBcl-") as tmp:
        check(args, Path(tmp).resolve(), output)


if __name__ == "__main__":
    main()
