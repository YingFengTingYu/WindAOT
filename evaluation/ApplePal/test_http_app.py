"""The simulator adapter must not manufacture client or collector results."""
from pathlib import Path
import plistlib
import tempfile
import unittest
from unittest.mock import patch

if __package__:
    from .check_http_app import result, validate
else:
    from check_http_app import result, validate


class HttpAppTests(unittest.TestCase):
    collector = "[dn2cpp] GC mode: incremental (time-limit 5 ms)\n"
    success = "PASS verified HTTPS\n[WindAOT] Main returned 0\n"
    rejection = "REJECT certificate verification\n[WindAOT] Main returned 3\n"

    def test_complete_records(self):
        self.assertEqual((0, "PASS verified HTTPS", "incremental (time-limit 5 ms)"),
                         result(self.success + self.collector, "1"))
        self.assertEqual((3, "REJECT certificate verification", "stop-the-world"),
                         result("[dn2cpp] GC mode: stop-the-world\n" + self.rejection, "0"))

    def test_wait_for_independent_streams(self):
        self.assertIsNone(result(self.success, "1"))
        self.assertIsNone(result(self.collector + "PASS verified HTTPS\n", "1"))
        self.assertIsNone(result(self.collector + "[WindAOT] Main returned 3\n", "1"))

    def test_reject_wrong_mode_or_ambiguous_output(self):
        for case in (self.success + self.success, self.success + self.rejection,
                     self.success.replace("returned 0", "returned 3"),
                     self.rejection.replace("returned 3", "returned 0"),
                     self.rejection + self.collector):
            with self.subTest(case=case), self.assertRaises(RuntimeError):
                result(self.collector + case, "1")
        with self.assertRaises(RuntimeError):
            result(self.collector + self.success, "0")

    def test_platform_and_single_slice(self):
        with tempfile.TemporaryDirectory() as temp, patch("subprocess.check_output", return_value="arm64\n"):
            bundle = Path(temp)
            info = {"CFBundleExecutable": "Http", "CFBundleIdentifier": "example.http",
                    "CFBundleSupportedPlatforms": ["iPhoneSimulator"]}
            (bundle / "Info.plist").write_bytes(plistlib.dumps(info))
            self.assertEqual("example.http", validate(bundle, "iossimulator-arm64", "portable"))
            for rid in ("iossimulator-x64", "tvossimulator-arm64", "ios-arm64"):
                with self.subTest(rid=rid), self.assertRaises(ValueError):
                    validate(bundle, rid, "portable")
            info.update(CFBundleSupportedPlatforms=["WatchSimulator"], WKWatchKitApp=True)
            (bundle / "Info.plist").write_bytes(plistlib.dumps(info))
            with self.assertRaises(ValueError):
                validate(bundle, "watchossimulator-arm64", "portable")
