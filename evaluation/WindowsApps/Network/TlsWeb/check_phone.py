"""Check the same TlsWeb input with both Phone socket providers, without deployment."""
import argparse
import json
from pathlib import Path
import re
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from evidence import image_record, load, require


def inspect(folder, provider):
    cfg = load(folder / "windaot.json")
    require(cfg["app"] == "TlsWeb" and cfg["windowsPackage"]["internetClient"] and
            cfg.get("windowsSocketProvider", "winsock") == provider and
            cfg["cryptoPolicy"]["sslStreamPal"] == "mbedtls", "Wrong probe or configuration")
    row = image_record(folder, False)
    require(row["model"] in ("phone80", "phone81"), "Expected a Phone XAP or AppX")
    image = load(folder / ("build-" + row["arch"]) / "package.json")["image"]
    imports = {k.lower(): v for k, v in image["imports"].items()}
    symbols = {name for names in imports.values() for name in names}
    require(not symbols.intersection({"SetFileCompletionNotificationModes", "CreateThreadpoolIo",
                                      "StartThreadpoolIo", "CancelThreadpoolIo", "CloseThreadpoolIo"}),
            "Forbidden completion import")
    # Small methods such as SafeHandle.ReleaseHandle can be emitted inline.
    # Match calls, excluding declarations and linker alternatenames.
    generated = folder / "generated"
    found = b"\n".join(p.read_bytes() for p in [generated / "generated.h", *generated.glob("*.cpp")])
    calls = set(re.findall(rb"(?m)^ +(?:\w+ = )?dn2cpp_pinvoke_windaot_tcp_([a-z]+)_\w+\(", found))
    if provider == "winsock":
        require("ws2_32.dll" in imports and not calls,
                "Expected the default Winsock route")
        require(found.count(b"Windows Phone 8.x apps do not expose Windows thread-pool I/O") == 2,
                "Both retained completion calls must explicitly refuse the operation")
    else:
        required = {b"create", b"connect", b"read", b"write", b"close", b"free", b"begin", b"end", b"cancel"}
        require("ws2_32.dll" not in imports and required <= calls,
                f"Incomplete StreamSocket route, missing {required - calls}")
    return row


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for provider in ("winsock", "streamsocket"):
        parser.add_argument("--" + provider, type=Path, nargs="+", required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    groups = {}
    for provider in ("winsock", "streamsocket"):
        rows = [inspect(folder, provider) for folder in getattr(args, provider)]
        keys = {(r["model"], r["arch"], r["inputSha256"]) for r in rows}
        require(len(keys) == len(rows), "Duplicate Phone export")
        groups[provider] = keys
    require(groups["winsock"] == groups["streamsocket"], "Mismatched targets or IL inputs")
    rows.sort(key=lambda r: (r["model"], r["arch"]))
    args.out.write_text(json.dumps({"windaot": rows}, indent=2) + "\n", encoding="utf8", newline="\n")
    print(len(rows), "pairs of Phone exports checked")


if __name__ == "__main__":
    main()
