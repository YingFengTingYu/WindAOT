"""Exercise public .NET SslStream across two processes using anonymous pipes."""

import argparse
import itertools
import os
from pathlib import Path
import re
import subprocess
import tempfile
import time


def invoke(command, role, options, ends, report):
    return subprocess.Popen([*command, role, *options], stdin=ends[0], stdout=ends[1],
                            stderr=report, close_fds=True)


def eku_rejection(client, version, c, s):
    # Mbed TLS can reject its own unsuitable server certificate before
    # presenting it. A generic pair of failed handshakes is inconclusive.
    rejected = "PASS certificate rejected eku "
    ended = "PASS peer ended handshake "
    if ended not in s:
        return None
    error = next((line for line in c.splitlines() if rejected in line), "")
    if error:
        flags = re.search(r"certificate flags (\d+)", error)
        if ((client == "native" and flags and int(flags.group(1)) & 4096) or
                (client == "stock" and "NotValidForUsage" in error)):
            return "client rejected certificate usage"
    # MBEDTLS_ERR_SSL_HANDSHAKE_FAILURE (-0x6e00). Network.framework
    # sometimes sees EOF before the alert. This never proves client EKU
    # validation, and is accepted only for the stock TLS 1.3 client.
    if ended + "Mbed TLS failed (native -28160," not in s:
        return None
    eof = client == "stock" and version == "13" and "PASS client transport ended during handshake" in c
    if error or eof:
        return "server rejected handshake with client-only identity"
    return None


def run_pair(commands, pair, key, version, test, mode, timeout, portable):
    client, server = pair.split("-")
    label = f"{pair} {key} TLS1.{version[-1]} {test} {mode}"
    options = [key, version, test, mode]
    if commands["native"][0] == "adb":
        options.append("hex")
    with tempfile.TemporaryFile() as cf, tempfile.TemporaryFile() as sf:
        incoming, send = os.pipe()
        outgoing, reply = os.pipe()
        children = []
        try:
            try:
                children.append(invoke(commands[server], "server", options, (incoming, reply), sf))
                children.append(invoke(commands[client], "client", options, (outgoing, send), cf))
            finally:
                for fd in (incoming, send, outgoing, reply):
                    os.close(fd)
            deadline = time.monotonic() + timeout
            for child in children:
                child.wait(max(0.0, deadline - time.monotonic()))
        except subprocess.TimeoutExpired:
            print(f"TIMEOUT {label}", flush=True)
        finally:
            for child in children:
                if child.poll() is None:
                    child.kill()
                child.wait()
        cf.seek(0)
        sf.seek(0)
        c, s = [f.read().decode("utf-8", "replace") for f in (cf, sf)]
        marker = {"ok": "PASS close_notify", "truncate": "PASS truncation rejected"}.get(
            test, "PASS certificate rejected " + test)
        evidence = next((line.strip() for line in c.splitlines() if "PASS certificate rejected " in line), "")
        if test not in ("ok", "truncate"):
            if test == "eku" and portable and server == "native":
                evidence = eku_rejection(client, version, c, s)
                if evidence is None:
                    print(f"FAIL {label} missing EKU or server diagnostic\nclient\n{c[-1600:]}\n"
                          f"server\n{s[-1600:]}", flush=True)
                    return False
                if marker not in c:
                    marker = "PASS client transport ended during handshake"
            elif portable and client == "native":
                bits = {"name": 4, "root": 8, "expired": 1, "eku": 4096}
                flag = re.search(r"certificate flags (\d+)", evidence)
                if not flag or not (int(flag.group(1)) & bits[test]):
                    marker = "missing certificate flag"
            else:
                reasons = {"name": ("RemoteCertificateNameMismatch",), "root": ("PartialChain", "UntrustedRoot"),
                           "expired": ("NotTimeValid",), "eku": ("NotValidForUsage",)}
                if not any(reason in evidence for reason in reasons[test]):
                    marker = "missing chain diagnostic"
        if (any(child.returncode for child in children) or marker not in c or
                (test == "ok" and marker not in s) or
                (test not in ("ok", "truncate") and ("complete payload" in c or "complete payload" in s))):
            print(f"FAIL {label} client={children[-1].returncode} server={children[0].returncode}\n"
                  f"client\n{c[-2400:]}\nserver\n{s[-2400:]}", flush=True)
            return False
        print(f"PASS {label}" + (" | " + evidence if evidence else ""), flush=True)
        return True


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("fixtures", type=Path)
    parser.add_argument("probe", type=Path, help="stock Probe.dll")
    parser.add_argument("native", type=Path, help="WindAOT executable or an emulator staging directory")
    parser.add_argument("--adb-serial", help="Run the staged Java test host in a disposable emulator")
    parser.add_argument("--native-mode", choices=("portable", "stock"), default="portable")
    parser.add_argument("--timeout", type=float, default=20)
    parser.add_argument("--pair", choices=("stock-stock", "native-stock", "stock-native", "native-native"))
    parser.add_argument("--case", choices=("ok", "name", "root", "eku", "expired", "truncate"))
    parser.add_argument("--version", choices=("12", "13"))
    parser.add_argument("--key", choices=("rsa", "ec"))
    parser.add_argument("--mode", choices=("sync", "async"))
    parser.add_argument("--stop", action="store_true")
    args = parser.parse_args()
    commands = {"stock": ["dotnet", args.probe.resolve(), args.fixtures.resolve(), "stock"],
                "native": [args.native.resolve(), args.fixtures.resolve(), args.native_mode]}
    if args.adb_serial:
        root = args.native.as_posix()
        if not re.fullmatch("emulator-[0-9]+", args.adb_serial) or not re.fullmatch("/data/local/tmp/[a-zA-Z0-9_-]+", root):
            parser.error("Use an emulator serial and an isolated directory under /data/local/tmp.")
        commands["native"] = ["adb", "-s", args.adb_serial, "shell", "-T", f"CLASSPATH={root}/host.jar",
                              f"LD_LIBRARY_PATH={root}", "app_process", "/system/bin", "org.windaot.host.MainActivity",
                              root, root + "/tls-fixtures", args.native_mode]
    cases = [args.case] if args.case else ["ok", "name", "root", "expired", "eku", "truncate"]
    pairs = [args.pair] if args.pair else ["native-stock", "stock-native", "native-native"]
    keys = [args.key] if args.key else ["rsa", "ec"]
    versions = [args.version] if args.version else ["12", "13"]
    modes = [args.mode] if args.mode else ["sync", "async"]
    passed = total = 0
    for pair, key, version, test, mode in itertools.product(pairs, keys, versions, cases, modes):
        if test == "truncate" and (not pair.startswith("native-") or args.native_mode != "portable"):
            continue
        if test in ("expired", "eku") and key != "rsa":
            continue
        total += 1
        if run_pair(commands, pair, key, version, test, mode, args.timeout, args.native_mode == "portable"):
            passed += 1
        elif args.stop:
            break
    print(f"Public SslStream {passed}/{total}")
    return 0 if total > 0 and passed == total else 1


if __name__ == "__main__":
    raise SystemExit(main())
