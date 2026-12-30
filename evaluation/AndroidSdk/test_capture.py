import tempfile
import unittest
from pathlib import Path

import capture


class CaptureTests(unittest.TestCase):
    def parse(self, *, abi="x86_64", arch="x64", rid="android-x64", extra=""):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "Sample.ilc.rsp"
            path.write_text(rf"""
--targetos:android
--targetarch:{arch}
--nativelib
--export-unmanaged-entrypoints
--typemap-entry-assembly:Maps
obj\Sample.dll
-r:obj\Sample.dll
-r:obj/Maps.dll
-r:obj/_Sample.TypeMap.dll
-r:obj/FrameworkMap.dll
-r:obj/Microsoft.Android.Runtime.NativeAOT.dll
-r:obj/System.Private.CoreLib.dll
--generateunmanagedentrypoints:_Sample.TypeMap
--generateunmanagedentrypoints:Microsoft.Android.Runtime.NativeAOT
--generateunmanagedentrypoints:System.Private.CoreLib,HIDDEN
--runtimeknob:RUNTIME_IDENTIFIER={rid}
--runtimeknob:System.Runtime.InteropServices.TypeMappingEntryAssembly=Maps
--feature:Microsoft.Android.Runtime.RuntimeFeature.TrimmableTypeMap=true
--feature:Microsoft.Android.Runtime.RuntimeFeature.IsNativeAotRuntime=true
""" + extra, encoding="utf-8")
            return capture.response(path, abi)

    def test_conditional_maps_are_not_export_roots(self):
        data, refs = self.parse(extra="-r:obj/Maps.dll")
        self.assertEqual(6, len(refs))
        self.assertEqual("Maps", data["typeMapEntryAssembly"])
        self.assertEqual(["_Sample.TypeMap", "Microsoft.Android.Runtime.NativeAOT"], data["unmanagedEntrypoints"])
        self.assertEqual(["System.Private.CoreLib"], data["hiddenUnmanagedEntrypoints"])

    def test_inconsistent_responses(self):
        with self.assertRaisesRegex(ValueError, "does not target"):
            self.parse(abi="arm64-v8a")
        for extra in ("-r:other/Maps.dll", "--root:Unknown", "--runtimeknob:RUNTIME_IDENTIFIER=android-arm",
                      "--feature:Microsoft.Android.Runtime.RuntimeFeature.TrimmableTypeMap=false"):
            with self.subTest(extra=extra), self.assertRaises(ValueError):
                self.parse(extra=extra)

    def test_android_arm_target_architecture_and_pack_rid(self):
        for abi, arch, rid in (("armeabi-v7a", "armel", "android-arm"), ("arm64-v8a", "arm64", "android-arm64")):
            data, _ = self.parse(abi=abi, arch=arch, rid=rid)
            self.assertEqual((abi, rid), (data["abi"], data["rid"]))
        for abi, arch, rid in (("armeabi-v7a", "arm", "android-arm"), ("armeabi-v7a", "arm64", "android-arm"),
                               ("arm64-v8a", "armel", "android-arm64"), ("armeabi-v7a", "armel", "android-armel"),
                               ("armeabi-v7a", "armel", "android-arm64")):
            with self.subTest(abi=abi, arch=arch, rid=rid), self.assertRaises(ValueError):
                self.parse(abi=abi, arch=arch, rid=rid)

    def test_arm_eabi_flags(self):
        for kind in (1, 3):
            header = b"\x7fELF\x01\x01" + bytes(10) + bytes([kind, 0, 40, 0]) + bytes(16)
            for flags in (0x05000000, 0x05000200):
                capture.check_elf(header + flags.to_bytes(4, "little"), "armeabi-v7a", kind, "arm")
            for flags in (b"", b"\x00\x04\x00\x05", b"\x00\x00\x00\x04"):
                with self.subTest(flags=flags, kind=kind), self.assertRaisesRegex(ValueError, "EABI5"):
                    capture.check_elf(header + flags, "armeabi-v7a", kind, "arm")

    def test_pack_identity(self):
        def classify(path):
            return capture.pack(capture.portable(path), "android-x64")
        self.assertIsNone(classify("app/System.ThirdParty.dll"))
        self.assertIsNone(classify("packages/widget/1.0/runtimes/android/lib/net11.0/Microsoft.Widget.dll"))
        template = "Microsoft.NETCore.App.Runtime.NativeAOT.{}/11.0.1/runtimes/{}/native/System.Private.CoreLib.dll"
        self.assertEqual(("bcl", "11.0.1"), classify(template.format("android-x64", "android-x64")))
        for path in (template.format("android-arm64", "android-x64"), template.format("android-x64", "android-arm"),
                     "dotnet/shared/Microsoft.NETCore.App/11.0.1/System.Private.CoreLib.dll"):
            with self.subTest(path=path), self.assertRaises(ValueError):
                classify(path)

    def write_library(self, folder, name, bits=2, machine=62):
        path = Path(folder).resolve() / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(b"\x7fELF" + bytes([bits, 1]) + bytes(10) + bytes([3, 0, machine, 0]) + bytes(20))
        return path

    def test_only_the_framework_application_output_is_replaced(self):
        with tempfile.TemporaryDirectory() as folder:
            soname = "libExample.so"
            output = str(Path(folder).resolve() / soname)
            dep = self.write_library(folder, "libExtra.so")
            explicit = self.write_library(folder, "jni/libWidget.so")
            items = {"native": [str(explicit)], "frameworkNative": ["x86_64||" + output, str(dep)]}
            self.assertEqual([(explicit, explicit.name), (dep, dep.name)],
                             capture.native_dependencies(items, [output], soname, "x86_64"))
            self.assertEqual([], capture.native_dependencies({}, [output], soname, "x86_64"))

    def test_sdk_native_library_selection(self):
        with tempfile.TemporaryDirectory() as folder:
            arm = self.write_library(folder, "arm64-v8a/libWidget.so", machine=183)
            x64 = self.write_library(folder, "linked/libWidget.so")
            x86 = self.write_library(folder, "x86/libWidget.so", bits=1, machine=3)
            foreign = [f"arm64-v8a||{arm}", f"x86||{x86}"]
            items = {"native": foreign + [f"x86_64||{x64}"]}
            self.assertEqual([(x64, x64.name)], capture.native_dependencies(items, [], "libApp.so", "x86_64"))
            self.assertEqual([(arm, arm.name)], capture.native_dependencies(items, [], "libApp.so", "arm64-v8a"))
            # The SDK selects zero items for a single ABI missing from the project.
            self.assertEqual([], capture.native_dependencies({"native": foreign}, [], "libApp.so", "x86_64"))
            alias = f"x86_64|libRenamed.so|{x64}"
            self.assertEqual([(x64, "libRenamed.so")], capture.native_dependencies(
                {"native": [alias], "frameworkNative": [alias]}, [], "libApp.so", "x86_64"))

    def test_invalid_native_inputs_do_not_disappear_during_selection(self):
        with tempfile.TemporaryDirectory() as folder:
            path = self.write_library(folder, "libWidget.so")
            other = self.write_library(folder, "other/libWidget.so")
            for rows in ([f"arm64-v8a||{path}"], [f"unknown||{path}"], [f"x86_64|libApp.so|{path}"],
                         [f"x86_64||{path}", f"x86_64||{other}"], [f"x86_64|sub/libAlias.so|{path}"],
                         [f"x86_64||{path}", f"x86_64|libWidget.so|{other}"]):
                with self.subTest(rows=rows), self.assertRaises(ValueError):
                    capture.native_dependencies({"native": rows}, [], "libApp.so", "x86_64")
            path.write_bytes(b"bad")
            with self.assertRaisesRegex(ValueError, "Wrong ELF"):
                capture.native_dependencies({"native": [f"arm64-v8a||{path}"]}, [], "libApp.so", "x86_64")

    def test_ambiguous_application_library_is_never_dropped(self):
        soname = "libExample.so"
        output = str(Path.cwd() / "out" / soname)
        other = str(Path.cwd() / "jni" / soname)
        for items, outputs in (
            ({"native": [output]}, []),  # legacy unclassified capture
            ({"frameworkNative": [output]}, []),
            ({"frameworkNative": [other]}, [output]),
            ({"native": [other]}, [output]),
            ({"native": [output], "frameworkNative": [output]}, [output]),
        ):
            with self.subTest(items=items), self.assertRaisesRegex(ValueError, "conflicts with application library"):
                capture.native_dependencies(items, outputs, soname, "x86_64")
        for outputs in ([soname], [output, other], [str(Path.cwd() / "libOther.so")]):
            with self.subTest(outputs=outputs), self.assertRaisesRegex(ValueError, "SDK application output"):
                capture.native_dependencies({}, outputs, soname, "x86_64")

    def test_native_objects(self):
        # A relocatable ELF must match the captured ABI. A dynamic library is
        # only valid as a separate APK payload, never as an archive member.
        header = b"\x7fELF\x02\x01" + bytes(10) + b"\x01\x00\x3e\x00"
        capture.check_elf(header, "x86_64", 1, "environment.o")
        for abi, kind in (("arm64-v8a", 1), ("x86_64", 3)):
            with self.subTest(abi=abi, kind=kind), self.assertRaises(ValueError):
                capture.check_elf(header, abi, kind, "wrong.o")
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "fixture.a"
            member = b"test.o/".ljust(48) + b"20".ljust(10) + b"`\n" + header
            path.write_bytes(b"!<arch>\n" + member)
            capture.check_archive(path, "x86_64")
            for blob in (b"!<arch>\n" + member[:-1], b"!<arch>\n" + member + member[:-2] + b"\xb7\x00"):
                path.write_bytes(blob)
                with self.assertRaises(ValueError):
                    capture.check_archive(path, "x86_64")


if __name__ == "__main__":
    unittest.main()
