"""Keep the Apple xUnit checks strict even for repeated theory display names."""
import hashlib
from pathlib import Path
import tempfile
import unittest
from xml.etree import ElementTree as ET

if __package__:
    from .check_official import check_xml
else:
    from check_official import check_xml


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
