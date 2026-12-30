"""Prepare an isolated, unmodified ART and Bionic from the pinned Cuttlefish build."""
import argparse
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "Probe"))
import runtime
from runtime import digest, require


# Only regular files. No mounts, absolute Android symlinks, services or ADB daemon.
FILES = {
    "art": ["bin/dalvikvm64",
            *("javalib/" + n + ".jar" for n in
              "core-oj core-libart okhttp bouncycastle apache-xml".split())],
    "conscrypt": ["javalib/conscrypt.jar"],
    "i18n": ["javalib/core-icu4j.jar", "etc/icu/icudt78l.dat"],
}
LIBS = {
    "art": """androidio art artbase artpalette base c++ dexfile expat javacore lz4 lzma
              nativebridge nativehelper nativeloader openjdk openjdkjvm profile sigchain unwindstack""",
    "i18n": "icu icu_jni icui18n icuuc",
    "os.statsd": "statspull statssocket",
    "adbd": "adbconnection_client",
}


def apex_files(name):
    if name in runtime.APEX_FILES:
        files = runtime.APEX_FILES[name].copy()
        if name == "apex/com.android.runtime.apex":
            files["/lib64/bionic/libdl_android.so"] = "system/lib64/libdl_android.so"
        return files
    dest = name.removesuffix(".apex")
    module = dest.removeprefix("apex/com.android.")
    files = FILES.get(module, []) + ["lib64/lib" + n + ".so" for n in LIBS.get(module, "").split()]
    require(files, "Unknown APEX " + name)
    return {"/" + file: dest + "/" + file for file in files}


def obtain(args, name, dest):
    # A failed HTTPS connection late in the sequence should not force another
    # download of the large APEX files. Integrity errors always fail immediately.
    for attempt in range(3):
        try:
            return runtime.obtain(args, name, dest)
        except subprocess.CalledProcessError as exc:
            if attempt == 2 or exc.returncode not in (6, 7, 18, 28, 52, 56):
                raise
            print("Retrying", name, file=sys.stderr)


def extract(args, name, temp):
    apex = temp / "package.apex"
    obtain(args, name, apex)
    with ZipFile(apex) as package:
        (temp / "payload.img").write_bytes(package.read("apex_payload.img"))
    for src, dst in apex_files(name).items():
        subprocess.run(["debugfs", "-R", f"dump {src} extracted", "payload.img"],
                       cwd=temp, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
        target = args.out / dst
        target.parent.mkdir(parents=True, exist_ok=True)
        require((temp / "extracted").stat().st_size > 0, "Empty file " + dst)
        (temp / "extracted").rename(target)


def configure(root):
    (root / "system/bin/dalvikvm64").hardlink_to(root / "apex/com.android.art/bin/dalvikvm64")
    for tool in ("linker64", "dalvikvm64"):
        (root / "system/bin" / tool).chmod(0o755)
    for vdex in (root / "system/framework").glob("*.vdex"):
        (vdex.parent / "riscv64" / vdex.name).hardlink_to(vdex)

    # No init/linkerconfig in user mode. Use explicit isolated namespaces and the
    # public set used by AOSP ART tools/public.libraries.buildbot.txt.
    (root / "linkerconfig").mkdir()
    cfg = (HERE / "ld.config.txt.in").read_text().replace("@ROOT@", str(root))
    (root / "linkerconfig/ld.config.txt").write_text(cfg)
    (root / "system/etc").mkdir()
    (root / "system/etc/public.libraries.txt").write_text(
        "libc.so\nlibc++.so\nlibdl.so\nlibm.so\nlibnativehelper.so\n")


def inventory(root):
    config = (HERE / "ld.config.txt.in").read_text().replace("@ROOT@", str(root))
    require((root / "linkerconfig/ld.config.txt").read_text() == config, "Runtime moved or linker config changed")
    result = {}
    for f in sorted(root.rglob("*")):
        require(not f.is_symlink(), "Unexpected symlink " + str(f))
        if f.is_file() and f != root / "files.json":
            result[f.relative_to(root).as_posix()] = digest(f)
    for name, expected in runtime.ROOT_FILES.items():
        require(result.get(name) == expected, "Bionic input mismatch " + name)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", type=Path, help="Offline pinned target_files ZIP")
    parser.add_argument("--curl", default="curl")
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    args.out = args.out.resolve()
    require(not any(c in str(args.out) for c in ":#\n\r"), "Invalid linker path")
    args.out.mkdir(parents=True)
    # Additional raw DEFLATE spans from the very same ZIP as Probe/runtime.py.
    runtime.MEMBERS.update(json.loads((HERE / "members.json").read_text()))
    with TemporaryDirectory(dir=args.out) as path:
        for name in runtime.MEMBERS:
            if name.endswith(".apex"):
                extract(args, name, Path(path))
            else:
                obtain(args, name, args.out / "system" / name)
    configure(args.out)
    files = inventory(args.out)
    (args.out / "files.json").write_text(json.dumps(files, indent=2) + "\n")
    print(f"ART {runtime.BUILD} at {args.out} ({len(files)} files)")


if __name__ == "__main__":
    main()
