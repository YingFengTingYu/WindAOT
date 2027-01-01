import hashlib
import io
import json
from pathlib import Path
import stat
import sys
import tarfile
import tempfile
import unittest
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
import check_linux_package as package_check
import stage_selfhost_release as release


VERSION = "0.3.0-preview.1+" + "a" * 40


def sha(data):
    return hashlib.sha256(data).hexdigest()


def runtime_zip(files=None):
    if files is None:
        files = {package_check.RUNTIME_CMAKE: b"project(runtime)"}
    data = io.BytesIO()
    with zipfile.ZipFile(data, "w", zipfile.ZIP_DEFLATED) as archive:
        for name, content in files.items():
            # ZipInfo's constructor otherwise folds backslashes on Windows
            # before we can exercise the reader's cross-platform path checks.
            entry = zipfile.ZipInfo(name)
            entry.filename = name
            archive.writestr(entry, content, compress_type=zipfile.ZIP_DEFLATED)
    return data.getvalue()


class StageTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.area = Path(temp.name)
        self.out = self.area / "release"
        self.win = self.package("windows")
        self.lin = self.package("linux")

    def package(self, platform, changes=None, additional=(), undeclared=(), link=None, repeat=False, stale=False,
                omit=None):
        windows = platform == "windows"
        launcher = "windaot.exe" if windows else "windaot"
        folder = self.area / platform
        folder.mkdir(exist_ok=True)
        path = folder / ("original.zip" if windows else "original.tar.gz")
        record = folder / "bootstrap.json"
        files = {launcher: platform.encode(), release.CORELIB: (platform + "-core").encode(),
                 package_check.RUNTIME: runtime_zip(),
                 "version.txt": (VERSION + "\n").encode(), "WindAOT.targets": b"targets"}
        for name in package_check.SDK_FILES + package_check.FRAMEWORK_FILES:
            files.setdefault(name, name.encode())
        if omit is not None:
            del files[omit]
        info = dict(platform=platform, target="x64", standard="c++11", version=VERSION, files=2,
                    inputSha256=sha(b"IL"), manifestSha256=sha(b"project"), seedSha256=sha(b"seed"),
                    compilerSha256=sha(files[launcher]), coreLibSha256=sha(files[release.CORELIB]))
        record.write_text(json.dumps(info), encoding="utf-8")
        files.update(changes or {})
        entries = list(files.items()) + list(additional)
        lines = [f"{sha(data)}  {name}\n".encode() for name, data in entries]
        entries.append(("SHA256SUMS", b"".join(lines + lines[:int(repeat)])))
        if stale:
            entries[list(files).index("WindAOT.targets")] = ("WindAOT.targets", b"stale")
        entries.extend(undeclared)
        if windows:
            with zipfile.ZipFile(path, "w") as archive:
                for name, data in entries:
                    item = zipfile.ZipInfo(name)
                    if name == link:
                        item.create_system = 3
                        item.external_attr = (stat.S_IFLNK | 0o777) << 16
                    archive.writestr(item, data)
        else:
            with tarfile.open(path, "w:gz") as archive:
                for name, data in entries:
                    item = tarfile.TarInfo(name)
                    item.mode = 0o755 if name == launcher else 0o644
                    item.size = len(data)
                    if name == link:
                        item.type, item.size, item.linkname = tarfile.LNKTYPE, 0, launcher
                    archive.addfile(item, io.BytesIO(data))
        return path, record

    def rejected(self, message):
        with self.assertRaisesRegex(RuntimeError, message):
            release.stage(self.win, self.lin, self.out)
        self.assertFalse(self.out.exists())

    def test_exact_archives_and_no_overwrite(self):
        release.stage(self.win, self.lin, self.out)
        prefix = "WindAOT-0.3.0-preview.1-"
        files = {prefix + "win-x64-selfhost.zip": self.win[0].read_bytes(),
                 prefix + "linux-x64-selfhost.tar.gz": self.lin[0].read_bytes()}
        files["SHA256SUMS"] = "".join(f"{sha(files[name])}  {name}\n" for name in sorted(files)).encode()
        with self.assertRaisesRegex(RuntimeError, "new output"):
            release.stage(self.win, self.lin, self.out)
        self.assertEqual({p.name: p.read_bytes() for p in self.out.iterdir()}, files)

    def test_receipts(self):
        record = self.win[1]
        good = json.loads(record.read_bytes())
        for key, value, message in [
            ("platform", "linux", "bootstrap"), ("target", "x86", "bootstrap"),
            ("standard", "c++17", "bootstrap"), ("version", "1.0+abc", "revision"),
            ("version", VERSION[:-1] + "b", "revisions"), ("version", "1.0+" + "a" * 40, "versions"),
            ("files", 0, "comparison"), ("seedSha256", good["compilerSha256"], "seed"),
            ("compilerSha256", sha(b"other"), "launcher"), ("coreLibSha256", sha(b"other"), "CoreLib"),
        ]:
            with self.subTest(key=key, value=value):
                record.write_text(json.dumps({**good, key: value}), encoding="utf-8")
                self.rejected(message)

        record.write_text('{"target": "x64", ' + json.dumps(good)[1:], encoding="utf-8")
        self.rejected("Duplicate bootstrap")

    def test_manifest_and_payload(self):
        for options, message in [
            ({"changes": {"version.txt": b"old\n"}}, "version.txt"),
            ({"changes": {"windaot.exe": b"seed"}}, "seed"),
            ({"omit": "windaot-runtime.zip"}, "Missing SDK file"),
            ({"changes": {"Dn2Cpp.Runtime.dll": b""}}, "Empty"),
            ({"undeclared": [("extra", b"extra")]}, "SHA256SUMS"),
            ({"repeat": True}, "SHA256SUMS"),
            ({"stale": True}, "SHA256SUMS"),
            ({"link": "WindAOT.targets"}, "regular ZIP"),
        ]:
            with self.subTest(options=options):
                self.package("windows", **options)
                self.rejected(message)
        self.package("windows")
        self.package("linux", link="WindAOT.targets")
        self.rejected("regular tar")

    def test_incomplete_sdk_with_matching_manifest(self):
        for platform in ("windows", "linux"):
            for name in ("LICENSE", "framework/THIRD-PARTY-NOTICES.TXT", "DnZlib.NOTICES.txt",
                         "DnZstd.NOTICES.txt", "templates/CMakeLists.txt", "DnZlib.dll"):
                with self.subTest(platform=platform, missing=name):
                    self.package(platform, omit=name)
                    self.rejected("Missing SDK file " + name)
            self.package(platform)

    def test_android_host_dependencies_and_platform_parity(self):
        sdk = {key: b"data" for key in (*package_check.DEPLOYMENT_FILES, package_check.ARGUMENTS,
                                       *package_check.ACTIVITY_FILES, *package_check.ENTRY_FILES)}
        # Existing exports placed the whole JNI bridge in the .cpp template.
        for platform in ("windows", "linux"):
            self.package(platform, changes=sdk)
        release.stage(self.win, self.lin, self.area / "previous")

        sdk[package_check.ANDROID_HOST] = b'#include "AndroidHost.h"'
        sdk["templates/AndroidHost.h"] = b"declarations"
        for platform in ("windows", "linux"):
            for name in ("templates/AndroidHost.h", "templates/window/AndroidWindow.cpp",
                         "templates/activity/ActivityBridge.java", package_check.ARGUMENTS):
                with self.subTest(platform=platform, missing=name):
                    self.package(platform, changes={key: value for key, value in sdk.items() if key != name})
                    self.rejected("Missing SDK file " + name)
            self.package(platform, changes=sdk)
            if platform == "windows":
                self.rejected("template inventories differ")
        release.stage(self.win, self.lin, self.out)

    def test_android_library_requires_a_complete_consumer_project(self):
        sdk = {key: b"data" for key in (*package_check.DEPLOYMENT_FILES, package_check.ARGUMENTS,
                                       *package_check.ACTIVITY_FILES, *package_check.ENTRY_FILES,
                                       "templates/AndroidHost.h")}
        sdk[package_check.CMAKE_TEMPLATE] = b'set(_android_library "@ANDROID_LIBRARY@")'
        self.package("windows", changes=sdk)
        self.rejected("Missing SDK file " + package_check.LIBRARY_FILES[0])
        for name in package_check.LIBRARY_FILES:
            sdk[name] = b"data"
        for platform in ("windows", "linux"):
            self.package(platform, changes=sdk)
        for name in package_check.LIBRARY_FILES:
            with self.subTest(missing=name):
                self.package("linux", changes={k: v for k, v in sdk.items() if k != name})
                self.rejected("Missing SDK file " + name)
        self.package("linux", changes=sdk)
        release.stage(self.win, self.lin, self.out)

    @staticmethod
    def android_sdk():
        # Exercise the actual source layout that PackWind recursively copies.
        root = Path(__file__).resolve().parents[1]
        files = {name: (root / "src/WindAOT" / name).read_bytes() for name in (
            *package_check.DEPLOYMENT_FILES, package_check.ARGUMENTS, *package_check.ACTIVITY_FILES,
            *package_check.ENTRY_FILES, "templates/AndroidHost.h", *package_check.LIBRARY_FILES,
            *package_check.ANDROID_SDK_FILES, *package_check.LEGACY_FILES, *package_check.CONSOLE_STYLES,
            *package_check.APPLE_FILES, package_check.CMAKE_TEMPLATE)}
        runtime = {name: (root / name).read_bytes() for name in package_check.RUNTIME_FILES}
        return files, runtime

    def test_apple_templates_and_pal_travel_together(self):
        files, runtime = self.android_sdk()
        complete = {**files, package_check.RUNTIME: runtime_zip(runtime)}
        for platform in ("windows", "linux"):
            for name in package_check.APPLE_FILES:
                with self.subTest(platform=platform, name=name):
                    self.package(platform, changes={k: v for k, v in complete.items() if k != name})
                    self.rejected("Missing SDK file " + name)
                    self.package(platform, changes={**complete, name: b""})
                    self.rejected("Empty SDK file " + name)
            self.package(platform, changes={k: v for k, v in complete.items() if k not in package_check.APPLE_FILES})
            self.rejected("Missing SDK file " + package_check.APPLE_FILES[0])
            self.package(platform, changes=complete)
        release.stage(self.win, self.lin, self.out)

    def test_sdk_capture_tools(self):
        files, runtime = self.android_sdk()
        base = {**files, package_check.RUNTIME: runtime_zip(runtime)}
        source = Path(__file__).resolve().parent / "AndroidSdk"
        tools = {key: (source / Path(key).name).read_bytes() for key in package_check.CAPTURE_FILES}
        for platform in ("windows", "linux"):
            self.package(platform, changes=base)
        release.stage(self.win, self.lin, self.area / "before-capture-tools")
        for platform in ("windows", "linux"):
            for name in tools:
                with self.subTest(platform=platform, missing=name):
                    self.package(platform, changes={**base, **{k: v for k, v in tools.items() if k != name}})
                    self.rejected("Missing SDK file " + name)
                    self.package(platform, changes={**base, **tools, name: b""})
                    self.rejected("Empty SDK file " + name)
            self.package(platform, changes={**base, **tools})
            if platform == "windows":
                self.rejected("template inventories differ")
        release.stage(self.win, self.lin, self.out)

    def test_release_excludes_debug_files(self):
        for platform, name in (("windows", "windaot.PDB"), ("linux", "symbols/windaot.dbg")):
            with self.subTest(platform=platform):
                self.package(platform, additional=[(name, b"debug")])
                self.rejected("Unexpected debug symbols")
                self.package(platform)

    def test_legacy_console_and_library_templates(self):
        files, runtime = self.android_sdk()
        complete = {**files, package_check.RUNTIME: runtime_zip(runtime)}
        for platform in ("windows", "linux"):
            for name in (*package_check.LEGACY_FILES, *package_check.CONSOLE_STYLES):
                with self.subTest(platform=platform, template=name):
                    self.package(platform, changes={k: v for k, v in complete.items() if k != name})
                    self.rejected("Missing SDK file " + name)
                    self.package(platform, changes={**complete, name: b""})
                    self.rejected("Empty SDK file " + name)
            # The CMake token still identifies the capability if the whole group is gone.
            self.package(platform, changes={k: v for k, v in complete.items() if k not in package_check.LEGACY_FILES})
            self.rejected("Missing SDK file templates/AndroidLegacy.cmake")
            self.package(platform, changes=complete)
        release.stage(self.win, self.lin, self.out)

    def test_pre_legacy_and_unrelated_runtime_payloads(self):
        # 61ca770c had AndroidHost.h and both collector selections, but no
        # library, Legacy Gradle templates, SPARC assembly or new POSIX includes.
        files = {name: b"data" for name in (*package_check.DEPLOYMENT_FILES, package_check.ARGUMENTS,
                 *package_check.ACTIVITY_FILES, *package_check.ENTRY_FILES, "templates/AndroidHost.h")}
        files[package_check.ANDROID_HOST] = b'#include "AndroidHost.h"'
        runtime = {package_check.RUNTIME_CMAKE: b'set(_dn2cpp_gc_root "${DN2CPP_ROOT}/third_party/bdwgc-upstream")',
                   "runtime/core/platform/posix/dn2cpp_system_native.cpp": b"#include <linux/futex.h>",
                   "runtime/core/dn2cpp_marshal.cpp": b'#include "dn2cpp.h"'}
        for platform in ("windows", "linux"):
            self.package(platform, changes={**files, package_check.RUNTIME: runtime_zip(runtime)})
        release.stage(self.win, self.lin, self.area / "previous")
        # A console theme or one independent source include must not require
        # a JavaMarshal implementation or the other native capabilities.
        files.update(dict.fromkeys(package_check.CONSOLE_STYLES, b"theme"))
        header = "runtime/core/platform/posix/dn2cpp_futex_linux.h"
        runtime["runtime/core/platform/posix/dn2cpp_system_native.cpp"] = b'#include "dn2cpp_futex_linux.h"'
        for platform in ("windows", "linux"):
            self.package(platform, changes={**files, package_check.RUNTIME: runtime_zip(runtime)})
            self.rejected("Missing runtime file " + header)
            self.package(platform, changes={**files, package_check.RUNTIME: runtime_zip({**runtime, header: b"data"})})
        release.stage(self.win, self.lin, self.out)

    def test_android_sdk_templates_and_runtime_are_one_capability(self):
        files, runtime = self.android_sdk()
        for platform in ("windows", "linux"):
            payload = runtime_zip({k.replace("/", "\\"): v for k, v in runtime.items()}
                                  if platform == "windows" else runtime)
            complete = {**files, package_check.RUNTIME: payload}
            for name in package_check.ANDROID_SDK_FILES:
                with self.subTest(platform=platform, template=name):
                    self.package(platform, changes={k: v for k, v in complete.items() if k != name})
                    self.rejected("Missing SDK file " + name)
                    self.package(platform, changes={**complete, name: b""})
                    self.rejected("Empty SDK file " + name)
            previous_templates = {k: v for k, v in files.items() if k not in package_check.ANDROID_SDK_FILES}
            self.package(platform, changes={**previous_templates, package_check.RUNTIME: payload})
            self.rejected("Missing SDK file templates/android-sdk/")
            # Missing all six files is still detectable from the build rules.
            only_cmake = {package_check.RUNTIME_CMAKE: runtime[package_check.RUNTIME_CMAKE]}
            self.package(platform, changes={**previous_templates, package_check.RUNTIME: runtime_zip(only_cmake)})
            self.rejected("Missing SDK file templates/android-sdk/")
            for name in runtime:
                with self.subTest(platform=platform, native=name):
                    partial = {k: v for k, v in runtime.items() if k != name}
                    self.package(platform, changes={**files, package_check.RUNTIME: runtime_zip(partial)})
                    self.rejected("Missing runtime file " + name)
                    partial[name] = b""
                    self.package(platform, changes={**files, package_check.RUNTIME: runtime_zip(partial)})
                    self.rejected("Empty runtime file " + name)
            missing_rules = {**runtime, package_check.RUNTIME_CMAKE: b"project(runtime)"}
            self.package(platform, changes={**files, package_check.RUNTIME: runtime_zip(missing_rules)})
            self.rejected("Missing JavaMarshal build rules")
            self.package(platform, changes=complete)
        release.stage(self.win, self.lin, self.out)

    def test_android_sdk_runtime_zip_integrity(self):
        files, runtime = self.android_sdk()
        nested = package_check.JAVA_MARSHAL_FILES[0]
        runtime[nested.replace("/", "\\")] = b"shadow"
        self.package("windows", changes={**files, package_check.RUNTIME: runtime_zip(runtime)})
        self.rejected("Duplicate runtime file " + nested)
        self.package("windows", changes={**files, package_check.RUNTIME: b"not a zip"})
        self.rejected("Invalid windaot-runtime.zip")

    def test_android_sdk_installation_rechecks_runtime(self):
        files, runtime = self.android_sdk()
        files[package_check.RUNTIME] = runtime_zip(runtime)
        self.package("linux", changes=files)
        package = self.area / "installed"
        with tarfile.open(self.lin[0], "r:gz") as archive:
            archive.extractall(package, filter="data")
        package_check.verify(package, sdk=True)
        del runtime[package_check.JAVA_MARSHAL_FILES[1]]
        (package / package_check.RUNTIME).write_bytes(runtime_zip(runtime))
        self.write_manifest(package)
        with self.assertRaisesRegex(RuntimeError, "Missing runtime file " + package_check.JAVA_MARSHAL_FILES[1]):
            package_check.verify(package, sdk=True)

    @staticmethod
    def write_manifest(package):
        manifest = package / "SHA256SUMS"
        lines = [f"{sha(f.read_bytes())}  {f.relative_to(package).as_posix()}\n"
                 for f in package.rglob("*") if f.is_file() and f != manifest]
        manifest.write_bytes("".join(lines).encode())

    def test_linux_installation_requires_notices_even_for_managed_tool(self):
        package = self.area / "sdk"
        for name in (*package_check.SDK_FILES, "windaot.dll"):
            path = package / name
            path.parent.mkdir(exist_ok=True, parents=True)
            path.write_bytes(runtime_zip() if name == package_check.RUNTIME else b"data")

        def verify():
            self.write_manifest(package)
            package_check.verify(package, sdk=True)

        verify()
        (package / "windaot.dll").unlink()
        with self.assertRaisesRegex(RuntimeError, "Missing SDK file framework/"):
            verify()
        (package / "windaot.dll").write_bytes(b"data")
        (package / "DnZlib.NOTICES.txt").write_bytes(b"")
        with self.assertRaisesRegex(RuntimeError, "Empty SDK file DnZlib.NOTICES.txt"):
            verify()

    def test_ambiguous_paths_and_extra_compilers(self):
        for name in ("../file", "/file", "C:/file", "a//b", "a/./b", "a\\b", "aux.txt",
                     "a.", "version.txt", "VERSION.txt", "version.txt/file", "Framework/another.dll"):
            with self.subTest(name=name):
                self.package("linux", additional=[(name, b"extra")])
                self.rejected("path|directory")
        for name, data in (("windaot.dll", b"IL"), ("bin/seed.exe", b"other"), ("ILDiet.Core.dll", b"IL"),
                           ("alias", b"seed"), ("renamed", b"IL"), ("other", b"linux"),
                           ("extra", b"windows"), ("lib/Mono.Cecil.Pdb.dll", b"IL")):
            with self.subTest(name=name):
                self.package("linux", additional=[(name, data)])
                self.rejected("compiler|seed")


if __name__ == "__main__":
    unittest.main()
