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


if __name__ == "__main__":
    unittest.main()
