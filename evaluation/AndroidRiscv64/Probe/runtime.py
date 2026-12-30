"""Extract a small, pinned RISC-V Bionic user space from an AOSP Cuttlefish build."""
import argparse
import hashlib
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
from zipfile import ZipFile
import zlib


BUILD = "17174557"
URL = (f"https://ci.android.com/builds/submitted/{BUILD}/aosp_cf_riscv64_phone-userdebug/"
       f"latest/raw/aosp_cf_riscv64_phone-target_files-{BUILD}.zip")
# Exact raw DEFLATE spans from the central directory and local headers. Pin the
# inflated bytes too. A redirect to another build or a non-range response fails.
MEMBERS = {
    "build.prop": (1376432864, 1951, "2e665fa4fd59b6127a83a16710703c065376e0599fa11ce441742f313a2c30cf"),
    "apex/com.android.runtime.apex": (1297082711, 2521348, "c7c2f88fa9584444861cc6b95be21c169bbe8b253657f0fd9b0d479ab5d6b6f5"),
    "lib64/liblog.so": (1782430411, 31137, "2c8d1d53e2a3baf460d2b5267ad079a3fcea54dcc78519e2c2448d7f203358b0"),
    "lib64/libc++.so": (1758992458, 399968, "0d7e1bfb4a9a3f1d9aa90a1b1b93cef6c60c9a90f35693aa2e440b27b7ce4292"),
    "apex/com.android.tzdata.apex": (1316502268, 252086, "d2589a7984e048eb988005bf97de1a6c4e6fe2c6e0770b6cf0b52b5e6ce99423"),
}
ROOT_FILES = {
    "system/bin/linker64": "566a5eabee21084b482e628f0e5e4f0d74a2a5a0bc4be332cc7f423b72869ff0",
    "system/lib64/libc.so": "0dc233abb52afdb184f5aa925023ad7c6cb438cca7829e60a318e54210e51999",
    "system/lib64/libm.so": "bd66e69edc574ea0a8b88c791acf5e11c6a28a05030011a14dddcd710616f1ff",
    "system/lib64/libdl.so": "a6d0ffcc5760b2b8c94bf7a234fadca8f20cbf04737bde1c1e6e0b308a2b1d45",
    "apex/com.android.tzdata/etc/tz/tzdata": "aa38d32fd3ff9a0de86ad7d710b808b0e1f4c329f47476df6054cebec64c2fe9",
    **{"system/" + key: sha for key, (_, _, sha) in MEMBERS.items() if not key.endswith(".apex")},
}
APEX_FILES = {
    "apex/com.android.runtime.apex": {
        "/bin/linker64": "system/bin/linker64",
        **{"/lib64/bionic/" + lib: "system/lib64/" + lib for lib in ("libc.so", "libm.so", "libdl.so")},
    },
    "apex/com.android.tzdata.apex": {"/etc/tz/tzdata": "apex/com.android.tzdata/etc/tz/tzdata"},
}


def require(test, message):
    if not test:
        raise ValueError(message)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def obtain(args, name, out):
    offset, length, expected = MEMBERS[name]
    if args.archive:
        with ZipFile(args.archive) as archive:
            data = archive.read("SYSTEM/" + name)
    else:
        chunk = subprocess.check_output([
            args.curl, "-fsSL", "--proto", "=https", "--max-time", "90", "--max-filesize", str(length),
            "--range", f"{offset}-{offset + length - 1}", "--output", "-", "--write-out", "%{http_code}", URL])
        require(len(chunk) == length + 3 and chunk[-3:] == b"206", f"Missing byte range for {name}")
        data = zlib.decompress(chunk[:-3], -15)
    require(hashlib.sha256(data).hexdigest() == expected, f"Unexpected input for {name}")
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_bytes(data)


def verify(root):
    present = {file.relative_to(root).as_posix() for file in root.rglob("*")
               if file.is_symlink() or not file.is_dir()}
    require(present == set(ROOT_FILES), "Use an unmodified probe root created by runtime.py")
    for name, expected in ROOT_FILES.items():
        path = root / name
        require(path.is_file() and not path.is_symlink() and digest(path) == expected,
                "Unexpected runtime file " + name)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", type=Path, help="Offline target_files ZIP from the pinned build")
    parser.add_argument("--curl", default="curl")
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    args.out.mkdir(parents=True)
    with TemporaryDirectory(dir=args.out) as path:
        temp = Path(path)
        for name in MEMBERS:
            if name not in APEX_FILES:
                obtain(args, name, args.out / "system" / name)
                continue
            apex = temp / Path(name).name
            obtain(args, name, apex)
            with ZipFile(apex) as package:
                (temp / "payload.img").write_bytes(package.read("apex_payload.img"))
            for source, dest in APEX_FILES[name].items():
                # No mount or privileged extraction. debugfs operates read-only.
                subprocess.run(["debugfs", "-R", f"dump {source} extracted", "payload.img"], cwd=temp, check=True)
                target = args.out / dest
                target.parent.mkdir(parents=True, exist_ok=True)
                (temp / "extracted").rename(target)
    verify(args.out)
    (args.out / "system/bin/linker64").chmod(0o755)
    print(f"Verified AOSP RISC-V user space {BUILD} (API 37) at {args.out}")


if __name__ == "__main__":
    main()
