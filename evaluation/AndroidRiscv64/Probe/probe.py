"""Run the API 35 native probes in a pinned, network-isolated Bionic user space."""
import argparse
import json
import os
from pathlib import Path
import re
import resource
import shutil
import struct
import subprocess
from zipfile import ZipFile

from runtime import BUILD, ROOT_FILES, digest, require, verify


HERE = Path(__file__).resolve().parent
CPU = "rv64,v=true,vlen=128,elen=64,vext_spec=v1.0,zba=true,zbb=true,zbs=true"
RID = "windaot-experimental-android-riscv64"
TEXT = "中文🌱"
NDK = "27.3.13750724"
WARNING = b'linker: Warning: failed to find generated linker configuration from "/linkerconfig/ld.config.txt"\n'


def elf(image, exports=None):
    with image.open("rb") as stream:
        header = stream.read(64)
    require(header[:6] == b"\x7fELF\x02\x01" and struct.unpack_from("<HH", header, 16) == (3, 243)
            and struct.unpack_from("<I", header, 48)[0] == 5, f"Wrong ELF or ABI flags for {image}")
    listing = subprocess.check_output(["readelf", "-W", "-A", "-d", "-l", "--dyn-syms", "-x",
                                       ".note.android.ident", image], text=True, env={"LC_ALL": "C"})
    note = bytes.fromhex(" ".join(re.findall(r"^\s*0x[0-9a-f]+\s+((?:[0-9a-f]{8}\s+){1,4})", listing, re.M)))
    require(note[12:29] == b"Android\0\x23\0\0\0r27d\0" and note[88:96] == b"13750724", "Wrong API or NDK")
    needed = set(re.findall(r"\(NEEDED\).*?\[(.*?)\]", listing))
    libs = {"libc.so", "libm.so", "libdl.so", "liblog.so"}
    features = re.search(r'Tag_RISCV_arch: "(.*?)"', listing)
    require(features and all(f in features[1] for f in ("_v1p0", "_zba", "_zbb", "_zbs", "_zvl128b")),
            "Missing RVV or bit manipulation attributes")
    symbols = set(re.findall(r"FUNC\s+GLOBAL\s+DEFAULT\s+\d+\s+([^\s@]+)", listing))
    if exports is None:
        require("interpreter: /system/bin/linker64]" in listing and needed == libs, "Wrong launcher")
    else:
        require("INTERP" not in listing and "libc.so" in needed <= libs and exports <= symbols,
                f"Unexpected imports or missing exports {needed}, {exports - symbols}")
    nodelete = bool(re.search(r"\(FLAGS_1\)[^\n]*\bNODELETE\b", listing))
    return dict(sha256=digest(image), needed=sorted(needed), isa=features[1], exports=sorted(symbols),
                nodelete=nodelete)


def build(args):
    properties = (args.ndk / "source.properties").read_text()
    require(f"Pkg.Revision = {NDK}" in properties.splitlines(), "Use Android NDK r27d")
    base = args.ndk / "toolchains/llvm/prebuilt"
    compiler = base / "linux-x86_64/bin/clang++"
    env = dict(os.environ, TMPDIR=str(args.out))
    if not compiler.is_file():
        compiler = base / "windows-x86_64/bin/clang++.exe"
        env.update(TEMP=str(args.out), TMP=str(args.out), WSLENV="TMPDIR/p:TEMP/p:TMP/p")
    source = args.out / "host.cpp"
    shutil.copyfile(HERE / "host.cpp", source)
    command = [str(compiler), "--target=riscv64-linux-android35", "-std=c++11", "-O2", "-fPIE", "-pie",
               "-static-libstdc++", "-fno-exceptions", "-fno-rtti", "-Wall", "-Wextra", "-Werror",
               "host.cpp", "-ldl", "-lm", "-llog", "-o", "host"]
    subprocess.run(command, cwd=args.out, env=env, check=True)
    host = args.out / "host"
    host.chmod(0o755)
    return dict(command=command, compiler=digest(compiler), source=digest(source), **elf(host))


def extract(args):
    path = args.apk or args.aar
    sha = digest(path)
    entry = "lib/riscv64/libwindaot_app.so" if args.apk else "jni/riscv64/libgame.so"
    image = args.out / Path(entry).name
    with ZipFile(path) as archive:
        names = archive.namelist()
        require(len(set(names)) == len(names) and "AndroidManifest.xml" in names and
                (not args.apk or "classes.dex" in names) and
                [n for n in names if n.startswith(entry.rsplit("/", 1)[0] + "/") and n.endswith(".so")] == [entry],
                "Wrong Android package contents")
        with archive.open(entry) as src, image.open("xb") as dst:
            shutil.copyfileobj(src, dst)
    exports = {"windaot_main"} if args.apk else {"windaot_runtime_init", "game_event"}
    native = elf(image, exports)
    require(native["nodelete"], "The runtime DSO can be unmapped while its worker threads are still running")
    if args.native:
        require(digest(args.native) == native["sha256"], "Packaged library differs from the build")
    project = args.project / "windaot.json"
    target = args.project / "native/riscv64/windaot.json"
    doc, meta = [json.loads(f.read_text(encoding="utf-8-sig")) for f in (project, target)]
    row, = [r for r in doc["targets"] if r["targetProfile"]["abi"] == "riscv64"]
    profile = meta["targetProfile"]
    require(row["targetProfile"] == profile and profile["experimental"] and profile["runtimeIdentifier"] == RID
            and int(profile["minOS"]) == doc["minSdk"] == 35 and profile["pointerBits"] == 64
            and profile["byteOrder"] == "little" and meta["platform"] == "android" and
            meta["standard"] == "c++11" and doc["ndkVersion"] == NDK, "Wrong target profile")
    il = digest(args.input)
    require(il == doc["inputSha256"].lower() == meta["assemblies"][0]["Sha256"].lower(), "Input IL mismatch")
    require(sha == digest(path), "Package changed during extraction")
    return dict(archiveSha256=sha, entry=entry, native=native, inputSha256=il,
                export=digest(project), target=digest(target), profile=profile, version=doc["version"])


def run(args, label, argv, expected, trace=False, missing=False):
    env = dict(LANG="C", TZ="UTC", PATH="/usr/bin:/bin", HOME=str(args.out), TMPDIR=str(args.out),
               ANDROID_ROOT="/system", ANDROID_DATA="/data")
    command = ["unshare", "--user", "--map-current-user", "--net", "--", str(args.qemu),
               "-cpu", CPU, "-L", str(args.sysroot), "-E", "LD_LIBRARY_PATH=/system/lib64"]
    if trace:
        command.append("-strace")
    command.extend(["./host", *argv])
    p = subprocess.run(command, cwd=args.out, env=env, stdin=subprocess.DEVNULL, capture_output=True, timeout=90)
    for ext, data in (("stdout", p.stdout), ("stderr", p.stderr)):
        (args.out / (label + "." + ext)).write_bytes(data)
    passed = p.returncode == (127 if missing else 0) and p.stdout == expected.encode()
    opened = []
    if trace:
        paths = re.findall(r'\bopen(?:at)?\([^"\n]*"([^"]+)",[^\n]*\) = \d+', p.stderr.decode(errors="replace"))
        opened = sorted(set(path for path in paths if path.endswith(".so")))
        libs = {args.sysroot / name for name in ROOT_FILES if name.endswith(".so")}
        if argv:
            libs.add(args.out / argv[0])
        loaded = {(args.out / path).resolve() for path in opened}
        passed &= libs == loaded
    else:
        error = p.stderr.removeprefix(WARNING + b"WARNING: " + WARNING)
        passed &= error == (b'dlopen: dlopen failed: library "./absent.so" not found\n' if missing else b"")
    print(label, p.returncode, "PASS" if passed else "FAIL", flush=True)
    return dict(command=command, exit=p.returncode, stdout=p.stdout.decode(errors="replace").splitlines(),
                opened=opened, passed=passed)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("sysroot", "ndk", "out", "qemu"):
        parser.add_argument("--" + key, type=lambda s: Path(s).resolve(), required=True)
    archives = parser.add_mutually_exclusive_group()
    archives.add_argument("--apk", type=Path)
    archives.add_argument("--aar", type=Path)
    parser.add_argument("--project", type=Path)
    parser.add_argument("--input", type=Path)
    parser.add_argument("--native", type=Path, help="Optional pre-packaging .so for byte comparison")
    args = parser.parse_args()
    if bool(args.apk or args.aar) != bool(args.project and args.input):
        parser.error("Use --project and --input with an APK or AAR")
    resource.setrlimit(resource.RLIMIT_CORE, (0, 0))
    verify(args.sysroot)
    args.out.mkdir(parents=True)
    report = dict(build=BUILD, androidUserSpace=37, ndkApi=35, device=False, runtime=ROOT_FILES,
                  qemu=digest(args.qemu), qemuVersion=subprocess.check_output([args.qemu, "--version"],
                  text=True).splitlines()[0], host=build(args))
    runs = report["runs"] = {}
    runs["bionic"] = run(args, "bionic", [], "Bionic PASS rv64 api=35 vector=16 math=1 pthread=42\n")
    runs["missing"] = run(args, "missing", ["./absent.so"], "", missing=True)
    if args.apk or args.aar:
        report["package"] = extract(args)
    if args.apk:
        for abi in ("riscv64", "auto"):
            argv = ["./libwindaot_app.so", abi, TEXT]
            expected = f"target={abi} process=RiscV64 rid={RID} width=8\nAndroidRuntime PASS {abi} {TEXT}\n"
            runs[abi] = run(args, abi, argv, expected)
    elif args.aar:
        argv = ["./libgame.so"]
        expected = "Game init=0,0 1 2 -1 3 4\n"
        runs["game"] = run(args, "game", argv, expected)
    else:
        argv, expected = [], "Bionic PASS rv64 api=35 vector=16 math=1 pthread=42\n"
    runs["trace"] = run(args, "trace", argv, expected, trace=True)
    verify(args.sysroot)
    report["passed"] = all(case["passed"] for case in runs.values())
    (args.out / "report.json").write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    require(report["passed"], f"See {args.out} for actual outputs")


if __name__ == "__main__":
    main()
