#!/usr/bin/env python3
"""Exercise the selected Apple TLS provider with disposable local identities."""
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
    parser.add_argument("--simulator", metavar="UDID", help="Use an already booted simulator")
    parser.add_argument("--provider", choices=("system", "mbedtls", "disabled"), default="system")
    parser.add_argument("--tls13-rounds", type=int, default=1, help="Repeat the 16-case Node server matrix")
    args = parser.parse_args()
    if args.tls13_rounds < 1:
        parser.error("Expected at least one TLS 1.3 round")
    command = [str(args.native.resolve(strict=True))]
    if args.simulator:
        command = ["xcrun", "simctl", "spawn", args.simulator, *command]

    # Only the stock .NET TLS 1.3 client needs Network.framework. Never
    # enable it implicitly in the native Mbed TLS executable.
    env = os.environ.copy()
    switch = "DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK"
    for name in (switch, "SIMCTL_CHILD_" + switch):
        env.pop(name, None)
    with tempfile.TemporaryDirectory(prefix="apple-pal-") as directory:
        root = Path(directory).resolve()
        identities = root / "identities"
        run("dotnet", args.fixtures, identities, env=env)
        mode, operations = {
            "system": ("stock", ("chain", "keys")),
            "mbedtls": ("portable", ("chain", "policy", "keys")),
            "disabled": ("disabled", ("chain", "policy")),
        }[args.provider]
        for operation in operations:
            run(*command, identities, mode, operation, env=env)
        if mode == "disabled":
            return
        # check_wire expects a single executable and connects the client's
        # and server's standard streams. Forward both pipes unchanged.
        executable = args.native.resolve()
        if args.simulator or mode == "portable":
            executable = root / "probe"
            executable.write_text(f'#!/bin/sh\nunset {switch}\nexec ' + shlex.join(command) + ' "$@"\n')
            executable.chmod(0o700)
        wire = ["python3", "-B", HERE.parent / "PortableTLS/Managed/check_wire.py", identities, args.managed,
                executable, "--native-mode", mode, "--stop"]
        run(*wire, "--version", "12", env=env)
        if mode == "portable":
            run(*wire, "--version", "13", "--pair", "native-native", env=env)
            # Network.framework's server does not report the SNI expected
            # by Probe. Use it only as the independent .NET client here.
            run(*wire, "--version", "13", "--pair", "stock-native", env={**env, switch: "1"})
        for index in range(args.tls13_rounds):
            run("node", HERE / "check_tls13.cjs", identities, *command, env={**env, "WIND_TEST_TLS": mode})
            print(f"PASS {args.provider} TLS 1.3 client round {index + 1}/{args.tls13_rounds}", flush=True)


if __name__ == "__main__":
    main()
