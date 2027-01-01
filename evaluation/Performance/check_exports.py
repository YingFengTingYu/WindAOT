"""Check Windows project hashes for different job counts, runtime inputs and outputs."""
import argparse
from hashlib import sha256
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from export_compare import check_output
from measure import digest


def run(tool, il, jobs, path):
    output = "--windows-project" if path.suffix == ".zip" else "-o"
    subprocess.run(["dotnet", tool, il, "--platform", "windows", "--target", "x64",
                    "--jobs", str(jobs), output, path], check=True, timeout=1800)
    if output == "-o":
        check_output(path)
        return digest(path / "SHA256SUMS")
    with ZipFile(path) as archive:
        manifest = archive.read("SHA256SUMS").decode()
        names = []
        for line in manifest.splitlines():
            expected, name = line.split("  ", 1)
            if sha256(archive.read(name)).hexdigest() != expected:
                raise ValueError(f"Incorrect entry hash for {name}")
            names.append(name)
        if archive.namelist() != [*sorted(set(names)), "SHA256SUMS"] or names != sorted(set(names)):
            raise ValueError("Unexpected ZIP entries or order")
    return digest(path)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tool", type=Path, help="A local development build with an unpacked runtime")
    parser.add_argument("il", type=Path)
    args = parser.parse_args()
    tool = args.tool.resolve()
    runtime = tool.parent / "windaot-runtime"
    if not runtime.is_dir() or runtime.with_suffix(".zip").exists():
        parser.error("Use a development build with only an unpacked runtime")
    with TemporaryDirectory() as scratch:
        root = Path(scratch)
        copy = root / "tool"
        shutil.copytree(tool.parent, copy, ignore=shutil.ignore_patterns("windaot-runtime"))
        with ZipFile(copy / "windaot-runtime.zip", "x") as archive:
            for path in sorted(p for p in runtime.rglob("*") if p.is_file()):
                archive.write(path, path.relative_to(runtime).as_posix())
        for suffix in ("", ".zip"):
            values = [
                run(cli, args.il, jobs, root / f"project{i}{suffix}")
                for i, (cli, jobs) in enumerate([(tool, 1), (tool, 4), (copy / tool.name, 4)])
            ]
            if len(set(values)) != 1:
                raise ValueError(f"Export differs for {suffix or 'directory'}: {values}")
            print(suffix or "directory", values[0])


if __name__ == "__main__":
    main()
