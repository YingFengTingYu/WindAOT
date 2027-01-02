"""Inspect Bionic's declared libc exports. Requires r27d and optionally r16b, no device."""
from argparse import ArgumentParser
from pathlib import Path
import platform
import subprocess

TRIPLES = {"arm": "arm-linux-androideabi", "arm64": "aarch64-linux-android",
           "x86": "i686-linux-android", "x86_64": "x86_64-linux-android"}
REQUIRED = {"getpid", "pthread_self", "pthread_create", "pthread_join", "pthread_getattr_np",
            "pthread_cond_init", "pthread_condattr_init", "pthread_cond_wait", "pthread_cond_timedwait",
            "pthread_cond_signal", "pthread_mutex_lock", "pthread_mutex_unlock", "clock_gettime",
            "sigaction", "sigprocmask", "pthread_sigmask", "pipe2"}
OPTIONAL = ["pthread_condattr_setclock", "pthread_getname_np", "pthread_sigmask64", "sigaction64",
            "pthread_cond_clockwait", "pthread_cancel", "pthread_setcancelstate"]


def inspect(nm, libc, cpu, api):
    raw = subprocess.check_output([nm, "-D", "--defined-only", "-j", libc], text=True)
    exported = {s.split("@")[0] for s in raw.splitlines()}
    missing = REQUIRED - exported
    if missing:
        raise ValueError(f"{libc}: missing {sorted(missing)}")
    flags = "".join("+" if symbol in exported else "-" for symbol in OPTIONAL)
    expected = "".join("+" if api >= level else "-" for level in (21, 26, 28, 28, 30)) + "--"
    if flags != expected:
        raise ValueError(f"{libc}: {flags}, expected {expected}")
    print(f"{cpu:7} API {api} {flags}")


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--ndk", type=Path, required=True)
    parser.add_argument("--legacy", type=Path)
    args = parser.parse_args()
    host = platform.system().lower()
    root = args.ndk / "toolchains/llvm/prebuilt" / (host + "-x86_64")
    nm = root / "bin" / ("llvm-nm.exe" if host == "windows" else "llvm-nm")
    print("Columns:", *OPTIONAL)
    if args.legacy:
        print("Legacy", args.legacy)
        for api in (14, 19, 21, 26):
            cpus = ["arm", "x86", "mips"]
            if api >= 21:
                cpus.extend(["arm64", "x86_64", "mips64"])
            for cpu in cpus:
                arch = args.legacy / f"platforms/android-{api}/arch-{cpu}"
                lib = "lib64" if cpu in ("mips64", "x86_64") else "lib"
                inspect(nm, arch / "usr" / lib / "libc.so", cpu, api)
    print("Unified", args.ndk)
    for api in (21, 24, 26, 28, 30, 35):
        for cpu, triple in TRIPLES.items():
            inspect(nm, root / "sysroot/usr/lib" / triple / str(api) / "libc.so", cpu, api)


if __name__ == "__main__":
    main()
