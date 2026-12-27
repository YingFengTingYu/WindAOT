import json
from pathlib import Path
import sqlite3
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import closure_reasons as reasons


class TestReasons(unittest.TestCase):
    def setUp(self):
        self.sets = sqlite3.connect(":memory:")
        self.graph = sqlite3.connect(":memory:")
        self.addCleanup(self.sets.close)
        self.addCleanup(self.graph.close)
        self.sets.executescript("""
            CREATE TABLE provenance(file,sha256);
            INSERT INTO provenance VALUES('scan.dgml.ids.tsv','ids');
            CREATE TABLE comparison(assembly,token,declaringType,name,section,side,
                                    windWitness,ilcWitness,windRows,ilcRows);
            INSERT INTO comparison VALUES('App','06000001','Test','A','scan-methods','ilc',NULL,5,0,3);
            INSERT INTO comparison VALUES('App','06000002','Test','B','scan-methods','wind',7,NULL,2,0);
            CREATE TABLE causes(method,importer,reason,line,phase);
            INSERT INTO causes VALUES(7,2,'DirectCall',21,'Discovery'),(2,0,'Root',10,'Discovery');
        """)
        self.graph.executescript("""
            CREATE TABLE summary(json);
            CREATE TABLE nodes(id,kind,label);
            CREATE TABLE witness(id,source,depth);
            CREATE TABLE edges(source,target,reason,kind);
            INSERT INTO nodes VALUES(0,'root','Root'),(1,'node','Slot'),(2,'node','Receiver'),
                (3,'condition','Both'),(4,'node','Other'),(5,'node','Target');
            INSERT INTO witness VALUES(0,NULL,0),(1,0,1),(2,0,1),(3,NULL,2),(4,0,1),(5,3,3);
            INSERT INTO edges VALUES(0,1,'','root'),(0,2,'','root'),(1,3,'Primary','primary'),
                (2,3,'Secondary','secondary'),(3,5,'Virtual method','combined'),(4,5,'Other','ordinary');
        """)
        summary = dict(complete=True, idsSha256="ids", dgmlSha256="graph", mode="all")
        self.graph.execute("INSERT INTO summary VALUES(?)", (json.dumps(summary),))

    def test_combined_and_importer(self):
        result = reasons.collect(self.sets, self.graph, "scan")
        self.assertEqual(set(result["nodes"]["ilc"]), {0, 1, 2, 3, 5})
        self.assertEqual(set(result["nodes"]["wind"]), {2, 7})
        self.assertEqual(result["directReasons"]["ilc"], {"Virtual method": 1})
        self.assertEqual(result["directReasons"]["wind"], {"DirectCall": 1})
        self.assertEqual(result["selected"][0]["observations"], 3)

    def test_wrong_graph_rejected(self):
        self.sets.execute("UPDATE provenance SET sha256='stale'")
        with self.assertRaises(ValueError):
            reasons.collect(self.sets, self.graph, "scan")

    def test_incomplete_and_rejected(self):
        self.graph.execute("DELETE FROM edges WHERE kind='secondary'")
        with self.assertRaises(ValueError):
            reasons.collect(self.sets, self.graph, "scan")


if __name__ == "__main__":
    unittest.main()
