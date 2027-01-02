"""Check guest receipt validation independently of the Windows test runner."""
from pathlib import Path
import tempfile
from types import SimpleNamespace
import unittest

import run


class GuestTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.base = self.root / "job-Probe"

    def logs(self, *messages):
        for mode, text in enumerate(messages):
            self.base.with_suffix(f".{mode}.log").write_text(text, encoding="ascii")

    def test_exact_application_exports(self):
        probe = "UnmanagedCallbackReachability"
        export = b"  4  3 00010FD0 wind_test_named_export\r\n"
        run.check_named_exports(probe, export)
        for invalid in (b"wind_test_named_export\n", export.replace(b"wind", b"_wind"),
                        export.replace(b"\r", b"@0\r"), export.replace(b"wind", b"Wind")):
            with self.assertRaisesRegex(ValueError, "Missing unmangled"):
                run.check_named_exports(probe, invalid)

    def test_export_assembly_selection(self):
        probe = "GenerateUnmanagedEntryPoints"
        main = b"  1  0 00010AA0 MainAssemblyMethod\n"
        selected = b"  2  1 00010BB0 ReferencedAssembly1Method\n"
        run.check_named_exports(probe, main + selected)
        # dumpbin can also show the implementation name after an equals sign.
        run.check_named_exports(probe, main + selected.rstrip() + b" = Library__Entry\n")
        with self.assertRaisesRegex(ValueError, "Missing unmangled ReferencedAssembly1Method"):
            run.check_named_exports(probe, main + b"  2  1 00010BB0 Other = ReferencedAssembly1Method\n")
        for name in (b"ReferencedAssembly2Method", b"_ReferencedAssembly2Method@0"):
            with self.assertRaisesRegex(ValueError, "Unexpected export"):
                run.check_named_exports(probe, main + selected + b"  3  2 00010CC0 " + name + b"\n")

    def test_imports_are_system_specific(self):
        prefix = "Local time zone resolved\nApp-owned module stays independent\n"
        missing = prefix + "App observed the absent Windows API\n"
        present = prefix + "App called the Windows API\n"

        def check(system):
            return run.classify("LegacyImports", "version=" + run.SYSTEMS[system], [0, 0], 0, self.base)

        self.logs(missing, missing)
        self.assertEqual(check("xp"), "pass")
        self.assertEqual(check("win7"), "failed")
        self.logs(present, present)
        self.assertEqual(check("xp"), "failed")
        self.assertEqual(check("win8"), "pass")
        self.logs(missing, present)
        self.assertEqual(check("xp"), "failed")
        self.assertEqual(check("win8"), "failed")

    def test_link_requires_matching_permission_or_capability(self):
        def check(system, codes):
            return run.classify("LegacyLinks", "version=" + run.SYSTEMS[system], codes, 0, self.base)

        xp = "Symbolic links unsupported on this system\n"
        denied = "Symbolic link privilege not held\n"
        resolved = "Symbolic link resolved\n"
        self.logs(xp, xp)
        self.assertEqual(check("xp64", [77, 77]), "unsupported")
        self.assertEqual(check("vista", [77, 77]), "failed")
        self.logs(resolved, resolved)
        self.assertEqual(check("xp", [0, 0]), "failed")
        self.assertEqual(check("win8", [0, 0]), "pass")
        self.logs(denied, resolved)
        self.assertEqual(check("win8", [0, 0]), "failed")
        self.logs(denied, denied)
        self.assertEqual(check("win7", [0, 0]), "privilege-unavailable")

    def test_interface_capability_is_not_success(self):
        def check(case, system, code):
            return run.classify("Legacy" + case, "version=" + run.SYSTEMS[system], [code, code], 0, self.base)

        stable = "Stable address query completed\n"
        reason = "Stable address notification unsupported: service unavailable\n"
        self.logs(reason, stable)
        self.assertEqual(check("Unicast", "xp", 77), "failed")
        self.logs(reason, reason)
        self.assertEqual(check("Unicast", "xp64", 77), "unsupported")
        self.assertEqual(check("Interfaces", "xp64", 77), "failed")
        self.assertEqual(check("Unicast", "win7", 77), "failed")
        self.logs(stable, stable)
        self.assertEqual(check("Unicast", "xp", 0), "failed")
        self.assertEqual(check("Unicast", "vista", 0), "pass")
        message = "Local loopback addresses and counters available\n"
        self.logs(message, message)
        self.assertEqual(check("Interfaces", "xp", 0), "pass")

    def test_missing_provider_does_not_hide_baseline_failures(self):
        def check(case, system, code):
            return run.classify("Legacy" + case, "version=" + run.SYSTEMS[system], [code, code], 0, self.base)

        detail = "DNS record queries unsupported: DnsQueryEx\n"
        both = "Localhost resolved\n" + detail
        self.logs(both, detail)
        self.assertEqual(check("DnsRecords", "win7", 77), "failed")
        self.logs(both, both)
        self.assertEqual(check("DnsRecords", "win7", 77), "unsupported")
        self.assertEqual(check("DnsRecords", "win8", 77), "failed")
        cng = "Portable SHA-256 completed\nCNG signature provider unsupported: NCrypt\n"
        self.logs(cng, cng)
        self.assertEqual(check("Cng", "xp64", 77), "unsupported")
        self.assertEqual(check("Cng", "vista", 77), "failed")
        success = "Portable SHA-256 completed\nCNG signature round trip passed\n"
        self.logs(success, success)
        self.assertEqual(check("Cng", "vista", 0), "pass")
        self.assertEqual(check("Cng", "xp", 0), "failed")
        missing = "HTTP Server API v2 unsupported: session support missing\n"
        self.logs(missing, missing)
        self.assertEqual(check("HttpApi", "xp", 77), "unsupported")
        self.assertEqual(check("HttpApi", "vista", 77), "failed")
        self.logs(missing, "HTTP Server API v2 unsupported: \n")
        self.assertEqual(check("HttpApi", "xp", 77), "failed")

    def test_cancellation_requires_both_diagnostics(self):
        partial = "read unsupported: test\n"
        both = partial + "write unsupported: test\n"
        self.logs(both, partial)
        args = ("SyncFileCancellation", "version=" + run.SYSTEMS["xp"], [77, 77], 0, self.base)
        self.assertEqual(run.classify(*args), "failed")
        self.logs(both, both)
        self.assertEqual(run.classify(*args), "unsupported")
        self.assertEqual(run.classify(args[0], "version=" + run.SYSTEMS["xp64"], *args[2:]), "unsupported")
        self.assertEqual(run.classify(args[0], "version=" + run.SYSTEMS["vista"], *args[2:]), "failed")
        self.assertEqual(run.classify(args[0], "version=" + run.SYSTEMS["win7"], *args[2:]), "failed")

    def test_unicode_control_requires_an_exact_match_and_recorded_code_page(self):
        text = '中文??/"字=值\nModuleInitializer=PASS\nMain=PASS\n'
        control = self.root / "control.log"
        output = self.root / "output.log"
        control.write_bytes(text.encode("utf-8"))
        output.write_bytes(text.replace("\n", "\r\n").encode("cp936"))
        case = "AppContextRuntimeProperties"
        self.assertTrue(run.same_guest_text(case, control, output, 936))
        self.assertFalse(run.same_guest_text(case, control, output, None))
        self.assertFalse(run.same_guest_text(case, control, output, 1252))
        self.assertFalse(run.same_guest_text("FloatBoundaries", control, output, 936))
        output.write_bytes(text.replace("值", "?").encode("cp936"))
        self.assertFalse(run.same_guest_text(case, control, output, 936))
        output.write_bytes(text.encode("cp936") + b"\x81")
        self.assertFalse(run.same_guest_text(case, control, output, 936))

    def test_incomplete_build_cannot_publish_a_partial_batch(self):
        args = SimpleNamespace(out=self.root, share=self.root, action="stage", label="job", case=None)
        run.save(self.root / "results.json", {
            "selected": ["Probe", "Rejected", "Pending"],
            "cases": {"Probe": {"image": "Probe.exe", "sha256": "unused"},
                      "Rejected": {"compile": "pass", "link": "pass", "pe": 1}}})
        with self.assertRaisesRegex(ValueError, "Rejected, Pending"):
            run.guest(args)
        self.assertFalse(self.base.exists())
        self.assertFalse(self.base.with_suffix(".ready").exists())
        args.case = ["Probe", "Probe"]
        with self.assertRaisesRegex(ValueError, "distinct"):
            run.guest(args)

    def test_old_receipts_and_unverified_copies_never_republish_a_job(self):
        args = SimpleNamespace(out=self.root, share=self.root, action="stage", label="job", case=None)
        (self.root / "images").mkdir()
        image = self.root / "images" / "Probe.exe"
        image.write_bytes(b"fixture")
        (image.parent / "Native.dll").write_bytes(b"different companion")
        valid = {"image": image.name, "sha256": run.sha(image)}
        run.save(self.root / "results.json", {"cases": {
            "Probe": valid, "Second": {**valid, "companion": {"Native.dll": {"sha256": "old"}}}}})
        old = self.base.with_suffix(".result")
        old.write_bytes(b"prior run")
        with self.assertRaisesRegex(ValueError, "fresh label"):
            run.guest(args)
        self.assertEqual(old.read_bytes(), b"prior run")
        self.assertFalse(self.base.exists())
        args.label = "retry"
        with self.assertRaisesRegex(ValueError, "Hash mismatch"):
            run.guest(args)
        self.assertFalse(list(self.root.glob("*.ready")))

    def test_dispatch_must_run_with_the_same_argument_twice(self):
        case = "ScalarFrames"
        self.base = self.root / ("job-" + case)
        args = SimpleNamespace(out=self.root, share=self.root, action="stage", label="job", case=None, system="xp")
        (self.root / "images").mkdir()
        image = self.root / "images" / (case + ".exe")
        image.write_bytes(b"fixture")
        (self.root / case).mkdir()
        (self.root / case / "control.log").write_text("ok", encoding="ascii")
        run.save(self.root / "results.json", {"cases": {case: {
            "image": image.name, "sha256": run.sha(image), "expected": 0,
            "arguments": ["--dispatch-trace"], "control": 0}}})
        self.assertEqual(run.guest(args), 0)
        args.action = "collect"
        self.logs("ok", "ok")
        receipt = self.base.with_suffix(".result")
        header = "version=" + run.SYSTEMS["xp"] + "\nimage=ScalarFrames.exe\n"
        runs = "".join(f"args=--dispatch-trace\ngc={mode} exit=0 ms=1\n" for mode in (0, 1))
        for invalid in (runs.replace("args=--dispatch-trace\n", ""), runs.replace("--dispatch-trace", "", 1),
                        runs.replace("args=--dispatch-trace\n", "", 1)):
            receipt.write_text(header + invalid, encoding="ascii")
            with self.assertRaisesRegex(ValueError, "arguments"):
                run.guest(args)
        receipt.write_text(header + runs, encoding="ascii")
        self.assertEqual(run.guest(args), 0)

    def test_xp64_guest_requires_native_version_and_x64_sp2(self):
        self.check_x64_sp2("xp64", "5.2.3790")

    def test_vista_guest_requires_native_version_and_x64_sp2(self):
        self.check_x64_sp2("vista", "6.0.6002")

    def check_x64_sp2(self, system, version):
        args = SimpleNamespace(out=self.root, share=self.root, action="stage", label="job", case=None, system=system)
        (self.root / "images").mkdir()
        image = self.root / "images" / "Probe.exe"
        image.write_bytes(b"fixture")
        run.save(self.root / "results.json", {
            "cases": {"Probe": {"image": image.name, "sha256": run.sha(image), "expected": 0}}})
        self.assertEqual(run.guest(args), 0)
        args.action = "collect"
        self.logs("", "")
        receipt = self.base.with_suffix(".result")
        full = (f"version={version} sp=2 arch=9\nversion-api=RtlGetVersion\nimage=Probe.exe\n"
                "gc=0 exit=0 ms=2\ngc=1 exit=0 ms=3\n")
        for invalid in (full.replace(version, "6.0.6001"), full.replace("sp=2", "sp=1"),
                        full.replace("version-api=RtlGetVersion\n", ""),
                        full.replace("arch=9", "arch=0"), full.replace("RtlGetVersion", "GetVersionExW")):
            receipt.write_text(invalid, encoding="ascii")
            with self.assertRaises(ValueError):
                run.guest(args)
        receipt.write_text(full, encoding="ascii")
        self.assertEqual(run.guest(args), 0)

    def test_wait_error_keeps_its_gc_slot(self):
        args = SimpleNamespace(out=self.root, share=self.root, action="stage", label="job", case=None, system="vista")
        (self.root / "images").mkdir()
        image = self.root / "images" / "Probe.exe"
        image.write_bytes(b"fixture")
        run.save(self.root / "results.json", {
            "cases": {"Probe": {"image": image.name, "sha256": run.sha(image), "expected": 0}}})
        self.assertEqual(run.guest(args), 0)
        args.action = "collect"
        self.logs("", "")
        header = "version=" + run.SYSTEMS["vista"] + "\nversion-api=RtlGetVersion\nimage=Probe.exe\n"
        for first, second, codes, waits in (
                ("wait-error=258", "exit=0", [None, 0], [258, None]),
                ("exit=0", "wait-error=258", [0, None], [None, 258]),
                ("wait-error=258", "wait-error=4294967295", [None, None], [258, 4294967295])):
            with self.subTest(first=first, second=second):
                self.base.with_suffix(".result").write_text(
                    header + f"gc=0 {first} ms=300005\ngc=1 {second} ms=300011\n", encoding="ascii")
                self.assertNotEqual(run.guest(args), 0)
                probe = run.load(self.root / "guest-job.json")["Probe"]
                self.assertEqual(probe["status"], "failed")
                self.assertEqual(probe["exit"], codes)
                self.assertEqual(probe["ms"], [300005, 300011])
                self.assertEqual(probe["wait_error"], waits)

    def test_receipt_must_match_os_modes_image_and_hash(self):
        args = SimpleNamespace(out=self.root, share=self.root, action="stage", label="job", case=None, system="win8")
        (self.root / "images").mkdir()
        image = self.root / "images" / "Probe.exe"
        image.write_bytes(b"fixture")
        companion = image.with_name("Companion.dll")
        companion.write_bytes(b"native")
        run.save(self.root / "results.json", {
            "cases": {"Probe": {"image": image.name, "sha256": run.sha(image), "expected": 0,
                                "companion": {companion.name: {"sha256": run.sha(companion)}}}}})
        self.assertEqual(run.guest(args), 0)
        args.action = "collect"
        self.assertNotEqual(run.guest(args), 0)
        self.logs("", "")
        receipt = self.base.with_suffix(".result")
        full = ("version=" + run.SYSTEMS["win8"] + "\nversion-api=RtlGetVersion\nimage=Probe.exe\n"
                "gc=0 exit=0 ms=2\ngc=1 exit=0 ms=3\n")
        for invalid in (full.replace("version-api=RtlGetVersion\n", ""),
                        full.replace("Probe.exe", "Other.exe"),
                        full + "image=Other.exe\n",
                        full + "version=" + run.SYSTEMS["win7"] + "\n",
                        full + "version-api=GetVersionExW\n",
                        full + "ansi-code-page=936\nansi-code-page=1252\n",
                        full.replace(run.SYSTEMS["win8"], run.SYSTEMS["win7"])):
            receipt.write_text(invalid, encoding="ascii")
            with self.assertRaises(ValueError):
                run.guest(args)
        for invalid in (full.replace("gc=1", "gc=0"),
                        full.replace("gc=1 exit=0 ms=3", "gc=1 environment-error=8"),
                        full.replace("gc=1", "ignored-gc=1"),
                        full + "gc=1 ",
                        full.rstrip() + " incomplete"):
            receipt.write_text(invalid, encoding="ascii")
            self.assertNotEqual(run.guest(args), 0)
        receipt.write_text(full, encoding="ascii")
        self.assertEqual(run.guest(args), 0)
        self.assertEqual(run.load(self.root / "guest-job.json")["Probe"]["companions"],
                         {companion.name: run.sha(companion)})
        (self.base / companion.name).write_bytes(b"other")
        with self.assertRaises(ValueError):
            run.guest(args)
        (self.base / companion.name).write_bytes(companion.read_bytes())
        (self.base / image.name).write_bytes(b"changed")
        with self.assertRaises(ValueError):
            run.guest(args)


if __name__ == "__main__":
    unittest.main()
