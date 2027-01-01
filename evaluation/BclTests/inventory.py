#!/usr/bin/env python3
"""Inventory upstream dotnet/runtime library test projects without building them.

The count is source project count, not executable test count or coverage.
Support a checked-out runtime tree or its pinned GitHub source tarball.
"""
import argparse
import collections
import hashlib
import json
from pathlib import Path, PurePosixPath
import tarfile


def paths(source):
    if source.is_dir():
        root = source / "src" / "libraries"
        if not root.is_dir():
            raise ValueError(f"not a dotnet/runtime source tree: {source}")
        for file in root.rglob("*.csproj"):
            yield file.relative_to(source).as_posix()
    else:
        with tarfile.open(source, "r|*") as archive:
            for member in archive:
                if member.isfile() and member.name.endswith(".csproj"):
                    yield member.name.partition("/")[2]


def inventory(source, revision):
    libraries = collections.defaultdict(list)
    for path in paths(source):
        p = PurePosixPath(path).parts
        if len(p) >= 5 and p[:2] == ("src", "libraries") and p[3] == "tests":
            libraries[p[2]].append(path)
    if not libraries:
        raise ValueError("No library test projects found")
    ordered = {key: sorted(set(value)) for key, value in sorted(libraries.items())}
    result = {
        "schema": 1,
        "upstream": "dotnet/runtime",
        "revision": revision,
        "test_project_count": sum(map(len, ordered.values())),
        "library_directory_count": len(ordered),
        "libraries": ordered,
        "limitations": [
            "Project inventory only; does not imply each project is NativeAOT-compatible.",
            "Evaluate SDK/platform conditions and supported test traits before execution.",
            "Coverage denominators require a concrete discovered and filtered test-case manifest."
        ],
    }
    if source.is_file():
        with source.open("rb") as f:
            result["source_archive_sha256"] = hashlib.file_digest(f, "sha256").hexdigest()
    return result


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("source", type=Path)
    p.add_argument("--revision", required=True)
    p.add_argument("--out", type=Path, required=True)
    args = p.parse_args()
    result = inventory(args.source, args.revision)
    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_text(json.dumps(result, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"{result['library_directory_count']} library directories, {result['test_project_count']} test projects")


if __name__ == "__main__":
    main()
