"""Configure-only regression for explicit and bundled runtime imports."""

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

    def configure(name, source, build, *options, error="", warning="", reuse_cache=False):
        command = ["cmake", "-S", source / "runtime", "-B", out / build]
        if not reuse_cache:
            command.extend(flags)
        command.extend(options)
        result = subprocess.run(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=120)
        (out / f"{name}.log").write_bytes(result.stdout)
        log = " ".join(result.stdout.decode(errors="replace").split())
        if bool(result.returncode) != bool(error) or error not in log or warning not in log:
            raise RuntimeError(f"{name} exited {result.returncode}\n{log}")
        print(f"{name}: OK")

    configure("export", producer, "library")
    export = out / "library" / "dn2cpp-targets.cmake"

    def check(name, path=export, *options, **expect):
        configure(name, consumer, "app", f"-DDN2CPP_APP_DIR={app}",
                  f"-DDN2CPP_RUNTIME_EXPORT={path}", *options, **expect)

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

    # A cache entry in the application cannot add a library to an already
    # exported runtime. Reconfiguring with AUTO must inherit the export.
    libraries = ("ZLIB", "BROTLI", "ZSTD", "CURL")
    for library, value in zip(libraries, ("ON", "YES", "true", "1")):
        option = f"DN2CPP_USE_{library}"
        check(f"{library}-missing", export, f"-D{option}={value}", error=f"conflicts with {option}=ON")
    check("libraries-auto", export, *(f"-DDN2CPP_USE_{lib}=AUTO" for lib in libraries))
    check("libraries-default", export, *(f"-UDN2CPP_USE_{lib}" for lib in libraries))
    configure("libraries-default-again", consumer, "app", reuse_cache=True)
    old_options = out / "old-options.cmake"
    old_options.write_text('set(DN2CPP_USE_ZLIB ON CACHE BOOL '
                           '"Compile and link the vendored zlib for System.IO.Compression" FORCE)\n', encoding="ascii")
    check("libraries-old-cache", export, "-C", old_options)
    check("libraries-new-override", export, "-C", old_options, "-DDN2CPP_USE_ZLIB=ON",
          error="conflicts with DN2CPP_USE_ZLIB=ON")
    configure("libraries-new-override-again", consumer, "app", reuse_cache=True,
              error="conflicts with DN2CPP_USE_ZLIB=ON")
    codecs = ("ZLIB", "BROTLI", "ZSTD")
    configure("compression-export", runtime.parent, "gc", *(f"-DDN2CPP_USE_{lib}=ON" for lib in codecs))
    compression = out / "gc/dn2cpp-targets.cmake"
    check("compression-auto", compression, *(f"-DDN2CPP_USE_{lib}=auto" for lib in codecs))
    for codec, value in zip(codecs, ("OFF", "no", "FALSE")):
        check(f"{codec}-unexpected", compression,
              *(f"-DDN2CPP_USE_{lib}={value if lib == codec else 'ON'}" for lib in codecs),
              error=f"conflicts with DN2CPP_USE_{codec}=OFF")

    # The consumer has no collector sources. Both explicit and discovered
    # imports must work without rebuilding or borrowing the wrong collector.
    enabled = "-DDN2CPP_USE_GC=ON"
    check("gc-required", export, enabled, error="different DN2CPP_USE_GC")
    check("gc-unknown", export, enabled, "-DDN2CPP_GC_BACKEND=other", error="Unknown DN2CPP_GC_BACKEND")
    key = out / "key.txt"
    for backend, other in (("unity", "upstream"), ("upstream", "unity")):
        select = f"-DDN2CPP_GC_BACKEND={backend}"
        wrong_backend = f"-DDN2CPP_GC_BACKEND={other}"
        configure(backend, runtime.parent, "gc", enabled, select, f"-DDN2CPP_EMIT_PREBUILT_KEY={key}")
        collector = out / "gc/dn2cpp-targets.cmake"
        if f'DN2CPP_GC_BACKEND "{backend}"' not in collector.read_text(encoding="utf-8"):
            raise RuntimeError(f"Missing {backend} collector metadata")
        check(f"{backend}-match", collector, enabled, select)
        check(f"{backend}-disabled", collector, error="different DN2CPP_USE_GC")
        check(f"{backend}-mismatch", collector, enabled, wrong_backend, error="Imported runtime has DN2CPP_GC_BACKEND")
        legacy.write_text(f'include("{collector.as_posix()}")\n'
                          'set_property(TARGET dn2cpp::dn2cpp_gc PROPERTY DN2CPP_GC_BACKEND "")\n', encoding="utf-8")
        check(f"{backend}-legacy", legacy, enabled, select)
        check(f"{backend}-legacy-mismatch", legacy, enabled, wrong_backend, error="Imported runtime has DN2CPP_GC_BACKEND")

    bundle = consumer / "prebuilt/native"
    bundle.mkdir(parents=True)
    (consumer / "runtime/dn2cpp-source-stamp.txt").write_text("test\n", encoding="ascii")
    (bundle / "key.txt").write_bytes(key.read_bytes() + b"SOURCE_STAMP=test\n")
    (bundle / collector.name).write_text(f'include("{collector.as_posix()}")\n', encoding="utf-8")
    check("gc-prebuilt", "", enabled, select, warning="using the prebuilt runtime")
    check("gc-prebuilt-mismatch", "", enabled, wrong_backend, warning="prebuilt runtime ignored",
          error="Missing DN2CPP_GC_BACKEND")

    # Test CMake parent-project selection independently of host SDKs.
    probe = out / "selection.cmake"
    probe.write_text('cmake_minimum_required(VERSION 3.20)\n'
                     'set(DN2CPP_GC_BACKEND upstream)\n'
                     f'include("{runtime.as_posix()}/cmake/dn2cpp_gc.cmake")\n', encoding="utf-8")
    for option, error in (("-DCMAKE_SYSTEM_NAME=watchOS", "watchOS requires"),
                          ("-DWIND_WINDOWS_MODEL=phone81", "Windows 8.x packages require")):
        result = subprocess.run(["cmake", option, "-P", probe], stdout=subprocess.PIPE,
                                stderr=subprocess.STDOUT, timeout=30, text=True)
        if not result.returncode or error not in result.stdout:
            raise RuntimeError(f"{option} failed to reject upstream GC\n{result.stdout}")
        print(f"{option}: OK")


if __name__ == "__main__":
    main()
