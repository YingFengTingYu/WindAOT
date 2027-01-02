"""Check the lazy import fixture and public Android library exports. No device needed."""
from argparse import ArgumentParser
from csv import DictReader
from pathlib import Path
import platform
import subprocess
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Threading"))
from ndk import TRIPLES

ACCOUNT = {"geteuid", "getuid", "getegid", "getgid", "getgroups", "getpwuid"}
EXPORTS = {
    "libc.so": ACCOUNT | {"getpid", "access", "getpwuid_r", "chmod", "fchmod"},
    "libdl.so": {"dlopen", "dlclose", "dlsym"},
    "liblog.so": {"__android_log_write"},
}
ABSENT = "WindMissing_9d41c471"
ALIAS = "WindPrivateAlias_9d41c471"


def report(path, assembly, expected):
    with (path / "s0-boundaries.tsv").open(encoding="utf-8-sig") as source:
        rows = list(DictReader(source, delimiter="\t"))
    imports = {(r["owner"], r["member"]) for r in rows
               if r["callerAssembly"] == assembly and r["kind"] == "native-lazy"}
    if imports != expected:
        raise ValueError(f"{assembly}: unexpected or missing imports {imports ^ expected}")
    if assembly == "Identity":
        pal = {r["member"] for r in rows if r["kind"] == "native-direct" and r["owner"] == "libSystem.Native"}
        missing = {"SystemNative_ChMod", "SystemNative_FChMod", "SystemNative_GetPwUidR", "SystemNative_GetEUid"} - pal
        if missing:
            raise ValueError(f"Missing System.Native calls {missing}")
    print("PASS", assembly, "imports", len(imports))


def directories(ndk, legacy):
    for api in (21, 24, 35):
        for triple in TRIPLES.values():
            yield ndk / "sysroot/usr/lib" / triple / str(api)
    if legacy:
        for cpu in ("arm", "x86", "mips", "arm64", "x86_64", "mips64"):
            api = 21 if cpu.endswith("64") else 14
            lib = "lib64" if cpu in ("x86_64", "mips64") else "lib"
            yield legacy / f"platforms/android-{api}/arch-{cpu}/usr" / lib


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--ndk", type=Path, required=True, help="NDK r27d")
    parser.add_argument("--legacy", type=Path, help="Optional NDK r16b")
    parser.add_argument("--interop", type=Path, help="Optional Interop --check report")
    parser.add_argument("--identity", type=Path, help="Optional Identity --check report")
    args = parser.parse_args()
    if args.interop:
        report(args.interop, "Interop", {(ABSENT, ABSENT), (ALIAS, "getpid"), ("c", "getpid"),
                                         ("libc.so", "access"), ("libc.so", ABSENT)})
    if args.identity:
        report(args.identity, "Identity", {("libc.so", name) for name in ACCOUNT})

    host = platform.system().lower()
    root = args.ndk / "toolchains/llvm/prebuilt" / (host + "-x86_64")
    nm = root / "bin" / ("llvm-nm.exe" if host == "windows" else "llvm-nm")
    count = 0
    for folder in directories(root, args.legacy):
        for library, names in EXPORTS.items():
            path = folder / library
            text = subprocess.check_output([nm, "-D", "--defined-only", "-j", path], text=True)
            exports = {line.split("@")[0] for line in text.splitlines()}
            if names - exports or ABSENT in exports:
                raise ValueError(f"Unexpected public exports in {path}, missing {names - exports}")
            count += 1
    print("PASS NDK library tables", count)


if __name__ == "__main__":
    main()
