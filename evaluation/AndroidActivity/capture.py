"""Capture one built .NET Android Activity for WindAOT without rebuilding it."""

import argparse
import hashlib
import os
from pathlib import Path
import re
import shutil
import stat


RIDS = {
    "arm64-v8a": "android-arm64",
    "armeabi-v7a": "android-arm",
    "x86_64": "android-x64",
    "x86": "android-x86",
}


def checked(path):
    """Reject links, including directory junctions, in every existing component."""
    for part in (*reversed(path.parents), path):
        try:
            info = part.lstat()
        except FileNotFoundError:
            continue
        attributes = getattr(info, "st_file_attributes", 0)
        if stat.S_ISLNK(info.st_mode) or (attributes and attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT):
            raise ValueError(f"linked path: {part}")
    return path


def token(value):
    if not re.fullmatch(r"[A-Za-z0-9_-]+(?:\.[A-Za-z0-9_-]+)*", value):
        raise ValueError(f"expected one name, got {value!r}")
    return value


def inputs(obj, abi):
    assets = obj / "android" / "assets" / abi
    mapping = checked(obj / "acw-map.txt")
    owners = [line.split(";", 1)[0].split(", ", 1)[1]
              for line in mapping.read_text(encoding="utf-8-sig").splitlines()
              if ", " in line.split(";", 1)[0]]
    if len(owners) != 1:
        raise ValueError("expected a single assembly-qualified Activity in acw-map.txt")
    app = token(owners[0])
    yield mapping, "bindings/acw-map.txt"
    yield obj / "R.txt", "bindings/R.txt"
    yield obj / "android" / "AndroidManifest.xml", "manifest/AndroidManifest.xml"
    for suffix in (".jlo.xml", ".typemap.xml"):
        yield assets / (app + suffix), "bindings/" + app + suffix
    for name in (app, "_Microsoft.Android.Resource.Designer", "Java.Interop",
                 "Mono.Android", "Mono.Android.Runtime", "Mono.Android.Export", "System.IO.Hashing"):
        yield assets / (name + ".dll"), "managed/" + name + ".dll"

    # Walk only the SDK's flat Android resource folders. The WindAOT importer
    # checks allowed file types, resource IDs and the callback contract.
    for folder in sorted(checked(obj / "res").iterdir()):
        if not checked(folder).is_dir() or not re.fullmatch(r"[A-Za-z0-9_+-]+", folder.name):
            raise ValueError(f"unexpected resource folder: {folder}")
        for file in sorted(folder.iterdir()):
            yield file, f"resources/res/{folder.name}/{token(file.name)}"


def digest(path):
    with path.open("rb") as stream:
        result = hashlib.sha256()
        while block := stream.read(1024 * 1024):
            result.update(block)
        return result.hexdigest()


def capture(args):
    project = checked(Path(os.path.abspath(args.project)))
    if project.is_file() and project.suffix.lower() == ".csproj":
        project = project.parent
    if not project.is_dir():
        raise ValueError("expected the Android project directory or its .csproj")
    obj = project / "obj" / token(args.configuration) / token(args.tfm) / RIDS[args.abi]
    dest = checked(Path(os.path.abspath(args.output)))
    if dest.is_relative_to(project / "obj") or dest.is_relative_to(project / "bin"):
        raise ValueError("place the capture outside the project's obj and bin directories")
    if dest.exists() and (not dest.is_dir() or any(dest.iterdir())):
        raise ValueError(f"output must be a new or empty directory: {dest}")

    # Plan before writing anything. Never guess another RID or mix in bin DLLs.
    files = {}
    seen = set()
    for source, name in inputs(obj, args.abi):
        if not checked(source).is_file() or not source.stat().st_size:
            raise ValueError(f"missing or empty SDK input: {source}")
        if name.casefold() in seen:
            raise ValueError(f"duplicate capture path: {name}")
        files[name] = (source, digest(source))
        seen.add(name.casefold())

    lines = []
    for name, (source, expected) in sorted(files.items()):
        target = checked(dest / name)
        target.parent.mkdir(parents=True, exist_ok=True)
        with checked(source).open("rb") as src, target.open("xb") as dst:
            shutil.copyfileobj(src, dst)
        if digest(target) != expected:
            raise ValueError(f"input changed while copying: {source}")
        lines.append(f"{expected}  {name}\n")
    with (dest / "SHA256SUMS").open("x", encoding="utf-8", newline="\n") as out:
        out.writelines(lines)
    print(f"Captured {len(files)} files from {obj} for {args.abi} in {dest}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("project", type=Path, help="project directory or .csproj")
    parser.add_argument("output", type=Path, help="new or empty capture directory")
    parser.add_argument("--abi", required=True, choices=RIDS)
    parser.add_argument("--tfm", default="net11.0-android")
    parser.add_argument("--configuration", default="Debug")
    try:
        capture(parser.parse_args())
    except (OSError, ValueError) as exc:
        parser.exit(1, f"Activity capture failed: {exc}\n")


if __name__ == "__main__":
    main()
