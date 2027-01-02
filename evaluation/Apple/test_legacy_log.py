"""Exercise combined launch evidence without any Apple runtime or SDK."""
import hashlib
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

if __package__:
    from .check_legacy_log import check_suite
else:
    from check_legacy_log import check_suite

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "ApplePal"))
import check_official


class LegacyEvidence(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.folder = Path(tmp.name)
        self.log = self.folder / "LegacyBcl.log"
        self.xml = self.folder / "LegacyOfficial.xml"
        self.journal = self.folder / "LegacyRun.log"
        # Keep the real XML checker. Only the size and names of its fixture change.
        suite = {"count": 1, "namesSha256": hashlib.sha256(b"case\n").hexdigest()}
        profile = patch.object(check_official, "invariant_suite", return_value={"common": suite})
        profile.start()
        self.addCleanup(profile.stop)
        self.xml.write_text('<assembly errors="0" failed="0" skipped="0" passed="1" total="1">'
                            '<test name="case" result="Pass" /></assembly>', encoding="utf-8")

    def prepare(self, rid="ios-arm64", ipv6=True):
        arm6 = rid == "ios-armv6"
        bits = 64 if rid == "ios-arm64" else 32
        device = f"{rid} {bits} bit"
        tests = ["Numbers and GUID", "Secure random bytes", "SHA-256", "HMAC-SHA-256"]
        if not arm6:
            tests.extend(["PBKDF2-SHA-256", "AES-CBC"])
        tests.extend(["Time and invariant dates", "Collections, LINQ, JSON", "GZip", "Process", "Reflection",
                      "File content and errors", "File copy and overwrite", "Async files", "Threads and events",
                      "Memory maps", "DNS localhost", "TCP", "UDP IPv4", "UDP IPv6", "HTTP loopback", "Loopback interface"])
        lines = [f"WindAOT Legacy BCL   {rid}   {bits} bit"]
        for name in tests:
            skip = name == "UDP IPv6" and not ipv6
            lines.extend(["RUN " + name, "SKIP UDP IPv6 (unavailable)" if skip else "OK " + name])
        passed = len(tests) if ipv6 else len(tests) - 1
        summary = f"{rid}   OK {passed}   FAIL 0   SKIP {2 if ipv6 else 3}"
        lines.extend(["SKIP Culture data (invariant mode)", "SKIP X509 and TLS (no certificate PAL)", summary])
        self.log.write_bytes(("\n".join(lines) + "\n").encode())
        journal = [f"RUN SELF {device}", f"SELF PASS {summary}", "RUN OFFICIAL 1", "OS 10.0.2",
                   "OFFICIAL PASS 1/1 verified"]
        for path in (self.log, self.xml):
            journal.append(f"SHA256 {path.name} {hashlib.sha256(path.read_bytes()).hexdigest()}")
        self.journal.write_bytes(("\n".join(journal + [f"OVERALL PASS {device}"]) + "\n").encode())

    def test_device_profiles(self):
        for rid in ("ios-arm64", "ios-arm", "ios-armv6"):
            for ipv6 in (False, True):
                with self.subTest(rid=rid, ipv6=ipv6):
                    self.prepare(rid, ipv6)
                    status = check_suite(self.folder, rid, "basic" if rid == "ios-armv6" else "extended")
                    self.assertIn("OS 10.0.2", status)

    def test_incomplete_failed_or_mixed_runs(self):
        self.prepare()
        for path, before, after in (
            (self.journal, b"OS 10.0.2", b"OS 0.0.0"),
            (self.journal, b"OVERALL PASS", b"OVERALL FAIL"),
            (self.journal, b"OVERALL PASS ios-arm64 64 bit\n",
             b"OVERALL PASS ios-arm64 64 bit\nOVERALL FAIL ios-arm64 64 bit\n"),
            (self.journal, b"SELF PASS", b"SELF FAIL"),
            (self.journal, b"OVERALL PASS ios-arm64 64 bit\n", b""),
            (self.journal, b"RUN OFFICIAL 1", b"RUN OFFICIAL 0"),
            (self.log, b"OK TCP", b"FAIL TCP"),
            (self.log, b"\n", b"\r\n"),
            (self.xml, b"<assembly ", b'<assembly time="1" '),
        ):
            with self.subTest(path=path.name, before=before):
                original = path.read_bytes()
                self.assertIn(before, original)
                path.write_bytes(original.replace(before, after))
                with self.assertRaises(ValueError):
                    check_suite(self.folder, "ios-arm64", "extended")
                path.write_bytes(original)

    def test_matching_digests_cannot_hide_skips_or_other_cases(self):
        original = self.xml.read_bytes()
        for key, value in ((b'skipped="0"', b'skipped="1"'), (b'case', b'other'), (b'Pass', b'Fail')):
            with self.subTest(key=key):
                self.xml.write_bytes(original.replace(key, value))
                self.prepare()
                with self.assertRaises(RuntimeError):
                    check_suite(self.folder, "ios-arm64", "extended")


if __name__ == "__main__":
    unittest.main()
