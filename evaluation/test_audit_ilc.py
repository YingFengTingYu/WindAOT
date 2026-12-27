#!/usr/bin/env python3
import hashlib
import io
import json
from pathlib import Path
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import audit_ilc as audit


def tsv(file, columns, records):
    with file.open("w", encoding="utf-8", newline="\n") as out:
        out.write("\t".join(columns) + "\n")
        for row in records:
            out.write("\t".join(row.get(k, "") for k in columns) + "\n")


class AuditCases(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.ids = self.root / "final.dgml.ids.tsv"
        self.rows = self.root / "rows.tsv"
        self.owner = "[Example]Box"
        self.mvid = "fca09f18-7ef0-4293-a425-c683b9397d9d"
        identity = dict(assembly="Example", definition="Box", owner=self.owner, arity="0",
                        name="Live", signature="[System.Private.CoreLib]System.Void()", header="0x20")
        first = dict(identity, id="0", role="body", kind="MethodCodeNode", token="06000001",
                     mvid=self.mvid, labelHash=self.sha("symbol\\A\tB"))
        self.nodes = [
            first, dict(first, id="1", role="method-symbol", kind="OtherSymbolNode"),
            dict(first, id="2", name="Alias", token="06000002", flags="folded", labelHash=self.sha("B"))
        ]
        self.data = [
            dict(identity, kind="method", symbol=r"symbol\\A\tB", token="0x0a000001",
                 canonical="none", bytes="7", gc="3", eh="1"),
            dict(identity, name="Alias", kind="alias", symbol=r"symbol\\A\tB", token="0x0a000002",
                 flags="target-symbol", canonical="none", relatedToken="0x0a000001", relatedOwner=self.owner),
            dict(kind="blob", name="ArrayOfFrozenObjects", bytes="32", canonical="none")
        ]

    @staticmethod
    def sha(s):
        return hashlib.sha256(s.encode()).hexdigest()

    def check(self, schema="auto", db=None):
        tsv(self.ids, ("id",) + audit.OBS, self.nodes)
        tsv(self.rows, audit.STATS, self.data)
        self.output = io.StringIO()
        return audit.audit(self.ids, self.rows, self.root, schema, self.output, db)

    def test_alias_direction_and_symbol_collision(self):
        report = self.check()
        self.assertTrue(report["reconciled"])
        self.assertEqual(report["observerSchema"], "v2")
        self.assertEqual(report["checks"]["verifiedTargets"], 1)
        self.assertEqual(report["collisions"]["method.observer-candidates"], 1)
        self.assertEqual(report["totals"]["gcBytes"], 3)
        self.assertEqual(report["totals"]["ehBytes"], 1)
        self.assertEqual(report["byAssembly"]["Example"]["methodBytes"], 7)
        names, _, alias = self.output.getvalue().splitlines()
        mapped = audit.unpack(alias, names.split("\t"))
        self.assertEqual((mapped["id"], mapped["targetId"]), ("2", "0"))
        self.assertEqual(mapped["labelHash"], self.sha("B"))

    def test_v1_inference_and_v2_requirement(self):
        self.nodes[2]["flags"] = ""
        report = self.check()
        self.assertTrue(report["reconciled"])
        self.assertEqual(report["observerSchema"], "v1")
        self.assertFalse(self.check("v2")["reconciled"])

    def test_wrong_target_or_source_is_not_a_match(self):
        original = self.data[1]
        for part in ({"relatedToken": "0x0a000002"}, {"relatedOwner": "[Example]Other"},
                     {"symbol": "B"}, {"name": "Wrong"}, {"signature": "int()"}):
            self.data[1] = dict(original, **part)
            with self.subTest(part=part):
                self.assertFalse(self.check()["reconciled"])

    def test_matching_label_is_not_identity(self):
        self.nodes[0]["name"] = "Wrong"
        self.assertFalse(self.check()["reconciled"])
        self.nodes[0]["name"] = "Live"
        self.nodes.append(dict(self.nodes[0], id="3"))
        self.assertEqual(self.check()["issues"]["method.ambiguous"], 1)

    def test_projection_never_erases_the_signature(self):
        self.nodes[0]["flags"] = "embedded-signature"
        self.data[0]["signature"] = "modreq([Example]Attribute)" + self.data[0]["signature"]
        report = self.check()
        self.assertEqual(report["matched"]["method"]["embedded-signature"], 1)
        self.nodes[0]["signature"] = "different()"
        self.assertFalse(self.check()["reconciled"])

    def test_synthetic_and_assembly_conflict(self):
        self.nodes[0].update(flags="synthetic", token="", signature="", header="", arity="")
        report = self.check()
        self.assertEqual(report["matched"]["method"]["synthetic-owner"], 1)
        self.nodes[2]["mvid"] = "3bd2b28a-6476-4c2e-a3e7-0fd587a60070"
        self.assertFalse(self.check()["reconciled"])

    def test_unsupported_source_or_malformed_rows(self):
        self.nodes[0]["kind"] = "ScannedMethodNode"
        with self.assertRaises(ValueError):
            self.check()
        self.nodes[0]["kind"] = "MethodCodeNode"
        self.nodes[2]["id"] = "1"
        with self.assertRaises(ValueError):
            self.check()
        self.nodes[2]["id"] = "2"
        self.data[0]["bytes"] = "-1"
        with self.assertRaises(ValueError):
            self.check()

    def test_graph_verifies_alias_label_independently(self):
        db = sqlite3.connect(":memory:")
        self.addCleanup(db.close)
        db.executescript("CREATE TABLE nodes(id, label, labelHash); CREATE TABLE summary(json);")
        db.execute("INSERT INTO summary VALUES(?)", (json.dumps({"complete": True, "dgmlSha256": "example"}),))
        for i, label in enumerate(("symbol\\A\tB", "symbol\\A\tB", "B")):
            db.execute("INSERT INTO nodes VALUES(?,?,?)", (i, label, self.sha(label)))
        self.assertTrue(self.check(db=db)["reconciled"])
        db.execute("UPDATE nodes SET label='forged' WHERE id=2")
        with self.assertRaisesRegex(ValueError, "DGML label"):
            self.check(db=db)


if __name__ == "__main__":
    unittest.main()
