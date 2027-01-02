"""Validate a single Documents/LegacyBcl.log from an iOS application."""
import argparse
from pathlib import Path


def check(lines, rid, network, crypto):
    bits = 32 if rid in ("ios-arm", "ios-armv6") else 64
    expected = [f"WindAOT Legacy BCL   {rid}   {bits} bit"]
    groups = ["Numbers and GUID", "Secure random bytes"]
    if crypto:
        groups += ["SHA-256", "HMAC-SHA-256"]
    if crypto == "extended":
        groups += ["PBKDF2-SHA-256", "AES-CBC"]
    groups += ["Time and invariant dates", "Collections, LINQ, JSON", "GZip", "Process", "Reflection",
               "File content and errors", "File copy and overwrite", "Async files", "Threads and events",
               "Memory maps"]
    if network:
        groups += ["DNS localhost", "TCP", "UDP IPv4", "UDP IPv6", "HTTP loopback", "Loopback interface"]
    for group in groups:
        expected.append("RUN " + group)
        if group == "UDP IPv6" and "SKIP UDP IPv6 (unavailable)" in lines:
            expected.append("SKIP UDP IPv6 (unavailable)")
        else:
            expected.append("OK " + group)
    if not network:
        expected.append("SKIP Network (no socket PAL in this build)")
    expected.append("SKIP Culture data (invariant mode)")
    expected.append("SKIP X509 and TLS (no certificate PAL)" if crypto else
                    "SKIP Other crypto, X509 and TLS (no Apple crypto PAL)")
    passed = sum(line.startswith("OK ") for line in expected)
    skipped = sum(line.startswith("SKIP ") for line in expected)
    expected.append(f"{rid}   OK {passed}   FAIL 0   SKIP {skipped}")
    for index, line in enumerate(expected):
        if index >= len(lines) or lines[index] != line:
            raise ValueError(f"Line {index + 1} expected {line!r}")
    if len(lines) != len(expected):
        raise ValueError("Unexpected trailing records")
    return expected[-1]


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("log", type=Path)
    parser.add_argument("--rid", choices=("ios-armv6", "ios-arm", "ios-arm64", "iossimulator-arm64",
                                          "iossimulator-x64"), required=True)
    parser.add_argument("--crypto", choices=("basic", "extended"), help="Expected CommonCrypto tests")
    parser.add_argument("--network", action=argparse.BooleanOptionalAction,
                        help="Defaults to on except for ios-armv6")
    args = parser.parse_args()
    network = args.network if args.network is not None else args.rid != "ios-armv6"
    try:
        print("PASS log", check(args.log.read_text(encoding="utf-8").splitlines(), args.rid, network, args.crypto))
    except ValueError as error:
        parser.error(str(error))
