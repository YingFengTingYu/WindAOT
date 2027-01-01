"""Configure-only regression for explicit DN2CPP_RUNTIME_EXPORT imports."""

import argparse
from pathlib import Path
import shutil
import subprocess


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True, help="New scratch directory")
    out = parser.parse_args().out.resolve()
    runtime = Path(__file__).resolve().parents[1] / "runtime"
    if runtime in out.parents:
        parser.error("--out must be outside the runtime source tree")
    out.mkdir(parents=True)
    producer = out / "producer"
    consumer = out / "application copy"
    for tree in (producer, consumer):
        shutil.copytree(runtime / "cmake", tree / "runtime/cmake")
        shutil.copy(runtime / "CMakeLists.txt", tree / "runtime")
        (tree / "third_party").mkdir()
    shutil.copytree(runtime / "core", producer / "runtime/core")
    (consumer / "runtime/core").mkdir()
    app = consumer / "generated"
    app.mkdir()
    (app / "generated.cpp").write_text("int main() {}\n", encoding="ascii")
    flags = [f"-DDN2CPP_USE_{name}=OFF" for name in ("GC", "CURL", "HIGHWAY", "ZLIB", "BROTLI", "ZSTD")]
    flags += ["-DDN2CPP_AOT_ONLY=ON", "-DCMAKE_CXX_STANDARD=11"]

    def configure(name, source, build, *options, error="", warning=""):
        command = ["cmake", "-S", source / "runtime", "-B", out / build, *flags, *options]
        result = subprocess.run(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=120)
        (out / f"{name}.log").write_bytes(result.stdout)
        log = " ".join(result.stdout.decode(errors="replace").split())
        if bool(result.returncode) != bool(error) or error not in log or warning not in log:
            raise RuntimeError(f"{name} exited {result.returncode}\n{log}")
        print(f"{name}: OK")

    configure("export", producer, "library")
    export = out / "library" / "dn2cpp-targets.cmake"

    def check(name, path=export, **expect):
        configure(name, consumer, "app", f"-DDN2CPP_APP_DIR={app}",
                  f"-DDN2CPP_RUNTIME_EXPORT={path}", **expect)

    # A copied project's line endings and source location are not ABI changes.
    headers = ("dn2cpp_core.h", "dn2cpp_metadata.h", "dn2cpp_cpu_features.h", "dn2cpp_thread_local.h")
    for header in headers:
        path = producer / "runtime/core" / header
        data = path.read_bytes().replace(b"\r\n", b"\n").replace(b"\n", b"\r\n")
        (consumer / "runtime/core" / header).write_bytes(data)
    check("relocated")

    legacy = out / "legacy.cmake"
    legacy.write_text(f'include("{export.as_posix()}")\n'
                      "set_target_properties(dn2cpp::dn2cpp_runtime PROPERTIES "
                      'DN2CPP_RUNTIME_ABI "" DN2CPP_RUNTIME_HEADERS "")\n', encoding="utf-8")
    check("legacy", legacy, warning="Legacy DN2CPP_RUNTIME_EXPORT")
    wrong = out / "wrong.cmake"
    wrong.write_text(f'include("{export.as_posix()}")\n'
                     'set_property(TARGET dn2cpp::dn2cpp_runtime PROPERTY DN2CPP_RUNTIME_ABI "other")\n',
                     encoding="utf-8")
    check("wrong-target", wrong, error="Imported runtime target ABI")

    # Even updating BOTH include trees in place cannot update the old export.
    for header in headers:
        files = [tree / "runtime/core" / header for tree in (consumer, producer)]
        original = [path.read_bytes() for path in files]
        for i, path in enumerate(files):
            path.write_bytes(original[i] + b"\nstruct AddedRuntimeContract { int field; };\n")
            if i == 0 and header == headers[0]:
                check("legacy-mismatch", legacy, error=f"Imported runtime header {header}")
        check(header, error=f"Imported runtime header {header}")
        for path, data in zip(files, original):
            path.write_bytes(data)
    check("restored")


if __name__ == "__main__":
    main()
