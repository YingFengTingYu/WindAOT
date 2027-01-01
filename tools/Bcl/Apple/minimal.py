"""Compile the core System.Native ABI for SDKs too old to build the full .NET PAL."""
import os
from pathlib import Path
import re
import shlex
import shutil
import subprocess

from pack import require


def configure_io(native, work, root, platform, arch, minimum, tools):
    config = work / "config"
    probes = work / "probes"
    api = native / "libs/System.Native"
    (config / "Common").mkdir(parents=True)
    shutil.copyfile(Path(__file__).with_name("io.cmake"), config / "CMakeLists.txt")
    shutil.copyfile(native / "libs/Common/pal_config.h.in", config / "Common/pal_config.h.in")
    compiler = subprocess.check_output([*tools, "--find", "clang"], text=True).strip()
    command = ["cmake", "-S", config, "-B", probes, "-G", "Ninja", f"-DNATIVE={native}",
               f"-DCMAKE_OSX_SYSROOT={root}", f"-DCMAKE_OSX_ARCHITECTURES={arch}",
               f"-DCMAKE_OSX_DEPLOYMENT_TARGET={minimum}", f"-DCMAKE_C_COMPILER={compiler}"]
    if platform != "macosx":
        shutil.copytree(api / "ios", config / "System.Native/ios")
        command.append("-DCMAKE_SYSTEM_NAME=iOS")
    subprocess.run(command, check=True)
    shutil.copyfile(probes / "Common/pal_config.h", work / "pal_config.h")

    io = api / "pal_io.c"
    if not (probes / "at").read_text().strip():
        # Do not expose unavailable entry points. Imports of these symbols
        # will fail during pack selection, just like any other missing API.
        text = io.read_text()
        for name in ("OpenAt", "MkDirAt", "UnlinkAt"):
            pattern = rf"^int(?:ptr|32)_t SystemNative_{name}\([^\n]+\)\n\{{\n.*?^\}}\n"
            text, count = re.subn(pattern, "", text, flags=re.MULTILINE | re.DOTALL)
            require(count == 1, f"Recheck the pinned SystemNative_{name} definition")
        io = work / "pal_io.c"
        io.write_text(text)
    mini = native / "minipal"
    thread = mini / "thread.c"
    if not (probes / "thread-storage").read_text().strip():
        # Older iOS targets cannot reference __thread, even in the signal
        # handler's thread-name helper. Retain the upstream pthread ID query
        # and select its uncached path. Never share IDs across threads.
        dest = work / "minipal"
        dest.mkdir()
        guard = "#if !defined(__wasm) || defined(_REENTRANT)"
        for name in ("thread.h", "thread.c"):
            text = (mini / name).read_text()
            require(text.count(guard) == 1, f"Recheck the pinned {name} thread cache")
            text = text.replace(guard, "#if 0")
            if name == "thread.h":
                uncached = "#if defined(__wasm) && !defined(_REENTRANT)"
                require(text.count(uncached) == 1, "Recheck the pinned uncached thread ID query")
                text = text.replace(uncached, "#if 1")
            (dest / name).write_text(text)
        thread = dest / "thread.c"

    # Follow System.Native's separate Apple desktop and mobile sources.
    files = [io, api / "pal_uid.c", api / "pal_process.c", api / "pal_signal.c",
             api / "pal_string.c", api / "pal_runtimeinformation.c", api / "pal_environment.m"]
    # URLsForDirectory:inDomains: requires macOS 10.6 or iOS 4.0.
    if platform == "macosx" or int(minimum.split(".")[0]) >= 4:
        files.append(api / "pal_searchpath.m")
    if platform == "macosx":
        files.extend([api / "pal_console.c", api / "pal_log.c"])
    else:
        files.append(api / "pal_log.m")
    return files, [mini / "getexepath.c", thread]


def build(source, work, root, target, minimum, have_buf, tools, sdk_version, with_io):
    platform, arch, _ = target
    system = "macos" if platform == "macosx" else "ios"
    triple = f"{arch}-apple-{system}{minimum}" + ("-simulator" if platform == "iphonesimulator" else "")
    work.mkdir()
    native = source / "src/native"
    api, mini = native / "libs/System.Native", native / "minipal"

    # Configure only the files below. Darwin supplies XSI strerror_r,
    # posix_memalign and malloc_size. Keep minipal/time.h out of <time.h>.
    includes = [work, native, native / "inc", native / "libs/Common", api]
    command = [*tools, "clang", "-target", triple, "-isysroot", root, "-Os",
               "-std=c11", "-DNDEBUG", "-Werror=unguarded-availability", "-fno-objc-arc",
               "-fvisibility=hidden", "-iquote", mini, *["-I" + str(p) for p in includes]]
    if not (root / "SDKSettings.json").exists():
        # Modern Clang cannot infer the SDK version from a plist-only
        # sysroot. Use the value checked by sdk_info, never the host SDK.
        help_text = subprocess.check_output([*tools, "clang", "-cc1", "--help"], text=True)
        if "-target-sdk-version" in help_text:
            command += ["-Xclang", "-target-sdk-version=" + sdk_version]
    system_io, mini_io = [], []
    if with_io:
        system_io, mini_io = configure_io(native, work, root, platform, arch, minimum, tools)
        if platform == "macosx":
            command += ["-DTARGET_OSX", "-DHAS_CONSOLE_SIGNALS"]
        else:
            command.append("-DTARGET_IOS")
    else:
        (work / "pal_config.h").write_text("#define HAVE_POSIX_MEMALIGN 1\n#define HAVE_MALLOC_SIZE 1\n")
    (work / "minipalconfig.h").write_text(f"#define HAVE_ARC4RANDOM_BUF {int(have_buf)}\n")

    # The pinned Apple branch uses CommonRandom, unavailable on these
    # targets. Use Security's earlier system RNG, preserving the PAL's
    # failure return. Never patch the input tree or substitute a PRNG.
    text = (mini / "random.c").read_text()
    for old, new in (
        ("#include <CommonCrypto/CommonRandom.h>", "#include <Security/SecRandom.h>"),
        ("CCRNGStatus status = CCRandomGenerateBytes(buffer, (size_t)bufferLength);",
         "int status = SecRandomCopyBytes(kSecRandomDefault, (size_t)bufferLength, buffer);"),
        ("status == kCCSuccess", "status == 0"),
    ):
        require(text.count(old) == 1, "Recheck the pinned minipal Apple random implementation")
        text = text.replace(old, new)
    (work / "random.c").write_text(text)

    archives = []
    for name, sources in {
        "libSystem.Native.a": [api / "pal_autoreleasepool.m", api / "pal_errno.c", api / "pal_memory.c",
                               api / "pal_random.c", *system_io],
        "libaotminipal.a": [work / "random.c", *mini_io],
    }.items():
        objects = []
        for path in sources:
            obj = work / (path.stem + ".o")
            flags = []
            if (platform == "macosx" and path.name == "pal_process.c" and
                    not (work / "probes/spawn-flags").read_text().strip()):
                flags.append("-UTARGET_OSX")
            subprocess.run([*command, *flags, "-c", path, "-o", obj], check=True)
            objects.append(obj)
        archive = work / name
        subprocess.run(["xcrun", "libtool", "-static", "-arch_only", arch, "-o", archive, *objects], check=True)
        archives.append(archive)
    if with_io:
        # A static archive can silently retain duplicate providers and
        # unresolved dependencies until an application needs both objects.
        # Check the whole PAL with the same linker selected for the probes.
        link = [*command, *shlex.split(os.environ.get("LDFLAGS", ""))]
        for archive in archives:
            link.extend(["-Xlinker", "-force_load", "-Xlinker", archive])
        subprocess.run([*link, "-framework", "Foundation", "-framework", "CoreFoundation", "-framework", "Security",
                        "-x", "c", "-", "-o", work / "check-io"],
                       input=b"int main(void) { return 0; }\n", check=True)
    return archives
