"""Check the library boundary without linking a C++ program. Needs a .NET 11 SDK."""
import argparse
from pathlib import Path
import subprocess
import tempfile


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tool", type=Path)
    parser.add_argument("sdk", type=Path, help="dotnet/sdk/11.0.xxx directory")
    parser.add_argument("refs", type=Path, help="Microsoft.NETCore.App.Ref/11.0.x/ref/net11.0 directory")
    args = parser.parse_args()
    compiler = args.sdk / "Roslyn/bincore/csc.dll"
    tool = (["dotnet"] if args.tool.suffix == ".dll" else []) + [str(args.tool.resolve())]
    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)

        def sample(name, methods):
            source = root / f"{name}.cs"
            image = root / f"{name}.dll"
            source.write_text("using System.Runtime.InteropServices;\n"
                              "public static class Api {\n" + methods + "\n}\n", encoding="utf-8")
            subprocess.run(["dotnet", compiler, "-nologo", "-target:library", "-unsafe", "-out:" + str(image),
                            "-r:" + str(args.refs / "System.Runtime.dll"),
                            "-r:" + str(args.refs / "System.Runtime.InteropServices.dll"), source], check=True)
            return image

        def check(image, *extra, error=None):
            args = [*tool, str(image), "--android-library", "game", "--abi", "x86_64", "--check", *extra]
            run = subprocess.run(args, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                 text=True, encoding="utf-8", errors="replace")
            if error is None:
                if run.returncode or "PASS static analysis" not in run.stdout:
                    raise RuntimeError(run.stdout)
            elif run.returncode not in (1, 2) or error not in run.stdout:
                raise RuntimeError(f"Expected {error} in {run.stdout}")

        def export(symbol, method="Call", value="int"):
            return f'[UnmanagedCallersOnly(EntryPoint="{symbol}")] public static {value} {method}({value} p) => p;\n'

        valid = sample("Valid", export("game_event") + export("class", "Other", "nint"))
        check(valid)
        for invalid in (["--platform", "windows"], ["--android-window"], ["--application-id", "com.example"],
                        ["--target-sdk", "36"], ["--android-argument", "one"], ["--android-activity", "unused"]):
            check(valid, *invalid, error="--android-library requires")
        check(sample("None", "[UnmanagedCallersOnly] public static void Run() {}"), error="requires a named")
        check(sample("Reserved", export("windaot_runtime_init")), error="reserved Android export")
        check(sample("Invalid", export("name;other")), error="reserved Android export")
        check(sample("Duplicate", export("api") + export("api", "Other")), error="exported by both")
        check(sample("NonBlittable", export("api", value="bool")), error="blittable unmanaged signature")
    print("PASS Android library exports and incompatible options")


if __name__ == "__main__":
    main()
