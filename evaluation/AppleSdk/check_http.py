#!/usr/bin/env python3
"""Check the iOS workload's HTTP handler choice against a local HTTP server."""
import argparse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import subprocess
import tempfile
from threading import Thread

from check import HERE, JOBS, call, require_booted, simulator

NATIVE = "System.Net.Http.UseNativeHttpHandler"
SESSION = "System.Net.Http.NativeHandler.UseNSUrlSessionHandler"
CFNETWORK = "System.Net.Http.NativeHandler.UseCFNetworkHandler"


def exercise(app, udid, native):
    require_booted(udid)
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
            env = dict(os.environ, SIMCTL_CHILD_PROBE_PORT=str(server.server_port))
            env.pop("SIMCTL_CHILD_PROBE_HEADLESS", None)
            with tempfile.TemporaryDirectory(prefix="WindAOT-Http-") as temp:
                simulator(udid, app, "org.windaot.bindings.http", Path(temp) / "http.log",
                          marker=f"PASS HTTP native={native}", env=env)
            if requests != ["/probe"]:
                raise RuntimeError(f"Unexpected UIKit HTTP requests {requests}")
            require_booted(udid)
            env["SIMCTL_CHILD_PROBE_HEADLESS"] = "1"
            result = subprocess.run(["xcrun", "simctl", "spawn", udid, app / "HttpProbe"], env=env,
                                    text=True, stdout=subprocess.PIPE, timeout=35, check=True)
            print(result.stdout, end="")
            if f"PASS HTTP headless native={native}" not in result.stdout:
                raise RuntimeError("Headless HTTP response check failed")
        finally:
            server.shutdown()
            thread.join()
    if requests != ["/probe", "/probe"]:
        raise RuntimeError(f"Unexpected HTTP requests {requests}")


def build(tool, pack, work, native):
    # Let macios select its normal handler by default. Also exercise the
    # supported MSBuild option for keeping SocketsHttpHandler.
    env = os.environ.copy()
    env.pop("UseNativeHttpHandler", None)
    env.pop("MtouchHttpClientHandler", None)
    if not native:
        env["UseNativeHttpHandler"] = "false"
    project = work / "export"
    command = [tool, "--apple-sdk-project", HERE / "Http/Http.csproj",
               "--platform", "ios", "--abi", "iossimulator-arm64", "--runtime-pack", pack,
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
    parser.add_argument("--simulator", metavar="UDID", help="Run on the only booted iOS simulator.")
    args = parser.parse_args()
    if args.simulator:
        require_booted(args.simulator)
    for enabled in (True, False):
        with tempfile.TemporaryDirectory(prefix="WindAOT-Http-") as temp:
            bundle = build(args.tool.resolve(), args.pack.resolve(), Path(temp).resolve(), enabled)
            if args.simulator:
                exercise(bundle, args.simulator, enabled)
