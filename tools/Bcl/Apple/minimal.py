"""Compile the core System.Native ABI for SDKs too old to build the full .NET PAL."""
import subprocess

from pack import require


def build(source, work, root, target, minimum, have_buf, tools, sdk_version):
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
                               api / "pal_random.c"],
        "libaotminipal.a": [work / "random.c"],
    }.items():
        objects = []
        for path in sources:
            obj = work / (path.stem + ".o")
            subprocess.run([*command, "-c", path, "-o", obj], check=True)
            objects.append(obj)
        archive = work / name
        subprocess.run(["xcrun", "libtool", "-static", "-arch_only", arch, "-o", archive, *objects], check=True)
        archives.append(archive)
    return archives
