#!/usr/bin/env python3
import hashlib
from contextlib import closing, redirect_stdout
from io import StringIO
import json
from pathlib import Path
import sqlite3
import sys
import tempfile
import unittest
from xml.etree import ElementTree as ET
from xml.parsers.expat import ExpatError

sys.path.insert(0, str(Path(__file__).resolve().parent))
import ilc_graph as graph


def dgml(labels, links):
    root = ET.Element("DirectedGraph", xmlns=graph.NS)
    nodes = ET.SubElement(root, "Nodes")
    for i, label in enumerate(labels):
        ET.SubElement(nodes, "Node", Id=str(i), Label=label)
    edges = ET.SubElement(root, "Links")
    for u, v, reason, stroke in links:
        attributes = dict(Source=str(u), Target=str(v), Reason=reason)
        if stroke:
            attributes["Stroke"] = stroke
        ET.SubElement(edges, "Link", attributes)
    return ET.tostring(root, encoding="utf-8", xml_declaration=True)


RED, GREEN, BLUE = "#FF0000", "#00FF00", "#0000FF"
LABELS = ["Type", "Call", "Implementation", "Entry", "Descriptor", "(Type, Call)"]
FIRST = [(3, 0, "", ""), (4, 1, "", ""), (0, 5, "Primary", GREEN),
         (1, 5, "Secondary", GREEN), (5, 2, "conditional method", BLUE)]


class GraphTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.input = self.root / "sample.dgml"
        self.output = self.root / "graph #1.sqlite"
        self.sidecar = self.root / "sample.dgml.ids.tsv"

    def test_first_and_joint_dependencies(self):
        self.input.write_bytes(dgml(LABELS, FIRST))
        info = graph.build(self.input, self.output, "first")
        self.assertEqual(info["roots"], 2)
        self.assertEqual(info["conditions"], 1)
        self.assertEqual(info["maxDepth"], 3)
        self.assertEqual(info["dgmlSha256"], hashlib.sha256(self.input.read_bytes()).hexdigest())
        self.assertIsNone(info["idsSha256"])
        with closing(graph.readonly(self.output)) as db:
            self.assertEqual(graph.summary(db), info)
            self.assertEqual(db.execute("PRAGMA foreign_key_check").fetchall(), [])
            self.assertEqual(db.execute("PRAGMA integrity_check").fetchone(), ("ok",))
            self.assertEqual(db.execute("SELECT depth,source FROM witness WHERE id=2").fetchone(), (3, 5))
            with self.assertRaises(sqlite3.OperationalError):
                db.execute("UPDATE nodes SET kind='root'")
        result = graph.trace(self.output, [2, 0, 2])
        self.assertTrue(result["complete"])
        self.assertEqual(result["targets"], [2, 0])
        self.assertEqual(result["witness"], "recorded-first")
        self.assertCountEqual(result["roots"], [3, 4])
        self.assertEqual(len(result["nodes"]), 6)
        self.assertEqual({(e["source"], e["target"], e["reason"]) for e in result["edges"]},
                         {(u, v, r) for u, v, r, stroke in FIRST})

    def test_no_half_condition_when_truncated(self):
        self.input.write_bytes(dgml(LABELS, FIRST))
        self.assertEqual(graph.build(self.input, self.output)["mode"], "unspecified")
        result = graph.trace(self.output, [2], max_nodes=3)
        self.assertFalse(result["complete"])
        self.assertEqual(result["boundary"], [{"id": 5, "limit": "nodes"}])
        self.assertEqual([e["kind"] for e in result["edges"]], ["combined"])
        out = StringIO()
        with redirect_stdout(out):
            status = graph.main(["trace", str(self.output), "2", "--max-depth", "1"])
        self.assertEqual(status, 3)
        self.assertEqual(json.loads(out.getvalue())["boundary"], [{"id": 5, "limit": "depth"}])
        for targets in ([99], [], list(range(129))):
            with self.assertRaises(ValueError):
                graph.trace(self.output, targets)

    def test_identical_condition_inputs_are_two_roles(self):
        links = FIRST[:3] + [(0, 5, "Secondary", GREEN)] + FIRST[4:]
        self.input.write_bytes(dgml(LABELS, links))
        graph.build(self.input, self.output)
        result = graph.trace(self.output, [2])
        self.assertTrue(result["complete"])
        self.assertEqual(result["roots"], [3])
        self.assertCountEqual([e["kind"] for e in result["edges"] if e["target"] == 5],
                              ["primary", "secondary"])

    def test_all_multiplicity_different_reasons_and_grounded_cycle(self):
        labels = ["X", "X", "Target", "Entry"]
        links = [(0, 1, "cyclic", RED), (1, 0, "recursion", RED),
                 (3, 0, "", ""), (3, 1, "", ""), (1, 2, "other", RED),
                 (0, 2, "z", RED), (0, 2, "Primary", RED), (0, 2, "Primary", RED)]
        self.input.write_bytes(dgml(labels, links))
        with self.assertRaisesRegex(ValueError, "multiple"):
            graph.build(self.input, self.output, "first")
        info = graph.build(self.input, self.output)
        self.assertEqual((info["mode"], info["edges"], info["links"]), ("all", 7, 8))
        self.assertEqual((info["duplicateLabels"], info["excessLabels"], info["duplicateLinks"]), (1, 1, 1))
        self.assertEqual(info["multipleCauses"], 3)
        result = graph.trace(self.output, [2])
        self.assertEqual(result["witness"], "possible-min-depth")
        self.assertEqual(result["edges"][0], dict(source=0, target=2, kind="direct", reason="Primary", copies=2))
        self.assertEqual(result["nodes"][0]["incoming"], 3)
        self.assertEqual(len(result["edges"]), 2)

    def test_unknown_roles_and_unfounded_conjunction(self):
        variants = [
            FIRST + [(1, 5, "Primary", GREEN)],
            FIRST + [(0, 3, "not a root", RED)],
            FIRST + [(0, 7, "out of range", RED)],
            FIRST + [(7, 0, "out of range", RED)],
            FIRST + [(0, 1, "unknown", "#FFFFFF")],
            FIRST[:2] + FIRST[3:],
            FIRST[:3] + [(2, 5, "Secondary", GREEN)] + FIRST[4:],
            FIRST[:-1],
            [],
        ]
        for links in variants:
            with self.subTest(links=links):
                self.input.write_bytes(dgml(LABELS, links))
                with self.assertRaises(ValueError):
                    graph.build(self.input, self.output)
                self.assertFalse(self.output.exists())

    def test_observer_unicode_and_isolated_root(self):
        labels = ['<A>\t"B"\r\nC & \u79d1\U0001f40d', "Entry", "Unused"]
        self.input.write_bytes(dgml(labels, [(1, 0, "", "")]))
        result = graph.build(self.input, self.output)
        self.assertEqual(result["isolated"], 1)
        self.assertFalse(graph.trace(self.output, [2])["complete"])
        rows = ["extra\tkind\tlabelHash\tid"]
        for i, label in enumerate(labels):
            digest = hashlib.sha256(label.encode("utf-8")).hexdigest()
            kind = "TypeNode" if i == 0 else "root"
            rows.append(f"x\t{kind}\t{digest}\t{i}")
        self.sidecar.write_bytes(("\r\n".join(rows) + "\r\n").encode("utf-8-sig"))
        db = self.root / "checked.sqlite"
        report = graph.build(self.input, db)
        self.assertEqual((report["roots"], report["unusedRoots"], report["grounded"]), (2, 1, 3))
        self.assertEqual(report["idsSha256"], hashlib.sha256(self.sidecar.read_bytes()).hexdigest())
        self.assertEqual(graph.trace(db, [0])["nodes"][0]["label"], labels[0])
        self.assertEqual(graph.trace(db, [2])["roots"], [2])

    def test_bad_sidecar(self):
        self.input.write_bytes(dgml(LABELS, FIRST))
        rows = ["id\tlabelHash"] + [f"{i}\t{hashlib.sha256(s.encode()).hexdigest()}" for i, s in enumerate(LABELS)]
        variants = [rows[:-1], rows + [rows[1]], [rows[0], rows[2], rows[1]] + rows[3:],
                    ["id\tid"] + rows[1:], [rows[0], rows[1].upper()] + rows[2:],
                    [rows[0] + "\tkind", rows[1] + "\troot"] + [s + "\tother" for s in rows[2:]]]
        for data in variants:
            with self.subTest(data=data):
                self.sidecar.write_text("\n".join(data), encoding="utf-8")
                with self.assertRaises(ValueError):
                    graph.build(self.input, self.output)
                self.assertFalse(self.output.exists())
        self.sidecar.write_text("\n".join(rows), encoding="utf-8")
        self.assertEqual(graph.build(self.input, self.output)["nodes"], len(LABELS))

    def test_xml_validation_and_output_protection(self):
        good = dgml(LABELS, FIRST)
        for bad in (good[:-15], good.replace(b'Id="1"', b'Id="0"'), good.replace(b'Id="1"', b'Id="-1"'),
                    good.replace(b'Label="Call"', b''), b'<!DOCTYPE foo><foo />'):
            self.input.write_bytes(bad)
            with self.assertRaises((ValueError, ExpatError)):
                graph.build(self.input, self.output)
            self.assertFalse(self.output.exists())
        self.output.write_bytes(b"keep")
        with self.assertRaises(FileExistsError):
            graph.build(self.input, self.output)
        self.assertEqual(self.output.read_bytes(), b"keep")

    def test_iterative_trace_longer_than_import_batch(self):
        count = graph.BATCH + 17
        links = [(count - 1, 0, "", "")] + [(i - 1, i, "edge", RED) for i in range(1, count - 1)]
        self.input.write_bytes(dgml([str(i) for i in range(count)], links))
        report = graph.build(self.input, self.output, "first")
        self.assertEqual(report["maxDepth"], count - 1)
        full = graph.trace(self.output, [count - 2], max_nodes=count, max_depth=count)
        self.assertTrue(full["complete"])
        self.assertEqual(len(full["nodes"]), count)
        self.assertFalse(graph.trace(self.output, [count - 2])["complete"])


if __name__ == "__main__":
    unittest.main()
