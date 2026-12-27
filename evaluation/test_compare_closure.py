from contextlib import closing
import hashlib
from pathlib import Path
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import compare_closure as c


class TestComparison(unittest.TestCase):
    def test_no_il_and_folding_are_independent(self):
        node = ("final", "MethodCodeNode", "body", "[Test]C", "")
        native = c.ilc_mask(*node, "shared,no-il,pinvoke")
        self.assertTrue(native & c.F_ANY)
        self.assertFalse(native & (c.F_BODY | c.F_REAL | c.F_PHYSICAL | c.F_IL))
        folded = c.ilc_mask(*node, "shared,folded")
        self.assertTrue(folded & c.F_BODY)
        self.assertFalse(folded & c.F_PHYSICAL)
        self.assertTrue(c.ilc_mask(*node, "") & c.F_PHYSICAL)

    def test_shadow_and_signature_placeholders(self):
        args = ("shadow", "[App]C", "[System.Private.CoreLib]System.String", "")
        self.assertEqual(c.ilc_mask("scan", "ShadowNonConcreteMethodNode", *args), 0)
        concrete = c.ilc_mask("scan", "ShadowConcreteMethodNode", *args)
        self.assertTrue(concrete & c.S_REAL)
        self.assertFalse(concrete & c.S_BODY)
        for key in ("[App]T`1", "[App]T`1+Inner", "[App]T`1[[<width>]Int32]",
                    "[App]T`1[[System.Private.CoreLib]System.__Canon]", "!!1"):
            self.assertFalse(c.concrete(key))
        self.assertTrue(c.concrete("[App]T`1+Inner`1[[App]S,[App]W]"))

    def test_repeated_token_and_projection(self):
        with closing(sqlite3.connect(":memory:")) as db:
            idx = c.Index(db, {"App": ("mvid", "hash")})
            token = idx.definition("App", "06000001", "", "F")
            self.assertEqual(idx.definition("App", "06000001", "C", "F"), token)
            with self.assertRaises(ValueError):
                idx.definition("App", "06000001", "Other", "F")
            for owner in (10, 20):
                idx.observe("method", owner, c.W_REAL, token, owner, 0, 100, 0)
            idx.observe("scan", 41, c.S_BODY, token, 100, 0, 100, 0)
            idx.flush()
            counts = idx.pair("canon", c.W_REAL, c.S_BODY, "specific")
            self.assertEqual((counts["intersection"], counts["windRows"], counts["ilcRows"]), (1, 2, 1))
            counts = idx.pair("raw", c.W_REAL, c.S_BODY, "representation")
            self.assertEqual((counts["intersection"], counts["windOnly"], counts["ilcOnly"]), (0, 2, 1))

    def test_input_change_or_ambiguity(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            rsp = root / "ilc.rsp"
            app = root / "Example.dll"
            app.write_bytes(b"input")
            apps = {"Example": ("mvid", hashlib.sha256(b"input").hexdigest())}
            job = dict(platform="windows", target="x64", reflectionRoots=[], reflectionTrimLevel="aggressive",
                       ilDiet=True, framework="11.0.1")
            lines = "Example.dll\n-r:Example.dll\n--targetos:win\n--targetarch:x64\n"
            rsp.write_text(lines, encoding="utf-8")
            self.assertEqual(c.verify_inputs(root, apps, job)["assemblies"], 1)
            for extra in ("Example.dll\n", "-r:Example.dll\n", "@unexpanded\n",
                          "--feature:X=true\n--feature:X=false\n"):
                rsp.write_text(lines + extra, encoding="utf-8")
                with self.assertRaises(ValueError):
                    c.verify_inputs(root, apps, job)
            rsp.write_text(lines, encoding="utf-8")
            app.write_bytes(b"changed")
            with self.assertRaises(ValueError):
                c.verify_inputs(root, apps, job)


def verify_fixture(folder):
    """Check the public ClosureCases sample using original definitions, not fixed tokens."""
    with closing(sqlite3.connect((folder / "sets.sqlite").resolve().as_uri() + "?mode=ro", uri=True)) as db:
        if db.execute("SELECT assembly FROM inputs").fetchall() != [("ClosureCases",)]:
            raise ValueError("expected the ClosureCases fixture")

        def lookup(section, owner, name, side="both"):
            return db.execute("""SELECT count(*), coalesce(sum(windRows),0), coalesce(sum(ilcRows),0)
                          FROM comparison WHERE section=? AND declaringType=? AND name=? AND side=?""",
                              (section, "ClosureCases." + owner, name, side)).fetchone()

        visits = lookup("scan-canon", "Family`1+Inner`1", "Visit")
        if visits != (6, 12, 6):
            raise ValueError(f"expected 12 application instances and 6 matching projected GVM keys, got {visits}")
        for owner, member in (("Service", "InvokeOnly"), ("TextSource", "Read"), ("AnySink", "Measure")):
            if lookup("scan-methods", owner, member)[0] != 1:
                raise ValueError(f"missing method: {owner}.{member}")
        if lookup("scan-methods", "Samples", "Select")[0] != 2:
            raise ValueError("lost an overload")
        unexpected = db.execute("""SELECT count(*) FROM comparison WHERE section='scan-methods'
                        AND (declaringType IN ('ClosureCases.Dormant','ClosureCases.Unreachable','ClosureCases.NameOnly')
                         OR (declaringType='ClosureCases.Samples' AND name='Select' AND side!='both'))""").fetchone()[0]
        if unexpected:
            raise ValueError("unexpected retention of a negative control")
        for owner, member in (("Service", "InvokeOnly"), ("Catalog", "Listed")):
            if lookup("metadata-methods", owner, member)[0] != 1:
                raise ValueError(f"missing metadata: {owner}.{member}")
        if lookup("invoke-candidates", "Service", "InvokeOnly")[0] != 1:
            raise ValueError("missing reflection invoke candidate")
        print("PASS original overloads, type lookup, 12 GVM targets, 6 projections and reflection rows")


if __name__ == "__main__":
    if len(sys.argv) == 3 and sys.argv[1] == "--fixture":
        verify_fixture(Path(sys.argv[2]))
    else:
        unittest.main()
