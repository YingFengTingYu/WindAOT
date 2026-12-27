"""Regression tests for wind_trace.py, with no build or external report required."""

import importlib.util
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


SCRIPT = Path(__file__).with_name("wind_trace.py")
SPEC = importlib.util.spec_from_file_location("wind_trace", SCRIPT)
wind = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(wind)


class TraceTests(unittest.TestCase):
    def write(self, name, columns, *rows):
        path = self.root / (name + ".tsv")
        lines = [columns.split(), *rows]
        path.write_bytes(("\ufeff" + "".join("\t".join(map(str, line)) + "\r\n"
                                              for line in lines)).encode())

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        (self.root / "summary.json").write_text('{"schema": 1, "stage": "check"}', encoding="utf-8")
        self.write("modules", "id assembly mvid", (0, "Tests", "after"), (1, "Core", "core"))
        self.write("types", "id module token owner projectedOwner constructed typeInfo sharedOwner",
                   (10, 0, "02000004", "App", "App", 0, "", 0),
                   (11, 1, "02000005", "IFace", "IFace", 0, "", 0),
                   (12, 0, "02000006", "Box[Item]", "Box[__Canon]", 1, "", 13),
                   (13, 0, "02000006", "Box[__Canon]", "Box[__Canon]", 0, "", 0))
        self.write("methods", "id owner module token name arguments projectedArguments "
                   "reachable canonical body sharedOwner sharedImpl entry",
                   (1, 10, 0, "06000001", "Main", "", "", 1, 0, 1, 0, 0, 1),
                   (2, 10, 0, "06000002", "Call", "", "", 1, 0, 1, 0, 0, 2),
                   (3, 12, 0, "06000003", 'Select"值', "Item", "__Canon", 1, 0, 0, 5, 5, 5),
                   (4, 11, 1, "06000003", "Select", "Item", "__Canon", 0, 0, 0, 0, 0, 4),
                   (5, 13, 0, "06000003", "Select", "__Canon", "__Canon", 1, 1, 1, 0, 0, 5),
                   (6, 10, 0, "06000006", "Virtual", "", "", 1, 0, 1, 0, 0, 6),
                   (7, 10, 0, "06000007", "New", "", "", 1, 0, 1, 0, 0, 7),
                   (8, 10, 0, "", "Synthetic", "", "", 1, 0, 1, 0, 0, 8))
        self.write("admissions", "method importer origin line phase",
                   (1, 0, "Driver", 20, "Discovery"), (2, 1, "Scan", 21, "Discovery"),
                   (3, 2, "Gvm", 22, "Planning"), (3, 6, "Again", 23, "Emission"),
                   (5, 0, "Canonical", 24, "Planning"), (6, 1, "Scan", 25, "Discovery"),
                   (7, 1, "Scan", 26, "Discovery"), (8, 0, "Scan", 27, "Discovery"))
        self.write("reuse", "method representative", (3, 8))
        self.write("dispatch", "kind slot receiver target caller offset",
                   ("interface", 0, 12, 3, 0, ""),
                   ("gvm-interface", 4, 12, 3, 6, 0), ("gvm-interface", 4, 12, 3, 6, 31))
        self.write("sites", "kind slot caller offset", ("callvirt", 4, 2, 71),
                   ("callvirt", 4, 6, 1), ("callvirt", 4, 6, 0), ("ldvirtftn", 4, 6, 31))
        self.write("allocations", "type importer origin line phase", (12, 7, "Allocate", 90, "Discovery"))
        self.write("bodies", "method symbol", (5, "Shared_5"))
        self.write("tokens", "assembly inputMvid outputMvid kind inputToken outputToken action",
                   ("Other", "old", "after", "MethodDef", "06008888", "06000003", "kept"),
                   ("Tests", "old", "before", "MethodDef", "06007777", "06000003", "kept"),
                   ("Tests", "old", "after", "MethodDef", "06006666", "06000003", "removed"),
                   ("Tests", "old", "after", "MethodDef", "06000009", "06000003", "kept"),
                   ("Tests", "old", "after", "TypeDef", "02000008", "02000006", "kept"),
                   ("Core", "core", "core", "MethodDef", "06000003", "06000003", "copied"))

    def get(self, *args, **options):
        report = wind.trace(self.root, args, **options)
        return report, {n["id"]: n for n in report["methods"]}

    def test_joint_witness_and_original_tokens(self):
        report, nodes = self.get(3, 3)
        self.assertEqual(report["paths"], [{"method": 3, "chain": [3, 2, 1], "boundary": "no-importer"}])
        self.assertEqual(len(nodes), 8)
        self.assertFalse(report["truncated"])
        n = nodes[3]
        self.assertEqual((n["admission"]["phase"], n["admission"]["line"]), ("Planning", 22))
        self.assertEqual(n["admission"]["matches"], 2)
        dispatch = n["dispatch"]
        self.assertEqual(dispatch["matches"], 2)
        self.assertEqual((dispatch["siteMatch"], dispatch["site"]["offset"]), ("exact", 0))
        self.assertEqual(dispatch["importerSite"]["caller"], 2)
        self.assertEqual(dispatch["allocation"]["importer"], 7)
        self.assertEqual(n["reuse"]["representative"], 8)
        self.assertEqual(n["original"], {"mvid": "old", "token": "06000009", "action": "kept"})
        self.assertEqual(nodes[4]["original"]["mvid"], "core")
        self.assertEqual(nodes[4]["boundary"], "admission-not-recorded")
        self.assertEqual(nodes[8]["tokenStatus"], "no-token")
        self.assertEqual(n["arguments"], "Item")
        self.assertEqual(n["projectedArguments"], "__Canon")
        self.assertEqual(n["entrySymbol"], nodes[5]["symbol"])
        self.assertEqual(n["sharedSymbol"], "Shared_5")
        self.assertIsNone(n["symbol"])
        types = {t["id"]: t for t in report["types"]}
        self.assertEqual(types[12]["original"]["token"], "02000008")
        self.assertIsNone(types[12]["typeInfo"])
        self.assertEqual(types[13]["owner"], "Box[__Canon]")

    def test_last_and_cli(self):
        p = subprocess.run([sys.executable, "-I", "-B", str(SCRIPT), str(self.root),
                            "3", "1", "--last", "--max-depth", "8", "--max-nodes", "20"],
                           stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=True)
        report = json.loads(p.stdout)
        self.assertEqual(report["paths"][0]["chain"], [3, 6, 1])
        self.assertEqual(report["methods"][0]["dispatch"]["site"]["kind"], "ldvirtftn")
        self.assertEqual(report["methods"][0]["name"], 'Select"值')

    def test_limits_cycles_and_unrecorded(self):
        self.write("admissions", "method importer origin line phase",
                   (1, 2, "P", 1, "Planning"), (2, 1, "P", 2, "Planning"))
        report, nodes = self.get(1, 2, 999)
        self.assertEqual(report["paths"][0], {"method": 1, "chain": [1, 2], "next": 1, "boundary": "cycle"})
        self.assertEqual(nodes[999]["boundary"], "method-not-recorded")
        for option, stop in (({"max_depth": 0}, "depth-limit"), ({"max_nodes": 1}, "node-limit")):
            report, nodes = self.get(1, **option)
            self.assertTrue(report["truncated"])
            self.assertEqual(len(nodes), 1)
            self.assertEqual(report["paths"][0]["boundary"], stop)
        for ids, options in (((1, 2), {"max_nodes": 1}), ((1,), {"max_depth": -1}), ((0,), {})):
            with self.assertRaises(ValueError):
                self.get(*ids, **options)

    def test_site_and_data_boundaries(self):
        self.write("sites", "kind slot caller offset", ("callvirt", 4, 2, 0))
        for stem in ("reuse", "allocations", "tokens", "bodies"):
            (self.root / (stem + ".tsv")).unlink()
        report, nodes = self.get(3)
        self.assertIn("allocations", report["missingTables"])
        self.assertIsNone(nodes[3]["dispatch"]["site"])
        self.assertIsNone(nodes[3]["dispatch"]["allocation"])
        self.assertEqual(nodes[3]["tokenStatus"], "unmapped")
        self.assertEqual(nodes[3]["dispatch"]["importerSite"]["caller"], 2)
        self.write("dispatch", "kind slot receiver target caller offset", ("class", 4, 12, 3, 0, ""))
        _, nodes = self.get(3)
        self.assertEqual(nodes[3]["dispatch"]["siteMatch"], "slot-only")
        self.assertEqual(nodes[3]["dispatch"]["caller"], 0)

    def test_ambiguous_token_and_sparse_ids(self):
        with (self.root / "tokens.tsv").open("ab") as f:
            f.write(b"Tests\told\tafter\tMethodDef\t06000010\t06000003\tkept\n")
        with (self.root / "methods.tsv").open("ab") as f:
            f.write(b"999999999\t10\t0\t06000013\tSparse\t\t\t0\t0\t0\t0\t0\t999999999\n")
        _, nodes = self.get(3, 999999999)
        self.assertEqual(nodes[3]["tokenStatus"], "ambiguous")
        self.assertNotIn("original", nodes[3])
        self.assertEqual(nodes[999999999]["name"], "Sparse")
        self.write("methods", "wrong header")
        with self.assertRaisesRegex(ValueError, "methods.tsv"):
            self.get(1)


if __name__ == "__main__":
    unittest.main()
