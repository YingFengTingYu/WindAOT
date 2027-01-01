#!/usr/bin/env python3
"""Run Apple's stock certificate and TLS matrix with disposable local test identities."""
import argparse
import os
from pathlib import Path
import shlex
import subprocess
import tempfile


HERE = Path(__file__).resolve().parent


def run(*args, **kwargs):
    subprocess.run(args, check=True, timeout=900, **kwargs)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("fixtures", type=Path, help="Fixtures.dll")
    parser.add_argument("managed", type=Path, help="Probe.dll")
    parser.add_argument("native", type=Path, help="Apple Probe executable")
    parser.add_argument("--simulator", metavar="UDID", help="Use an already booted iOS simulator")
    parser.add_argument("--tls13-rounds", type=int, default=1, help="Repeat the 16-case Network.framework matrix")
    args = parser.parse_args()
    if args.tls13_rounds < 1:
        parser.error("Expected at least one TLS 1.3 round")
    command = [str(args.native.resolve(strict=True))]
    if args.simulator:
        command = ["xcrun", "simctl", "spawn", args.simulator, *command]

    # The wire test uses the default platform provider. The separate TLS 1.3
    # client test opts into Network.framework in the child process alone.
    env = os.environ.copy()
    switch = "DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK"
    for name in (switch, "SIMCTL_CHILD_" + switch):
        env.pop(name, None)
    with tempfile.TemporaryDirectory(prefix="apple-pal-") as directory:
        root = Path(directory).resolve()
        identities = root / "identities"
        run("dotnet", args.fixtures, identities, env=env)
        for mode in ("chain", "keys"):
            run(*command, identities, "stock", mode, env=env)
        # check_wire expects a single executable and connects the client's
        # and server's standard streams. Forward both pipes unchanged.
        executable = args.native.resolve()
        if args.simulator:
            executable = root / "probe"
            executable.write_text('#!/bin/sh\nexec ' + shlex.join(command) + ' "$@"\n')
            executable.chmod(0o700)
        run("python3", "-B", HERE.parent / "PortableTLS/Managed/check_wire.py", identities, args.managed,
            executable, "--native-mode", "stock", "--version", "12", "--stop", env=env)
        for index in range(args.tls13_rounds):
            run("node", HERE / "check_tls13.cjs", identities, *command, env=env)
            print(f"PASS Network.framework round {index + 1}/{args.tls13_rounds}", flush=True)


if __name__ == "__main__":
    main()
