"""Run rejection probes against a verified schema 1 build without changing the inputs."""
import argparse
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory

import pack


def reject(label, reason, fn, *args):
    try:
        fn(*args)
    except (ValueError, subprocess.CalledProcessError) as ex:
        message = ex.output.decode() if isinstance(ex, subprocess.CalledProcessError) else str(ex)
        if reason not in message:
            raise
        print(f"Rejected {label}: {reason}")
        return
    raise AssertionError(f"Accepted {label}")


def check_riscv64(source, out, common, run, tmp):
    abi = "riscv64"
    expected = pack.manifest(source, abi, common, run, tmp)
    pack.verify(out / abi / "framework", expected)
    core = source / abi / pack.CORE
    reject("legacy architecture code", "Architecture", run, "CoreLibTools.dll", "audit", core, abi, "102", "8")
    reject("MIPS64 metadata", "ABI metadata", run, "CoreLibTools.dll", "audit", core, "mips64", "102", "8")

    fake = tmp / "input"
    (fake / abi).mkdir(parents=True)
    for file in (pack.CORE, "audit.json"):
        shutil.copyfile(source / abi / file, fake / abi / file)
    lock = pack.read(source / "experimental.json")
    row, = (r for r in lock["targets"] if r["abi"] == abi)
    for key, value in (("patch", "0" * 64), ("defines", [*row["defines"], "TARGET_MIPS64EL"])):
        saved, row[key] = row[key], value
        (fake / "experimental.json").write_bytes(pack.encode(lock))
        reject("legacy " + key, "Expected upstream RISC-V", pack.manifest, fake, abi, common, run, tmp)
        row[key] = saved


def check(args):
    host, source, out = (p.resolve() for p in (args.dotnet_root, args.input, args.out))
    controls = pack.read(out / "comparison.json")["controls"]
    common, _ = pack.classify(controls)
    first = controls["android-x86"][0]
    for field in ("metadata", "il", "resources", "fieldData", "sha256"):
        saved = first[field]
        first[field] = "0" * 64
        reject("changed " + field, "Wrong Mono" if field == "sha256" else "Review changes",
               pack.classify, controls)
        first[field] = saved

    with TemporaryDirectory(dir=out.parent, prefix="negative-") as work:
        tmp = Path(work)
        run = pack.tools(host, source, tmp)
        hashes = {n: r["sha256"] for n, r in common.items()}
        if args.abi == "riscv64":
            return check_riscv64(source, out, hashes, run, tmp)
        expected = pack.manifest(source, "armeabi", hashes, run, tmp)
        pack.verify(out / "armeabi/framework", expected)
        reject("O32 pack as ARM32", "Manifest does not match", pack.verify, out / "mips/framework", expected)

        # Give the substituted CoreLib a matching file hash. The IL audit must still reject it.
        lock = pack.read(source / "experimental.json")
        row, = (r for r in lock["targets"] if r["abi"] == "armeabi")
        fake = tmp / "input"
        arm = fake / "armeabi"
        arm.mkdir(parents=True)
        shutil.copyfile(source / "armeabi/audit.json", arm / "audit.json")
        for other in ("mips", "mips64"):
            shutil.copyfile(source / other / pack.CORE, arm / pack.CORE)
            row["sha256"] = pack.sha(arm / pack.CORE)
            (fake / "experimental.json").write_bytes(pack.encode(lock))
            reject(other + " CoreLib as ARM32", "ABI metadata", pack.manifest, fake, "armeabi", {}, run, tmp)

        # Keep the file-level fixtures small. The real three-ABI pass runs in pack.py verify.
        folder = tmp / "framework"
        folder.mkdir()
        dll = folder / pack.CORE
        shutil.copyfile(source / "armeabi" / pack.CORE, dll)
        expected["files"] = {pack.CORE: pack.sha(dll)}
        manifest = folder / pack.MANIFEST
        manifest.write_bytes(pack.encode(expected))
        pack.verify(folder, expected)
        for extra in ("libSystem.Native.so", *pack.EXCLUDED):
            path = folder / extra
            path.touch()
            reject(extra, "Unexpected or missing", pack.verify, folder, expected)
            path.unlink()
        for key, bad in (("runtimeIdentifier", "android-arm"), ("pointerBits", 64),
                         ("byteOrder", "big"), ("version", "11.0.0"), ("floatAbi", "hard")):
            manifest.write_bytes(pack.encode({**expected, key: bad}))
            reject(key, "Manifest does not match", pack.verify, folder, expected)
        manifest.write_bytes(pack.encode(expected))
        dll.write_bytes(b"truncated")
        reject("corrupt DLL", "File mismatch", pack.verify, folder, expected)
        dll.unlink()
        reject("missing DLL", "Unexpected or missing", pack.verify, folder, expected)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    pack.paths(parser)
    parser.add_argument("--abi", choices=["riscv64"], help="Run the RISC-V checks instead of the three r16b checks")
    check(parser.parse_args())
