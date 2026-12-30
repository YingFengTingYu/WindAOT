"""Run the WindAOT CLI's SDK import rejection tests on a private capture copy."""
import argparse
import copy
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile


def verify(tool, source, temporary=None):
    command = ["dotnet", str(tool)] if tool.suffix.lower() == ".dll" else [str(tool)]
    with tempfile.TemporaryDirectory(prefix="sdk-input-", dir=temporary) as tmp:
        root = Path(tmp) / "capture"
        shutil.copytree(source, root)
        metadata = root / "capture.json"
        inventory = root / "SHA256SUMS"
        base = json.loads(metadata.read_bytes())
        if base["source"] != "sdk" or "nativeLink" not in base:
            raise ValueError("Supply a verified live SDK capture")
        lines = inventory.read_text(encoding="utf-8").splitlines()
        others = [line for line in lines if not line.endswith("  capture.json")]
        if len(others) != len(lines) - 1:
            raise ValueError("Expected one capture.json record")

        def expect(case, message, modify, *, checksum=True):
            data = copy.deepcopy(base)
            modify(data)
            payload = json.dumps(data, indent=2).encode("utf-8")
            metadata.write_bytes(payload)
            digest = hashlib.sha256(payload).hexdigest() if checksum else "0" * 64
            inventory.write_text("\n".join([digest + "  capture.json", *others]) + "\n", encoding="utf-8")
            proc = subprocess.run([*command, "--android-sdk", str(root), "--check"],
                                  stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace",
                                  timeout=60, check=False)
            if not proc.returncode or message not in proc.stdout:
                raise ValueError(f"{case} failed with exit {proc.returncode}\n{proc.stdout[-600:]}")
            print("PASS", case)

        expect("checksum", "changed file capture.json", lambda d: None, checksum=False)
        expect("RID", "mismatched SDK RID and ABI", lambda d: d.update(rid="android-x86"))
        expect("runtime RID", "SDK runtime properties disagree",
               lambda d: d["runtimeKnobs"].update(RUNTIME_IDENTIFIER="android-x86"))
        expect("host", "expected the SDK's NativeAOT host",
               lambda d: d["features"].update({"Microsoft.Android.Runtime.RuntimeFeature.TrimmableTypeMap": "false"}))
        expect("initializer", "unsupported NativeAOT initializer",
               lambda d: d["initAssemblies"].append("UnknownInitializer"))
        expect("hidden export", "unsupported hidden application export assembly",
               lambda d: d["hiddenUnmanagedEntrypoints"].append(d["assembly"]))
        expect("native API", "wrong SDK native profile",
               lambda d: d["nativeLink"].update(nativeApi=d["minSdk"] + 1))
        expect("missing direct import", "missing SDK native import policy",
               lambda d: d["directPInvokes"].remove("System.Security.Cryptography.Native.Android"))
        expect("missing archive", "missing SDK native archive",
               lambda d: d["nativeLink"]["archives"].pop())
        expect("duplicate archive", "duplicate native link input",
               lambda d: d["nativeLink"]["archives"].append(d["nativeLink"]["archives"][0]))
        expect("stale published library", "duplicate APK library",
               lambda d: d["nativeLibraries"].append("nativeLibraries/0/" + d["soname"]))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tool", type=Path)
    parser.add_argument("capture", type=Path)
    parser.add_argument("--temp-dir", type=Path)
    args = parser.parse_args()
    verify(args.tool.resolve(strict=True), args.capture.resolve(strict=True), args.temp_dir)
