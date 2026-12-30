"""Exercise packaged AndroidRuntime JNI in AOSP ART under Linux qemu-user."""
import argparse
import json
from pathlib import Path
import resource
import shutil
import subprocess
from zipfile import ZipFile

from acquire import HERE, digest, inventory, require, runtime
from probe import CPU, TEXT, elf


MODES = ("smoke", "load", "single", "twice")
LIB = "libwindaot_app.so"
BCP = ":".join([
    *("/apex/com.android.art/javalib/" + name + ".jar" for name in
      "core-oj core-libart okhttp bouncycastle apache-xml".split()),
    "/apex/com.android.i18n/javalib/core-icu4j.jar",
    "/apex/com.android.conscrypt/javalib/conscrypt.jar",
])


def build(args):
    out = args.out
    source = HERE / "MainActivity.java"
    opts = ["-XX:-UsePerfData", f"-Djava.io.tmpdir={out}", f"-Duser.home={out}"]
    subprocess.run(["javac", *("-J" + opt for opt in opts), "--release", "8", "-encoding", "UTF-8",
                    "-d", out, source], check=True)
    subprocess.run(["java", *opts, "-cp", args.d8, "com.android.tools.r8.D8", "--min-api", "35",
                    "--lib", args.android_jar, "--output", out, out / "org/windaot/host/MainActivity.class"],
                   check=True)
    dex = out / "classes.dex"
    dex.chmod(0o444)
    return dict(source=digest(source), dex=digest(dex), d8=digest(args.d8), androidJar=digest(args.android_jar))


def library(args):
    dest = args.out / LIB
    apk = None
    if args.apk:
        apk = digest(args.apk)
        with ZipFile(args.apk) as package:
            entry = "lib/riscv64/" + LIB
            require(package.namelist().count(entry) == 1 and "classes.dex" in package.namelist()
                    and "AndroidManifest.xml" in package.namelist(), "Unexpected APK structure")
            with package.open(entry) as src, dest.open("xb") as dst:
                shutil.copyfileobj(src, dst)
        require(apk == digest(args.apk), "APK changed during extraction")
    elif args.native:
        shutil.copyfile(args.native, dest)
        require(digest(args.native) == digest(dest), "Library changed during copy")
    else:
        require(args.cases == ["smoke"], "Pass --apk or --native for JNI tests")
        return None
    metadata = elf(dest, {"Java_org_windaot_host_MainActivity_nativeMain"})
    # Keep the unpinned control runnable to reproduce unload failures on ART.
    return dict(apk=apk, **metadata)


def run(args, mode):
    work = args.out / mode
    temp = work / "data/local/tmp"
    temp.mkdir(parents=True)
    (work / "data/dalvik-cache/riscv64").mkdir(parents=True)
    env = dict(LANG="C.UTF-8", TZ="UTC", PATH="/usr/bin:/bin", HOME=str(work), TMPDIR=str(temp),
               ANDROID_ROOT="/system", ANDROID_DATA=str(work / "data"), BOOTCLASSPATH=BCP,
               ANDROID_ART_ROOT="/apex/com.android.art", ANDROID_I18N_ROOT="/apex/com.android.i18n",
               ANDROID_TZDATA_ROOT="/apex/com.android.tzdata")
    command = ["unshare", "--user", "--map-current-user", "--net", "--", str(args.qemu),
               "-cpu", CPU, "-L", str(args.root)]
    if args.trace:
        command.append("-strace")
    command.append(str(args.root / "system/bin/dalvikvm64"))
    if args.check_jni:
        command.append("-Xcheck:jni")
    command.extend(["-Xint", "-Xms32m", "-Xmx128m", "-Ximage:/system/framework/boot.art",
                    "-Djava.library.path=" + str(args.out), "-cp", str(args.out / "classes.dex"),
                    "org.windaot.host.MainActivity", mode, str(args.out / LIB), str(work), args.abi, TEXT])
    with (work / "stderr").open("xb") as err:
        p = subprocess.run(command, env=env, cwd=work, stdin=subprocess.DEVNULL,
                           stdout=subprocess.PIPE, stderr=err, timeout=90)
    (work / "stdout").write_bytes(p.stdout)
    lines = p.stdout.decode(errors="replace").splitlines()
    marker = f"ART {mode} PASS" + (" " + TEXT if mode == "smoke" else "")
    # Java checks the complete managed output and exception. Always wait for ART
    # teardown: a JNI call can succeed but a background worker can fault on unload.
    passed = p.returncode == 0 and lines[-1:] == [marker]
    if not args.trace:
        passed &= (work / "stderr").stat().st_size == 0
    print(mode, "exit", p.returncode, "PASS" if passed else "FAIL", flush=True)
    return dict(command=command, env=env, exit=p.returncode, stdout=lines, passed=passed)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, required=True)
    parser.add_argument("--qemu", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--d8", type=Path, required=True, help="Android build-tools lib/d8.jar")
    parser.add_argument("--android-jar", type=Path, required=True)
    source = parser.add_mutually_exclusive_group()
    source.add_argument("--apk", type=Path)
    source.add_argument("--native", type=Path, help="Diagnostic standalone libwindaot_app.so")
    parser.add_argument("--abi", choices=("auto", "riscv64"), default="riscv64")
    parser.add_argument("--cases", nargs="+", choices=MODES, default=list(MODES))
    parser.add_argument("--trace", action="store_true", help="Write QEMU syscall traces to stderr logs")
    parser.add_argument("--check-jni", action="store_true")
    args = parser.parse_args()
    args.root, args.out, args.qemu = (p.resolve() for p in (args.root, args.out, args.qemu))
    require(len(set(args.cases)) == len(args.cases), "Duplicate test")
    require(not args.out.is_relative_to(args.root), "Keep test output outside the runtime")
    resource.setrlimit(resource.RLIMIT_CORE, (0, 0))
    require(inventory(args.root) == json.loads((args.root / "files.json").read_text()), "ART files changed")
    args.out.mkdir(parents=True)
    report = dict(build=runtime.BUILD, runtime=digest(args.root / "files.json"), qemu=digest(args.qemu),
                  library=library(args), java=build(args), cases={})
    for mode in args.cases:
        report["cases"][mode] = run(args, mode)
        (args.out / "report.json").write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n")
    if not all(row["passed"] for row in report["cases"].values()):
        raise SystemExit(1)


if __name__ == "__main__":
    main()
