"""Small synthetic PE32/PE32+ and LINK map fixtures for measure-pe.py."""
from pathlib import Path
import runpy
import struct
import tempfile
import unittest


ops = runpy.run_path(str(Path(__file__).with_name("measure-pe.py")))
measure = ops["measure"]


class ImageLayout(unittest.TestCase):
    def test_delegate_tables_before_general_delegate_prefix(self):
        for name in (b"dgid_", b"dgidv_", b"dgdetail_", b"dn2cpp_delegate_rows_", b"dn2cpp_delegate_"):
            self.assertEqual(ops["family"](b"?" + name + b"123@@"), name.decode("ascii"))

    def setUp(self):
        root = tempfile.TemporaryDirectory()
        self.addCleanup(root.cleanup)
        self.image = Path(root.name, "sample.exe")
        self.map = Path(root.name, "sample.map")

    def write_pair(self, wide):
        base = 0x140000000 if wide else 0x400000
        data = bytearray(0x600)
        data[:2] = b"MZ"
        struct.pack_into("<I", data, 60, 0x80)
        size = 240 if wide else 224
        struct.pack_into("<4sHHI8xH", data, 0x80, b"PE\0\0", 0x8664 if wide else 0x14c, 2, 42, size)
        header = 0x80 + 24
        struct.pack_into("<H", data, header, 0x20b if wide else 0x10b)
        struct.pack_into("<Q" if wide else "<I", data, header + (24 if wide else 28), base)
        struct.pack_into("<I", data, header + 60, 0x200)
        directories = header + (112 if wide else 96)
        struct.pack_into("<I", data, directories - 4, 16)
        struct.pack_into("<II", data, directories + 40, 0x2000, 20)
        table = header + size
        struct.pack_into("<8sIIII", data, table, b".rdata", 100, 0x1000, 512, 512)
        struct.pack_into("<8sIIII", data, table + 40, b".reloc", 20, 0x2000, 512, 1024)
        # Mixed slot types in a single page. HIGHADJ's second word looks like
        # an ordinary DIR64 relocation and must be skipped.
        tag = 0xa000 if wide else 0x3000
        struct.pack_into("<II6H", data, 1024, 0x1000, 20, tag + 94, tag + 8, tag + 32, 0x4032, 0xa123, 0)
        self.image.write_bytes(data)
        text = [
            " Timestamp is 0000002a",
            f" Preferred load address is {base:016x}",
            " 0001:00000008 00000050H .rdata DATA",
            " 0001:0000005c 00000008H .xdata DATA",
            " 0002:00000000 00000014H .reloc DATA",
            "  Address   Publics by Value   Rva+Base",
        ]
        def symbol(address, name):
            return f" 0001:{address:08x}  ?{name}@@  {base + 0x1000 + address:016x}  generated.cpp.obj"
        text.extend([symbol(8, "ti_first"), symbol(64, "ti_second"), " Static symbols",
                     f" 0001:fffff000  .idata$6  {base:016x}  obj:lib.dll",
                     symbol(8, "ti_alias with spaces"), symbol(24, "arr_itf_methods_example"), symbol(64, "md_ptr_alias")])
        self.map.write_text("\n".join(text), encoding="ascii")

    def test_section_and_relocation_accounting(self):
        for wide in (False, True):
            with self.subTest(wide=wide):
                self.write_pair(wide)
                doc = measure(self.image, self.map, {"arr_itf_methods_": 18})
                self.assertEqual(doc["pointerBytes"], 8 if wide else 4)
                self.assertEqual(doc["outsideSectionsAndHeadersBytes"], 0)
                self.assertEqual(doc["baseRelocations"]["sites"], 4)
                self.assertEqual(doc["baseRelocations"]["highAdjExtraBytes"], 2)
                self.assertEqual(doc["baseRelocations"]["paddingBytes"], 2)
                section = doc["sections"][0]
                self.assertEqual(section["fileAlignmentBytes"], 412)
                self.assertEqual(section["subsectionBytes"], {".rdata": 80, ".xdata": 8, "linkerGap": 12})
                spans = section["estimatedSpans"]
                self.assertEqual(sum(x["fileBytes"] for x in spans.values()), 100)
                self.assertEqual(spans["ti_"]["extraAliases"], 1)
                self.assertEqual(spans["ti_"]["spanBytes"], 16)
                self.assertEqual(spans["mixedAliases"]["spanBytes"], 24)
                self.assertEqual(spans[".xdata"]["relocations"], 1)
                row = spans["arr_itf_methods_"]
                self.assertEqual((row["maxRows"], row["remainderBytes"], row["relocations"]), (2, 4, 2))
                self.assertEqual(measure(self.image)["sections"][0]["relocations"], section["relocations"])

    def test_stale_map_and_truncation(self):
        self.write_pair(True)
        self.map.write_text(self.map.read_text(encoding="ascii").replace("0000002a", "0000002b"), encoding="ascii")
        with self.assertRaises(ValueError):
            measure(self.image, self.map)
        self.image.write_bytes(self.image.read_bytes()[:-1])
        with self.assertRaises(ValueError):
            measure(self.image)


if __name__ == "__main__":
    unittest.main()
