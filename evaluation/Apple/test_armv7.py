"""Exercise the ARMv7 link check with synthetic otool layouts and pointer tables."""
import os
from pathlib import Path
import struct
import subprocess
import tempfile
import unittest


CHECK = Path(__file__).resolve().parents[2] / "src/WindAOT/templates/apple/CheckArmv7.cmake"


@unittest.skipUnless(os.name == "posix", "The otool fixture uses a POSIX shell")
class Armv7Initializers(unittest.TestCase):
    def check(self, mode, words, error=None, *, size=None, segment="__DATA"):
        with tempfile.TemporaryDirectory(prefix="armv7 probe ") as tmp:
            # Only otool's load commands are mocked. CMake reads the actual
            # little-endian bytes, including a nonzero offset and other entries.
            root = Path(tmp)
            xcrun = root / "xcrun"
            xcrun.write_text('#!/bin/sh\n[ "$1 $2" = "otool -l" ] && cat "$3.layout"\n')
            xcrun.chmod(0o700)
            image = root / "probe"
            table = struct.pack(f"<{len(words)}I", *words)
            image.write_bytes(bytes(64) + table)
            layout = f"""Section
  sectname __wind_{mode}
   segname __TEXT
      addr 0x00008014
      size 0x00000010
    offset 32
Section
  sectname __mod_init_func
   segname {segment}
      addr 0x0000c000
      size 0x{len(table) if size is None else size:08x}
    offset 64
"""
            image.with_suffix(".layout").write_text(layout)
            result = subprocess.run(["cmake", f"-Dxcrun={xcrun}", f"-Dimage={image}", "-P", CHECK],
                                    capture_output=True, text=True, timeout=15)
            if error is None:
                self.assertEqual(result.returncode, 0, result.stderr)
            else:
                self.assertNotEqual(result.returncode, 0)
                self.assertIn(error, result.stderr)

    def test_thumb_among_arm_entries(self):
        self.check("thumb", [0x7000, 0x8015, 0x9000], segment="__DATA_CONST")

    def test_missing_thumb_bit_even_with_other_thumb_entries(self):
        self.check("thumb", [0x7001, 0x8014, 0x9001], "Invalid ARMv7 initializer pointer")

    def test_arm_among_thumb_entries(self):
        self.check("arm", [0x7001, 0x8014, 0x9001])

    def test_spurious_thumb_bit(self):
        self.check("arm", [0x8015], "Invalid ARMv7 initializer pointer")

    def test_missing_constructor(self):
        self.check("thumb", [0x8017], "Missing ARMv7 initializer for")

    def test_unknown_code_section(self):
        self.check("other", [0x8015], "Missing ARMv7 initializer code")

    def test_inconsistent_duplicate_entries(self):
        self.check("thumb", [0x8015, 0x8014], "Invalid ARMv7 initializer pointer")

    def test_incomplete_table(self):
        for size in (0, 3, 8):
            with self.subTest(size=size):
                self.check("thumb", [0x8015], "Invalid ARMv7 initializer table", size=size)


if __name__ == "__main__":
    unittest.main()
