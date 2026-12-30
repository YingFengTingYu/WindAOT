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
            entries[3] = ("WindAOT.targets", b"stale")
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

    def test_linux_installation_requires_notices_even_for_managed_tool(self):
        package = self.area / "sdk"
        for name in (*package_check.SDK_FILES, "windaot.dll"):
            path = package / name
            path.parent.mkdir(exist_ok=True, parents=True)
            path.write_bytes(b"data")

        def verify():
            manifest = package / "SHA256SUMS"
            lines = [f"{sha(f.read_bytes())}  {f.relative_to(package).as_posix()}\n"
                     for f in package.rglob("*") if f.is_file() and f != manifest]
            manifest.write_bytes("".join(lines).encode())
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
