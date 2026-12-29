"""Generate window import fixtures once, then exercise the Android CLI without a device."""
import argparse
import csv
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import xml.etree.ElementTree as ET

HERE = Path(__file__).resolve().parent
WINDOW = "--android-window"
PERMISSION = "--android-permission"
PREFIX = "android.permission."
INTERNET = PREFIX + "INTERNET"
ABI = "x86_64"
COMMAND = "windaot_android_command"
SYMBOLS = ["windaot_android_poll_event", COMMAND, "windaot_android_present_rgba"]


def latest(directory):
    versions = [p for p in directory.glob("11.0.*") if p.name.split(".")[-1].isdigit()]
    if not versions:
        raise FileNotFoundError(f"Expected a .NET 11 SDK or reference pack under {directory}")
    return max(versions, key=lambda path: int(path.name.split(".")[-1]))


def generate(dotnet, cecil, inputs, log):
    # Use the installed SDK's Roslyn directly. No workload, MSBuild or package restore.
    csc = latest(dotnet.parent / "sdk") / "Roslyn/bincore/csc.dll"
    refs = latest(dotnet.parent / "packs/Microsoft.NETCore.App.Ref") / "ref/net11.0"
    with tempfile.TemporaryDirectory(dir=inputs.parent) as tmp, log.open("wb") as output:
        project = Path(tmp)
        shutil.copyfile(cecil, project / "Mono.Cecil.dll")
        (project / "Generate.runtimeconfig.json").write_text(json.dumps({"runtimeOptions": {
            "tfm": "net11.0", "framework": {"name": "Microsoft.NETCore.App", "version": "11.0.0"}}}))
        (project / "refs.rsp").write_text("".join(f'-r:"{f}"\n' for f in sorted(refs.glob("*.dll"))), encoding="utf-8")
        for cmd in ([csc, "-noconfig", "-nostdlib", "-nologo", "-parallel-", "-nullable:enable",
                     "-r:Mono.Cecil.dll", "@refs.rsp", "-out:Generate.dll", HERE / "Generate.cs"],
                    ["Generate.dll", inputs]):
            subprocess.run([dotnet, *cmd], cwd=project, stdout=output, stderr=subprocess.STDOUT,
                           check=True, timeout=120)


def check_project(project, permissions):
    main = project / "app/src/main"
    manifest = ET.parse(main / "AndroidManifest.xml")
    name = "{http://schemas.android.com/apk/res/android}name"
    activity, = manifest.findall("application/activity")
    declared = [node.get(name) for node in manifest.findall("uses-permission")]
    java = (main / "java/org/windaot/host/WindowActivity.java").read_text(encoding="utf-8")
    window = json.loads((project / "windaot.json").read_text(encoding="utf-8"))["window"]
    allowlist = re.search(r"\bPERMISSIONS\s*=\s*\{([^}]*)\}", java)
    if (activity.get(name) != "org.windaot.host.WindowActivity" or window["abiVersion"] != 1 or
            declared != permissions or window["permissions"] != permissions or not allowlist or
            json.loads("[" + allowlist[1] + "]") != permissions):
        raise RuntimeError("Window activity or permission declarations disagree")
    native = project / "native" / ABI
    if not (native / "AndroidWindow.cpp").is_file():
        raise RuntimeError("Missing native window host")
    # The C++ calls use compiler-generated aliases. Resolve their actual Android linker names.
    generated = native / "generated"
    header = (generated / "generated.h").read_text(encoding="utf-8")
    aliases = re.findall(r'\b(\w+)\([^()\n]*\) DN2CPP_PINVOKE_ASM\("(windaot_android_\w+)"\)', header)
    if sorted(symbol for _, symbol in aliases) != sorted(SYMBOLS):
        raise RuntimeError(f"Unexpected window symbol declarations {aliases}")
    code = "\n".join(p.read_text(encoding="utf-8") for p in generated.glob("generated*.cpp"))
    for alias, symbol in aliases:
        if not re.search(r"\b" + alias + r"\s*\(", code):
            raise RuntimeError(f"Missing generated call to {symbol}")


def run(args):
    dotnet = args.dotnet.resolve()
    tool = args.tool.resolve()
    command = [dotnet, tool] if tool.suffix.lower() == ".dll" else [tool]
    out = args.out.resolve()
    out.mkdir(parents=True)
    inputs = out / "inputs"
    generate(dotnet, args.cecil, inputs, out / "generate.log")
    android = ["--abi", ABI]
    if args.runtime_pack:
        android.extend(["--runtime-pack", args.runtime_pack.resolve()])
    check = ["--check", "--platform", "android", *android]
    count = 0

    def invoke(label, case, flags, reject=(), assembly="Probe.dll"):
        nonlocal count
        app = [inputs / case / assembly] if case else []
        cmd = [*command, *app, "--jobs", "1", "--invariant-globalization", "true", *flags]
        p = subprocess.run(cmd, cwd=out, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=180)
        log = out / (label + ".log")
        log.write_bytes(p.stdout)
        text = p.stdout.decode("utf-8", errors="replace")
        if p.returncode != (2 if reject else 0) or not all(term in text for term in reject):
            raise RuntimeError(f"{label} exited {p.returncode}, expected {reject or 'success'}. See {log}")
        count += 1

    def inspect(label, case, flags, kind, owner, symbols, caller="Probe", desktop=False):
        report = out / label
        invoke(label, case, [*flags, "--report", report])
        summary = json.loads((report / "summary.json").read_text(encoding="utf-8"))
        host = "windows" if os.name == "nt" else "linux"
        if (not summary["passedStaticAnalysis"] or not summary["ilDiet"] or
                summary["platform"] != (host if desktop else "android") or
                not desktop and summary["targetProfile"]["abi"] != ABI):
            raise RuntimeError(f"{label} used an unexpected target or analysis path")
        with (report / "s0-boundaries.tsv").open(encoding="utf-8-sig", newline="") as stream:
            actual = {(r["kind"], r["owner"], r["member"], r["callerAssembly"])
                      for r in csv.DictReader(stream, delimiter="\t") if r["member"].startswith("windaot_android_")}
        if actual != {(kind, owner, symbol, caller) for symbol in symbols}:
            raise RuntimeError(f"{label} unexpected native imports {actual}")

    # These diagnostics must come from import validation, including references outside the entry DLL.
    invalid = json.loads((inputs / "invalid.json").read_text())
    for case, symbol in invalid.items():
        invoke(case, case, [*check, WINDOW], (WINDOW, symbol))
    invoke("disabled", "single", check, (WINDOW, COMMAND))
    invoke("disabled-library", "library", check, (WINDOW, SYMBOLS[0], "Bridge.dll"))
    invoke("entry-required", "library", [*check, WINDOW], ("entry point",), "Bridge.dll")
    invoke("not-android", "single", [WINDOW, "--check", "--platform", "windows"], (WINDOW,))
    invoke("activity", None, [WINDOW, "--check", "--android-activity", inputs], (WINDOW,))
    invoke("not-project", "single", [WINDOW, "--output", out / "not-project", *android], (WINDOW,))
    invoke("api23", "single", [*check, WINDOW, "--min-os", "23"], (WINDOW,))
    invoke("sdk29", "single", [WINDOW, "--android-project", out / "sdk29", *android,
                               "--compile-sdk", "29"], (WINDOW,))
    invoke("no-window", "single", [*check, PERMISSION, INTERNET], (PERMISSION,))
    invoke("duplicate", "single", [*check, WINDOW, PERMISSION, INTERNET, PERMISSION, INTERNET], (PERMISSION,))
    longest = PREFIX + "A" * (255 - len(PREFIX))
    for label, permission in {
        "empty-name": PREFIX, "namespace": "app.permission.INTERNET", "lowercase": PREFIX + "Wifi",
        "unicode": PREFIX + "A\u00c9", "extra-dot": PREFIX + "A.B", "newline": INTERNET + "\n",
        "too-long": longest + "A"
    }.items():
        invoke(label, "single", [*check, WINDOW, PERMISSION, permission], (PERMISSION,))

    inspect("single", "single", ["--check", *android, WINDOW, PERMISSION, longest],
            "native-direct", "__Internal", [COMMAND])
    inspect("library", "library", [*check, WINDOW], "native-direct", "__Internal", SYMBOLS, "Bridge")
    inspect("ordinary", "ordinary", [*check, WINDOW], "native-lazy", "other", [COMMAND])
    inspect("near-name", "near-name", [*check, WINDOW], "native-lazy", "__Internal", [COMMAND + "_other"])
    inspect("desktop", "single", ["--check"], "native-lazy", "__Internal", [COMMAND], desktop=True)

    if not args.check_only:
        project = out / "project"
        permissions = [INTERNET, PREFIX + "ACCESS_NETWORK_STATE"]
        flags = [WINDOW, "--android-project", project, *android, "--min-os", "24", "--compile-sdk", "30"]
        for permission in permissions:
            flags.extend([PERMISSION, permission])
        invoke("project", "library", flags)
        check_project(project, permissions)
    print(f"PASS {count} Android window ABI checks")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tool", type=Path, required=True, help="WindAOT executable or windaot.dll")
    parser.add_argument("--out", type=Path, required=True, help="New directory for inputs, reports and logs")
    parser.add_argument("--dotnet", type=Path, default=Path(shutil.which("dotnet") or "dotnet"))
    cache = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget/packages"))
    parser.add_argument("--cecil", type=Path, default=cache / "mono.cecil/0.11.6/lib/netstandard2.0/Mono.Cecil.dll")
    parser.add_argument("--runtime-pack", type=Path, help="Optional Android x64 implementation pack")
    parser.add_argument("--check-only", action="store_true", help="Skip successful project generation")
    run(parser.parse_args())
