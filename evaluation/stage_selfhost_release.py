#!/usr/bin/env python3
"""Stage matching self-built Windows and Linux x64 SDKs from trusted local PackWind outputs."""
import argparse
import hashlib
import io
import json
from pathlib import Path
import re
import shutil
import stat
import tarfile
import tempfile
import zipfile

from check_linux_package import (ANDROID_HOST, CMAKE_TEMPLATE, CORELIB, RUNTIME,
                                 android_runtime, check_sdk, digest, require)


NOT_FILE = stat.FILE_ATTRIBUTE_DIRECTORY | stat.FILE_ATTRIBUTE_REPARSE_POINT
COMPILER_FILES = {
    "windaot", "windaot.dll", "windaot.deps.json", "windaot.runtimeconfig.json",
    "dn2cpp.transpiler.dll", "ilcompiler.dependencyanalysisframework.dll", "windaot.il.dll",
    "ildiet", "ildiet.dll", "ildiet.core.dll", "mono.cecil.dll",
}


def unique_object(items):
    record = dict(items)
    require(len(items) == len(record), "Duplicate bootstrap property")
    return record


def read_bootstrap(path, platform):
    info = json.loads(path.read_bytes(), object_pairs_hook=unique_object)
    require(isinstance(info, dict) and info.get("platform") == platform and info.get("target") == "x64"
            and info.get("standard") == "c++11", f"Wrong {platform} x64 C++11 bootstrap record")
    require(isinstance(info.get("version"), str)
            and re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9.-]*\+[0-9a-f]{40}", info["version"]),
            f"Expected version and full Git revision in {path}")
    for key in ("compilerSha256", "seedSha256", "coreLibSha256", "inputSha256", "manifestSha256"):
        require(isinstance(info.get(key), str) and re.fullmatch("[0-9a-f]{64}", info[key]), f"Bad {key} in {path}")
    require(type(info.get("files")) is int and info["files"] > 0, f"Missing bootstrap comparison in {path}")
    require(info["compilerSha256"] != info["seedSha256"], f"{platform} compiler is the NativeAOT seed")
    return info


def entries(path, windows):
    if windows:
        with zipfile.ZipFile(path) as archive:
            for entry in archive.infolist():
                kind = stat.S_IFMT(entry.external_attr >> 16)
                require(entry.orig_filename == entry.filename and not entry.is_dir()
                        and kind in (0, stat.S_IFREG) and not entry.external_attr & NOT_FILE,
                        f"Not a regular ZIP file: {entry.orig_filename!r}")
                with archive.open(entry) as stream:
                    yield entry.filename, stream
    else:
        # Visit any additional entries beyond the first end marker.
        with tarfile.open(path, "r:gz", ignore_zeros=True) as archive:
            for entry in archive:
                require(entry.type in (tarfile.REGTYPE, tarfile.AREGTYPE) and not entry.linkname,
                        f"Not a regular tar file: {entry.name!r}")
                require(bool(entry.mode & 0o111) == (entry.name == "windaot"),
                        f"Unexpected executable mode: {entry.name!r}")
                with archive.extractfile(entry) as stream:
                    yield entry.name, stream


def check_path(name, paths):
    # PackWind uses portable ASCII paths. Track directory spellings too,
    # including collisions between a file and another entry's parent.
    for part in name.split("/"):
        require(re.fullmatch(r"[A-Za-z0-9_+-][A-Za-z0-9_+.-]*", part) and not part.endswith(".")
                and not re.fullmatch(r"con|prn|aux|nul|com[1-9]|lpt[1-9]", part.split(".")[0], re.I),
                f"Invalid package path: {name!r}")
    require(name.lower() not in paths, f"Duplicate package path: {name}")
    paths[name.lower()] = name
    while "/" in name:
        name = name.rsplit("/", 1)[0]
        require(paths.setdefault(name.lower(), name + "/") == name + "/", f"Ambiguous directory: {name}")


def verify(path, info, seeds, compilers):
    windows = info["platform"] == "windows"
    launcher = "windaot.exe" if windows else "windaot"
    paths, actual = {}, {}
    manifest = version = None
    android_host = cmake = b""
    runtime = None
    for name, stream in entries(path, windows):
        check_path(name, paths)
        if name == "SHA256SUMS":
            manifest = stream.read().splitlines()
            continue
        if name == "version.txt":
            version = stream.read()
            checksum = hashlib.sha256(version).hexdigest()
        elif name == ANDROID_HOST:
            android_host = stream.read()
            checksum = hashlib.sha256(android_host).hexdigest()
        elif name == CMAKE_TEMPLATE:
            cmake = stream.read()
            checksum = hashlib.sha256(cmake).hexdigest()
        elif name == RUNTIME:
            data = stream.read()
            checksum = hashlib.sha256(data).hexdigest()
            runtime = android_runtime(io.BytesIO(data))
            del data
        else:
            checksum = hashlib.file_digest(stream, "sha256").hexdigest()
            if name == launcher:
                require(checksum != hashlib.sha256(b"").hexdigest(), f"Empty {name}")
        leaf = name.rsplit("/", 1)[-1].lower()
        if name != launcher:
            require(not leaf.endswith((".pdb", ".dbg")), f"Unexpected debug symbols in {path.name} at {name}")
            require(leaf not in COMPILER_FILES and not leaf.endswith(".exe")
                    and not (leaf.startswith("mono.cecil.") and leaf.endswith(".dll"))
                    and checksum not in compilers, f"Unexpected compiler entry: {name}")
        require(checksum not in seeds, f"NativeAOT seed in {path.name} at {name}")
        actual[name] = checksum

    require(version == (info["version"] + "\n").encode(), f"Wrong version.txt in {path.name}")
    require(actual.get(launcher) == info["compilerSha256"], f"Wrong self-built launcher in {path.name}")
    require(actual.get(CORELIB) == info["coreLibSha256"], f"Wrong CoreLib in {path.name}")
    check_sdk(actual, native=True, android_host=android_host, cmake=cmake, runtime=runtime)
    # A list retains duplicate manifest lines, unlike a dictionary or set.
    expected = sorted(f"{checksum}  {name}".encode() for name, checksum in actual.items())
    require(manifest and sorted(manifest) == expected, f"Incomplete or modified SHA256SUMS in {path.name}")
    return {name for name in actual if name.startswith(("templates/", "tools/AndroidSdk/"))}


def stage(windows, linux, out):
    require(not out.exists() and not out.is_symlink(), f"Choose a new output directory: {out}")
    for path in (*windows, *linux):
        status = path.lstat()
        require(stat.S_ISREG(status.st_mode) and not getattr(status, "st_file_attributes", 0) & NOT_FILE,
                f"Expected a regular input file: {path}")
    win = read_bootstrap(windows[1], "windows")
    lin = read_bootstrap(linux[1], "linux")
    require(win["version"] == lin["version"], "The bootstrap versions or Git revisions differ")
    prefix = "WindAOT-" + win["version"].split("+")[0]
    seeds = {win["seedSha256"], lin["seedSha256"]}
    compilers = {record[key] for record in (win, lin) for key in ("compilerSha256", "inputSha256")}
    out.parent.mkdir(parents=True, exist_ok=True)
    # Verify copies before reserving the final directory. Never extract or
    # execute package contents.
    with tempfile.TemporaryDirectory(dir=out.parent) as area:
        sums = []
        templates = None
        for source, info, suffix in ((linux[0], lin, "linux-x64-selfhost.tar.gz"),
                                     (windows[0], win, "win-x64-selfhost.zip")):
            target = Path(area) / f"{prefix}-{suffix}"
            shutil.copyfile(source, target)
            inventory = verify(target, info, seeds, compilers)
            require(templates is None or templates == inventory, "SDK template inventories differ between platforms")
            templates = inventory
            checksum = digest(target)
            require(checksum == digest(source), f"Archive changed during staging: {source}")
            sums.append(f"{checksum}  {target.name}\n")
        out.mkdir()
        for file in Path(area).iterdir():
            file.rename(out / file.name)
        (out / "SHA256SUMS").write_bytes("".join(sums).encode())
    print("PASS", win["version"], out)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--windows", nargs=2, type=Path, required=True, metavar=("ZIP", "BOOTSTRAP_JSON"))
    parser.add_argument("--linux", nargs=2, type=Path, required=True, metavar=("TAR_GZ", "BOOTSTRAP_JSON"))
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    try:
        stage(args.windows, args.linux, args.out)
    except (RuntimeError, OSError, ValueError, EOFError, zipfile.BadZipFile, tarfile.TarError) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
