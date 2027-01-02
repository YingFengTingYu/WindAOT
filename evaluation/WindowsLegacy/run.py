"""Build desktop PE probes in a VS developer shell. Guest runs are separate."""
import argparse
import ctypes
from contextlib import contextmanager
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys

HERE = Path(__file__).resolve().parent
EVAL = HERE.parent
SYSTEMS = {
    "xp": "5.1.2600 sp=3 arch=0",
    "xp64": "5.2.3790 sp=2 arch=9",
    "vista": "6.0.6002 sp=2 arch=9",
    "win7": "6.1.7601 sp=1 arch=9",
    "win8": "6.2.9200 sp=0 arch=9",
}
NUMERIC = ("FloatBoundaries", "FloatingFormats", "FloatingSpanFormats")
REFLECTION = ("TypeSerializable", "TypeGenericVirtual")
APP_CONTEXT = ("AppContextActivitySwitch", "AppContextRuntimeProperties")
RUNTIME_CONTRACTS = ("TaskWaitAllArray", "UnmanagedCallbackReachability", "InheritedStreamMemberRef",
                     "ScalarFrames")
ARGUMENTS = {"ScalarFrames": ("--dispatch-trace",)}
COMPARE = (*NUMERIC, *REFLECTION, *APP_CONTEXT, *RUNTIME_CONTRACTS,
           "LegacyProviders", "LegacyProtectedMemory", "LegacyFloatOrder", "LegacyHandles", "LegacyProcesses",
           "LegacyShell", "LegacyProcessIO", "LegacyRegistry", "LegacyEvents")
SMOKE = dict((p.split("/")[-1], p) for p in (
    "FrameworkStrings/Baseline", "Exceptions/Exceptions", "UnitTests/UnitTests",
    "Reflection/Reflection", "DynamicGenerics/DynamicGenerics",
    "AttributeTrimming/AttributeTrimming", "Preinitialization/Preinitialization",
    "StackTraceMetadata/StackTraceMetadata", "Win32Resources/Win32Resources",
    "FrameworkStrings/UseSystemResourceKeys", "Reflection/Reflection_FromUsage",
    "StackTraceMetadata/StackTraceMetadata_Stripped", "PInvoke/PInvoke"))
# The extra NativeAOT project uses the upstream xUnit generator and needs
# an offline xUnit package cache. Keep the default smoke set self-contained.
UPSTREAM = {**SMOKE, "GenerateUnmanagedEntryPoints": "GenerateUnmanagedEntryPoints/GenerateUnmanagedEntryPoints"}
NAMED_EXPORTS = {
    "UnmanagedCallbackReachability": ({"wind_test_named_export"}, set()),
    "GenerateUnmanagedEntryPoints": ({"MainAssemblyMethod", "ReferencedAssembly1Method"},
                                      {"ReferencedAssembly2Method"}),
}
BCL = (
    "LegacyStorage", "LegacyCrypto", "LegacyCipher", "LegacyCancellation", "LegacyImports", "LegacyProviders",
    "LegacyProtectedMemory", "LegacyFloatOrder", "LegacyHandles", "LegacyProcesses", "LegacyShell",
    "LegacyProcessIO", "LegacyRegistry", "LegacyEvents", "LegacyLinks", "LegacyInterfaces", "LegacyUnicast",
    "LegacyCng", "LegacyDnsRecords", "LegacyHttpApi",
    "GenericDispatch", "GenericReflectionCalls",
    "ExceptionEvents", "AtomicCounters", "AsyncWaits", "RegisteredWaits", "BlockingPool",
    "TaskContracts", "NamedMutexHandles", "WindowsPipes", "MappedFiles", "MappedFilePortable",
    "WindowsOverlappedFiles", "WindowsFilePaths", "AsyncFiles", "ProcessTimes",
    "SocketEvents", "HttpLoopback", "HttpCallback", "WindowsDateData", "WindowsCalendars", "WindowsInterop",
    "WindowsMarshalling", "WindowsHResults", "WindowsApartments", "ProcessEnvironment",
    "ProcessExitEvents", "ThreadIds", "FileWatch", "SyncFileCancellation",
    *NUMERIC)
EXTRA = ("ManagedWaits", "ThreadLocalValues", "SharedThreadStatics", "CancellationEvents",
         "CancellationDisposeAsync", "UserInterfaceCulture", "CultureFlow", "WindowsStringOwnership",
         "ArchiveFiles", *APP_CONTEXT, *REFLECTION, *RUNTIME_CONTRACTS)


def sha(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def save(path, value):
    path.write_text(json.dumps(value, indent=2) + "\n", encoding="utf-8")


def load(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def same_text(control, output):
    return (control.read_bytes().splitlines() == output.read_bytes().splitlines()
            and control.stat().st_size != 0)


def check_named_exports(case, output):
    names = {name.decode("ascii") for name in re.findall(
        rb"(?m)^[ \t]*\d+[ \t]+[0-9A-Fa-f]+[ \t]+[0-9A-Fa-f]+[ \t]+([a-zA-Z0-9_@]+)(?=\s|$)", output)}
    required, excluded = NAMED_EXPORTS[case]
    for name in sorted(required):
        if name not in names:
            raise ValueError(f"Missing unmangled {name}")
    for name in sorted(excluded):
        if any(re.fullmatch("_?" + re.escape(name) + r"(@\d+)?", export) for export in names):
            raise ValueError(f"Unexpected export {name}")


def check_callback_export(case, exe, log):
    if run(log, ["dumpbin", "/nologo", "/exports", exe]):
        raise ValueError("Cannot inspect the unmanaged callback exports")
    check_named_exports(case, log.read_bytes())


def same_guest_text(case, control, output, code_page):
    if same_text(control, output):
        return True
    # The redirected Windows console on XP can use the system ANSI code
    # page. Only this probe emits non-ASCII text. Require an exact Unicode
    # match and a recorded guest code page, without replacement characters.
    if case != "AppContextRuntimeProperties" or not code_page:
        return False
    try:
        expected = control.read_bytes().decode("utf-8").splitlines()
        actual = output.read_bytes().decode(f"cp{code_page}").splitlines()
        return bool(expected) and expected == actual
    except (LookupError, UnicodeError):
        return False


def run(log, command, env=None, timeout=3600):
    with log.open("wb") as f:
        try:
            return subprocess.run(command, shell=False, stdin=subprocess.DEVNULL, stdout=f,
                                  stderr=subprocess.STDOUT, env=env, timeout=timeout).returncode
        except subprocess.TimeoutExpired:
            f.write(b"\nTIMEOUT\n")
            return "timeout"


@contextmanager
def single_cpu():
    # The unmodified Exceptions project requires Server GC on multiple CPUs.
    # Keep this supplemental run separate from the ordinary result.
    win = ctypes.windll.kernel32
    process = ctypes.c_void_p(-1)
    mask, system = ctypes.c_size_t(), ctypes.c_size_t()
    if not win.GetProcessAffinityMask(process, ctypes.byref(mask), ctypes.byref(system)):
        raise ctypes.WinError()
    if not win.SetProcessAffinityMask(process, ctypes.c_size_t(mask.value & -mask.value)):
        raise ctypes.WinError()
    try:
        yield
    finally:
        if not win.SetProcessAffinityMask(process, mask):
            raise ctypes.WinError()


def export_bcl(args, case, path, row):
    project = (HERE if case.startswith("Legacy") else EVAL) / case
    properties = []
    if case in REFLECTION:
        project = EVAL / "BclTests" / case / "Probe.csproj"
    if case in REFLECTION or case == "InheritedStreamMemberRef":
        properties.append("-p:AssemblyName=" + case)
    il = path / "managed"
    row["managed"] = run(path / "managed.log", [
        "dotnet", "build", project, "-c", "Release", "-o", il,
        "--artifacts-path", path / "il", "-m:1", "-p:NuGetAudit=false", *properties])
    if row["managed"]:
        return
    cmd = [args.tool, il / (case + ".dll"), "--platform", "windows", "--target", args.arch,
           "--runtime-pack", args.runtime_pack, "--jobs", args.jobs, "-o", path / "generated"]
    if args.min_os:
        cmd += ["--min-os", args.min_os]
    if case == "GenericReflectionCalls":
        cmd += ["--rdxml", project / "rd.xml"]
    row["export"] = run(path / "export.log", cmd)


def build_case(args, case, path, row, runtimes):
    companions = {}
    if case in UPSTREAM:
        report = load(path / "report.json")
        row["managed"] = report["steps"].get("build", {}).get("exit")
        row["export"] = report["classification"]
        if row["export"] != "export-only" or not report["original_sources_unchanged"]:
            return
        companions = report.get("companion", {})
    else:
        path.mkdir()
        export_bcl(args, case, path, row)
        if row.get("export") != 0:
            return
    gen, build = path / "generated", path / "native"
    manifest = load(gen / "windaot.json")
    if (manifest["targetProfile"]["minOS"] != (args.min_os or "6.1") or
            manifest["target"] != args.arch or manifest["app"] != case):
        raise ValueError(f"Unexpected export profile for {case}")
    shutil.copyfile(gen / "windaot.json", path / "export.json")
    key = manifest["invariantGlobalization"]
    cmd = ["cmake", "-S", gen, "-B", build, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release",
           "-DWINDAOT_BUILD_ARCH=" + args.arch, "-DDN2CPP_USE_CURL=OFF"]
    if key in runtimes:
        cmd += ["-DDN2CPP_RUNTIME_EXPORT=" + str(runtimes[key])]
    else:
        # A runtime shared by other probes must include their compression backends.
        cmd += ["-DDN2CPP_USE_" + lib + "=ON" for lib in ("ZLIB", "BROTLI", "ZSTD")]
    row["configure"] = run(path / "configure.log", cmd)
    if row["configure"]:
        return
    log = path / "compile.log"
    row["build"] = run(log, ["cmake", "--build", build, "--parallel", args.jobs, "--target", "app"])
    exe = build / "bin" / (case + ".exe")
    # A failed post-link check can leave the linked file behind. Record it,
    # but never stage that file or count it as passing PE inspection.
    row["compile"] = "pass" if b"Linking CXX executable" in log.read_bytes() else "incomplete"
    if row["compile"] != "pass":
        return
    row["link"] = "pass" if exe.is_file() else "failed"
    if not exe.is_file():
        return
    row["sha256"] = sha(exe)
    row["dumpbin"] = run(path / "imports.txt", ["dumpbin", "/headers", "/imports", exe])
    row["pe"] = run(path / "pe.log", [
        "cmake", "-DWINDAOT_IMAGE=" + str(exe), "-DWINDAOT_CPU=" + args.arch,
        "-DWINDAOT_MIN_OS=" + (args.min_os or "6.1"),
        "-DWINDAOT_DUMPBIN=" + shutil.which("dumpbin"), "-P", gen / "CheckWindows.cmake"])
    summary = re.search(r"WindAOT PE .*", (path / "pe.log").read_text(errors="replace"))
    if summary:
        row["pe_summary"] = summary.group()
    stamp = build / "CMakeFiles/windaot-program-Release.verified"
    if row["build"] or row["dumpbin"] or row["pe"] or not stamp.is_file():
        return
    if case in NAMED_EXPORTS:
        check_callback_export(case, exe, path / "named-exports.txt")
    for name, digest in companions.items():
        if Path(name).name != name or not name.lower().endswith(".dll"):
            raise ValueError("Invalid native companion name")
        dll = path / "companion" / "native" / name
        if sha(dll) != digest:
            raise ValueError("Native companion changed")
        companion = row.setdefault("companion", {})[name] = {"sha256": digest}
        companion["dumpbin"] = run(path / (name + "-imports.txt"), ["dumpbin", "/headers", "/imports", dll])
        companion["pe"] = run(path / (name + "-pe.log"), [
            "cmake", "-DWINDAOT_IMAGE=" + str(dll), "-DWINDAOT_CPU=" + args.arch,
            "-DWINDAOT_DESKTOP_DLL=ON", "-DWINDAOT_MIN_OS=" + (args.min_os or "6.1"),
            "-DWINDAOT_DUMPBIN=" + shutil.which("dumpbin"), "-P", gen / "CheckWindows.cmake"])
        if companion["dumpbin"] or companion["pe"]:
            return
        shutil.copyfile(dll, args.out / "images" / name)
    shutil.copyfile(stamp, path / stamp.name)
    image = args.out / "images" / exe.name
    shutil.copyfile(exe, image)
    row["image"] = image.name
    arguments = ARGUMENTS.get(case, ())
    if arguments:
        row["arguments"] = arguments

    def execute(prefix):
        return [run(path / f"{prefix}{gc}.log", [image, *arguments], {**os.environ, "DN2CPP_GC_INCREMENTAL": gc},
                    timeout=300) for gc in ("0", "1")]
    row["host"] = execute("host")
    if case in COMPARE or case == "UserInterfaceCulture":
        control = path / "control.log"
        row["control"] = run(control, ["dotnet", path / "managed" / (case + ".dll"), *arguments], timeout=300)
        row["matches_control"] = [same_text(control, path / f"host{gc}.log") for gc in (0, 1)]
    if case == "Exceptions":
        with single_cpu():
            row["host_single"] = execute("host-single")
    if key not in runtimes:
        runtimes[key] = build / "dn2cpp-targets.cmake"


def build_all(args):
    cases = args.case or [*SMOKE, *BCL, *EXTRA]
    arch = os.environ.get("VSCMD_ARG_TGT_ARCH")
    if os.name != "nt" or arch != args.arch and not (arch == "amd64" and args.arch == "x64"):
        raise ValueError("Select a developer shell matching --arch")
    if not 1 <= int(args.jobs) <= 64 or len(set(cases)) != len(cases):
        raise ValueError("Use unique cases and 1..64 jobs")
    ctypes.windll.kernel32.SetErrorMode(3)
    smoke = [case for case in cases if case in UPSTREAM]
    if smoke and not args.archive:
        raise ValueError("--archive is required for NativeAOT SmokeTests")
    args.out.mkdir(parents=True)
    (args.out / "images").mkdir()
    result = {"arch": args.arch, "minimum": args.min_os or "6.1", "host": sys.getwindowsversion()[:3],
              "selected": cases,
              "tool_sha256": sha(args.tool), "msvc": os.getenv("VCToolsVersion"),
              "sdk": os.getenv("WindowsSDKVersion"), "cases": {}}
    if smoke:
        cmd = [sys.executable, "-B", EVAL / "NativeAotSmokeTests/windows.py", "--export-only",
               "--tool", args.tool, "--runtime-pack", args.runtime_pack, "--archive", args.archive,
               "--arch", args.arch, "--jobs", args.jobs, "--out", args.out / "smoke"]
        if args.min_os:
            cmd += ["--min-os", args.min_os]
        for case in smoke:
            cmd += ["--project", UPSTREAM[case]]
        result["smoke_driver"] = run(args.out / "smoke.log", cmd, timeout=14400)
    runtimes = {}
    for case in cases:
        path = (args.out / "smoke" if case in UPSTREAM else args.out) / case
        expected = 100 if case in UPSTREAM or case == "GenericReflectionCalls" else 0
        row = result["cases"][case] = {"expected": expected}
        try:
            build_case(args, case, path, row, runtimes)
        except (OSError, ValueError, KeyError) as e:
            row["error"] = str(e)
        save(args.out / "results.json", result)
        print(case, row, flush=True)
    return int(any(row.get("host") != [row["expected"]] * 2 or
                   row.get("control", 0) or not all(row.get("matches_control", [])) or
                   row.get("host_single", [100, 100]) != [100, 100] for row in result["cases"].values()))


def classify(case, system, codes, expected, base):
    if case == "Exceptions" and codes == [42, 42]:
        return "server-gc-prerequisite"
    xp = system.startswith(("version=5.1.", "version=5.2."))
    before_8 = xp or system.startswith(("version=6.0.", "version=6.1."))
    providers = {
        "LegacyCng": (xp, [b"Portable SHA-256 completed"], b"CNG signature provider", b"CNG signature round trip passed"),
        "LegacyDnsRecords": (before_8, [b"Localhost resolved"], b"DNS record queries", b"Localhost DNS record returned"),
        "LegacyHttpApi": (xp, [], b"HTTP Server API v2", b"HTTP Server API v2 session opened"),
        "LegacyUnicast": (xp, [], b"Stable address notification", b"Stable address query completed"),
        # XP can report an IPv4-only snapshot. An incompatible interface
        # configuration must produce the specific unsupported diagnostic.
        "LegacyInterfaces": (xp and codes == [77, 77], [], b"Network interface reporting",
                             b"Local loopback addresses and counters available"),
    }
    if case in providers:
        absent, prerequisites, feature, success = providers[case]
        prefix = feature + b" unsupported: "
        if codes != ([77, 77] if absent else [0, 0]):
            return "failed"
        for mode in (0, 1):
            lines = base.with_suffix(f".{mode}.log").read_bytes().splitlines()
            if not lines or lines[:-1] != prerequisites:
                return "failed"
            if absent:
                if not lines[-1].startswith(prefix) or not lines[-1][len(prefix):].strip():
                    return "failed"
            elif lines[-1] != success:
                return "failed"
        return "unsupported" if absent else "pass"
    if case == "LegacyLinks":
        logs = [base.with_suffix(f".{mode}.log").read_bytes().splitlines() for mode in (0, 1)]
        if xp:
            if codes == [77, 77] and logs == [[b"Symbolic links unsupported on this system"]] * 2:
                return "unsupported"
        elif codes == [0, 0]:
            if logs == [[b"Symbolic link privilege not held"]] * 2:
                return "privilege-unavailable"
            if logs == [[b"Symbolic link resolved"]] * 2:
                return "pass"
        return "failed"
    if case == "SyncFileCancellation" and xp and codes == [77, 77]:
        for mode in (0, 1):
            log = base.with_suffix(f".{mode}.log").read_bytes()
            if not all(word in log for word in (b"read unsupported:", b"write unsupported:")):
                return "failed"
        return "unsupported"
    if codes != [expected, expected]:
        return "failed"
    if case == "Exceptions-single":
        for mode in (0, 1):
            log = base.with_suffix(f".{mode}.log").read_bytes()
            if not all(message in log for message in (b"Exception triggered FirstChanceException event handler",
                                                       b"Exception triggered UnhandledExceptionHandler")):
                return "failed"
    if case == "LegacyImports":
        # This application requests the very same API that the BCL adapts.
        # A global symbol rewrite would hide the missing entry point on XP.
        observed = (b"App observed the absent Windows API" if system.startswith("version=5.")
                    else b"App called the Windows API")
        for mode in (0, 1):
            if base.with_suffix(f".{mode}.log").read_bytes().splitlines() != [
                    b"Local time zone resolved", b"App-owned module stays independent", observed]:
                return "failed"
    if case == "UserInterfaceCulture":
        # The default UI language belongs to the guest, not the build host.
        for mode in (0, 1):
            lines = base.with_suffix(f".{mode}.log").read_bytes().splitlines()
            if not lines or not lines[0] or lines != [
                    lines[0], *([b"True"] * 4), b"ja-JP", b"True", lines[0], b"UI culture end", b"False"]:
                return "failed"
    if case == "WindowsDateData":
        # Date text varies by OS. Assert actual localized month/day data
        # instead of comparing XP's date patterns with a modern host.
        for mode in (0, 1):
            rows = [line.split(b"|") for line in base.with_suffix(f".{mode}.log").read_bytes().splitlines()]
            named = [row for row in rows if len(row) >= 11 and row[0]]
            if not named or any(not row[5] for row in named) or len({r[2] for r in named}) < 2:
                return "failed"
    return "pass"


def guest(args):
    result = load(args.out / "results.json")
    observed = {}
    staged = []
    selected = result.get("selected", result["cases"])
    if args.case and not set(args.case).issubset(selected):
        raise ValueError("Requested cases outside of the build selection")
    cases = args.case or selected
    if args.action == "stage":
        # Fail before publishing a partial batch when a post-link PE check
        # rejected a binary, or when the build is still in progress.
        missing = [name for name in cases if not result["cases"].get(name, {}).get("image")]
        if missing:
            raise ValueError("No verified image for " + ", ".join(missing))
        if not cases or len(set(cases)) != len(cases):
            raise ValueError("Select one or more distinct cases")
    for case in cases:
        row = result["cases"].get(case, {})
        if "image" not in row:
            observed[case] = {"status": "no-verified-image"}
            continue
        for single in ([False, True] if case == "Exceptions" else [False]):
            name = case + ("-single" if single else "")
            base = args.share / (args.label + "-" + name)
            marker = base.with_suffix(".ready")
            images = {row["image"]: row["sha256"]}
            images.update({dll: data["sha256"] for dll, data in row.get("companion", {}).items()})
            if any(Path(file).name != file for file in images):
                raise ValueError(f"Invalid image name for {name}")
            if args.action == "stage":
                # The launcher skips jobs with an existing .result. Never
                # attach an old receipt to a newly staged executable after
                # the previous image directory has been cleaned.
                if base.exists() or any(base.parent.glob(base.name + ".*")):
                    raise ValueError(f"Existing guest job {base.name}, use a fresh label")
                base.mkdir()
                for file, digest in images.items():
                    target = base / file
                    shutil.copyfile(args.out / "images" / file, target)
                    if sha(target) != digest:
                        raise ValueError(f"Hash mismatch for {target}")
                if single:
                    base.with_suffix(".single").touch()
                staged.append((marker, row["image"] + " " + row["sha256"]))
                continue
            report = base.with_suffix(".result")
            if not report.is_file():
                observed[name] = {"status": "unrun-or-pending"}
                continue
            text = report.read_text(encoding="ascii")
            lines = text.splitlines()

            def records(field):
                return [line for line in lines if line.startswith(field + "=")]

            if (any(sha(base / file) != digest for file, digest in images.items()) or
                    marker.read_text(encoding="ascii").strip() != row["image"] + " " + row["sha256"] or
                    records("image") != ["image=" + row["image"]] or
                    records("affinity") != (["affinity=one"] if single else [])):
                raise ValueError(f"Image or affinity mismatch for {name}")
            arguments = ARGUMENTS.get(case, ())
            if (tuple(row.get("arguments", ())) != arguments or
                    records("args") != (["args=" + " ".join(arguments)] * 2 if arguments else [])):
                raise ValueError(f"Guest arguments mismatch for {name}")
            system = lines[0]
            if records("version") != [system] or args.system and system != "version=" + SYSTEMS[args.system]:
                raise ValueError(f"Unexpected guest for {name}: {system}")
            if system.startswith(("version=5.2.", "version=6.0.", "version=6.2.")) and records("version-api") != ["version-api=RtlGetVersion"]:
                raise ValueError("Ambiguous Windows result. Rebuild Guest.cpp and repeat the run.")
            pages = records("ansi-code-page")
            if pages and (len(pages) != 1 or not re.fullmatch(r"ansi-code-page=[1-9]\d{0,4}", pages[0])):
                raise ValueError(f"Invalid ANSI code page for {name}")
            code_page = int(pages[0].split("=")[1]) if pages else None
            runs = re.findall(r"^gc=([01]) (exit|wait-error)=(\d+) ms=(\d+)$", text, re.M)
            if len(records("gc")) != 2 or [r[0] for r in runs] != ["0", "1"]:
                runs = []
            # A timed-out child has no exit code. Keep the other mode in its
            # original slot and preserve the launcher's own wait result.
            codes = [int(value) if kind == "exit" else None for _, kind, value, _ in runs]
            status = "failed"
            if (runs and "error=" not in text and
                    all(base.with_suffix(f".{gc}.log").is_file() for gc in (0, 1))):
                status = classify(name, system, codes, row["expected"], base)
                if case in COMPARE and (row.get("control") != 0 or not all(
                        same_guest_text(case, args.out / case / "control.log", base.with_suffix(f".{gc}.log"), code_page)
                        for gc in (0, 1))):
                    status = "control-mismatch"
            observed[name] = {"status": status, "exit": codes, "ms": [int(r[3]) for r in runs],
                              "system": system, "sha256": row["sha256"]}
            if None in codes:
                observed[name]["wait_error"] = [
                    int(value) if kind == "wait-error" else None for _, kind, value, _ in runs]
            if row.get("companion"):
                observed[name]["companions"] = {dll: images[dll] for dll in row["companion"]}
            if code_page:
                observed[name]["ansi_code_page"] = code_page
    if args.action == "collect":
        save(args.out / ("guest-" + args.label + ".json"), observed)
        return int(not observed or any(r["status"] != "pass" for r in observed.values()))
    # Publish only after all executable and companion hashes match.
    for marker, identity in staged:
        with marker.open("x", encoding="ascii") as f:
            f.write(identity)
    return 0


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["build", "stage", "collect"])
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--arch", choices=("x86", "x64"))
    parser.add_argument("--min-os", choices=("5.1", "5.2", "6.0", "6.1", "6.2", "6.3", "10.0"))
    parser.add_argument("--case", choices=[*UPSTREAM, *BCL, *EXTRA], action="append")
    parser.add_argument("--jobs", default="2")
    for key in ("archive", "tool", "runtime-pack", "share"):
        parser.add_argument("--" + key, type=Path)
    parser.add_argument("--label")
    parser.add_argument("--system", choices=SYSTEMS, help="Require the expected OS, service pack and CPU on collect")
    options = parser.parse_args()
    options.out = options.out.resolve()
    if options.action == "build":
        if not (options.arch and options.tool and options.runtime_pack):
            parser.error("build requires --arch, --tool (windaot.exe), --runtime-pack")
        raise SystemExit(build_all(options))
    if not (options.share and re.fullmatch("[a-zA-Z0-9_-]+", options.label or "")):
        parser.error("stage and collect require --share and --label (letters, digits, _ or -)")
    raise SystemExit(guest(options))
