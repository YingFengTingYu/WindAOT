"""Run the HTTP loopback checks inside an installed Apple simulator application."""
import argparse
import os
from pathlib import Path
import plistlib
import re
import shlex
import shutil
import subprocess
import sys
import tempfile
import time

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "Apple"))
from run_app import PLATFORMS, SIM, active, sim, simulator

PROFILES = {
    "portable": ((), ("--http2",)),
    "system": (("--framework-system",),),
    "mbedtls": (("--framework-mbedtls",),),
}
SIMULATORS = {"iossimulator": "iPhoneSimulator", "tvossimulator": "AppleTVSimulator",
              "watchossimulator": "WatchSimulator", "visionossimulator": "XRSimulator"}


def result(trace, mode):
    # stdout and stderr drain independently. Wait for all three records.
    codes = re.findall(r"^\[WindAOT\] Main returned (-?\d+)$", trace, re.M)
    reports = re.findall(r"^(?:PASS|REJECT) .+$", trace, re.M)
    collectors = re.findall(r"^\[dn2cpp\] GC mode: (.+)$", trace, re.M)
    if not codes or not reports or not collectors:
        return None
    expected = "incremental" if mode == "1" else "stop-the-world"
    if len(codes) != 1 or len(reports) != 1 or len(collectors) != 1 or not re.fullmatch(
            expected + r"(?: \(time-limit [0-9]+ ms\))?", collectors[0]):
        raise RuntimeError("Ambiguous HTTP application result or incorrect GC mode")
    if (codes[0], reports[0].split()[0]) not in (("0", "PASS"), ("3", "REJECT")):
        raise RuntimeError("Unexpected HTTP application exit code")
    return int(codes[0]), reports[0], collectors[0]


def client(udid, identifier, cache, *args):
    # check_curl.cjs creates fresh certificates on the Mac. Only the public
    # root for this invocation belongs in the app container.
    env = {k: v for k, v in os.environ.items() if not k.startswith("SIMCTL_CHILD_")}
    for key in ("DN2CPP_GC_INCREMENTAL", "DN2CPP_GC_STATS", "NO_PROXY", "no_proxy",
                "DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK"):
        if key in env:
            env["SIMCTL_CHILD_" + key] = env[key]
    env["SIMCTL_CHILD_NSUnbufferedIO"] = "YES"
    with tempfile.TemporaryDirectory(dir=cache) as temp, tempfile.TemporaryFile() as console:
        if args[0] in ("--verify-h2", "--verify-https"):
            if "DN2CPP_HTTP_CAINFO" in env:
                env["SIMCTL_CHILD_DN2CPP_HTTP_CAINFO"] = shutil.copyfile(
                    env["DN2CPP_HTTP_CAINFO"], str(Path(temp) / "ca.pem"))
        elif args[2] != "-":
            args = [*args[:2], shutil.copyfile(args[2], str(Path(temp) / "ca.der"))]
        proc = subprocess.Popen([*SIM, "launch", "--console-pty", udid, identifier, *args],
                                stdout=console, stderr=subprocess.STDOUT, env=env)
        try:
            deadline = time.monotonic() + 14
            while True:
                data = os.pread(console.fileno(), 256 * 1024, 0)
                trace = data.rpartition(b"\n")[0].decode(errors="replace").replace("\r", "")
                summary = result(trace, env["DN2CPP_GC_INCREMENTAL"])
                if proc.poll() is not None or time.monotonic() >= deadline:
                    raise RuntimeError("Premature exit or timeout in HTTP application\n" + trace[-1500:])
                if summary:
                    code, line, mode = summary
                    print(line)
                    print("GC mode: " + mode, file=sys.stderr)
                    return code
                time.sleep(0.05)
        finally:
            try:
                if proc.poll() is None:
                    subprocess.run([*SIM, "terminate", udid, identifier],
                                   capture_output=True, check=True, timeout=3)
            finally:
                try:
                    proc.wait(timeout=1)
                except subprocess.TimeoutExpired:
                    proc.kill()
                    proc.wait()
                    raise


def validate(bundle, rid, profile):
    family, _, arch = rid.partition("-")
    if family not in SIMULATORS or arch not in ("arm64", "x64"):
        raise ValueError("Expected a simulator RID")
    info = plistlib.loads((bundle / "Info.plist").read_bytes())
    expected = "Http" if profile == "portable" else "FrameworkHttp"
    if (info["CFBundleExecutable"] != expected or info["CFBundleSupportedPlatforms"] != [SIMULATORS[family]]
            or info.get("WKWatchKitApp")):
        raise ValueError("Expected a matching HTTP console app that forwards launch arguments")
    cpu = subprocess.check_output(["xcrun", "lipo", "-archs", bundle / expected], text=True).strip()
    if cpu != ("x86_64" if arch == "x64" else "arm64"):
        raise ValueError(f"Unexpected CPU for {rid}: {cpu}")
    return info["CFBundleIdentifier"]


def check(udid, bundle, fixtures, profile, identifier):
    if active() != [udid]:
        raise RuntimeError("Expected a single active simulator")
    sim("install", udid, bundle)
    try:
        cache = Path(sim("get_app_container", udid, identifier, "data")) / "tmp"
        with tempfile.TemporaryDirectory() as temp:
            # Adapt the native client protocol without changing the Node server
            # or its assertions about requests, certificate failures and ALPN.
            adapter = Path(temp) / "client"
            args = [sys.executable, "-B", str(HERE / "check_http_app.py"), "--client",
                    udid, identifier, str(cache)]
            adapter.write_text("#!/bin/sh\nexec " + shlex.join(args) + ' "$@"\n')
            adapter.chmod(0o700)
            for mode in ("0", "1"):
                env = {**os.environ, "DN2CPP_GC_INCREMENTAL": mode, "DN2CPP_GC_STATS": "1"}
                for flags in PROFILES[profile]:
                    print("Testing", profile, *flags, f"GC={mode}", flush=True)
                    subprocess.run(["node", HERE / "check_curl.cjs", fixtures, adapter, *flags],
                                   check=True, env=env)
    finally:
        sim("uninstall", udid, identifier)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("fixtures", type=Path, help="Host Fixtures.dll")
    parser.add_argument("bundle", type=Path, help="Simulator Http.app or FrameworkHttp.app")
    parser.add_argument("--profile", choices=PROFILES, required=True)
    parser.add_argument("--rid", default="iossimulator-arm64")
    args = parser.parse_args()
    identifier = validate(args.bundle, args.rid, args.profile)
    family, arch = args.rid.split("-")
    with simulator(PLATFORMS[family], arch, None, None) as udid:
        check(udid, args.bundle.resolve(), args.fixtures.resolve(), args.profile, identifier)


if __name__ == "__main__":
    if sys.argv[1:2] == ["--client"]:
        sys.exit(client(*sys.argv[2:]))
    main()
