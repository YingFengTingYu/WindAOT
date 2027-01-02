"""Run an ELF-checked AndroidLauncher probe. Only for a disposable test device."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import shlex
import subprocess
import sys
import uuid


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def checked(image, report):
    item = json.loads(report.read_text(encoding="utf-8"))
    if item["passed"] is not True or item["sha256"] != digest(image):
        raise ValueError(f"Image failed preflight or changed after verification: {image.name}")
    return item


def execute(args):
    app = checked(args.image, args.imports)
    host = checked(args.launcher, args.launcher_imports)
    if host["abi"] != app["abi"] or host.get("bundled"):
        raise ValueError("Use a standalone launcher for the same ABI")
    pals = {path.name: path for path in args.pal}
    bundled = {key: value["sha256"] for key, value in app.get("bundled", {}).items()}
    if len(pals) != len(args.pal) or {name: digest(path) for name, path in pals.items()} != bundled:
        raise ValueError("Supply exactly the bundled libraries in the import report")
    if not all(re.fullmatch(r"libSystem\.[A-Za-z0-9.]+\.so", name) for name in pals):
        raise ValueError("Only System PALs are supported")
    if args.out.exists() or not args.out.parent.is_dir() or not args.expect.strip():
        raise ValueError("Choose a new receipt path and a nonempty success marker")

    def adb(*command, check=True, timeout=90):
        return subprocess.run([args.adb, "-s", args.serial, *command], stdout=subprocess.PIPE,
                              stderr=subprocess.PIPE, check=check, timeout=timeout)

    def shell(command):
        return adb("shell", command).stdout.decode("utf-8").strip()

    abi = shell("getprop ro.product.cpu.abi")
    api = int(shell("getprop ro.build.version.sdk"))
    if abi != app["abi"] or api < max(app["api"], host["api"]):
        raise ValueError(f"Device ABI/API mismatch: {abi} API {api}")
    fingerprint = shell("getprop ro.build.fingerprint")
    pagesize = shell("getconf PAGESIZE 2>/dev/null || echo unknown")
    token = uuid.uuid4().hex
    work = "/data/local/tmp/wa-bcl-" + token
    files = {"launcher": args.launcher, "libwindaot_app.so": args.image, **pals}
    # API 19 shell protocol does not return the remote status. Require an
    # explicit per-run marker even if the adb client itself returns zero.
    prefix = "LD_LIBRARY_PATH=. " if pals else ""
    run = "./launcher ./libwindaot_app.so " + shlex.join(args.arguments)
    if shell("command -v timeout 2>/dev/null || echo missing").startswith("/"):
        run = "timeout -s KILL 65 " + run
    command = (f"cd {work} && chmod 700 ./launcher && {prefix}{run}\n"
               f"rc=$?; printf '\\n{token}=%d\\n' \"$rc\"")
    if shell(f"mkdir {work} && echo {token}") != token:
        raise RuntimeError("Failed to create a unique staging directory")
    try:
        for name, local in files.items():
            adb("push", local, f"{work}/{name}")
        result = adb("shell", command, check=False)
        output = result.stdout.decode("utf-8", errors="replace").replace("\r", "")
        stderr = result.stderr.decode("utf-8", errors="replace").replace("\r", "")
        match = re.search(f"\\n{token}=([0-9]+)\\n?\\Z", output)
        rc = int(match[1]) if match else None
        if match:
            output = output[:match.start()]
    finally:
        # Never remove files outside the explicit staging list. Unexpected
        # leftovers are a failed cleanup and should be investigated.
        names = shlex.join(["./" + key for key in files])
        if shell(f"cd {work} && rm -f {names} && cd .. && rmdir {work} && echo {token}") != token:
            raise RuntimeError(f"Inspect the probe directory: {work}")
    passed = result.returncode == 0 and rc == 0 and args.expect in output
    receipt = dict(model="adb shell", abi=abi, api=api, system=fingerprint,
                   pagesize=int(pagesize) if pagesize.isdigit() else None, args=args.arguments,
                   library=app["sha256"], launcher=host["sha256"], bundled=bundled,
                   exitCode=rc, adbExitCode=result.returncode, stdout=output, stderr=stderr, passed=passed)
    with args.out.open("x", encoding="utf-8", newline="\n") as file:
        json.dump(receipt, file, ensure_ascii=False, indent=2)
        file.write("\n")
    print(output, end="")
    if stderr:
        print(stderr, file=sys.stderr)
    return 0 if passed else 1


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--serial", required=True)
    parser.add_argument("--adb", default="adb")
    for name in ("image", "imports", "launcher", "launcher-imports", "out"):
        parser.add_argument("--" + name, type=Path, required=True)
    parser.add_argument("--pal", type=Path, action="append", default=[])
    parser.add_argument("--expect", required=True)
    parser.add_argument("arguments", nargs="*")
    sys.exit(execute(parser.parse_args()))
