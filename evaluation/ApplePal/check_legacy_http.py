"""Check the actual Apple --portable-http archives, including dead-stripped objects."""
import argparse
import json
from pathlib import Path
import subprocess


def symbols(build, name):
    matches = list(build.rglob(name))
    if len(matches) != 1:
        raise RuntimeError(f"Expected one {name} in {build}, found {len(matches)}")
    output = subprocess.run(["xcrun", "nm", "-uj", matches[0]], text=True, capture_output=True, check=True)
    return {line.split("$")[0] for line in output.stdout.splitlines() if line.startswith("_")}


def check(project, build):
    manifest = json.loads((project / "windaot.json").read_bytes())
    if manifest["httpTransport"] != "portable":
        raise ValueError("Expected --portable-http")
    target = manifest["targetProfile"]
    rid = target["runtimeIdentifier"]
    os = rid.split("-")[0].removesuffix("simulator")
    minimum = tuple(map(int, target["minOS"].split("."))) + (0,)
    clock_floor = {"osx": (10, 12), "ios": (10, 0), "tvos": (10, 0), "watchos": (3, 0)}
    connect_floor = {"osx": (10, 11), "ios": (9, 0)}
    curl = symbols(build, "libcurl.a")
    if "_connect" not in curl:
        raise RuntimeError(f"{rid} lacks the ordinary connect path")
    if minimum < connect_floor.get(os, ()) and curl.intersection({"_connectx", "_disconnectx"}):
        raise RuntimeError(f"curl depends on connectx below the deployment floor for {rid}")
    archives = {"curl": curl, "nghttp2": symbols(build, "libdn2cpp_nghttp2.a")}
    if manifest["cryptoPolicy"]["nativeTls"] != "disabled":
        tls = symbols(build, "libdn2cpp_mbedtls.a")
        if "_SecRandomCopyBytes" not in tls:
            raise RuntimeError(f"{rid} TLS lacks Security entropy")
        archives["Mbed TLS"] = tls
    if minimum < clock_floor.get(os, ()):
        for name, imports in archives.items():
            if imports.intersection({"_clock_gettime", "_clock_gettime_nsec_np"}) or not {
                    "_mach_absolute_time", "_mach_timebase_info"} <= imports:
                raise RuntimeError(f"{name} lacks the legacy Mach clock on {rid}")
    print("PASS", rid, target["minOS"], ", ".join(archives))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("project", type=Path)
    parser.add_argument("build", type=Path)
    args = parser.parse_args()
    check(args.project, args.build)
