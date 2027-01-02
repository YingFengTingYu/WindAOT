"""Check macOS arm64 static --portable-http exports with the default macOS 14 PAL."""

import argparse
import os
from pathlib import Path
import subprocess
import tempfile


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("system", type=Path, help="bin directory for --tls-provider system")
    parser.add_argument("disabled", type=Path, help="bin directory for --tls-provider disabled")
    parser.add_argument("fixtures", type=Path, help="path to Fixtures.dll")
    args = parser.parse_args()
    here = Path(__file__).resolve().parent
    with tempfile.TemporaryDirectory() as tmp:
        for mode, folder, count in (("system", args.system, 1), ("disabled", args.disabled, 0)):
            rsp = folder / "libHttpLibrary.rsp"
            flags = rsp.read_text().splitlines()
            for framework, expected in (("Security", count), ("SystemConfiguration", 1)):
                if flags.count(f"-framework {framework}") != expected:
                    raise SystemExit(f"Expected {expected} {framework} entries in {rsp}")
            host = Path(tmp) / mode
            subprocess.run(["xcrun", "--sdk", "macosx", "clang++", "-arch", "arm64",
                            "-mmacosx-version-min=14.0", "-std=c++11", here / "Host.cpp",
                            folder / "libHttpLibrary.a", f"@{rsp}", "-o", host], check=True)
            print(f"PASS {mode} static host, Security entries={count}", flush=True)
        for gc in ("0", "1"):
            print(f"DN2CPP_GC_INCREMENTAL={gc}", flush=True)
            env = dict(os.environ, DN2CPP_GC_INCREMENTAL=gc, DN2CPP_GC_STATS="1")
            subprocess.run(["node", here.parents[1] / "ApplePal/check_curl.cjs",
                            args.fixtures, Path(tmp) / "system", "--http2"], env=env, check=True)


if __name__ == "__main__":
    main()
