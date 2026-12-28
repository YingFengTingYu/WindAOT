"""Check input identity and distinguish partial from complete Ninja logs."""
import json
from pathlib import Path
import runpy
import tempfile
import unittest


ops = runpy.run_path(str(Path(__file__).with_name("measure-generated.py")))


class GeneratedReport(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.project = self.root / "project"
        self.build = self.root / "build"
        self.build.mkdir()
        self.sources = self.project / "generated"
        self.sources.mkdir(parents=True)
        self.inputs = [{"Sha256": x * 64} for x in "abc"]
        self.manifest = dict(version="v1", assemblies=self.inputs, target="x64", ilDiet=True)
        self.info = dict(tool="v1", inputs=[dict(sha256=x["Sha256"].upper()) for x in self.inputs],
                         measurement=dict(successfulBodyCount=2), target="x64", ilDiet=True,
                         passedStaticAnalysis=True)
        (self.root / "s0-bodies.tsv").write_text(
            "assembly\tmethod\ttoken\thasIL\nA\tMain\t06000001\t1\nA\tEquals\t06000000\t0\n",
            encoding="utf-8")

    def inspect(self):
        (self.root / "summary.json").write_text(json.dumps(self.info), encoding="utf-8")
        return ops["measure_bodies"](self.root, self.manifest)

    def test_different_entry_and_different_references(self):
        self.info["inputs"][1:] = reversed(self.info["inputs"][1:])
        self.assertEqual(self.inspect()["differentSettings"], [])
        self.info["inputs"].reverse()
        with self.assertRaisesRegex(ValueError, "entry assembly"):
            self.inspect()
        self.info["inputs"].pop()
        with self.assertRaisesRegex(ValueError, "input assemblies"):
            self.inspect()
        for inputs in ([], [{"Sha256": "zz" * 32}], [{}]):
            with self.assertRaises(ValueError):
                ops["input_id"](inputs)

    def test_settings_and_census(self):
        self.info.update(tool="v2", ilDiet=False)
        result = self.inspect()
        self.assertEqual(result["differentSettings"], ["ilDiet", "tool"])
        self.assertEqual((result["bodiesWithIl"], result["bodiesWithoutIl"]), (1, 1))
        self.info["measurement"]["successfulBodyCount"] = 3
        with self.assertRaisesRegex(ValueError, "Incomplete"):
            self.inspect()

    def test_partial_repeated_compiles_and_pch(self):
        for f in ("generated.cpp", "generated_b1.cpp"):
            (self.sources / f).touch()
        (self.build / "CMakeCache.txt").write_text(
            f"CMAKE_HOME_DIRECTORY:INTERNAL={self.project}\n", encoding="utf-8")
        log = self.build / ".ninja_log"
        log.write_text("# ninja log v5\n0\t20\t0\tcmake_pch.cxx.obj\t1\n"
                       "0\t20\t0\tcmake_pch.cxx.pch\t1\n"
                       "0\t11\t0\ta/generated.cpp.obj\t1\n"
                       "0\t12\t0\ta/generated.cpp.obj\t1\n"
                       "0\t13\t0\tb/generated.cpp.obj\t1\n", encoding="utf-8")
        stats, count = ops["measure_ninja"](self.project, self.build)
        self.assertEqual((count, stats["pch"]["tasks"], stats["primary"]["sumTaskMs"]), (1, 1, 25))
        with log.open("a", encoding="utf-8") as stream:
            stream.write("0\t12\t0\tgenerated_b1.cpp.o\t1\n")
        self.assertEqual(ops["measure_ninja"](self.project, self.build)[1], 2)

    def test_sharing_dependency_and_weight(self):
        table = self.root / "sharing.tsv"
        header = "id\towner\tname\targuments\tusers\tbound\thidden\treason\tdependency\n"
        rows = ("1\tA\tUse\tT\t19\t0\t0\tcascade\t2\n"
                "2\tB\tSet\tT\t4\t0\t0\tcascade\t3\n"
                "3\tC\tAllocate\tT\t2\t0\t0\tnewarr\t0\n"
                "4\tD\tGet\tT\t7\t7\t5\tshared\t0\n"
                "5\tA\tClear\tT\t3\t0\t0\tcascade\t2\n")
        table.write_text(header + rows, encoding="utf8")
        result = ops["measure_sharing"](table, 7)
        self.assertEqual(result["users"], 35)
        self.assertEqual(result["hiddenArgumentUsers"], 5)
        self.assertEqual(result["fallbackReasons"], {"newarr": 28})
        self.assertEqual(result["largestBlockers"][0]["id"], 3)
        with self.assertRaisesRegex(ValueError, "total differs"):
            ops["measure_sharing"](table, 8)
        for case in ("cascade\t1", "cascade\t6", "cascade\t4", "newarr\t1", "cascade\t0"):
            table.write_text(header + rows.replace("cascade\t3", case), encoding="utf8")
            with self.assertRaises(ValueError):
                ops["measure_sharing"](table, 7)

    def test_sharing_site_belongs_to_the_blocking_candidate(self):
        table = self.root / "sharing.tsv"
        table.write_text("id\towner\tname\targuments\tusers\tbound\thidden\treason\tdependency\n"
                         "1\tA\tUse\tT\t4\t0\t0\tcascade\t2\n"
                         "2\tB\tRead\tT\t2\t0\t0\ttype-identity\t0\n"
                         "3\tC\tSave\tT\t2\t2\t2\tshared\t0\n", encoding="utf8")
        sites = table.with_name("sharing-sites.tsv")
        header = "id\treason\tilOffset\tsite\n"
        row = "2\ttype-identity\t17\tType query\n"
        sites.write_text(header + row, encoding="utf8")
        top = ops["measure_sharing"](table, 2)["largestBlockers"][0]
        self.assertEqual((top["id"], top["affectedUsers"], top["ilOffset"], top["site"]), (2, 6, 17, "Type query"))
        for bad in (row + row, "1\tcascade\t1\tX\n", "3\tshared\t1\tX\n", "2\tgvm\t1\tX\n",
                    "2\ttype-identity\t-1\tX\n", "4\ttype-identity\t0\tX\n"):
            sites.write_text(header + bad, encoding="utf8")
            with self.assertRaisesRegex(ValueError, "sharing site"):
                ops["measure_sharing"](table, 2)

    def test_delegate_roots_and_independent_constructors(self):
        table = self.root / "reflection-roots.tsv"
        header = ("type\tmembers\tconstructors\troot\tdelegateType\tselectedOwner\t"
                  "selectedOnlyMembers\tselectedOnlyCtors\n")
        roots = ("1\t1\t1\t0\t0\t1\t1\t0\n"
                 "2\t1\t1\t1\t0\t1\t0\t0\n"
                 "3\t1\t1\t0\t1\t0\t0\t1\n"
                 "4\t1\t1\t0\t0\t0\t1\t1\n")
        table.write_text(header + roots, encoding="utf8")
        (self.root / "members.tsv").write_text(
            "owner\tkind\n1\tfield\n1\tconstructor\n2\tmethod\n3\tconstructor\n4\tmethod\n0\tfield\n",
            encoding="utf8")
        result = ops["measure_reflection"](self.root, 6)
        self.assertEqual(result["decisions"]["selectedOwner"], 2)
        self.assertEqual(result["rowsUnderSelectedOnlyOwners"], {"field": 1, "constructor": 1, "method": 1})
        with self.assertRaisesRegex(ValueError, "Incomplete"):
            ops["measure_reflection"](self.root, 7)
        for extra in ("4\t1\t0\t0\t0\t0\t0\t0", "5\t1\t0\t1\t0\t1\t1\t0", "6\t1\t0\t0\t0\t0\t0\t1"):
            table.write_text(header + roots + extra + "\n", encoding="utf8")
            with self.assertRaises(ValueError):
                ops["measure_reflection"](self.root, 6)

    def test_type_table_positions_and_self_references(self):
        closure = self.sources / "closure"
        closure.mkdir()
        layout = closure / "type-layout.tsv"
        header = self.sources / "generated.h"
        body = self.sources / "generated_m1.cpp"
        table = "dn2cpp_type_rows_0"
        entries = f"symbol\ttable\trow\nti_A\t{table}\t0\nti_B\t{table}\t1\n"
        declaration = f"extern const Dn2CppTypeInfo {table}[2];\n"
        rows = [f"    {{ nullptr, Dn2CppTypeObjectSlot::baked(&{table}[{i}]) }},\n" for i in range(2)]
        definition = f"const Dn2CppTypeInfo {table}[2] = {{\n" + "".join(rows) + "};\n"
        for file, text in ((header, declaration), (body, definition), (layout, entries)):
            file.write_text(text, encoding="utf8")
        check = ops["check_type_tables"]
        self.assertEqual(check(self.sources)["rows"], 2)
        for file, original, malformed in (
                (layout, entries, entries.replace("ti_B", "ti_A")),
                (layout, entries, entries.replace("\t1\n", "\t2\n")),
                (header, declaration, declaration.replace("[2]", "[1]")),
                (body, definition, definition.replace(rows[1], "")),
                (body, definition, definition.replace(rows[0], rows[1])),
                (body, definition, definition + definition),
                (body, definition, "")):
            file.write_text(malformed, encoding="utf8")
            with self.assertRaises(ValueError):
                check(self.sources)
            file.write_text(original, encoding="utf8")


if __name__ == "__main__":
    unittest.main()
