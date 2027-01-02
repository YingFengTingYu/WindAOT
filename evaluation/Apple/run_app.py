#!/usr/bin/env python3
"""Execute a built probe or Flipside replay on the Mac or one temporary simulator."""
import argparse
from contextlib import contextmanager, nullcontext
import json
import os
from pathlib import Path
import plistlib
import re
import signal
import subprocess
import threading
import time


SIM = ["xcrun", "simctl"]
PLATFORMS = {"osx": 1, "maccatalyst": 6, "iossimulator": 7, "tvossimulator": 8,
             "watchossimulator": 9, "visionossimulator": 12}
RUNTIMES = {7: "iOS", 8: "tvOS", 9: "watchOS", 12: "xrOS"}
PROBE = ("PASS ABI and P/Invoke", "PASS exceptions, generics and reflection",
         "PASS threads, thread statics and GC", "PASS bundle resource and file I/O",
         "PASS TCP loopback", "PASS WindAOT Apple probe")
PAL = ("PASS Unicode normalization", "PASS priority processors=", "PASS ThreadPool minimum reflection workers=",
       "PASS threads GC reflection exceptions",
       "PASS RuntimeFeature dynamic code supported=False compiled=False",
       "PASS reflection generic attribute delegate byref",
       "PASS Unix event names WaitAny WaitAll", "PASS SemaphoreSlim Monitor ThreadLocal",
       "PASS files timestamps", "PASS files BOM bytes exceptions", "PASS file copy collision overwrite truncate",
       "PASS memory maps shared private anonymous lifetime",
       "PASS German Swedish Chinese Japanese dates collation timezone",
       "PASS Japanese calendar current era and transition",
       "PASS IANA zones DST gap fold and subsecond round trip",
       "PASS SHA-256 HMAC PBKDF2 HKDF", "PASS AES-GCM", "PASS ChaCha20-Poly1305", "PASS AES key wrap",
       "PASS X25519 agreement and P-256 import",
       "PASS IPv4 UDP select and packet info",
       "PASS DNS RSA X509 trust SslStream HttpClient Tls12", "PASS Apple PAL")
PAL_MBEDTLS = (*PAL[:-1], "PASS DNS RSA X509 trust SslStream HttpClient Tls13", PAL[-1])
REPLAY = ("[REPLAY] driver=MetalGraphicsDriver", "[REPLAY] draw=title", "[REPLAY] draw=double",
          "[REPLAY] tick=2500", "[REPLAY] finish=2660 winner=0 score=1331 checksum=239D3D68",
          "[REPLAY] PASS returned to title")


def sim(*args, timeout=60):
    return subprocess.check_output([*SIM, *args], text=True, timeout=timeout).strip()


def active():
    devices = json.loads(sim("list", "devices", "--json"))["devices"]
    return [d["udid"] for group in devices.values() for d in group
            if d["state"] in ("Booted", "Booting", "Shutting Down")]


def choose(platform, arch, runtime_id, device_type):
    family = RUNTIMES[platform]
    cpu = {"x64": "x86_64", "x86": "i386"}.get(arch, arch)
    available = json.loads(sim("list", "runtimes", "--json"))["runtimes"]
    choices = []
    for runtime in available:
        if not runtime["isAvailable"] or f".{family}-" not in runtime["identifier"]:
            continue
        if runtime_id and runtime["identifier"] != runtime_id:
            continue
        if cpu not in runtime.get("supportedArchitectures", [cpu]):
            continue
        for model in runtime["supportedDeviceTypes"]:
            if device_type and model["identifier"] != device_type:
                continue
            if platform == 7 and model["productFamily"] != "iPhone" and not device_type:
                continue
            version = tuple(int(x) for x in runtime["version"].split("."))
            choices.append(((version, "1080p" in model["name"]), runtime, model))
    if not choices:
        raise RuntimeError(f"No installed {family} runtime and device for {arch}")
    _, runtime, model = max(choices, key=lambda c: c[0])
    return runtime, model


@contextmanager
def simulator(platform, arch, runtime_id, device_type):
    # Serialise the active() check and the entire boot cycle across the
    # probe, SDK and native client launchers in this checkout. Locking the
    # shared module leaves no lock file behind on exit or interruption.
    import fcntl
    with Path(__file__).open("rb") as guard:
        try:
            fcntl.flock(guard, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise RuntimeError("Another WindAOT simulator test is running.") from None
        # Importing this helper from the other launchers skips __main__.
        # Let their normal cleanup run on SIGTERM too.
        handle_term = (threading.current_thread() is threading.main_thread()
                       and signal.getsignal(signal.SIGTERM) == signal.SIG_DFL)
        if handle_term:
            signal.signal(signal.SIGTERM, signal.default_int_handler)
        try:
            with _temporary_simulator(platform, arch, runtime_id, device_type) as udid:
                yield udid
        finally:
            if handle_term:
                signal.signal(signal.SIGTERM, signal.SIG_DFL)


@contextmanager
def _temporary_simulator(platform, arch, runtime_id, device_type):
    runtime, model = choose(platform, arch, runtime_id, device_type)
    if active():
        raise RuntimeError("Close existing simulators first. This test only boots its own standalone device.")
    print(f'Booting {model["name"]}, {runtime["name"]} ({runtime["buildversion"]})', flush=True)
    udid = sim("create", "WindAOT-" + str(os.getpid()), model["identifier"], runtime["identifier"])
    try:
        sim("boot", udid)
        sim("bootstatus", udid, timeout=150)
        if active() != [udid]:
            raise RuntimeError("Expected exactly one booted simulator")
        yield udid
    finally:
        try:
            subprocess.run([*SIM, "shutdown", udid], timeout=45, check=False)
        finally:
            sim("delete", udid)
        if udid in active():
            raise RuntimeError("Failed to stop temporary simulator")
        print("Shut down and removed temporary simulator.", flush=True)


def run(bundle, platform, rid, mode, work, test, udid):
    contents = bundle if udid else bundle / "Contents"
    info = plistlib.loads((contents / "Info.plist").read_bytes())
    identifier = info["CFBundleIdentifier"]
    image = contents / ("MacOS" if not udid else "") / info["CFBundleExecutable"]
    env = os.environ.copy()
    prefix = "SIMCTL_CHILD_" if udid else ""
    env[prefix + "DN2CPP_GC_STATS"] = "1"
    env[prefix + "DN2CPP_GC_INCREMENTAL"] = str(mode)
    env[prefix + "NSUnbufferedIO"] = "YES"
    game = test == "flipside"
    watch = "PASS Mac Catalyst FileSystemWatcher" if platform == 6 else "PASS macOS FileSystemWatcher"
    markers = {"flipside": REPLAY, "pal": PAL, "pal-mbedtls": PAL_MBEDTLS, "pal-watch": (watch,), "probe": PROBE}[test]
    label = f"{rid}-{test}-gc{mode}"
    log = work / (label + ".log")
    command = [*SIM, "launch", "--console-pty", udid, identifier] if udid else [image]
    if test == "pal-mbedtls":
        command.append("--mbedtls")
    elif test == "pal-watch":
        command.append("--watch")
    deadline = time.monotonic() + (300 if game else 50)
    shot = False
    print("Launching", label, flush=True)
    with log.open("wb") as output:
        proc = subprocess.Popen(command, env=env, stdout=output, stderr=subprocess.STDOUT)
        try:
            while True:
                # Poll before reading the log so the last write from a
                # short-lived macOS console process cannot race this check.
                status = proc.poll()
                trace = log.read_text(errors="replace")
                # A direct managed entry on the Mac exits with Main's code.
                # UIKit and SwiftUI hosts keep their event loop running.
                returned = (not udid and status == 0) or "[WindAOT] Main returned 0" in trace
                if markers[-1] in trace and (game or returned):
                    break
                if status is not None or time.monotonic() > deadline or "FAIL " in trace or re.search(r"Main returned -?[1-9]", trace):
                    raise RuntimeError(f"Launch failed or timed out, see {log}\n{trace[-1700:]}")
                if game and udid and not shot and "[REPLAY] tick=750 " in trace:
                    sim("io", udid, "screenshot", str(work / (label + ".png")))
                    shot = True
                time.sleep(0.2)
        finally:
            if udid and proc.poll() is None:
                subprocess.run([*SIM, "terminate", udid, identifier], check=False, timeout=15)
            elif proc.poll() is None:
                proc.terminate()
            try:
                proc.wait(timeout=5)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.wait()
    for marker in markers:
        if marker not in trace:
            raise RuntimeError(f"Missing {marker!r} from {log}")
    if game:
        if not re.search(r"\[REPLAY\] effects gpu=True panes=[1-9]\d* glow=[1-9]\d* lighten=[1-9]\d* fallback=0\b", trace):
            raise RuntimeError(f"Missing GPU effects or unexpected software fallback in {log}")
    elif test in ("pal", "pal-mbedtls", "pal-watch"):
        collector = "incremental" if mode else "stop-the-world"
        if f"PASS {rid} " not in trace or f"GC mode: {collector}" not in trace:
            raise RuntimeError(f"Unexpected process target or collector in {log}")
        if udid and "PASS mobile FileSystemWatcher unavailable" not in trace:
            raise RuntimeError(f"Missing mobile watcher check in {log}")
        if test != "pal-watch":
            if platform != PLATFORMS["osx"] and "PASS Apple mobile console capabilities" not in trace:
                raise RuntimeError(f"Missing mobile console check in {log}")
            cpu = "PASS process CPU time unavailable" if udid else "PASS process CPU time"
            if cpu not in trace.splitlines():
                raise RuntimeError(f"Missing process CPU check in {log}")
            if not udid and "PASS loopback interface counters and properties" not in trace:
                raise RuntimeError(f"Missing desktop interface check in {log}")
            if not ("PASS IPv6 UDP select and packet info" in trace or "SKIP IPv6 unavailable" in trace):
                raise RuntimeError(f"Missing IPv6 result in {log}")
            if not ("PASS Unix domain socket bind stream and cleanup" in trace or "PASS Unix domain sockets unavailable" in trace):
                raise RuntimeError(f"Missing Unix socket result in {log}")
    else:
        width = 4 if rid.endswith("-x86") else 8
        if not re.search(rf"Apple probe {re.escape(rid)} platform={platform} ptr={width} arch=\w+ gc={mode}", trace):
            raise RuntimeError(f"Unexpected target, ABI or collector in {log}")
    print(markers[-1], flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid")
    parser.add_argument("bundle", type=Path)
    parser.add_argument("--work", required=True, type=Path)
    parser.add_argument("--repeat", type=int, default=1, help="Launch a new process for each mode in each round.")
    test = parser.add_mutually_exclusive_group()
    test.add_argument("--flipside", dest="test", action="store_const", const="flipside")
    test.add_argument("--pal", dest="test", action="store_const", const="pal")
    test.add_argument("--pal-mbedtls", dest="test", action="store_const", const="pal-mbedtls")
    test.add_argument("--pal-watch", dest="test", action="store_const", const="pal-watch")
    parser.set_defaults(test="probe")
    parser.add_argument("--runtime", help="Optional simctl runtime identifier")
    parser.add_argument("--device-type", help="Optional simctl device type identifier")
    args = parser.parse_args()
    if args.repeat < 1:
        parser.error("--repeat must be positive")
    os_name, arch = args.rid.rsplit("-", 1)
    if os_name not in PLATFORMS:
        parser.error("Expected a simulator, osx or maccatalyst RID")
    platform = PLATFORMS[os_name]
    if args.test == "pal-watch" and os_name not in ("osx", "maccatalyst"):
        parser.error("--pal-watch requires macOS or Mac Catalyst")
    bundle = args.bundle.resolve(strict=True)
    args.work.mkdir(parents=True, exist_ok=True)
    context = simulator(platform, arch, args.runtime, args.device_type) if platform in RUNTIMES else nullcontext()
    with context as udid:
        if udid:
            sim("install", udid, bundle)
        for index in range(1, args.repeat + 1):
            logs = args.work
            if args.repeat > 1:
                logs /= f"round-{index:02d}"
                logs.mkdir(exist_ok=True)
            for mode in ([1] if args.test == "flipside" else [0, 1]):
                run(bundle, platform, args.rid, mode, logs, args.test, udid)


if __name__ == "__main__":
    signal.signal(signal.SIGTERM, signal.default_int_handler)
    main()
