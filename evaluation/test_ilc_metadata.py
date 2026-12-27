"""Independent, synthetic checks for the .NET 11 NativeFormat log reader."""

import csv
import importlib.util
import io
from pathlib import Path
import sqlite3
import unittest

spec = importlib.util.spec_from_file_location("ilc_metadata", Path(__file__).with_name("ilc_metadata.py"))
metadata = importlib.util.module_from_spec(spec)
spec.loader.exec_module(metadata)


def log(*items):
    chunks = ["Handle, Kind, Name, Children"]
    for handle, kind, value, children in items:
        if kind != "ConstantStringValue":
            value = value.replace("\\", "\\\\").replace('"', '\\"')
        refs = " ".join(f"{c:x}" for c in children)
        chunks.append(f'{handle:08x}, {kind}, "{value}", "{refs}"')
    return io.StringIO("\r\n".join(chunks) + "\r\n")


def convert(*items):
    target = io.StringIO()
    summary = metadata.convert(log(*items), target)
    target.seek(0)
    rows = list(csv.DictReader(target, delimiter="\t", quoting=csv.QUOTE_NONE))
    return summary, rows


BASE = [
    (1, "ScopeDefinition", "Lib", [2, 3]),
    (2, "ConstantStringValue", "Lib", []),
    (3, "NamespaceDefinition", "", [1, 4]),
    (4, "NamespaceDefinition", "N", [3, 5, 6]),
    (5, "ConstantStringValue", "N", []),
    (7, "ConstantStringValue", "A", []),
    (8, "ConstantStringValue", "B", []),
    (10, "ConstantStringValue", "M", []),
]


class MetadataTests(unittest.TestCase):
    def test_shared_method_nested_owner_and_method_parameters(self):
        summary, rows = convert(*BASE,
            (6, "TypeDefinition", "N.A", [4, 7, 9, 11]),
            (9, "TypeDefinition", "N.A+B", [4, 8, 6, 11]),
            (11, "Method", "M", [10, 12, 13]),
            (12, "MethodSignature", "[HasThis]  !0  `1(!!0&, N.A+B<!!0>)", [14, 16, 17]),
            (13, "GenericParameter", "GenericMethodParameter T(0)", [10]),
            (14, "TypeVariableSignature", "!0", []),
            (15, "MethodTypeVariableSignature", "!!0", []),
            (16, "ByReferenceSignature", "ref !!0", [15]),
            (17, "TypeSpecification", "", [18]),
            (18, "TypeInstantiationSignature", "", [9, 15]))
        self.assertEqual(1, summary["records"]["Method"])
        self.assertEqual({"type": 2, "method": 2}, summary["rows"])
        self.assertFalse(summary["flags"])
        methods = [r for r in rows if r["kind"] == "method"]
        self.assertEqual(["[Lib]N.A", "[Lib]N.A+B"], [r["owner"] for r in methods])
        self.assertNotEqual(methods[0]["ownerToken"], methods[1]["ownerToken"])
        self.assertEqual(methods[0]["token"], methods[1]["token"])
        self.assertEqual("!0(!!0&,[Lib]N.A+B[!!0])", methods[0]["signature"])
        self.assertEqual("0x30", methods[0]["header"])

    def test_members_and_raw_literal_names(self):
        _, rows = convert(*BASE,
            (6, "TypeDefinition", "N.A", [4, 7, 11, 12, 13]),
            (11, "Field", "F", [14, 15]),
            (12, "Property", "P", [10, 16]),
            (13, "Event", "E", [8, 17]),
            (14, "ConstantStringValue", 'X"\\tmp,\t\r\nZ', []),
            (15, "FieldSignature", "", [18]),
            (16, "PropertySignature", "Standard N.A(N.A*)", [6, 19]),
            (17, "TypeReference", "N.R", [20, 21]),
            (18, "SZArraySignature", "", [17]),
            (19, "PointerSignature", "", [6]),
            (20, "NamespaceReference", "N", [22, 5]),
            (21, "ConstantStringValue", "R", []),
            (22, "ScopeReference", "Other", [23]),
            (23, "ConstantStringValue", "Other", []))
        self.assertEqual(["field", "property", "event"], [r["kind"] for r in rows[1:]])
        self.assertEqual(r'X"\\tmp,\t\r\nZ', rows[1]["name"])
        self.assertEqual(["[Other]N.R[]", "[Lib]N.A([Lib]N.A*)", "[Other]N.R"],
                         [r["signature"] for r in rows[1:]])
        self.assertEqual(["0x06", "0x08", ""], [r["header"] for r in rows[1:]])

    def test_rank_function_pointer_and_orphan_flags(self):
        summary, rows = convert(*BASE,
            (6, "TypeDefinition", "N.A", [4, 7, 11]),
            (11, "Field", "F", [8, 12]),
            (12, "FieldSignature", "", [13]),
            (13, "FunctionPointerSignature", "[@TODO]", [14]),
            (14, "MethodSignature", "[Unmanaged]  N.A  (N.A[])", [6, 15]),
            (15, "ArraySignature", "N.A[]", [6]),
            (16, "Field", "Other", [10, 17]),
            (17, "FieldSignature", "", [18]),
            (18, "TypeReference", "A", [7]))
        self.assertEqual("fnptr[09,1][Lib]N.A([Lib]N.A[*])", rows[1]["signature"])
        self.assertEqual({"array-bounds-unavailable": 1, "unscoped-reference": 1,
                          "unowned-member": 1}, summary["flags"])
        self.assertEqual("", rows[-1]["ownerToken"])

    def test_bad_data_is_not_a_smaller_closure(self):
        with self.assertRaisesRegex(ValueError, "Unknown child"):
            convert(*BASE)
        with self.assertRaises(sqlite3.IntegrityError):
            convert(*BASE, BASE[0])
        with self.assertRaisesRegex(ValueError, "Cyclic"):
            convert(*BASE, (6, "TypeDefinition", "N.A", [4, 7, 11]),
                    (11, "Field", "F", [8, 12]), (12, "FieldSignature", "", [13]),
                    (13, "ByReferenceSignature", "", [13]))
        with self.assertRaisesRegex(ValueError, "Unterminated"):
            list(metadata.records(io.StringIO('Handle, Kind, Name, Children\n00000001, Method, "bad')))


if __name__ == "__main__":
    unittest.main()
