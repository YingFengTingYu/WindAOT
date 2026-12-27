import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import compare_framework as f


MEMBER = f.Definition("Library", "native", "06000008", "method", "N.Outer`1+Inner",
                      "Pick", "1", "!0(!!0)", "0x30", "")
WIND = MEMBER._replace(mvid="shared", token="06000001")


def classify(*options, observed=MEMBER, count=1, same=False, owner=True):
    return f.classify(observed, options, count, same, owner)


def table(folder, name, header, rows):
    with (folder / name).open("w", encoding="utf-8", newline="\n") as fp:
        print(*header.split(), sep="\t", file=fp)
        for row in rows:
            print(*row, sep="\t", file=fp)


class TestFramework(unittest.TestCase):
    def test_identity_and_overloads(self):
        collision = WIND._replace(token=MEMBER.token, signature="!0(!0)")
        self.assertEqual(classify(collision, WIND)[:3], ("nominal", WIND, 1))
        self.assertEqual(classify(collision)[0], "signature-differs")
        self.assertEqual(classify(WIND._replace(header="0x10"))[0], "signature-differs")
        self.assertEqual(classify(WIND._replace(arity="2"))[0], "signature-differs")
        self.assertEqual(classify(WIND._replace(assembly="Other"))[0], "signature-differs")
        self.assertEqual(classify(WIND._replace(owner="N.Inner"))[0], "signature-differs")
        self.assertEqual(classify(WIND, count=2)[0], "ambiguous")
        self.assertEqual(classify(WIND, WIND._replace(token="06000002"))[0], "ambiguous")
        self.assertEqual(classify(MEMBER, same=True)[0], "mvid-token")
        with self.assertRaises(ValueError):
            classify(MEMBER._replace(token="06000001"), same=True)
        self.assertEqual(classify(owner=False)[0], "no-owner")
        self.assertEqual(classify()[0], "no-name")

    def test_weak_signatures_are_quarantined(self):
        for flags, warning in (("volatile", "extended-signature"), ("modopt", "extended-signature"),
                               ("unresolved", "unresolved"), ("no-il,pinvoke", "il-presence-differs")):
            self.assertIn(warning, classify(WIND._replace(flags=flags))[3])
        ptr = MEMBER._replace(signature="!0(fnptr:!!0())")
        self.assertIn("function-pointer", classify(WIND._replace(signature=ptr.signature), observed=ptr)[3])
        prop = MEMBER._replace(kind="property", token="17000001", arity="", signature="", header="")
        a = prop._replace(mvid="shared", signature="!0(!0)")
        self.assertIn("name-only", classify(a, observed=prop)[3])
        self.assertEqual(classify(a, a._replace(token="17000002", signature="!0(!!0)"),
                                  observed=prop)[0], "ambiguous")

    def test_streamed_counts_and_rewritten_application(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            wind = root / "generated" / "closure"
            wind.mkdir(parents=True)
            app = root / "App.dll"
            app.write_bytes(b"identity-check-only")
            item = dict(Name="App", Mvid="input", Sha256=hashlib.sha256(app.read_bytes()).hexdigest())
            job = dict(assemblies=[item], platform="windows", target="x64", framework="11.0.1",
                       reflectionRoots=[], reflectionTrimLevel="aggressive", ilDiet=True)
            (root / "windaot.json").write_text(json.dumps(job), encoding="utf-8")
            (root / "ilc.rsp").write_text("App.dll\n--targetarch:x64\n--targetos:win\n", encoding="utf-8")
            summary = dict(schema=1, stage="emit", types=1, methods=4, reachable=3, bodies=3, members=2,
                           dependencies=dict(modelTypes=1, constructedTypes=0, scannedMethods=2,
                                             reachableIlMethods=2))
            (wind / "summary.json").write_text(json.dumps(summary), encoding="utf-8")
            table(wind, "modules.tsv", "id assembly version mvid sha256 framework diet",
                  [(0, "App", "1", "rewritten", "new", 0, 1), (1, "Library", "1", "shared", "hash", 1, 0)])
            typ = "02000001"
            table(wind, "types.tsv", f.TYPES, [(1, 1, typ, WIND.owner, "", "", 1, 0, 1, 0, 0, 0)])
            table(wind, "definitions.tsv", f.DEFINITIONS,
                  [(1, typ, "type", WIND.owner, "", "", "", "", ""), (1, *WIND[2:]),
                   (1, *WIND._replace(token="06000002", name="Native", flags="no-il,pinvoke")[2:])])
            table(wind, "methods.tsv", f.METHODS, [
                (1, 1, 1, WIND.token, "Pick", "", "", 1, 1, 1, 1, 0, 0, 0, 1, 0, 0),
                (2, 1, 1, WIND.token, "Pick", "", "", 1, 1, 1, 0, 0, 0, 0, 1, 0, 0),
                (3, 1, 1, "06000002", "Native", "", "", 0, 0, 0, 1, 0, 0, 0, 3, 0, 0),
                (4, 1, 1, "", "Helper", "", "", 0, 1, 0, 1, 0, 0, 0, 4, 0, 1)])
            table(wind, "members.tsv", f.MEMBERS, [
                (1, 1, typ, WIND.token, "method", "methtab", 1, 1, 1, "Pick", "diagnostic"),
                (1, 1, typ, "06000002", "method", "methtab", 3, 1, 1, "Native", "")])

            def node(i, role, flags="", d=MEMBER, kind="MethodCodeNode"):
                return (i, "", kind, role, d.assembly, d.mvid, d.token, d.owner, "", d.name, d.arity,
                        "", d.signature, d.header, flags, "")

            native = MEMBER._replace(token="06000009", name="Native")
            app_member = MEMBER._replace(assembly="App", mvid="input")
            for phase in ("scan", "final"):
                table(root, f.SIDECARS[phase], f.base.ILC_HEADER, [
                    node(0, "body", "folded" if phase == "final" else ""),
                    node(1, "shadow", "concrete", kind="ShadowConcreteMethodNode"),
                    node(2, "shadow", "nonconcrete", kind="ShadowNonConcreteMethodNode"),
                    node(3, "body", "no-il,pinvoke", native),
                    node(4, "body", "synthetic", MEMBER._replace(token="")),
                    node(5, "body", d=app_member)])
            table(root, f.SIDECARS["maps"], f.base.ILC_HEADER,
                  [node(0, "invoke-map", "entrypoint,no-il,pinvoke", native)])
            result = f.compare(wind, root, root / "out")
            raw = result["observations"]
            self.assertEqual(raw["final.application"], 1)
            self.assertEqual(raw["final.synthetic.body"], 1)
            self.assertEqual(raw["final.no-il-body"], 1)
            self.assertEqual(raw["members.diagnostic"], 1)
            self.assertEqual(raw["members.invoke"], 1)
            self.assertEqual(result["ilcObservedDefinitions"], 2)
            s = result["sections"]
            self.assertEqual(s["scan-reachable"]["ilcRows"], 2)
            self.assertEqual(s["scan-reachable"]["windRows"], 2)
            self.assertEqual(s["scan-reachable"]["both"], 1)
            self.assertEqual(s["emitted-bodies"]["windRows"], 1)
            self.assertEqual(s["emitted-bodies"]["both"], 1)
            self.assertEqual(s["unfolded-bodies"]["ilcDefs"], 0)
            self.assertEqual(s["invoke-entrypoints"]["both"], 1)
            self.assertNotIn("App", (root / "out" / "alignment.tsv").read_text(encoding="utf-8"))
            for section in s.values():
                for side in ("wind", "ilc"):
                    self.assertEqual(section[side + "Defs"], section["both"] + sum(
                        section[side + key] for key in ("Only", "Review", "Unpaired")))
            with self.assertRaises(FileExistsError):
                f.compare(wind, root, root / "out")
            (root / "sha256.json").write_text('{"final.dgml.ids.tsv":"stale"}', encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "checksum"):
                f.compare(wind, root, root / "stale")
            (root / "sha256.json").unlink()
            table(root, f.SIDECARS["final"], f.base.ILC_HEADER, [node(0, "body")])
            with self.assertRaisesRegex(ValueError, "v3 no-il"):
                f.compare(wind, root, root / "old-observer")
            app.write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError, "different input"):
                f.compare(wind, root, root / "mismatch")
            self.assertFalse((root / "mismatch").exists())


if __name__ == "__main__":
    unittest.main()
