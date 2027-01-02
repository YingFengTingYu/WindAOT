"""Check the configuration used by the in-process legacy HTTPS fixture."""
import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
try:
    from check_legacy import check_https_config
finally:
    sys.path.pop(0)


class LegacyHttpsConfig(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.build = Path(directory.name)
        command = ('clang -I"test dir" -DMBEDTLS_THREADING_C -DMBEDTLS_THREADING_PTHREAD '
                   '-DMBEDTLS_ENTROPY_HARDWARE_ALT -DMBEDTLS_NO_PLATFORM_ENTROPY')
        self.rows = [dict(file="/export/" + path, command=command) for path in
                     ("mbedtls/library/ssl_tls.c", "curl/lib/vtls/mbedtls.c", "apple/native/Server.c")]

    def check(self, rows):
        (self.build / "compile_commands.json").write_text(json.dumps(rows))
        check_https_config(self.build)

    def test_matching(self):
        self.rows[1]["command"] += " -DCURL_STATICLIB"
        self.check(self.rows)

    def test_missing_or_duplicate(self):
        for rows in (self.rows[:2], self.rows + self.rows[:1]):
            with self.assertRaisesRegex(RuntimeError, "single compile command"):
                self.check(rows)

    def test_no_threading(self):
        for row in self.rows:
            row["command"] = row["command"].replace("-DMBEDTLS_THREADING_C", "")
        with self.assertRaisesRegex(RuntimeError, "Missing threading"):
            self.check(self.rows)

    def test_inconsistent_server(self):
        self.rows[2]["command"] += " -DMBEDTLS_PLATFORM_MS_TIME_ALT"
        with self.assertRaisesRegex(RuntimeError, "configuration mismatch"):
            self.check(self.rows)

    def test_undefines(self):
        self.rows[1]["command"] += " -UMBEDTLS_ENTROPY_HARDWARE_ALT"
        with self.assertRaisesRegex(RuntimeError, "Missing threading"):
            self.check(self.rows)


if __name__ == "__main__":
    unittest.main()
