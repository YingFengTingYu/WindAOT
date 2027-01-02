"""Check native Join, detach and signal finalization in a temporary macOS export."""
import argparse
import os
from pathlib import Path
import re
import subprocess
import tempfile


HERE = Path(__file__).resolve().parent
COUNTER = r"""
static std::atomic<int> started{0}, destroyed{0}, joined{0}, detached{0}, errors{0};
static void* markers[1024];
static void trackSignal(void* signal) {
    int index = started++;
    if (index >= 1024) { ++errors; return; }
    // Store a static sentinel. A signal pointer here would keep it alive.
    markers[index] = &started;
    if (GC_general_register_disappearing_link(&markers[index], signal) != GC_SUCCESS)
        ++errors;
}
static void* GC_CALLBACK countMarked(void* count) {
    for (auto marker : markers)
        if (marker) ++*static_cast<int*>(count);
    return nullptr;
}
extern "C" void ReportThreadSignals() {
    int marked = 0;
    GC_call_with_alloc_lock(countMarked, &marked);
    std::fprintf(stderr, "SIGNALS started=%d destroyed=%d joined=%d detached=%d marked=%d errors=%d\n",
        started.load(), destroyed.load(), joined.load(), detached.load(), marked, errors.load());
}
"""


def instrument(root):
    # Add a counter only in this test's fresh export. The app host uses
    # _Exit, which skips both global destructors and registered exit hooks.
    tasks = root / "native/runtime/core/dn2cpp_tasks.cpp"
    main = root / "apple/ManagedMain.m"
    for path in (tasks, main):
        if path.resolve() != path or path.stat().st_nlink != 1:
            raise ValueError(f"Expected an independent generated file at {path}")
    source = tasks.read_text()
    host = main.read_text()
    if host.count("_Exit(result);") != 1:
        raise ValueError("Unrecognized console layout")
    register = ("GC_register_finalizer_unreachable(ordinary, dn2cpp_darwin_destroy_thread_signal, "
                "nullptr, nullptr, nullptr);")
    hooks = {
        "struct Dn2CppThreadSync\n{": COUNTER + "struct Dn2CppThreadSync\n{",
        register: "{ " + register + " trackSignal(ordinary); }",
        "try { th->join(); }": "try { th->join(); ++joined; }",
        "if (th->joinable()) th->detach();": "if (th->joinable()) { th->detach(); ++detached; }",
        "if (!th->joinable()) delete th;": "if (!th->joinable()) delete th; else ++errors;",
        "signal->~Dn2CppThreadSync();": "signal->~Dn2CppThreadSync(); ++destroyed;",
    }
    for anchor, replacement in hooks.items():
        if source.count(anchor) != 1:
            raise ValueError(f"Unrecognized Thread implementation at {anchor}")
        source = source.replace(anchor, replacement)
    tasks.write_text(source)
    main.write_text("extern void ReportThreadSignals(void);\n" +
                    host.replace("_Exit(result);", "ReportThreadSignals(); _Exit(result);"))


def check(tool, pack, external, repeat):
    with tempfile.TemporaryDirectory() as folder:
        work = Path(folder).resolve()
        source, build, managed = work / "source", work / "build", work / "managed"
        jobs = os.environ.get("CMAKE_BUILD_PARALLEL_LEVEL") or "2"
        subprocess.run(["dotnet", "build", HERE, "-c", "Release", "-m:1", "-p:NativeExit=true", "-p:SignalStress=true",
                        "--artifacts-path", work / "obj", "-o", managed], check=True)
        subprocess.run([tool, managed / "ThreadLifetime.dll", "--platform", "macos", "--abi", "osx-arm64",
                        "--external-runtime-pack" if external else "--runtime-pack", pack,
                        "--invariant-globalization", "true", "--apple-native", HERE / "NativeExit.c",
                        "--jobs", jobs, "-o", source], check=True)
        instrument(source)
        subprocess.run(["cmake", "-G", "Ninja", "-S", source, "-B", build,
                        "-DCMAKE_BUILD_TYPE=Release"], check=True)
        subprocess.run(["cmake", "--build", build, "--target", "app", "--parallel", jobs], check=True)
        for mode, name in enumerate(("stop-the-world", "incremental")):
            env = {**os.environ, "DN2CPP_GC_INCREMENTAL": str(mode), "DN2CPP_GC_STATS": "1"}
            for _ in range(repeat):
                p = subprocess.run([build / "bin/ThreadLifetime"], capture_output=True, timeout=65, env=env, text=True)
                output = p.stdout + p.stderr
                counts = re.findall(r"^SIGNALS started=(\d+) destroyed=(\d+) joined=(\d+) detached=(\d+) "
                                    r"marked=(\d+) errors=(\d+)$", output, re.M)
                if (p.returncode or len(counts) != 1 or "GC mode: " + name not in output or
                        "PASS late joins after native thread-local teardown" not in output or
                        output.count("PASS retained thread objects after collection") != 3):
                    raise RuntimeError(output)
                started, destroyed, joined, detached, marked, errors = map(int, counts[0])
                # Join the 3 gate threads, 12 triples, and 192 of each batch
                # of 256. All unreachable unjoined threads must be detached.
                if (started != 39 + 3 * 256 or joined != 39 + 3 * 192 or errors or
                        destroyed + marked != started or marked > 3 or
                        not 3 * 64 - marked <= detached <= 3 * 64):
                    raise RuntimeError(output)
                print(f"PASS {name}  {started=} {destroyed=} {joined=} {detached=} {marked=} {errors=}", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tool", type=Path, required=True)
    packs = parser.add_mutually_exclusive_group(required=True)
    packs.add_argument("--pack", type=Path)
    packs.add_argument("--external", type=Path)
    parser.add_argument("--repeat", type=int, default=1)
    args = parser.parse_args()
    if args.repeat < 1:
        parser.error("--repeat must be positive")
    check(args.tool.resolve(), (args.pack or args.external).resolve(), bool(args.external), args.repeat)
