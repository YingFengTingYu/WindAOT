"""Run a probe shared object from a Legacy Release APK under Bionic/QEMU."""
import argparse
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
from zipfile import ZipFile, ZIP_STORED

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
from Dynamic.check_dynamic import ABIS, check_image, digest, options, require, save
from Managed.native import TARGETS

SOURCE = HERE.parents[1] / "AndroidLauncher/launcher.cpp"
CHECK = HERE.parents[2] / "src/WindAOT/templates/CheckElf.cmake"
LIB = "libwindaot_app.so"
ZONE = "system/usr/share/zoneinfo/tzdata"
TEXT = "中文🌱"
NDK = "16.1.4479499"
NO_TZDATA = b"".join(b"__bionic_open_tzdata: couldn't find any tzdata when looking for " + key + b"!\n"
                     for key in (b"UTC", b"GMT", b"posixrules"))


def build(ndk, out):
    require(re.search(r"^Pkg\.Revision\s*=\s*16\.1\.4479499\s*$", (ndk / "source.properties").read_text(), re.M),
            f"Expected Android NDK {NDK}")
    out.mkdir(parents=True)
    for abi, (triple, _, api, *_) in ABIS.items():
        folder = out / abi
        folder.mkdir()
        driver, *_, tools, platform = options(ndk, abi)
        cc = [*driver, "--sysroot=" + str(ndk / "sysroot"), "-isystem", ndk / "sysroot/usr/include" / triple,
              f"-D__ANDROID_API__={api}", "-std=c++11", "-O2", "-fPIE", "-fno-exceptions", "-fno-rtti",
              "-c", SOURCE, "-o", "launcher.o"]
        ld = [*driver, "--sysroot=" + str(platform), "-pie", "-Wl,--hash-style=sysv,--no-undefined"]
        if abi == "armeabi":
            # Gold propagates ARMv7 attributes from the NDK platform stubs.
            ld.append("-fuse-ld=" + str(tools / triple / "bin" / ("ld.bfd.exe" if os.name == "nt" else "ld.bfd")))
        ld.extend(["launcher.o", "-ldl", "-o", "launch"])
        for cmd in (cc, ld):
            subprocess.run(cmd, cwd=folder, check=True)
        sha = digest(folder / "launch")
        save(folder / "proof.json", dict(cc=list(map(str, cc)), ld=list(map(str, ld)), cpp=digest(SOURCE),
                                         sha256=sha, api=api, abi=abi, ndk=NDK, clang=digest(Path(driver[0]))))
        (folder / "launcher.o").unlink()
        print(abi, sha)


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def extract(project, root, abi, api, ptr, il_hash, apk_hash, probe):
    manifest = project / "windaot.json"
    target = project / "native" / abi / "windaot.json"
    export, native = read(manifest), read(target)
    rid = "windaot-experimental-android-" + abi
    cpu = "armv5" if abi == "armeabi" else abi
    rows = [row for row in export["targets"] if row["targetProfile"]["abi"] == abi]
    require(len(rows) == 1 and rows[0]["manifest"] == f"native/{abi}/windaot.json" and
            rows[0]["target"] == native["target"] == cpu and export["minSdk"] == api, "Wrong export ABI or API")
    profile = native["targetProfile"]
    require(rows[0]["targetProfile"] == profile and profile["runtimeIdentifier"] == rid
            and int(profile["minOS"]) == api and profile["pointerBits"] == 8 * ptr
            and profile["byteOrder"] == "little" and profile["experimental"], "Unexpected target profile")
    require(export["app"] == native["app"] == probe and not export.get("library")
            and export["platform"] == native["platform"] == "android" and native["invariantGlobalization"]
            and export["ndkVersion"] == native["ndkVersion"] == NDK and native["standard"] == "c++11"
            and native["runtimePack"]["rid"] == rid, f"Expected a Legacy {probe} Invariant app")
    require(re.fullmatch("[0-9a-f]{64}", il_hash) and il_hash == export["inputSha256"].lower()
            and [a["Sha256"].lower() for a in native["assemblies"] if a["Name"] == probe] == [il_hash],
            f"{probe} input SHA-256 mismatch")
    apk = project / "build/outputs/apk/release/app-release-unsigned.apk"
    before = digest(apk)
    require(not apk_hash or before == apk_hash.lower(), "APK SHA-256 mismatch")
    image = root / LIB
    entry = f"lib/{abi}/{LIB}"
    with ZipFile(apk) as archive:
        entries = archive.namelist()
        require(len(entries) == len(set(entries)) and {"classes.dex", "AndroidManifest.xml", "resources.arsc"} <= set(entries)
                and [p for p in entries if p.startswith(f"lib/{abi}/")] == [entry]
                and archive.getinfo(entry).compress_type == ZIP_STORED, "Unexpected APK payload")
        with archive.open(entry) as src, image.open("xb") as dst:
            shutil.copyfileobj(src, dst)
    sha = digest(image)
    require(sha == digest(project / "build/native/release" / abi / "lib" / LIB)
            and before == digest(apk), "Changed APK or shared object")
    reader = shutil.which("readelf")
    require(reader, "GNU readelf is required")
    check = subprocess.check_output(["cmake", "-DLEGACY=ON", "-DWINDAOT_PLATFORM=android",
                                     f"-DWINDAOT_IMAGE={image}", f"-DWINDAOT_READELF={reader}",
                                     f"-DWINDAOT_CPU={cpu}", f"-DWINDAOT_ABI={abi}", f"-DWINDAOT_MIN_OS={api}",
                                     "-P", CHECK], text=True)
    elf = subprocess.run([reader, "-W", "-l", "-d", "--dyn-syms", image], text=True, check=True,
                         env={**os.environ, "LC_ALL": "C"}, capture_output=True)
    if elf.stderr:
        print(elf.stderr, file=sys.stderr, end="")
    needed = re.findall(r"\(NEEDED\).*?\[(.*?)\]", elf.stdout)
    require("INTERP" not in elf.stdout and set(needed) <= {"libdl.so", "libc.so", "libm.so"} and
            re.search(r"FUNC\s+GLOBAL\s+DEFAULT\s+\d+\s+windaot_main\b", elf.stdout), "Unexpected exports or dependencies")
    return dict(abi=abi, api=api, probe=probe, profile=profile, entry=entry, sha256=sha, needed=needed, elf=check.strip(),
                readelfDiagnostics=elf.stderr.splitlines(), arguments=export.get("arguments", []),
                exportSha256=digest(manifest), targetSha256=digest(target), apkSha256=before, inputSha256=il_hash)


def run(args):
    abi = args.abi
    _, _, api, _, emu, cpu, _, ptr = ABIS[abi]
    require(not args.no_vfp or abi == "armeabi", "--no-vfp is only for armeabi")
    require(not args.tzdata or abi == "mips64", "--tzdata expects the API 21 MIPS64 root")
    require(not args.allow_missing_tzdata or abi == "mips64", "Only the minimal MIPS64 root needs --allow-missing-tzdata")
    suffix = "64" if ptr == 8 else ""
    linker = "system/bin/linker" + suffix
    libs = "system/lib" + suffix
    launcher = "system/bin/launch"
    il_hash = digest(args.input) if args.input else args.input_sha256.lower()
    proof = read(args.launchers / abi / "proof.json")
    require(proof["cpp"] == digest(SOURCE) and proof["abi"] == abi and proof["api"] == api and proof["ndk"] == NDK,
            "Wrong launcher identity. Run the build command for this test.")
    qemu = shutil.which("qemu-" + emu)
    require(qemu, f"Need qemu-{emu} in PATH")
    out = args.out.resolve()
    out.mkdir(parents=True)
    with TemporaryDirectory(dir=out) as temp:
        root = Path(temp)
        report = extract(args.project, root, abi, api, ptr, il_hash, args.apk_sha256, args.probe)
        files = {LIB: report["sha256"]}
        for name in (linker, libs + "/libc.so", libs + "/libm.so", launcher):
            src = args.launchers / abi / "launch" if name == launcher else args.sysroots / abi / name
            dst = root / name
            dst.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(src, dst)
            files[name] = digest(dst)
            require(files[name] == digest(src), f"Changed file: {src}")
            check_image(dst, abi, linker)
        require(files[launcher] == proof["sha256"], "Launcher changed")
        if args.tzdata:
            dst = root / ZONE
            dst.parent.mkdir(parents=True)
            shutil.copyfile(args.tzdata, dst)
            files[ZONE] = digest(dst)
            with dst.open("rb") as stream:
                header = stream.read(12)
            require(files[ZONE] == digest(args.tzdata) and re.fullmatch(br"tzdata[0-9]{4}[a-z]\x00", header),
                    "Expected an Android tzdata file")
            report["tzdataVersion"] = header[6:11].decode("ascii")
        note = subprocess.check_output(["readelf", "-W", "-x", ".note.android.ident", root / launcher],
                                       text=True, env={**os.environ, "LC_ALL": "C"})
        raw = bytes.fromhex(" ".join(re.findall(r"^\s*0x[0-9a-f]+\s+((?:[0-9a-f]{8}\s+){1,4})", note, re.M)))
        require(raw[12:29] == b"Android\0" + api.to_bytes(4, "little") + b"r16b\0" and raw[88:96] == b"4479499\0",
                "Launcher ABI/API note does not match the expected r16b build")
        (root / launcher).chmod(0o755)
        (root / "data").mkdir()
        env = dict(HOME=str(root), TMPDIR=str(root), LANG="C", TZ="UTC", ANDROID_ROOT="/system", ANDROID_DATA="/data")
        report.update(files=files, launcherSource=proof["cpp"], qemu=digest(Path(qemu)),
                      qemuVersion=subprocess.check_output([qemu, "--version"], text=True).splitlines()[0],
                      environment=env, allowMissingTzdata=args.allow_missing_tzdata, runs={})
        expected = (f"target={abi} process={TARGETS[abi][2]} rid={report['profile']['runtimeIdentifier']} width={ptr}\n"
                    f"AndroidRuntime PASS {abi} {TEXT}\n").encode()
        if args.probe == "IntegerProbe":
            expected = f"{ptr}\ninteger-ok\n".encode()
        cases = ["run1", "run2", "run3", "missing"]
        if args.trace:
            cases.append("trace")
        if args.no_vfp:
            cases.append("soft")
        for label in cases:
            model = cpu + (",vfp=off" if label == "soft" else "")
            cmd = [qemu, "-cpu", model, "-L", str(root), "-E", "LD_LIBRARY_PATH=/" + libs]
            if label == "trace":
                cmd.append("-strace")
            app = "/missing-windaot-app.so" if label == "missing" else "/" + LIB
            cmd.extend([str(root / launcher), app, abi, TEXT])
            p = subprocess.run(cmd, cwd=root, env=env, stdin=subprocess.DEVNULL, capture_output=True, timeout=60)
            (out / (label + ".stdout")).write_bytes(p.stdout)
            (out / (label + ".stderr")).write_bytes(p.stderr)
            row = dict(command=cmd, exit=p.returncode, stdout=p.stdout.decode(errors="replace").splitlines())
            if label != "trace":
                row["stderr"] = p.stderr.decode(errors="replace").splitlines()
            if label == "missing":
                passed = (p.returncode == 127 and not p.stdout and p.stderr.startswith(b"dlopen:")
                          and app.encode() in p.stderr and b"not found" in p.stderr)
            else:
                passed = p.returncode == 0 and p.stdout == expected
                if label == "trace":
                    paths = [LIB, libs + "/libc.so", libs + "/libm.so"]
                    if args.tzdata:
                        paths.append(ZONE)
                    # Lollipop joins ANDROID_ROOT and the timezone path with two slashes.
                    opened = {Path(path) for path in re.findall(r'\bopen(?:at)?\([^"\n]*"(/[^"]+)",[^\n]*\) = \d+',
                                                                p.stderr.decode(errors="replace"))}
                    row["opened"] = [file for file in paths if Path("/") / file in opened]
                    passed &= row["opened"] == paths
                else:
                    passed &= not p.stderr or (args.allow_missing_tzdata and p.stderr == NO_TZDATA)
            row["passed"] = bool(passed)
            report["runs"][label] = row
            print(abi, label, p.returncode, row["passed"], flush=True)
        require(all(digest(root / name) == sha for name, sha in files.items()), "Runtime input changed")
        report["passed"] = all(case["passed"] for case in report["runs"].values())
        save(out / "report.json", report)
        require(report["passed"], f"Unexpected guest results. See {out}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    actions = parser.add_subparsers(dest="action", required=True)
    builder = actions.add_parser("build")
    builder.add_argument("--ndk", required=True, type=Path)
    builder.add_argument("--out", required=True, type=Path)
    runner = actions.add_parser("run")
    for name in ("project", "launchers", "sysroots", "out"):
        runner.add_argument("--" + name, required=True, type=Path)
    runner.add_argument("--abi", required=True, choices=ABIS)
    runner.add_argument("--probe", choices=("AndroidRuntime", "IntegerProbe"), default="AndroidRuntime")
    inputs = runner.add_mutually_exclusive_group(required=True)
    inputs.add_argument("--input", type=Path, help="Original managed probe DLL")
    inputs.add_argument("--input-sha256", help="Pinned managed probe DLL SHA-256")
    runner.add_argument("--apk-sha256", help="Optional independent APK pin")
    runner.add_argument("--trace", action="store_true", help="Add a run tracing opens of APK library, libc and libm")
    runner.add_argument("--no-vfp", action="store_true", help="Add an arm926,vfp=off run")
    zones = runner.add_mutually_exclusive_group()
    zones.add_argument("--tzdata", type=Path, help="Android 5.0 /system/usr/share/zoneinfo/tzdata for MIPS64")
    zones.add_argument("--allow-missing-tzdata", action="store_true",
                       help="Also accept the three known missing-zone diagnostics on minimal MIPS64 Bionic")
    args = parser.parse_args()
    if args.action == "build":
        build(args.ndk.resolve(), args.out.resolve())
    else:
        run(args)
