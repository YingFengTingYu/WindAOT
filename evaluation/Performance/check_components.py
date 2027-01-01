"""Check optional native libraries with a disposable WindPerf export."""
import argparse
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory


LIBS = {"CURL": "libcurl_object", "ZLIB": "dn2cpp_zlib",
        "BROTLI": "dn2cpp_brotli", "ZSTD": "dn2cpp_zstd"}


def check(project, build, expected, *options):
    if options:
        command = ["cmake", "-S", project, "-B", build, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release",
                   "-DWINDAOT_BUILD_ARCH=x64", *options]
    else:
        # Requesting help triggers the normal Ninja regeneration checks.
        command = ["cmake", "--build", build, "--target", "help"]
    subprocess.run(command, stdout=subprocess.DEVNULL, check=True)
    graph = (build / "build.ninja").read_text(encoding="utf8")
    found = {name for name, target in LIBS.items() if f"cmake_object_order_depends_target_{target}:" in graph}
    if found != set(expected):
        raise ValueError(f"Expected {sorted(expected)}, found {sorted(found)}")
    print(build.name, sorted(found))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tool", type=Path)
    parser.add_argument("il", type=Path, help="Frozen WindPerf.dll without native library requirements")
    args = parser.parse_args()
    with TemporaryDirectory() as directory:
        root = Path(directory)
        project, build, forced = root / "project", root / "auto", root / "explicit"
        subprocess.run(["dotnet", args.tool, args.il, "--platform", "windows", "--target", "x64",
                        "-o", project], check=True)
        marker = project / "generated/generated-unused-libraries.txt"
        original = marker.read_bytes()
        if set(original.decode("utf8").splitlines()) != set(LIBS):
            raise ValueError("The test requires a closed application with all four components unused")
        check(project, build, [], "-DDN2CPP_GC_BACKEND=unity")
        check(project, forced, LIBS, *(f"-DDN2CPP_USE_{lib}=ON" for lib in LIBS))
        marker.write_text("CURL\nBROTLI\nZSTD\n", encoding="utf8")
        check(project, build, ["ZLIB"])
        check(project, forced, LIBS)
        marker.unlink()
        check(project, build, LIBS)
        marker.write_bytes(original)
        check(project, build, [])
        check(project, forced, [], *(f"-DDN2CPP_USE_{lib}=AUTO" for lib in LIBS))
        check(project, build, LIBS, "-DDN2CPP_APP_LINK_LIBS=kernel32.lib")
        check(project, build, LIBS.keys() - {"CURL"}, "-DDN2CPP_USE_CURL=OFF")
        check(project, build, LIBS, "-DDN2CPP_APP_LINK_LIBS=", "-DDN2CPP_APP_LINK_FLAGS=/DEBUG",
              "-DDN2CPP_USE_CURL=AUTO")
        check(project, build, [], "-DDN2CPP_APP_LINK_FLAGS=")
        # A native link input on the very first configure must not turn
        # the conservative defaults into permanent explicit opt-ins.
        linked = root / "linked-first"
        check(project, linked, LIBS, "-DDN2CPP_APP_LINK_LIBS=kernel32.lib")
        check(project, linked, [], "-DDN2CPP_APP_LINK_LIBS=")
        assets = marker.with_name("native-assets.txt")
        assets.write_text("", encoding="utf8")
        check(project, linked, LIBS)
        assets.unlink()
        check(project, linked, [])


if __name__ == "__main__":
    main()
