from contextlib import redirect_stderr, redirect_stdout
from io import StringIO
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

import capture_project as cli


class CaptureProjectTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.app = self.root / "copied app" / "Example.csproj"
        self.app.parent.mkdir()
        self.app.touch()
        self.out = self.root / "captured"
        self.tool = self.root / "managed tool.dll"
        self.tool.touch()
        self.args = ["--project-copy", str(self.app), "--rid", "android-x64", str(self.out)]

    def commands(self, *extra):
        cwd, steps = cli.plan(cli.arguments([*self.args, *extra]))
        self.assertEqual(self.app.parent, cwd)
        return [cmd for _, cmd in steps]

    def test_mode_and_single_argument_paths(self):
        sdk = self.root / "sdk & tools"
        sdk.mkdir()
        restore, build, verify = self.commands("--sdk", str(sdk), "--jdk", str(sdk), "--ndk", str(sdk),
                                                "-p", "RestoreSources=local feed", "-p", "NuGetAudit=false")
        self.assertEqual(restore[:-1], build[:-1])
        self.assertEqual("-t:Restore", restore[-1])
        self.assertEqual("-t:WindAOTCaptureAndroid", build[-1])
        self.assertEqual(["dotnet", "msbuild", str(self.app)], build[:3])
        for arg in ("AndroidSdkDirectory", "AndroidNdkDirectory", "JavaSdkDirectory"):
            self.assertIn(f"-p:{arg}={sdk}", build)
        for arg in ("RuntimeIdentifier=android-x64", "RuntimeIdentifiers=android-x64",
                    "RestoreSources=local feed", "PublishAot=true", "AndroidEnableSdkDownload=false",
                    "AcceptAndroidSdkLicenses=false", "_AndroidTrimmableTypemapTrimJavaCode=false",
                    "_AndroidRunNativeCompileDependsOn=WriteIlcRspFileForCompilation",
                    "_ComputeFilesToPublishDependsOn=ComputeResolvedFilesToPublishList"):
            self.assertIn("-p:" + arg, build)
        self.assertEqual(sys.executable, verify[0])
        self.assertEqual("x86_64", verify[verify.index("--abi") + 1])
        self.assertEqual(str(self.app.parent / "obj/Release/net11.0-android/android-x64"), verify[-2])
        self.assertEqual(str(self.out), verify[-1])

    def test_explicit_runtime_pack_only_goes_to_windaot(self):
        pack = self.root / "runtime packs" / "11.0.1"
        pack.mkdir(parents=True)
        *capture, run = self.commands("--windaot", str(self.tool), "--check", "--runtime-pack", str(pack))
        self.assertEqual(["--runtime-pack", str(pack), "--check"], run[-3:])
        self.assertFalse(any(str(pack) in step for step in capture))
        with self.assertRaisesRegex(ValueError, "--runtime-pack requires --windaot"):
            self.commands("--runtime-pack", str(pack))

    def test_rids_and_managed_export_without_restore(self):
        export = self.root / "new project"
        for rid, abi in (("android-arm64", "arm64-v8a"), ("android-arm", "armeabi-v7a")):
            self.args[3] = rid
            build, verify, run = self.commands("--framework", "net11.0-android37.0", "--no-restore",
                                                "--windaot", str(self.tool), "--android-project", str(export))
            self.assertIn(f"-p:RuntimeIdentifiers={rid}", build)
            self.assertIn("-p:TargetFramework=net11.0-android37.0", build)
            self.assertIn(abi, verify)
            self.assertEqual(["dotnet", str(self.tool), "--android-sdk", str(self.out),
                              "--android-project", str(export)], run)

    def test_direct_executable_and_custom_intermediates(self):
        exe = self.root / "windaot"
        exe.touch()
        obj = self.root / "intermediates"
        _, _, verify, run = self.commands("--windaot", str(exe), "--check", "--obj", str(obj))
        self.assertEqual(str(obj), verify[-2])
        self.assertEqual([str(exe), "--android-sdk", str(self.out), "--check"], run)

    @patch("capture_project.subprocess.run")
    def test_reject_before_restore(self, run):
        for extra in (["--windaot", str(self.tool)], ["--check"], ["--sdk", str(self.root / "missing")],
                      ["--framework", "net11.0"], ["-p", "RuntimeIdentifier=android-arm"],
                      ["-p", "LaunchDependsOn=Install"], ["-p", "NuGetAudit=false;PublishAot=false"],
                      ["-p", "NuGetAudit=true", "-p", "nugetaudit=false"],
                      ["--windaot", str(self.tool), "--android-project", str(self.out / "export")],
                      ["--windaot", str(self.tool), "--android-project", str(self.app.parent / "export")]):
            with self.subTest(extra=extra), redirect_stderr(StringIO()):
                self.assertNotEqual(0, cli.main([*self.args, *extra]))
        self.out.mkdir()
        with redirect_stderr(StringIO()):
            self.assertNotEqual(0, cli.main(self.args))
            for rid in ("android-x86", "android-arm64"):
                with self.assertRaises(SystemExit):
                    cli.main([*self.args, "--rid", rid])
        run.assert_not_called()

    @patch("capture_project.subprocess.run")
    def test_fail_fast(self, run):
        run.return_value.returncode = 13
        with redirect_stdout(StringIO()), redirect_stderr(StringIO()) as errors:
            self.assertEqual(13, cli.main([*self.args, "--no-restore", "--windaot", str(self.tool), "--check"]))
        self.assertIn("SDK input generation failed", errors.getvalue())
        run.assert_called_once()
        self.assertIsInstance(run.call_args.args[0], list)
        self.assertFalse(run.call_args.kwargs.get("shell"))


if __name__ == "__main__":
    unittest.main()
