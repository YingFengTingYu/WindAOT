"""Keep the Apple xUnit checks strict even for repeated theory display names."""
import hashlib
import json
from pathlib import Path
import tempfile
import unittest
from xml.etree import ElementTree as ET

if __package__:
    from .check_official import HERE, SUITE, check_xml, invariant_suite, launcher_files
else:
    from check_official import HERE, SUITE, check_xml, invariant_suite, launcher_files

from check_probe import input_digest


class InvariantProfile(unittest.TestCase):
    def test_legacy_launcher_uses_the_same_case_digest_and_dependencies(self):
        source = (HERE.parent / "Apple/LegacyOfficial/Program.cs").read_text()
        expected = invariant_suite()["common"]
        self.assertIn(f'NamesSha256 = "{expected["namesSha256"]}"', source)
        self.assertIn(f'Expected = {expected["count"]};', source)
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            for path in ("test-types.xml", "upstream/default.rd.xml", "upstream/ILLink.Descriptor.xunit.xml",
                         "managed/OfficialBclRunner.dll", "launcher/OfficialBclRunner.dll", "launcher/LegacyOfficial.dll"):
                file = root / path
                file.parent.mkdir(exist_ok=True)
                file.write_text(file.name)
            initial = launcher_files(root)
            (root / "test-types.xml").write_text("different")
            self.assertNotEqual(launcher_files(root), initial)
            (root / "launcher/OfficialBclRunner.dll").write_text("old build")
            with self.assertRaisesRegex(RuntimeError, "differs from the reference"):
                launcher_files(root)
            (root / "launcher/Other.dll").touch()
            with self.assertRaisesRegex(RuntimeError, "assembly set"):
                launcher_files(root)

    def test_same_inputs_for_desktop_and_mobile_without_changing_full_suite(self):
        full = json.loads((HERE / "official.json").read_bytes())
        profile = invariant_suite()
        self.assertEqual(SUITE, full)
        self.assertEqual(profile["revision"], full["revision"])
        self.assertIs(profile["invariant"], True)
        self.assertEqual((full["desktop"]["count"], full["mobile"]["count"]), (252, 250))
        self.assertEqual(profile["common"]["count"], 230)
        self.assertEqual(len(profile["sources"]), 21)
        omitted = {spec["type"] for path, spec in full["sources"].items()
                   if path not in profile["sources"]}
        self.assertEqual(profile["excluded"], sorted(omitted))
        self.assertEqual(omitted, {
            "System.IO.Tests.ErrorEventArgsTests",
            "System.Globalization.Tests.JapaneseCalendarAddMonths",
            "System.Globalization.Tests.JapaneseCalendarToFourDigitYear",
            "System.Globalization.Tests.JapaneseCalendarTwoDigitYearMax",
        })
        for path, spec in profile["sources"].items():
            self.assertEqual(spec, full["sources"][path])
            self.assertNotIn("platforms", spec)


class ExportInput(unittest.TestCase):
    def test_one_digest_for_the_selected_entry_assembly(self):
        entry = {"Name": "Probe", "Sha256": "AB" * 32}
        other = {"Name": "Other", "Sha256": "12" * 32}
        self.assertEqual(input_digest({"assemblies": [other, entry]}, "Probe"), "ab" * 32)
        for records in ([other], [entry, entry], [{"Name": "Probe"}], [dict(entry, Sha256="a" * 63)]):
            with self.subTest(records=records), self.assertRaisesRegex(RuntimeError, "export digest"):
                input_digest({"assemblies": records}, "Probe")


class CaseNames(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.xml = Path(folder.name) / "native.xml"
        self.assembly = ET.Element("assembly", total="3", passed="3", errors="0", failed="0", skipped="0")
        for name in ("b", "a", "a"):
            ET.SubElement(self.assembly, "test", name=name, result="Pass")
        ET.ElementTree(self.assembly).write(self.xml)
        self.expected = dict(count=3, namesSha256=hashlib.sha256(b"a\na\nb\n").hexdigest())

    def test_ordinary_suite_rejects_duplicates_even_when_digest_matches(self):
        with self.assertRaisesRegex(RuntimeError, "Unexpected test discovery"):
            check_xml(self.xml, self.expected)

    def test_requires_exact_repetitions_and_checks_each_result(self):
        self.expected["repeatedNames"] = {"a": 2}
        self.assertEqual(check_xml(self.xml, self.expected), ["a", "a", "b"])
        with self.assertRaisesRegex(RuntimeError, "Unexpected test discovery"):
            check_xml(self.xml, dict(self.expected, repeatedNames={"a": 3}))
        self.assembly[1].set("result", "Skip")
        ET.ElementTree(self.assembly).write(self.xml)
        with self.assertRaisesRegex(RuntimeError, "Test result mismatch"):
            check_xml(self.xml, self.expected)


if __name__ == "__main__":
    unittest.main()
