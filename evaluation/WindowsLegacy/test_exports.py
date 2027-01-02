"""Offline PE test fixtures. The files contain tables only and are never executed."""
from pathlib import Path
import struct
import tempfile
import unittest

import verify_exports as verify


def tables(*, wide, dll, va=False):
    data = bytearray(4096)

    def put(index, fmt, *args):
        struct.pack_into("<" + fmt, data, index, *args)

    def text(index, value):
        data[index:index + len(value)] = value

    text(0, b"MZ")
    put(60, "I", 64)
    text(64, b"PE")
    size = 240 if wide else 224
    put(68, "HH12xHHH", 0x8664 if wide else 0x14c, 1, size, 0x2002 if dll else 2, 0x20b if wide else 0x10b)
    put(88 + size + 8, "IIII12xI", 3584, 512, 3584, 512, 0x40000040)
    directory = 88 + size - 128
    put(directory - 4, "I", 16)
    if dll:
        # Ordinals 7 and 9 are occupied, 8 is a hole. The named one forwards.
        put(directory, "II", 512, 256)
        put(528, "6I", 7, 3, 1, 560, 580, 600)
        put(560, "III", 1024, 0, 640)
        put(580, "I", 620)
        put(600, "H", 2)
        text(620, b"Forward")
        text(640, b"Other.#7")
    else:
        put(directory + 8, "II", 512, 40)
        put(512, "I8xI", 720, 820)
        put(directory + 13 * 8, "II", 576, 64)
        base = 0x400000 if va else 0
        if va:
            put(64 + 52, "I", base)
        put(576, "II8xI", int(not va), base + 820, base + 768)
        text(820, b"SOURCE.dll")
        text(842, b"Forward")
        put(720, "Q" if wide else "I", (1 << (63 if wide else 31)) | 7)
        put(768, "Q" if wide else "I", base + 840)
    return data


class ExportTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.app = self.root / "test.exe"
        self.lib = self.root / "source.dll"

    def test_names_ordinals_delay_and_forwarders(self):
        for arch, va in (("x86", True), ("x86", False), ("x64", False)):
            wide = arch == "x64"
            self.app.write_bytes(tables(wide=wide, dll=False, va=va))
            self.lib.write_bytes(tables(wide=wide, dll=True))
            (self.root / "other.dll").write_bytes(self.lib.read_bytes())
            report = verify.audit(arch, [self.root], [self.app])
            self.assertEqual(report["images"][0]["direct"], ["source.dll!#7"])
            self.assertEqual(report["images"][0]["delay"], ["source.dll!Forward"])
            self.assertEqual(report["symbols"]["source.dll!Forward"], {
                "status": "present", "chain": ["source.dll!Forward", "other.dll!#7"]})
            self.assertNotIn("#8", verify.exported(self.lib, arch))

    def test_no_host_fallback(self):
        self.app.write_bytes(tables(wide=True, dll=False))
        self.lib.write_bytes(tables(wide=True, dll=True))
        report = verify.audit("x64", [self.root], [self.app])
        self.assertEqual(report["symbols"]["source.dll!Forward"]["status"], "no-reference")
        with self.assertRaisesRegex(ValueError, "Expected x86"):
            verify.audit("x86", [self.root], [self.app])
        with self.assertRaisesRegex(ValueError, "Ambiguous"):
            verify.audit("x64", [self.root, self.root], [self.app])

    def test_case_sensitive_missing_export_and_cycle(self):
        lookup = {"test.dll": {"Entry": "Test.Entry"}}.get
        self.assertEqual(verify.resolve("test.dll", "entry", lookup)[0], "missing")
        self.assertEqual(verify.resolve("test.dll", "Entry", lookup)[0], "cycle")


if __name__ == "__main__":
    unittest.main()
