"""Compare the managed DLL and native EXE on Windows without changing the code page."""

import json
import subprocess
import sys


def capture(command, mode, flags):
    run = subprocess.run([*command, mode, "--binary"], creationflags=flags,
                         capture_output=True, check=True, timeout=30)
    return run.stdout, run.stderr


def main(managed, native, expectation="--expect-windows"):
    if expectation not in ("--expect-windows", "--expect-compact"):
        raise SystemExit("Use --expect-windows or --expect-compact")
    raw = b"\xff\x00\x80\n"
    text = "中文 café \U0001f600\r\n".encode("utf-8")
    expected = (b"out " + text + b"trace " + text + raw, b"err " + text + raw)
    compact = (b"65001\r\nConsole.WriteLine " + text + b"Console.Out " + text + b"trace " + text + raw,
               b"Console.Error " + text + raw)
    for label, flags in [("inherited", 0), ("no-window", subprocess.CREATE_NO_WINDOW)]:
        for mode in ["--default", "--utf8"]:
            reference = capture(["dotnet", managed], mode, flags)
            actual = capture([native], mode, flags)
            pages = ([int(data.partition(b"\n")[0]) for data in (reference[0], actual[0])]
                     if mode == "--default" else None)
            print(json.dumps(dict(process=label, mode=mode,
                                  managed_native_codepages=pages,
                                  stdout_equal=reference[0] == actual[0],
                                  stderr_equal=reference[1] == actual[1],
                                  managed=[data.hex() for data in reference],
                                  native=[data.hex() for data in actual])))
            if not all(data.endswith(raw) for data in reference + actual):
                raise SystemExit("The binary suffix changed")
            if mode == "--default" and actual != (compact if expectation == "--expect-compact" else reference):
                raise SystemExit("Default console encoding mismatch")
            if mode == "--utf8" and not (reference == actual == expected):
                raise SystemExit("Explicit UTF-8 mismatch")


if __name__ == "__main__":
    main(*sys.argv[1:])
