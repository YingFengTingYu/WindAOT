"""Compare the runtime content copy step with a generated project and optional game assets."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory
from time import perf_counter_ns


def manifest(root):
    return {p.relative_to(root).as_posix(): hashlib.sha256(p.read_bytes()).hexdigest()
            for p in sorted(root.rglob('*')) if p.is_file()}


def copy(verb, source, dest):
    start = perf_counter_ns()
    subprocess.run(["cmake", "-E", verb, source, dest], check=True, timeout=180)
    return (perf_counter_ns() - start) / 1000000


def run(root, files, assets, rounds):
    with TemporaryDirectory(dir=root) as folder:
        path = Path(folder).resolve()
        if path.parent != root:
            raise ValueError("Unexpected staging directory")
        src = path / "runfiles"
        shutil.copytree(files, src)
        if assets:
            shutil.copytree(assets, src / "wind-assets")
        modes = ["copy_directory", "copy_directory_if_different"]
        hashes = manifest(src)
        rows = []
        for verb in modes:
            dest = path / verb
            copy(verb, src, dest)
            if not hashes or manifest(dest) != hashes:
                raise ValueError("Initial copy mismatch")
        for index in range(rounds):
            for verb in modes[::1 if index % 2 == 0 else -1]:
                dest = path / verb
                timestamps = {p: (dest/p).stat().st_mtime_ns for p in hashes}
                elapsed = copy(verb, src, dest)
                changed = sum((dest/p).stat().st_mtime_ns != t for p, t in timestamps.items())
                rows.append(dict(round=index+1, command=verb, ms=elapsed, touched=changed))
        # A missing destination, new nested source and a modified file with
        # identical size and a newer destination timestamp must all recover.
        original = list(hashes)
        if len(original) < 2:
            raise ValueError("Expected a project with runfiles")
        (src / "nested").mkdir()
        (src / "nested/added.dat").write_bytes(b"new")
        for verb in modes:
            dest = path / verb
            if manifest(dest) != hashes:
                raise ValueError("No-op changed content")
            (dest / original[0]).unlink()
            target = dest / original[1]
            data = target.read_bytes()
            target.write_bytes(bytes(b ^ 255 for b in data))
            copy(verb, src, dest)
            if manifest(dest) != manifest(src):
                raise ValueError("Incremental content mismatch")
        return dict(files=len(hashes), total_bytes=sum((src/p).stat().st_size for p in hashes),
                    manifest=hashlib.sha256(json.dumps(hashes, sort_keys=True).encode()).hexdigest(),
                    samples=rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("runfiles", type=Path)
    parser.add_argument("out", type=Path)
    parser.add_argument("--assets", type=Path)
    parser.add_argument("--rounds", type=int, default=20)
    args = parser.parse_args()
    if args.rounds < 2 or args.rounds % 2:
        parser.error("Use an even number of rounds")
    root = args.out.resolve()
    files = args.runfiles.resolve(strict=True)
    assets = args.assets.resolve(strict=True) if args.assets else None
    if root.is_relative_to(files) or (assets and root.is_relative_to(assets)):
        parser.error("Choose a fresh directory outside the inputs")
    root.mkdir(parents=True)
    values = dict(cmake=subprocess.check_output(["cmake", "--version"], text=True).splitlines()[0],
                  project=run(root, files, None, args.rounds))
    if assets:
        values["game"] = run(root, files, assets, args.rounds)
    (root / "runfiles.json").write_text(json.dumps(values, indent=2) + "\n", encoding="utf8")


if __name__ == "__main__":
    main()
