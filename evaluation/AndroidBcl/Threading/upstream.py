"""Stage pinned dotnet/runtime tests with real xUnit assertions and run them on CoreCLR."""
import argparse
from io import BytesIO
import json
from pathlib import Path
import shutil
import subprocess
import sys
from urllib.request import urlopen
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
sys.path.insert(0, str(ROOT / "evaluation/BclTests"))
from pilot import MANIFEST, checked

REVISION = "ee358105ac01d75539f3b08a5afd8230664af4ff"
SOURCE = "src/libraries/System.Threading/tests/"
# Complete cancellation test files. Drop only the multithreading discovery attribute.
CONDITION = b"    [ConditionalClass(typeof(PlatformDetection), nameof(PlatformDetection.IsMultithreadingSupported))]\n"
CANCELLATION = {
    "BarrierCancellationTests": "fdce135a139500ca9612a3f7a0e509cdb12dbaac86889e5c0760d17f8ef60cba",
    "CountdownEventCancellationTests": "36d3bf2bdb87f61266a2e5bf733408d9fc3e605bcea6048cab0f493a1ea46709",
    "ManualResetEventSlimCancellationTests": "e6ae71dbb58c22741845be0c4eabe6abb336c35b64cd2f060607df5bc8100037",
    "SemaphoreSlimCancellationTests": "057e6df41a75390debaefa0e83434dfb173cc883b3acd43ee53868aca1497ae5",
}
# Complete header and leading unconditional Facts, through the indicated line inclusive.
PREFIX = {
    "AsyncLocalTests": (70, "eca56f72126ce06d06faee4a06c494328b20c07bfab5169cf141de031e8983c8"),
    "AutoResetEventTests": (41, "243f544e267c70f8dfc3054b914361b1bed1780226210aefedd54702d179c10b"),
    "ManualResetEventTests": (41, "f60ed7aaa45d905f61531eda7ed9cac540088aa361377af9a4beb2e37dbff066"),
}


def inputs(base, path, url, digest, download):
    if base is not None:
        blob = (base / path).read_bytes()
    elif download:
        with urlopen(url, timeout=40) as reply:
            blob = reply.read()
    else:
        raise ValueError(f"Missing local input {path}. Specify --source and --packages or --download.")
    return checked(blob, digest, path)


def entries():
    for cls in ("BarrierCancellationTests", "CountdownEventCancellationTests",
                "ManualResetEventCancellationTests", "SemaphoreSlimCancellationTests"):
        prefix = cls if cls == "BarrierCancellationTests" else ""
        for method in ("CancelBeforeWait", "CancelAfterWait"):
            yield f"{cls}.{prefix}{method}()"
    yield "BarrierCancellationTests.BarrierCancellationTestsCancelAfterWait_Negative()"
    for flag in ("false", "true"):
        yield f"SemaphoreSlimCancellationTests.Cancel_WaitAsync_ContinuationInvokedAsynchronously({flag}).GetAwaiter().GetResult()"
    for method in ("ValueProperty", "CaptureAndRestore", "CaptureAndRestoreEmptyContext"):
        yield f"AsyncLocalTests.{method}().GetAwaiter().GetResult()"
    for cls in ("AutoResetEventTests", "ManualResetEventTests"):
        for method in ("ConstructorAndDisposeTest", "SetAndResetTest"):
            yield f"new {cls}().{method}()"


def stage(args):
    lock = json.loads((ROOT / "src/WindAOT/Targets/net11.0.lock.json").read_text(encoding="utf-8"))
    if lock["runtimeCommit"] != REVISION or MANIFEST["revision"] != REVISION:
        raise ValueError("Recheck the selected tests against the current runtime and BCL pilot revision.")
    src = args.out / "src"
    tests, deps = src / "Official", src / "deps"
    args.out.mkdir(parents=True)
    tests.mkdir(parents=True)
    deps.mkdir()
    for path in ("Threading.csproj", "Program.cs"):
        shutil.copyfile(HERE / path, src / path)
    for item in MANIFEST["packages"]:
        data = inputs(args.packages, item["name"], item["url"], item["sha256"], args.download)
        with ZipFile(BytesIO(data)) as package:
            entry = item["entry"]
            (deps / Path(entry).name).write_bytes(package.read(entry))
    for name in [*CANCELLATION, *PREFIX]:
        path = SOURCE + name + ".cs"
        url = f"https://raw.githubusercontent.com/dotnet/runtime/{REVISION}/{path}"
        digest = CANCELLATION[name] if name in CANCELLATION else PREFIX[name][1]
        data = inputs(args.source, path, url, digest, args.download)
        if name in CANCELLATION:
            if data.count(CONDITION) != 1:
                raise ValueError(f"Unexpected class condition in {name}")
            data = data.replace(CONDITION, b"")
        else:
            data = b"".join(data.splitlines(keepends=True)[:PREFIX[name][0]]) + b"    }\n}\n"
        (tests / (name + ".cs")).write_bytes(data)

    calls = ["using System.Threading.Tests;", "internal static partial class Program", "{",
             "    private static void Official()", "    {"]
    ids = []
    for entry in entries():
        name = entry.removeprefix("new ").replace("()", "").split(".GetAwaiter")[0]
        ids.append(name)
        calls.append(f'        Check("{name}", () => {entry});')
    (tests / "Calls.cs").write_text("\n".join([*calls, "    }", "}", ""]), encoding="utf-8")
    return [*ids, "Monitor", "Exception", "Import", "Reflection", "Dynamic"]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True, help="New scratch directory")
    parser.add_argument("--download", action="store_true", help="Download missing input groups from pinned URLs")
    parser.add_argument("--source", type=Path, help="Pinned runtime source tree, LF line endings")
    parser.add_argument("--packages", type=Path, help="Directory of nupkg files from BclTests/pilot.json")
    args = parser.parse_args()
    args.out = args.out.resolve()
    ids = stage(args)
    (args.out / "cases.txt").write_text("\n".join(ids) + "\n", encoding="utf-8")
    il = args.out / "il"
    subprocess.run(["dotnet", "build", args.out / "src/Threading.csproj", "-c", "Release",
                    "--artifacts-path", args.out / "obj", "-o", il, "-p:NuGetAudit=false",
                    f"-p:RestoreSources={args.out}", "-v:q"], check=True)
    run = subprocess.run(["dotnet", "exec", "--fx-version", "11.0.1", il / "Threading.dll"],
                         capture_output=True, text=True, timeout=90)
    print(run.stdout, end="")
    print(run.stderr, file=sys.stderr, end="")
    lines = run.stdout.splitlines()
    if run.returncode or any(lines.count("PASS " + case) != 1 for case in [*ids, f"Threading {len(ids)}"]):
        raise RuntimeError("Host run incomplete or failed")


if __name__ == "__main__":
    main()
