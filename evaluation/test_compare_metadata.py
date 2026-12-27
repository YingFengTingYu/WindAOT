"""Check that NativeFormat descriptions compare as owner/member edges."""

from contextlib import closing
import json
from pathlib import Path
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import compare_metadata as cmp
from test_ilc_metadata import BASE, log


def method(token, signature, flags=""):
    return cmp.Description("method", "Lib", "N.A", "M", "0", signature, "0x20", flags, token)


class ResolutionTests(unittest.TestCase):
    def test_overloads_and_ambiguity(self):
        a = method("06000001", "!0()")
        b = method("06000002", "!0(!1)")
        edge = b._replace(token="abc00003")
        self.assertEqual(cmp.resolve(edge, [a, b], ""), ("signature", b.token))
        self.assertEqual(cmp.resolve(edge, [a, b._replace(header="0x00")], "")[0], "signature-differs")
        self.assertEqual(cmp.resolve(edge, [a, b._replace(arity="1")], "")[0], "signature-differs")
        self.assertEqual(cmp.resolve(edge, [a._replace(signature=b.signature), b], "")[0], "ambiguous")
        self.assertEqual(cmp.resolve(edge, [a._replace(flags="unresolved"), b], "")[1], "")
        self.assertEqual(cmp.resolve(edge._replace(flags="array-bounds-unavailable"), [b], "")[1], "")

    def test_modifier_requires_witness(self):
        old = method("06000001", "!0(!1&)", "embedded-signature,modreq")
        edge = method("abc00003", "!0(modreq([Lib]In)!1&)")
        self.assertEqual(cmp.resolve(edge, [old], ""), ("signature-review", ""))
        self.assertEqual(cmp.resolve(edge, [old], old.token), ("map-modifier", old.token))
        self.assertEqual(cmp.resolve(edge, [old._replace(signature="!0(!2&)")], old.token)[1], "")
        with self.assertRaisesRegex(ValueError, "contradicts"):
            cmp.resolve(edge, [old], "06000003")


class MetadataComparisonTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        root = self.root = Path(directory.name)
        original = self.original = root / "closure"
        original.mkdir()
        self.db = root / "sets.sqlite"
        self.output = root / "descriptions"
        self.job = dict(passedStaticAnalysis=True, ilDiet=False,
                        inputs=[dict(name="Lib", mvid="m", sha256="a" * 64)])
        (root / "summary.json").write_text(json.dumps(self.job))
        (original / "summary.json").write_text(json.dumps(dict(schema=1, stage="check")))
        (original / "modules.tsv").write_text(
            "id\tassembly\tversion\tmvid\tsha256\tframework\tdiet\n0\tLib\t1\tm\t" + "a" * 64 + "\t0\t0\n")
        (original / "definitions.tsv").write_text(
            "module\ttoken\tkind\tdefinition\tname\tarity\tsignature\theader\tflags\n"
            "0\t02000001\ttype\tN.A\t\t\t\t\t\n"
            "0\t02000002\ttype\tN.A+B\t\t\t\t\t\n"
            "0\t06000001\tmethod\tN.A\tM\t0\t!0()\t0x20\t\n"
            "0\t06000002\tmethod\tN.A+B\tM\t0\t!0()\t0x20\t\n")
        (root / cmp.META).write_text(log(*BASE,
            (6, "TypeDefinition", "N.A", [4, 7, 9, 11]),
            (9, "TypeDefinition", "N.A+B", [4, 8, 6, 11]),
            (11, "Method", "M", [10, 12]),
            (12, "MethodSignature", "[HasThis]  !0()", [14]),
            (14, "TypeVariableSignature", "!0", [])).getvalue(), newline="")
        (root / cmp.MAP).write_text(cmp.base.ILC_HEADER.replace(" ", "\t") + "\n"
            "0\t\tmethod\tinvoke-map\tLib\tm\t06000001\tN.A\t[Lib]N.A\tM\t0\t\t!0()\t0x20\t\t0000000b\n")
        with closing(sqlite3.connect(self.db)) as db:
            db.executescript("""
                CREATE TABLE inputs(assembly TEXT,mvid TEXT,sha256 TEXT);
                CREATE TABLE provenance(file TEXT,sha256 TEXT);
                CREATE TABLE comparison(section TEXT,assembly TEXT,token TEXT,windRows INT,ilcRows INT);
                INSERT INTO comparison VALUES('metadata-methods','Lib','06000001',3,0),
                    ('metadata-methods','Lib','06000003',1,1);
                INSERT INTO provenance VALUES('members.tsv','member-hash');
            """)
            db.execute("INSERT INTO inputs VALUES('Lib','m',?)", ("a" * 64,))
            db.executemany("INSERT INTO provenance VALUES(?,?)",
                           ((file, cmp.base.digest(root / file)) for file in (cmp.META, cmp.MAP)))
            db.commit()

    def run_compare(self):
        return cmp.compare(self.original, self.root, self.db, self.output)

    def test_shared_nested_member_and_scan_drift(self):
        result = self.run_compare()
        self.assertEqual(result["sharedOccurrences"], 1)
        self.assertEqual(result["edges"], 4)
        self.assertEqual(result["decisions"], {"map": 1, "signature": 3})
        self.assertEqual(result["sections"]["method"],
                         dict(wind=2, scan=1, finalResolved=2, pending=0, intersection=1,
                              windOnly=1, ilcOnly=1, scanOnly=1, finalOnly=2))
        table = (self.output / "definitions.tsv").read_text()
        self.assertIn("Lib\tmethod\t06000001\t3\t0\t00000006\t0000000b", table)
        self.assertIn("Lib\tmethod\t06000002\t0\t0\t00000009\t0000000b", table)

    def test_unresolved_suppresses_absence_claims(self):
        with (self.original / "definitions.tsv").open("a") as f:
            f.write("0\t06000004\tmethod\tN.A+B\tM\t0\t!0()\t0x20\t\n")
        methods = self.run_compare()["sections"]["method"]
        self.assertEqual(methods["pending"], 1)
        self.assertEqual(methods["intersection"], 1)
        for field in ("scanOnly", "finalOnly", "windOnly", "ilcOnly"):
            self.assertIsNone(methods[field])

    def test_wrong_inventory(self):
        self.job["inputs"][0]["mvid"] = "foreign"
        (self.root / "summary.json").write_text(json.dumps(self.job))
        with self.assertRaisesRegex(ValueError, "identical"):
            self.run_compare()
        self.assertFalse(self.output.exists())

    def test_wrong_log_or_map(self):
        for name in (cmp.META, cmp.MAP):
            path = self.root / name
            content = path.read_bytes()
            path.write_bytes(content + b"\n")
            with self.assertRaisesRegex(ValueError, "mismatched"):
                self.run_compare()
            path.write_bytes(content)
        self.assertFalse(self.output.exists())


if __name__ == "__main__":
    unittest.main()
