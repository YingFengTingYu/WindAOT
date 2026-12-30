"""Run with python3 evaluation/test_check_linux_glibc.py. No compiler or test executable is run."""
import contextlib
import io
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import check_linux_glibc as check
from check_linux_targets import check_debuglink


# Abbreviated GNU readelf -W -d --dyn-syms -V output. The symbol table also
# contains an export. Two providers require the same GLIBC version.
INFO = """Dynamic section at offset 0x10 contains 4 entries:
  0x01 (NEEDED) Shared library: [libc.so.6]
  0x01 (NEEDED) Shared library: [libm.so.6]
  0x01 (NEEDED) Shared library: [libstdc++.so.6]
  0x02 (VERNEEDNUM) 3

Symbol table '.dynsym' contains 7 entries:
   Num: Value Size Type Bind Vis Ndx Name
     0: 0000 0 NOTYPE LOCAL DEFAULT UND
     1: 0000 0 FUNC WEAK DEFAULT UND __isoc23_strtol@GLIBC_2.38 (2)
     2: 0000 0 FUNC GLOBAL DEFAULT UND __isoc23_strtoul@GLIBC_2.38 (2)
     3: 0000 0 FUNC GLOBAL DEFAULT UND sin@GLIBC_2.2.5 (4)
     4: 0000 0 FUNC GLOBAL DEFAULT UND alloc@GLIBCXX_3.4.30 (5)
     5: 0000 0 FUNC GLOBAL DEFAULT UND puts@GLIBC_2.2.5 (3)
     6: 0040 0 FUNC GLOBAL DEFAULT 13 own@@GLIBC_9.9

Version definition section '.gnu.version_d' contains 1 entry:
 Addr: 0x10
  000000: Rev: 1  Flags: none  Index: 6  Cnt: 1  Name: GLIBC_9.9

Version needs section '.gnu.version_r' contains 3 entries:
 Addr: 0x80
  000000: Version: 1  File: libc.so.6  Cnt: 2
  0x0010:   Name: GLIBC_2.38  Flags: none  Version: 2
  0x0020:   Name: GLIBC_2.2.5  Flags: none  Version: 3
  0x0030: Version: 1  File: libm.so.6  Cnt: 1
  0x0040:   Name: GLIBC_2.2.5  Flags: none  Version: 4
  0x0050: Version: 1  File: libstdc++.so.6  Cnt: 1
  0x0060:   Name: GLIBCXX_3.4.30  Flags: none  Version: 5
"""


class GlibcTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.image = Path(folder.name) / "with spaces"
        # A big-endian PPC64 ET_DYN header, used only with a mocked readelf.
        self.image.write_bytes(b"\x7fELF\x02\x02\x01" + bytes(9) + b"\0\x03\0\x15" + bytes(44))
        reader = patch.object(check.subprocess, "run")
        self.readelf = reader.start()
        self.addCleanup(reader.stop)
        self.result = subprocess.CompletedProcess([], 0, INFO, "")
        self.readelf.return_value = self.result

    def test_gate_and_evidence(self):
        out = self.image.with_name("out.json")
        args = [str(self.image), "--target", "ppc64", "--max-glibc", "2.28", "--out", str(out)]
        with contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(check.main(args), 1)
        report = json.loads(out.read_bytes())
        self.assertFalse(report["passed"])
        self.assertEqual(report["highestNumericGlibc"], "2.38")
        self.assertEqual(report["needed"], ["libc.so.6", "libm.so.6", "libstdc++.so.6"])
        c, puts, sine = report["glibcNeeds"]
        self.assertTrue(c["exceedsLimit"])
        self.assertFalse(sine["exceedsLimit"])
        self.assertEqual([s["binding"] for s in c["symbols"]], ["WEAK", "GLOBAL"])
        self.assertEqual((puts["library"], sine["library"]), ("libc.so.6", "libm.so.6"))
        self.assertIn("__isoc23_strtol, __isoc23_strtoul", report["errors"][0])
        self.assertEqual(self.readelf.call_count, 1)
        self.assertEqual(self.readelf.call_args.args[0][0], "readelf")
        self.assertEqual(self.readelf.call_args.kwargs["env"]["LC_ALL"], "C")
        self.assertTrue(check.inspect_elf(self.image, max_glibc="2.38")["passed"])
        self.assertFalse(check.inspect_elf(self.image, target="ppc64le")["passed"])

    def header(self, name, flags):
        bits, order, machine = check.ARCH[name]
        data = bytearray(52 if bits == 32 else 64)
        data[:7] = b"\x7fELF" + bytes((bits // 32, 1 if order == "little" else 2, 1))
        data[16:20] = (3).to_bytes(2, order) + machine.to_bytes(2, order)
        offset = 36 if bits == 32 else 48
        data[offset:offset + 4] = flags.to_bytes(4, order)
        self.image.write_bytes(data)

    def test_arm_cpu_and_calling_convention(self):
        for name, flags, arch in (("arm32", 0x5000400, "v7"), ("armv6", 0x5000200, "v6"),
                                  ("armv5", 0x5000200, "v5TE"), ("armv5", 0x5000200, "v5TEJ")):
            with self.subTest(name=name):
                self.header(name, flags)
                self.result.stdout = INFO + f"Attribute Section: aeabi\n  Tag_CPU_arch: {arch}\n"
                self.assertEqual(check.inspect_elf(self.image)["target"], name)
                self.header(name, flags ^ 0x600)
                with self.assertRaisesRegex(RuntimeError, "ARMv5TE/ARMv6"):
                    check.inspect_elf(self.image)
        self.header("armv6", 0x5000200)
        self.result.stdout = INFO
        with self.assertRaisesRegex(RuntimeError, "CPU attributes"):
            check.inspect_elf(self.image)

    def test_linux_abis(self):
        for name, valid, invalid in (("loongarch32", 0x43, 0x41), ("loongarch64", 0x43, 0x41), ("riscv32", 0x5, 0x1),
                                     ("riscv64", 0x5, 0x3), ("mips32", 0x70001007, 0x80000027),
                                     ("mips32le", 0x70001007, 0x70002007)):
            with self.subTest(name=name):
                self.header(name, valid)
                report = check.inspect_elf(self.image, target=name)
                self.assertTrue(report["passed"])
                self.assertEqual(report["flags"], valid)
                self.header(name, invalid)
                with self.assertRaises(RuntimeError):
                    check.inspect_elf(self.image, target=name)

    def test_linux_mips_n64(self):
        for name in ("mips64", "mips64le"):
            with self.subTest(name=name):
                self.header(name, 0x20000007)
                self.result.stdout = INFO + "\n\nMIPS ABI Flags Version: 0\nFP ABI: Hard float (double precision)\n"
                self.assertEqual(check.inspect_elf(self.image)["target"], name)
                for flags in (0x20000027, 0x20001007, 0x20002007):
                    self.header(name, flags)
                    with self.assertRaisesRegex(RuntimeError, "MIPS N64"):
                        check.inspect_elf(self.image)
                self.header(name, 0x20000007)
                self.result.stdout = INFO + "\n\nMIPS ABI Flags Version: 0\nFP ABI: Soft float\n"
                with self.assertRaisesRegex(RuntimeError, "MIPS N64 hard float"):
                    check.inspect_elf(self.image)

    def test_sh4_elf_class_machine_and_byte_order(self):
        # GNU SH can emit shared ISA flags; CMake separately checks __SH4__.
        for flags in (0x2, 0x9, 0x17):
            self.header("sh4", flags)
            self.assertTrue(check.inspect_elf(self.image, target="sh4")["passed"])
        data = bytearray(self.image.read_bytes())
        data[5] = 2
        data[16:18] = (3).to_bytes(2, "big")
        data[18:20] = (42).to_bytes(2, "big")
        self.image.write_bytes(data)
        with self.assertRaisesRegex(RuntimeError, "Unsupported ELF machine"):
            check.inspect_elf(self.image, target="sh4")

    def test_debuglink_byte_order_and_mismatched_symbols(self):
        debug = self.image.with_name("test.dbg")
        sections = "[29] .gnu_debuglink PROGBITS 0000 000004 000010 00 0 0 4"
        for order in ("little", "big"):
            with self.subTest(order=order):
                self.image.write_bytes(b"test" + b"test.dbg".ljust(12, b"\0") + (0xcbf43926).to_bytes(4, order))
                debug.write_bytes(b"123456789")
                check_debuglink(self.image, sections, debug, order)
                with self.assertRaisesRegex(RuntimeError, "Debug link mismatch"):
                    check_debuglink(self.image, sections, debug, "big" if order == "little" else "little")
                debug.write_bytes(b"old symbols")
                with self.assertRaisesRegex(RuntimeError, "Debug link mismatch"):
                    check_debuglink(self.image, sections, debug, order)

    def test_numeric_versions(self):
        self.result.stdout = INFO.replace("2.38", "2.9")
        self.assertTrue(check.inspect_elf(self.image, max_glibc="2.17")["passed"])
        self.assertGreater(check.version_key("2.2.5"), check.version_key("2.2"))
        self.assertEqual(check.version_key("2.17"), check.version_key("2.17.0"))
        with self.assertRaises(ValueError):
            check.inspect_elf(self.image, max_glibc="2.28x")

    def test_version_without_symbol_and_unknown_tags(self):
        for tag in ("GLIBC_2.40", "GLIBC_PRIVATE", "GLIBC_ABI_DT_RELR"):
            with self.subTest(tag=tag):
                self.result.stdout = INFO.replace("Cnt: 2", "Cnt: 3").replace(
                    "  0x0030:", f"  0x0028:   Name: {tag}  Flags: WEAK  Version: 7\n  0x0030:")
                report = check.inspect_elf(self.image, max_glibc="2.38")
                self.assertFalse(report["passed"])
                self.assertIn(tag, report["errors"][0])

    def test_invalid_input_and_incomplete_reports(self):
        for damaged in (INFO.replace("(2)", "(5)"), INFO.replace("Cnt: 2", "Cnt: 1"),
                        INFO.replace("7 entries", "6 entries"), INFO.split("Version needs")[0],
                        INFO.replace("GLIBC_", "OTHER_")):
            with self.assertRaises(RuntimeError):
                check.requirements(damaged)
        self.image.write_bytes(b"not an ELF\n")
        with self.assertRaisesRegex(RuntimeError, "ELF"):
            check.inspect_elf(self.image)
        self.readelf.assert_not_called()

    def test_existing_report_survives(self):
        output = self.image.with_suffix(".json")
        output.write_text("keep", encoding="utf-8")
        with self.assertRaises(SystemExit), contextlib.redirect_stderr(io.StringIO()):
            check.main([str(self.image), "--out", str(output)])
        self.assertEqual(output.read_text(encoding="utf-8"), "keep")

    def test_readelf_errors(self):
        self.result.stderr = "readelf: Warning: truncated input"
        with self.assertRaisesRegex(RuntimeError, "truncated"):
            check.inspect_elf(self.image)
        self.readelf.side_effect = FileNotFoundError("missing readelf")
        with contextlib.redirect_stdout(io.StringIO()) as out, contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(check.main([str(self.image)]), 2)
        self.assertFalse(json.loads(out.getvalue())["passed"])


if __name__ == "__main__":
    unittest.main()
