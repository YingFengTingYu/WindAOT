"""Check the WindAOT runtime directive input contract against the companion IL."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory


def main():
    ap = argparse.ArgumentParser()
    for key in ("tool", "runtime-pack", "il", "project"):
        ap.add_argument("--" + key, type=Path, required=True)
    args = ap.parse_args()
    original = Path(__file__).with_name("rd.xml").read_bytes()
    manifest = json.loads((args.project / "windaot.json").read_bytes())
    expected = dict(name="rd.xml", sha256=sha256(original).hexdigest(), assemblies=1, types=3, methods=4)
    if manifest.get("runtimeDirectives") != [expected]:
        raise RuntimeError("Unexpected directive manifest")
    print("PASS input hash and counts")
    cases = [
        ("unknown directive", '<Method Name="Pick">', '<Method Name="Pick"><Unsupported/>', "unsupported Method directive"),
        ("unsupported degree", 'Dynamic="Required All"', 'Dynamic="Optional"', "unsupported Dynamic"),
        ("unsupported marshalling", 'Dynamic="Required All"', 'MarshalStructure="Required All"', "MarshalStructure"),
        ("wrong assembly", 'Name="DirectiveRoots"', 'Name="MissingLibrary"', "MissingLibrary"),
        ("missing target", 'Name="Echo"', 'Name="NoSuchMethod"', "NoSuchMethod"),
        ("wrong arity", '<GenericArgument Name="Program+Nested[]" />', '', "Describe"),
        ("wrong overload", '<Parameter Name="System.String, System.Runtime" />',
         '<Parameter Name="System.Double, System.Runtime" />', "Pick"),
        ("unknown owner", 'Name="Calls"', 'Name="MissingOwner"', "MissingOwner"),
    ]
    with TemporaryDirectory(prefix="windaot-rd-") as scratch:
        xml = Path(scratch) / "test.xml"
        output = Path(scratch) / "output"
        for label, before, after, message in cases:
            data = original.decode("utf-8").replace(before, after, 1)
            if data == original.decode("utf-8"):
                raise RuntimeError("Stale test input " + label)
            xml.write_text(data, encoding="utf-8")
            run = subprocess.run([args.tool, args.il, "--platform", "windows", "--target", "x64",
                                  "--runtime-pack", args.runtime_pack, "--rdxml", xml, "--no-ildiet",
                                  "-o", output], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=120)
            if run.returncode != 2 or message.encode() not in run.stdout or output.exists():
                raise RuntimeError(f"{label} exited {run.returncode} {run.stdout[-700:]!r}")
            print("PASS", label)


if __name__ == "__main__":
    main()
