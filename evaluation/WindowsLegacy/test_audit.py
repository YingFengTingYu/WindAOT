"""Offline audit invariants. No DLLs or archive members are executed."""
from pathlib import Path
import struct
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).with_name("Audit")))
from catalog import Catalog
from coff import BIGOBJ, members, object_data, short_import


SAMPLE = """catalog\t1\tx86
module\ta.dll\tok\t00000001\t2048
3\tFoo\tB.#11
3\tAlias\tB.#11
4\tCycle\tB.Loop
5\tQuery\tapi-ms-test.Func
module\tb.dll\tok\t00000002\t1024
11\t\t
12\tLoop\ta.Cycle
module\tmissing.dll\tabsent\t2\t0
module\tunknown.dll\tunverified\twrong-machine\t0
module\tapi-ms-test.dll\tabsent\t2\t0
end\t5
"""


class CatalogTests(unittest.TestCase):
    def load(self, sample=SAMPLE, arch="x86", required=()):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "data.tsv"
            path.write_text(sample, encoding="ascii")
            return Catalog.read(path, arch, required)

    def test_forwarders(self):
        catalog = self.load()
        for name in ("Foo", "Alias", "#3"):
            self.assertEqual(catalog.lookup("A", name), ("present", ["a.dll!" + name, "b.dll!#11"]))
        self.assertEqual(catalog.lookup("a.dll", "foo")[0], "missing")
        self.assertEqual(catalog.lookup("B", "#10")[0], "missing")
        self.assertEqual(catalog.lookup("A", "Cycle")[0], "cycle")

    def test_absent_is_not_unverified(self):
        catalog = self.load()
        for name, state in (("missing", "no-file"), ("unknown", "unverified"), ("other", "no-reference")):
            self.assertEqual(catalog.lookup(name, "Bar")[0], state)
        self.assertEqual(catalog.lookup("a", "Query")[0], "contract")

    def test_contract_is_evidence_for_the_hosts_name_only(self):
        catalog = self.load(SAMPLE.replace("api-ms-test", "api-ms-win-test"))
        with tempfile.TemporaryDirectory() as folder:
            table = Path(folder) / "contracts.tsv"
            table.write_text("contracts\t1\tx86\napi-ms-win-test.dll\tA.DLL\t0\nend\t1\n", encoding="ascii")
            catalog.read_contracts(table)
            self.assertEqual(catalog.lookup("a", "Query")[0], "missing")
            self.assertEqual(catalog.lookup("api-ms-win-test", "Foo"),
                             ("present", ["api-ms-win-test.dll!Foo", "a.dll!Foo", "b.dll!#11"]))
            table.write_text("contracts\t1\tx86\napi-ms-win-test.dll\t-\t87\nend\t1\n", encoding="ascii")
            catalog.read_contracts(table)
            self.assertEqual(catalog.lookup("a", "Query")[0], "contract")
            table.write_text("contracts\t1\tx86\napi-ms-win-test.dll\tA.DLL\t87\nend\t1\n", encoding="ascii")
            with self.assertRaises(ValueError):
                catalog.read_contracts(table)

    def test_importer_specific_contract_resolution(self):
        catalog = self.load(SAMPLE.replace("a.dll", "kernel32.dll").replace("api-ms-test", "api-ms-win-test")
                            .replace(".Func", ".Query").replace("12\tLoop", "13\tQuery\t\n12\tLoop"))
        catalog.aliases["api-ms-win-test.dll"] = "kernel32.dll"
        self.assertEqual(catalog.lookup("kernel32", "Query")[0], "cycle")
        with tempfile.TemporaryDirectory() as folder:
            table = Path(folder) / "forwarders.tsv"
            data = "forwarders\t1\tx86\nkernel32.dll!Query\tB.dll\t0\nend\t1\n"
            table.write_text(data, encoding="ascii")
            catalog.read_forwarders(table)
            self.assertEqual(catalog.lookup("kernel32", "Query"), ("present", [
                "kernel32.dll!Query", "api-ms-win-test.dll!Query", "b.dll!Query"]))
            for old, new in [("x86", "x64"), ("Query", "Alias"), ("B.dll", "missing.dll"),
                             ("B.dll", "kernel32.dll"), ("end\t1", "end\t2")]:
                table.write_text(data.replace(old, new), encoding="ascii")
                with self.assertRaises(ValueError):
                    catalog.read_forwarders(table)

    def test_mapped_winhttp_requires_same_arch_and_absent_file(self):
        catalog = self.load(SAMPLE.replace("missing.dll", "winhttp.dll"))
        with tempfile.TemporaryDirectory() as folder:
            table = Path(folder) / "http.tsv"
            table.write_text(SAMPLE.replace("a.dll", "winhttp.dll").replace("x86", "x64"), encoding="ascii")
            with self.assertRaises(ValueError):
                catalog.winhttp_mapping(table)
            table.write_text(SAMPLE.replace("a.dll", "winhttp.dll"), encoding="ascii")
            catalog.winhttp_mapping(table)
            self.assertEqual(catalog.lookup("WinHTTP", "Foo")[0], "present")
            with self.assertRaises(ValueError):
                catalog.winhttp_mapping(table)

    def test_incomplete_or_wrong_reference(self):
        with self.assertRaises(ValueError):
            self.load(arch="x64")
        with self.assertRaises(ValueError):
            self.load(required=["other.dll"])
        for sample in (SAMPLE[:-8], SAMPLE.replace("end\t5", "end\t4"),
                       SAMPLE.replace("Alias\tB.#11", "Alias\tB.#12"), SAMPLE + "extra\n"):
            with self.assertRaises(ValueError):
                self.load(sample)


class CoffTests(unittest.TestCase):
    def test_short_imports(self):
        for kind, expected in enumerate(("#9", "_Foo@4", "Foo@4", "Foo", "Alias")):
            payload = b"_Foo@4\0Test.DLL\0Alias\0"
            header = struct.pack("<HHHHIIHH", 0, 0xffff, 0, 0x14c, 0, len(payload), 9, kind << 2)
            self.assertEqual(short_import(header + payload, 0x14c), ("_Foo@4", "test.dll", expected))
            with self.assertRaises(ValueError):
                short_import(header + payload, 0x8664)

    def test_archive_long_names_and_padding(self):
        def record(name, data):
            return (name.ljust(48) + str(len(data)).encode().ljust(10) +
                    b"`\n" + data + (b"\n" if len(data) % 2 else b""))
        data = (b"!<arch>\n" + record(b"/", b"index") + record(b"//", b"a long file name.obj\0") +
                record(b"/0", b"obj") + record(b"b.obj/", b"data"))
        self.assertEqual(list(members(data)), [("a long file name.obj", b"obj"), ("b.obj", b"data")])
        with self.assertRaises(ValueError):
            list(members(data[:-2]))

    def test_neutral_alias_only(self):
        obj = struct.pack("<HHIIII", 0, 1, 0, 0, 0, 0)
        self.assertFalse(object_data(obj + b".drectve" + bytes(32), 0x14c)[0])
        self.assertFalse(object_data(obj + b".debug$S" + bytes(32), 0x8664)[0])
        with self.assertRaises(ValueError):
            object_data(obj + b".text" + bytes(35), 0x14c)

    def test_bigobj_and_undefined_import(self):
        header = struct.pack("<HHHHI", 0, 0xffff, 2, 0x8664, 0) + BIGOBJ + bytes(16) + struct.pack("<III", 0, 56, 1)
        obj = header + struct.pack("<8sIIHBB", b"__imp_X", 0, 0, 0, 2, 0)
        self.assertEqual(object_data(obj, 0x8664)[0], {("__imp_X", "undefined")})
        with self.assertRaises(ValueError):
            object_data(obj[:-1], 0x8664)
