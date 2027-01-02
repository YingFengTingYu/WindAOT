"""Compile the core System.Native ABI for SDKs too old to build the full .NET PAL."""
from pathlib import Path
import re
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
    if platform.os != "macos":
        shutil.copytree(api / "ios", config / "System.Native/ios")
        command.append(f"-DCMAKE_SYSTEM_NAME={platform.system}")
        if platform.suffix == "-macabi":
            command += ["-DCMAKE_SYSTEM_VARIANT=maccatalyst",
                        "-DCMAKE_C_COMPILER_TARGET=" + platform.triple(arch, minimum),
                        "-DCMAKE_C_FLAGS=-Wno-overriding-option"]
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
        # Older Apple targets cannot reference __thread, even in the signal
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
    if not (probes / "thread-id").read_text().strip():
        # iPhoneOS 4.0's pthread.h declares pthread_threadid_np for Intel
        # only. Ask Mach for the kernel thread ID, not a Mach port number.
        # pthread_mach_thread_np returns a borrowed port.
        text = thread.read_text()
        query = "    pthread_threadid_np(pthread_self(), &thread_id);"
        require(text.count(query) == 1, "Recheck the pinned minipal thread ID query")
        text = text.replace(query, """    thread_identifier_info_data_t info;
    mach_msg_type_number_t count = THREAD_IDENTIFIER_INFO_COUNT;
    if (thread_info(pthread_mach_thread_np(pthread_self()), THREAD_IDENTIFIER_INFO,
                    (thread_info_t)&info, &count) != KERN_SUCCESS)
        return 0;
    thread_id = info.thread_id;""")
        # Keep the local "thread.h" first when the cache was disabled.
        thread = work / "minipal/thread.c"
        thread.parent.mkdir(exist_ok=True)
        thread.write_text("#include <mach/mach.h>\n" + text)

    # Follow System.Native's separate Apple desktop and mobile sources.
    files = [io, api / "pal_uid.c", api / "pal_process.c", api / "pal_signal.c",
             api / "pal_string.c", api / "pal_runtimeinformation.c", api / "pal_environment.m"]
    # URLsForDirectory:inDomains: requires macOS 10.6 or iOS 4.0.
    if platform.system != "iOS" or int(minimum.split(".")[0]) >= 4:
        files.append(api / "pal_searchpath.m")
    if platform.os == "macos":
        files.extend([api / "pal_console.c", api / "pal_log.c"])
    else:
        files.append(api / "pal_log.m")
    mini_files = [mini / "getexepath.c", thread]
    files.extend([api / "pal_threading.c", api / "pal_time.c",
                  api / "pal_dynamicload.c", api / "pal_mount.c", api / "pal_datetime.c", api / "pal_datetime.m",
                  api / "pal_sysctl.c", api / "pal_crossprocessmutex_unsupported.c",
                  api / ("pal_iossupportversion.m" if platform.suffix == "-macabi" else "pal_iossupportversion.c")])
    mini_files.append(Path(__file__).with_name("legacy_ticks.c"))
    if not (probes / "sockets").read_text().strip():
        print(f"Skipping socket PAL for {root.name} without the required packet and interface APIs", flush=True)
        return files, mini_files

    network = api / "pal_networking.c"
    text = network.read_text()
    if not (root / "usr/include/sys/socketvar.h").exists():
        # Some old device SDKs omit the kernel xsocket declaration.
        # The pinned PAL only uses it to assert the size of so_linger.
        # Keep its conservative signed-short bound and public socket API.
        for old, new in (("#include <sys/socketvar.h>", ""),
                         ("c_static_assert(sizeof_member(xsocket, so_linger) == 2);",
                          "c_static_assert(sizeof(short) == 2);")):
            require(text.count(old) == 1, "Recheck the pinned Darwin socket linger bound")
            text = text.replace(old, new)
    if (probes / "rfc2292").read_text().strip():
        # RFC 2292 uses IPV6_PKTINFO for the receive option and the cmsg.
        # The upstream !HAVE_IN_PKTINFO path handles IP_RECVDSTADDR.
        old = "*optName = IPV6_RECVPKTINFO;"
        require(text.count(old) == 1, "Recheck the pinned IPv6 packet-info option")
        text = text.replace(old, "*optName = IPV6_PKTINFO;")
        old = "if (addrs->ifa_addr->sa_family == AF_INET &&"
        require(text.count(old) == 1, "Recheck the pinned IPv4 interface lookup")
        text = text.replace(old, "if (addrs->ifa_addr != NULL && addrs->ifa_name != NULL &&\n"
                                 "                addrs->ifa_addr->sa_len >= sizeof(struct sockaddr_in) &&\n"
                                 "                addrs->ifa_addr->sa_family == AF_INET &&")
    # The upstream fallback resets the pointer itself, leaving its caller
    # with an undefined byte count. Plain connect sends no initial data.
    old = "    sent = 0;\n    return SystemNative_Connect("
    require(text.count(old) == 1, "Recheck the pinned plain connect fallback")
    network = work / network.name
    network.write_text(text.replace(old, old.replace("sent =", "*sent =")))
    files.extend([network, api / "pal_networkchange.c"])
    if not (root / "usr/include/net/if_types.h").exists():
        if not (probes / "legacy-interfaces").read_text().strip():
            return files, mini_files
        (work / "net").mkdir()
        shutil.copyfile(Path(__file__).with_name("legacy_if_types.h"), work / "net/if_types.h")
    # BsdNetworkInterface reads per-interface statistics even when
    # the application requests only the list of interfaces.
    statistics = api / "pal_networkstatistics.c"
    text = statistics.read_text()
    estimate = "sysctl(statisticsMib, 6, NULL, &len, NULL, 0) == -1"
    loop = """    for (uint8_t* headPtr = buffer; headPtr <= buffer + len;
         headPtr += ((struct if_msghdr*)headPtr)->ifm_msglen)
    {
        struct if_msghdr* ifHdr = (struct if_msghdr*)headPtr;"""
    require(text.count(estimate) == 1 and text.count(loop) == 1,
            "Recheck the pinned Darwin interface statistics query")
    # The interface may disappear between sysctl calls. Respect the returned
    # length and skip shorter address records using their common length field.
    text = text.replace(estimate, estimate + " || len == 0")
    statistics = work / statistics.name
    statistics.write_text(text.replace(loop, """#if HAVE_IF_MSGHDR2
    struct if_msghdr2 header, *ifHdr = &header;
#else
    struct if_msghdr header, *ifHdr = &header;
#endif
    size_t step;
    for (size_t offset = 0; len - offset >= sizeof(header.ifm_msglen); offset += step)
    {
        memcpy(&header.ifm_msglen, buffer + offset, sizeof(header.ifm_msglen));
        step = header.ifm_msglen;
        if (step < sizeof(header.ifm_msglen) || step > len - offset)
            break;
        if (step < sizeof(header))
            continue;
        memcpy(&header, buffer + offset, sizeof(header));"""))
    files.extend([api / "pal_interfaceaddresses.c", api / "pal_maphardwaretype.c",
                  statistics, api / "pal_tcpstate.c"])
    return files, mini_files


def crypto_sources(native, work, platform, minimum):
    """CommonCrypto primitives only. Never synthesize a certificate or key store."""
    apple = native / "libs/System.Security.Cryptography.Native.Apple"
    # SDK 4.0 has CommonDigest and CommonHMAC but not the umbrella header.
    # Keep these headers separate from System.Native's pal_random.h.
    stage = work / "crypto"
    stage.mkdir()
    for name in ("pal_random.h", "pal_hmac.h", "pal_hmac.c"):
        shutil.copyfile(apple / name, stage / name)
    header = (apple / "pal_digest.h").read_text()
    common = "#include <CommonCrypto/CommonCrypto.h>"
    require(header.count(common) == 1, "Recheck the pinned CommonCrypto digest headers")
    (stage / "pal_digest.h").write_text(header.replace(common, """#include <limits.h>
#include <stdlib.h>
#include <string.h>
#include <CommonCrypto/CommonDigest.h>"""))

    text = (apple / "pal_random.c").read_text()
    for old, new in (
        (common + "\n#include <CommonCrypto/CommonRandom.h>", "#include <Security/SecRandom.h>"),
        ("CCRNGStatus status = CCRandomGenerateBytes(pBuf, cbBuf);",
         "int status = SecRandomCopyBytes(kSecRandomDefault, cbBuf, pBuf);"),
        ("status == kCCSuccess", "status == 0"),
    ):
        require(text.count(old) == 1, "Recheck the pinned Apple crypto RNG")
        text = text.replace(old, new)
    random = stage / "pal_crypto_random.c"
    random.write_text(text)
    sources = [random, stage / "pal_hmac.c", Path(__file__).with_name("legacy_digest.c")]
    # CCCryptorCreateWithMode and CCKeyDerivationPBKDF require macOS 10.7 or
    # iOS 5. All other supported Apple platforms started above those floors.
    if platform.system != "iOS" or int(minimum.split(".")[0]) >= 5:
        sources.extend([apple / "pal_symmetric.c", apple / "pal_keyderivation.c"])
    return sources


def build(source, work, root, platform, arch, minimum, have_buf, tools, sdk_version, with_io, with_crypto=False):
    triple = platform.triple(arch, minimum)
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
        if platform.os == "macos":
            command += ["-DTARGET_OSX", "-DHAS_CONSOLE_SIGNALS"]
        elif platform.suffix == "-macabi":
            command.append("-DTARGET_MACCATALYST")
        else:
            command.append("-DTARGET_" + platform.system.upper())
        old_packets = (work / "probes/rfc2292").read_text().strip()
        command.append("-D__APPLE_USE_RFC_2292" if old_packets else "-D__APPLE_USE_RFC_3542")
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
    modules = {
        "libSystem.Native.a": [api / "pal_autoreleasepool.m", api / "pal_errno.c", api / "pal_memory.c",
                               api / "pal_random.c", *system_io],
        "libaotminipal.a": [work / "random.c", *mini_io],
    }
    if with_crypto:
        modules["libSystem.Security.Cryptography.Native.Apple.a"] = crypto_sources(native, work, platform, minimum)
    for name, sources in modules.items():
        objects = []
        for path in sources:
            # pal_datetime.c and pal_datetime.m implement distinct exports.
            obj = work / ((path.name if path.stem == "pal_datetime" else path.stem) + ".o")
            flags = []
            if (platform.os == "macos" and path.name == "pal_process.c" and
                    not (work / "probes/spawn-flags").read_text().strip()):
                flags.append("-UTARGET_OSX")
            subprocess.run([*command, *flags, "-c", path, "-o", obj], check=True)
            objects.append(obj)
        archive = work / name
        subprocess.run(["xcrun", "libtool", "-static", "-arch_only", arch, "-o", archive, *objects], check=True)
        archives.append(archive)
    return archives
