"""Validate an iOS LegacyBcl.log or a combined suite's Documents directory."""
import argparse
import hashlib
from pathlib import Path
import re
import sys
from xml.etree import ElementTree as ET


def width(rid):
    return 32 if rid in ("ios-arm", "ios-armv6", "osx-x86") else 64


def check(lines, rid, network, crypto):
    bits = width(rid)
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


def check_suite(directory, rid, crypto):
    apple_pal = str(Path(__file__).resolve().parents[1] / "ApplePal")
    if apple_pal not in sys.path:
        sys.path.insert(0, apple_pal)
    from check_official import check_xml, invariant_suite
    log = directory / "LegacyBcl.log"
    xml = directory / "LegacyOfficial.xml"
    summary = check(log.read_text(encoding="utf-8").splitlines(), rid, True, crypto)
    cases = invariant_suite()["common"]
    check_xml(xml, cases)
    count = cases["count"]
    device = f"{rid} {width(rid)} bit"
    journal = (directory / "LegacyRun.log").read_text(encoding="utf-8").splitlines()
    if len(journal) != 8 or not re.fullmatch(r"OS [1-9][0-9]*\.[0-9]+\.[0-9]+", journal[3]):
        raise ValueError("Missing suite results or product version")
    expected = [f"RUN SELF {device}", f"SELF PASS {summary}", f"RUN OFFICIAL {count}", journal[3],
                f"OFFICIAL PASS {count}/{count} verified"]
    for path in (log, xml):
        expected.append(f"SHA256 {path.name} {hashlib.sha256(path.read_bytes()).hexdigest()}")
    expected.append(f"OVERALL PASS {device}")
    if journal != expected:
        raise ValueError("Combined results are incomplete, failed or from different runs")
    return f"{journal[3]}   {summary}   official {count}/{count}"


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("log", type=Path, help="LegacyBcl.log or, with --suite, the Documents directory")
    parser.add_argument("--suite", action="store_true", help="Check the journal, self-test log, and official XML together")
    parser.add_argument("--rid", choices=("ios-armv6", "ios-arm", "ios-arm64", "iossimulator-arm64",
                                          "iossimulator-x64"), required=True)
    parser.add_argument("--crypto", choices=("basic", "extended"),
                        help="Expected CommonCrypto tests. Suite defaults to basic on ARMv6 and extended elsewhere. "
                             "For other deployments select basic before iOS 5 or extended from iOS 5.")
    parser.add_argument("--network", action=argparse.BooleanOptionalAction,
                        help="Defaults to on except for ios-armv6")
    args = parser.parse_args()
    try:
        if args.suite:
            if args.network is False:
                parser.error("--suite requires networking")
            crypto = args.crypto or ("basic" if args.rid == "ios-armv6" else "extended")
            print("PASS suite", check_suite(args.log, args.rid, crypto))
        else:
            network = args.network if args.network is not None else args.rid != "ios-armv6"
            print("PASS log", check(args.log.read_text(encoding="utf-8").splitlines(), args.rid, network, args.crypto))
    except (ValueError, RuntimeError, OSError, ET.ParseError, KeyError) as error:
        parser.error(str(error))
