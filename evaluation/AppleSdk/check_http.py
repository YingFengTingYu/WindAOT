#!/usr/bin/env python3
"""Check UIKit workloads' HTTP handler choices against a local HTTP server."""
import argparse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import plistlib
import shutil
import signal
import subprocess
import tempfile
from threading import Thread
import xml.etree.ElementTree as ET

from check import HERE, JOBS, call, destination, launch, require_booted, simulator

NATIVE = "System.Net.Http.UseNativeHttpHandler"
SESSION = "System.Net.Http.NativeHandler.UseNSUrlSessionHandler"
CFNETWORK = "System.Net.Http.NativeHandler.UseCFNetworkHandler"


def catalyst_headless(app, env):
    # Default NSURLSession cache access can wait on a RunningBoard handshake
    # before the first request when starting a bare Mac Catalyst executable
    # without UIApplicationMain. Use Launch Services, even without a window.
    with tempfile.TemporaryDirectory(prefix="WindAOT-Catalyst-") as temp:
        stdout, stderr = Path(temp) / "stdout", Path(temp) / "stderr"
        command = ["open", "-n", "-g", "-j", "-W", "--stdout", stdout, "--stderr", stderr]
        for key in ("PROBE_PORT", "PROBE_HEADLESS", "DN2CPP_GC_INCREMENTAL"):
            command.extend(["--env", key + "=" + env[key]])
        try:
            result = subprocess.run([*command, app], capture_output=True, text=True, timeout=35)
        except subprocess.TimeoutExpired:
            # Killing the launcher alone leaves the app running. Match only
            # the private executable in this test's temporary directory.
            image = str(app / "Contents/MacOS/HttpProbe")
            processes = subprocess.check_output(["ps", "-A", "-o", "pid=,comm="], text=True)
            for row in processes.splitlines():
                if row.strip().endswith(" " + image):
                    try:
                        os.kill(int(row.split()[0]), signal.SIGTERM)
                    except ProcessLookupError:
                        pass
            raise
        # open does not return the child's exit status. A fast process may
        # even finish before open registers its exit notification. The caller
        # checks the actual app marker and the exact request count.
        if stderr.exists():
            print(stderr.read_text(errors="replace"), end="")
        if result.returncode:
            print(result.stderr, end="")
        return stdout.read_text() if stdout.exists() else ""


def exercise(app, udid, native, platform, gc):
    family = "tvOS" if platform == "tvos" else "iOS"
    if udid:
        require_booted(udid, family)
    requests = []

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            requests.append(self.path)
            payload = "Apple HTTP · 雪".encode()
            self.send_response(200)
            self.send_header("Content-Type", "text/plain; charset=utf-8")
            self.send_header("Content-Length", str(len(payload)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(payload)

    with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
        thread = Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            prefix = "SIMCTL_CHILD_" if udid else ""
            env = dict(os.environ)
            env[prefix + "PROBE_PORT"] = str(server.server_port)
            env[prefix + "DN2CPP_GC_INCREMENTAL"] = str(gc)
            env.pop(prefix + "PROBE_HEADLESS", None)
            binary = app / ("HttpProbe" if udid else "Contents/MacOS/HttpProbe")
            marker = f"PASS HTTP native={native}"
            with tempfile.TemporaryDirectory(prefix="WindAOT-Http-") as temp:
                log = Path(temp) / "http.log"
                if udid:
                    simulator(udid, app, "org.windaot.bindings.http", log, marker=marker, env=env, family=family)
                else:
                    launch([binary], log, marker=marker, env=env)
            if requests != ["/probe"]:
                raise RuntimeError(f"Unexpected UIKit HTTP requests {requests}")
            env[prefix + "PROBE_HEADLESS"] = "1"
            if udid:
                require_booted(udid, family)
                output = subprocess.check_output(["xcrun", "simctl", "spawn", udid, binary], env=env,
                                                 text=True, timeout=35)
            else:
                output = catalyst_headless(app, env)
            print(output, end="")
            if f"PASS HTTP headless native={native}" not in output:
                raise RuntimeError("Headless HTTP response check failed")
        finally:
            server.shutdown()
            thread.join()
    if requests != ["/probe", "/probe"]:
        raise RuntimeError(f"Unexpected HTTP requests {requests}")
    print(f"PASS {platform} HTTP native={native} gc={gc} UIKit and headless", flush=True)


def input_project(work, platform):
    source = HERE / "Http"
    if platform == "ios":
        return source / "Http.csproj"
    # Keep the original iOS sample buildable with just the iOS workload.
    # Only the TFM, device family and supported OS differ for this probe.
    app = work / "Http"
    app.mkdir()
    shutil.copyfile(source / "Program.cs", app / "Program.cs")
    project = ET.parse(source / "Http.csproj")
    project.find(".//TargetFramework").text = "net11.0-" + platform
    project.find(".//SupportedOSPlatformVersion").text = "17.0"
    project.write(app / "Http.csproj", encoding="utf-8")
    info = plistlib.loads((source / "Info.plist").read_bytes())
    info["UIDeviceFamily"] = [3 if platform == "tvos" else 2]
    for key in ("UILaunchScreen", "UISupportedInterfaceOrientations"):
        info.pop(key, None)
    (app / "Info.plist").write_bytes(plistlib.dumps(info))
    return app / "Http.csproj"


def build(tool, pack, work, native, platform, arch):
    # Let macios select its normal handler by default. Also exercise the
    # supported MSBuild option for keeping SocketsHttpHandler.
    env = os.environ.copy()
    env.pop("UseNativeHttpHandler", None)
    env.pop("MtouchHttpClientHandler", None)
    if not native:
        env["UseNativeHttpHandler"] = "false"
    project = work / "export"
    rid = platform + ("" if platform == "maccatalyst" else "simulator") + "-" + arch
    command = [tool, "--apple-sdk-project", input_project(work, platform),
               "--platform", platform, "--abi", rid, "--runtime-pack", pack,
               "--jobs", JOBS]
    if native:
        conflict = subprocess.run([*command, "--feature", NATIVE, "false", "--check"],
                                  text=True, env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        if not conflict.returncode or f"--feature {NATIVE} conflicts with the SDK capture" not in conflict.stdout:
            raise RuntimeError("Expected rejection of a conflicting feature override.\n" + conflict.stdout)
    subprocess.run([*command, "-o", project], env=env, check=True)
    manifest = json.loads((project / "windaot.json").read_bytes())
    switches = manifest["featureSwitches"]
    expected = {NATIVE: native, SESSION: native, CFNETWORK: False}
    if any(switches.get(key) is not value for key, value in expected.items()) or "Probe.RuntimeOnly" in switches:
        raise RuntimeError("SDK trim settings and runtime-only options were not kept separate.")
    output = work / "build"
    call("cmake", "-G", "Ninja", "-S", project, "-B", output, "-DCMAKE_BUILD_TYPE=Release")
    call("cmake", "--build", output, "--target", "app", "--parallel", JOBS)
    app = output / "bin/HttpProbe.app"
    call("codesign", "--verify", "--strict", app)
    return app


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tool", type=Path, required=True)
    parser.add_argument("--pack", type=Path, required=True)
    parser.add_argument("--platform", choices=("ios", "tvos", "maccatalyst"), default="ios")
    parser.add_argument("--arch", choices=("arm64", "x64"), default="arm64")
    parser.add_argument("--simulator", metavar="auto|UDID", help="Use a temporary simulator or the only booted one.")
    parser.add_argument("--run", action="store_true", help="Run the Mac Catalyst app.")
    args = parser.parse_args()
    if (args.run and args.platform != "maccatalyst") or (args.simulator and args.platform == "maccatalyst"):
        parser.error("Use --run for Mac Catalyst or --simulator auto|UDID for iOS and tvOS.")
    for enabled in (True, False):
        with tempfile.TemporaryDirectory(prefix="WindAOT-Http-") as temp:
            bundle = build(args.tool.resolve(), args.pack.resolve(), Path(temp).resolve(), enabled, args.platform, args.arch)
            if args.run or args.simulator:
                with destination(args, args.platform) as device:
                    for gc in (0, 1):
                        exercise(bundle, device, enabled, args.platform, gc)
