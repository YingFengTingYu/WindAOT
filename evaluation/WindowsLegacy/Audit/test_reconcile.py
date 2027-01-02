"""Offline checks for evidence joining. No compiler, host DLL or guest required."""
from contextlib import redirect_stdout
from dataclasses import replace
from io import StringIO
import json
from pathlib import Path
import struct
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import emitted
import reconcile as rec
from catalog import Catalog, digest
from coff import BIGOBJ, tsv
from test_exports import tables


class EmittedTests(unittest.TestCase):
    def test_resolver_sites_keep_candidates_and_opaque_calls(self):
        code = b"""dn2cpp_pinvoke_resolve("A.dll", "Entry", "App", 1, 2048, 2, 0);
dn2cpp_pinvoke_resolve(mod, name, owner, 0, 0, 0);
GetProcAddress(other, "Entry");
dn2cpp_win_require_bcrypt("BCryptEncrypt");
void* dn2cpp_win_require_bcrypt(const char*);
LoadLibraryW(L"Foo.dll");
"""
        records = list(emitted.calls(code))
        self.assertEqual([r[2] for r in records], [1, 2, 3, 4, 6])
        self.assertEqual(records[0][0], ("A.dll", "Entry", "App", "1", "2048", "2"))
        self.assertEqual(records[1][0][:2], ("", ""))
        self.assertEqual(records[2][0][:2], ("", "Entry"))
        self.assertEqual(records[3][0][:2], ("bcrypt.dll", "BCryptEncrypt"))
        self.assertEqual(records[4][0][:2], ("Foo.dll", "@load"))

    def test_stdcall_argument_size_is_from_the_native_signature(self):
        prefix = 'dn2cpp_pinvoke_resolve("Mod", "Fn", "Owner", 0, 0, 2'
        self.assertEqual(emitted.stack_bytes(prefix + ");"), "")
        self.assertEqual(emitted.stack_bytes(prefix + ", 0);"), "0")
        expr = prefix + ", " + " + ".join(f"((sizeof({t}) + 3u) & ~3u)"
                                         for t in ("void*", "uint16_t", "double", "Value")) + ");"
        self.assertEqual(emitted.stack_bytes(expr), "?")
        self.assertEqual(emitted.stack_bytes(expr, {"Value": 5}), "24")
        self.assertEqual(emitted.stack_bytes(prefix + ", unexpected);"), "?")

    def test_layout_rejects_different_header_wrong_machine_and_short_objects(self):
        key = bytes(range(32))
        for big in (True, False):
            data = bytearray(56 if big else 20)
            if big:
                struct.pack_into("<HHHH", data, 0, 0, 0xffff, 2, 0x14c)
                data[12:28] = BIGOBJ
                struct.pack_into("<I", data, 44, 1)
            else:
                struct.pack_into("<HH", data, 0, 0x14c, 1)
            data += struct.pack("<8s8xII16x", b".wsize", 36, len(data) + 40) + key + struct.pack("<I", 16)
            self.assertEqual(emitted.layout_sizes(data, key, ["Box"]), {"Box": 16})
            with self.assertRaises(ValueError):
                emitted.layout_sizes(data, key[::-1], ["Box"])
            with self.assertRaises(ValueError):
                emitted.layout_sizes(data[:-1], key, ["Box"])
            struct.pack_into("<H", data, 6 if big else 0, 0x8664)
            with self.assertRaises(ValueError):
                emitted.layout_sizes(data, key, ["Box"])


class AuditTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.base = Path(self.tmp.name)
        self.profile = dict(name="xp-x86", arch="x86", version="5.1", catalog="refs.tsv")
        self.ref = self.base / "refs.tsv"
        self.ref.write_text("catalog\t1\tx86\nmodule\tsource.dll\tok\t12345678\t2048\n"
                            "7\tOrdinal\t\nend\t1\n", encoding="ascii")
        self.item = rec.Observation("x86", "test", "ImplMap", "kernel32.dll", "GetTempPath2W",
                                    "System.Private.CoreLib", "method", "lazy", sha256="abc", review="managed")

    def run_audit(self, output, **sections):
        manifest = self.base / "manifest.json"
        manifest.write_text(json.dumps(dict(schema=1, profiles=[self.profile], **sections)))
        with redirect_stdout(StringIO()):
            return rec.audit(manifest, self.base / output)

    def test_binding_matches_framework_and_abi(self):
        for key in ("BCryptHash", "BCryptEncapsulate", "BCryptDecapsulate"):
            row = {"entry": key, "kind": "ImplMap", "library": "BCrypt.dll"}
            self.assertEqual(rec.binding(row, "System.Security.Cryptography"), "lazy")
        self.assertEqual(rec.managed_spelling(dict(kind="ImplMap", flags=5)), "0")
        self.assertEqual(rec.managed_spelling(dict(kind="ImplMap", flags=6)), "1")
        self.assertEqual(rec.managed_spelling(dict(kind="ImplMap", flags=0)), "2")
        self.assertEqual(rec.managed_spelling(dict(kind="LibraryImport", flags=0)), "0")

    def test_fallback_is_not_a_missing_direct_import_waiver(self):
        item = self.item
        policy = ("guarded", "Fallback")
        self.assertEqual(rec.verdict(item, "missing", policy), "guarded")
        self.assertEqual(rec.verdict(item, "no-reference", policy), "unverified")
        self.assertEqual(rec.verdict(item, "present", policy), "direct")
        self.assertEqual(rec.verdict(replace(item, kind="pe-direct"), "no-file", policy), "required")
        self.assertEqual(rec.verdict(replace(item, kind="pe-delay"), "missing", policy), "unverified")

    def test_hash_and_generated_search_paths(self):
        item = self.item
        rules = rec.policies()
        approved = {("managed", item.owner, item.sha256)}
        self.assertEqual(rec.reviewed(item, rules, approved, set())[0], "guarded")
        self.assertIsNone(rec.reviewed(replace(item, sha256="changed"), rules, approved, set()))
        emitted_item = replace(item, review="emitted", detail='{"hasPath":"1","flags":"2048"}')
        imports = {("x86", item.owner, item.module, item.entry, "0", "1", "2048")}
        self.assertIsNotNone(rec.reviewed(emitted_item, rules, approved, imports))
        for other in (replace(emitted_item, owner="App"), replace(emitted_item, arch="x64"),
                      replace(emitted_item, spelling="1"), replace(emitted_item, detail='{"hasPath":"0","flags":"0"}')):
            self.assertIsNone(rec.reviewed(other, rules, approved, imports))

    def test_private_export_is_scoped_to_its_case_and_exact_decoration(self):
        cat = Catalog.read(self.ref, "x86")
        with self.assertRaisesRegex(ValueError, "masks"):
            rec.with_local(cat, {"source.dll": {}})
        local = {"native.dll": {"_TestW@8": "Source.#7"}}
        private = rec.with_local(cat, local)
        self.assertEqual(rec.resolve(private, "Native", "Test", "1", "8")[0], "present")
        self.assertEqual(rec.resolve(private, "Native", "Test", "1", "4")[0], "missing")
        self.assertEqual(rec.resolve(private, "Native", "Test", "1", "?")[0], "unverified")
        self.assertEqual(rec.resolve(cat, "Native", "Test", "1", "8")[0], "no-reference")
        item = replace(self.item, module="Native", detail='{"cases":"A,B"}', site="A,B")
        batches = list(rec.call_batches([item], {("test/A", "x86", "0.0"): local}))
        self.assertEqual([(rows[0].site, bool(bindings)) for rows, bindings in batches if rows],
                         [("A", True), ("B", False)])

    def test_probes_and_conditional_source_references_have_separate_reviews(self):
        rules = rec.policies()
        path = "runtime/core/platform/windows/dn2cpp_pal_windows.cpp"
        key = "kernel32.dll", "FlushProcessWriteBuffers", path
        self.assertIn(("source", *key), rules)
        self.assertIn(("native", *key), rules)
        item = replace(self.item, entry=key[1], owner=path, review="source")
        approved = {("native", path, item.sha256)}
        self.assertIsNone(rec.reviewed(item, rules, approved, set()))
        approved.add(("source", path, item.sha256))
        self.assertEqual(rec.reviewed(item, rules, approved, set())[0], "guarded")

    def test_typed_provider_requires_same_arch_reviewed_helper(self):
        item = replace(self.item, kind="emitted", module="bcrypt.dll", entry="BCryptExportKey",
                       binding="dn2cpp_win_require_bcrypt", owner="", review="")
        self.assertIsNone(rec.reviewed(item, {}, set(), set()))
        helpers = {("x86", rec.BCRYPT_ADAPTER)}
        self.assertEqual(rec.reviewed(item, {}, set(), set(), helpers)[0], "unsupported")
        for other in (replace(item, arch="x64"), replace(item, owner="App"), replace(item, module="other.dll")):
            self.assertIsNone(rec.reviewed(other, {}, set(), set(), helpers))

    def test_guest_receipt_and_architecture_must_match(self):
        system = "version=5.1.2600 sp=3 arch=0"
        spec = dict(self.profile, receipt="receipt", system=system)
        result = self.base / "receipt"
        result.write_text(system + "\nversion-api=RtlGetVersion\nimage=ExportCatalog.exe\n"
                          "gc=0 exit=0 ms=75\ngc=1 exit=0 ms=58\n")
        self.assertIn(spec["name"], rec.read_profiles([spec], self.base))
        for change in (dict(arch="x64"), dict(system="version=6.0.6002 sp=2 arch=9"), dict(version="6.0")):
            with self.assertRaises(ValueError):
                rec.read_profiles([spec | change], self.base)
        result.write_text(result.read_text().replace("gc=1 exit=0", "gc=1 exit=1"))
        with self.assertRaisesRegex(ValueError, "receipt"):
            rec.read_profiles([spec], self.base)

    def test_direct_and_delayed_ordinal_checks(self):
        path = self.base / "app.exe"
        path.write_bytes(tables(wide=False, dll=False, va=True))
        unit = dict(name="test/App", arch="x86", minimum="5.1", path=path.name, sha256=digest(path))
        self.assertEqual(self.run_audit("good", images=[unit]), 0)
        results = {r["kind"]: r for r in rec.rows(self.base / "good/resolutions.tsv", "kind entry")}
        self.assertEqual(results["pe-direct"]["entry"], "#7")
        self.assertEqual(results["pe-delay"]["category"], "unverified")
        self.ref.write_text(self.ref.read_text().replace("7\tOrdinal", "8\tOrdinal"))
        self.assertEqual(self.run_audit("bad", images=[unit]), 1)
        self.assertEqual(self.run_audit("high", images=[unit | {"minimum": "6.1"}]), 1)
        with self.assertRaisesRegex(ValueError, "hash"):
            self.run_audit("changed", images=[unit | {"sha256": "00"}])

    def test_changed_and_new_framework_imports_require_review(self):
        self.ref.write_text(self.ref.read_text().replace("source.dll", "kernel32.dll"))
        row = dict(kind="ImplMap", library=self.item.module, entry=self.item.entry, flags=1,
                   searchPath=2048, token="T", method="Caller")
        assembly = dict(assembly=self.item.owner, targets=["win-x86"], sha256="changed", imports=[row], lookups=[])
        for tag, name in [("changed", self.item.entry), ("new", "NewEntry")]:
            row["entry"] = name
            (self.base / "scan").write_text(json.dumps(assembly))
            self.assertEqual(self.run_audit(tag, managed="scan"), 1)
            self.assertEqual(next(rec.rows(self.base / tag / "pending.tsv", "entry"))["entry"], name)
            matrix = list(rec.rows(self.base / tag / "managed-matrix.tsv", "entry profile:xp-x86 ids"))
            self.assertEqual(len(matrix), 1)
            self.assertEqual((matrix[0]["entry"], matrix[0]["profile:xp-x86"], matrix[0]["ids"]),
                             (name, "unverified", "1"))

    def test_matrix_keeps_mixed_bindings_and_skips_opaque_targets(self):
        item = self.item
        path = self.base / "matrix.tsv"
        rec.write_managed_matrix(path, ["x86", "x64", "absent"], [
            (item, 10, "x86", "guarded"),
            (replace(item, module="KERNEL32", kind="LibraryImport"), 2, "x86", "unverified"),
            (replace(item, arch="x64"), 13, "x64", "direct"),
            (replace(item, module="QCall"), 3, "x86", "unverified"),
            (replace(item, module=""), 4, "x86", "unverified"),
            (replace(item, entry=""), 5, "x86", "unverified"),
        ])
        matrix = list(rec.rows(path, "module entry profile:x86 profile:x64 profile:absent ids"))
        self.assertEqual(matrix, [{
            "assembly": item.owner, "module": item.module, "entry": item.entry, "ids": "2,10,13",
            "profile:x86": "guarded,unverified", "profile:x64": "direct", "profile:absent": "",
        }])

    def test_wrong_archive_arch_and_truncated_members(self):
        tsv(self.base / "archives.tsv", "arch archive sha256 objects imports unverified",
            [("x64", "a.lib", "hash", 2, 0, 0)])
        tsv(self.base / "objects.tsv", "archive index member state detail", [("a.lib", 0, "a.obj", "object", 0)])
        with self.assertRaisesRegex(ValueError, "architecture"):
            list(rec.archive_items(self.base, {"arch": "x86"}))
        with self.assertRaisesRegex(ValueError, "Incomplete"):
            list(rec.archive_items(self.base, {"arch": "x64"}))

    def test_suite_cannot_drop_an_unbuilt_case(self):
        images = self.base / "images"
        images.mkdir()
        app = images / "app.exe"
        app.write_bytes(tables(wide=False, dll=False))
        row = dict(image=app.name, sha256=digest(app), compile="pass", link="pass")
        data = dict(arch="x86", minimum="5.1", cases={"App": row}, selected=["App"])
        unit = dict(name="test", results="results.json")
        path = self.base / unit["results"]
        path.write_text(json.dumps(data))
        self.assertEqual(self.run_audit("suite", suites=[unit]), 0)
        data["selected"].append("Forgotten")
        path.write_text(json.dumps(data))
        with self.assertRaisesRegex(ValueError, "Incomplete suite"):
            self.run_audit("omitted", suites=[unit])
        data["cases"]["Forgotten"] = {"link": "failed"}
        path.write_text(json.dumps(data))
        with self.assertRaisesRegex(ValueError, "Missing linked"):
            self.run_audit("failed", suites=[unit])


if __name__ == "__main__":
    unittest.main()
