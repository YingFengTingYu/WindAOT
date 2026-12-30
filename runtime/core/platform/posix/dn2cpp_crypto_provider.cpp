// Optional OpenSSL PAL resolution. Explicit OPENSSL builds never link the
// PAL into the executable. Its version must match the managed framework.
#include "dn2cpp_core.h"
#if defined(DN2CPP_CRYPTO_BACKEND_OPENSSL)
#include <dlfcn.h>
#if defined(WINDAOT_OPENSSL_PAL_SHA256)
#include "intrinsics/dn2cpp_hash_cores.h"
#include "platform/dn2cpp_pal.h"
#include <cerrno>
#include <cstdio>
#include <fcntl.h>
#include <limits.h>
#include <string>
#include <sys/stat.h>
#include <unistd.h>
#include <vector>
#endif

namespace {
void* load_crypto_pal()
{
#if defined(WINDAOT_OPENSSL_PAL_SHA256)
    // This is an optional application asset. Neither the loader search path nor
    // a host framework installation may provide another runtime's PAL. Verify
    // the opened file before any of its ELF initializers can execute.
    std::vector<char> scratch(PATH_MAX);
    if (dn2cpp_pal_executable_path(scratch.data(), scratch.size()) != 0) return nullptr;
    std::string path(scratch.data());
    size_t slash = path.rfind('/');
    if (slash == std::string::npos || path[0] != '/') return nullptr;
    path.resize(slash + 1);
    path += "libSystem.Security.Cryptography.Native.OpenSsl.so";
    struct File {
        int fd;
        ~File() { if (fd >= 0) ::close(fd); }
    } file{::open(path.c_str(), O_RDONLY | O_CLOEXEC | O_NOFOLLOW | O_NONBLOCK)};
    struct stat st;
    if (file.fd < 0 || ::fstat(file.fd, &st) != 0 || !S_ISREG(st.st_mode)) return nullptr;
    Sha256Ctx ctx;
    sha256_init(ctx);
    for (;;) {
        ssize_t n = ::read(file.fd, scratch.data(), scratch.size());
        if (n == 0) break;
        if (n < 0) {
            if (errno == EINTR) continue;
            return nullptr;
        }
        sha256_update(ctx, reinterpret_cast<const uint8_t*>(scratch.data()), static_cast<size_t>(n));
    }
    uint8_t hash[32];
    sha256_final(ctx, hash);
    const char expected[] = WINDAOT_OPENSSL_PAL_SHA256;
    static_assert(sizeof(expected) == 65, "Invalid crypto PAL digest");
    const char hex[] = "0123456789abcdef";
    for (size_t i = 0; i < sizeof(hash); ++i)
        if (hex[hash[i] >> 4] != expected[2*i] || hex[hash[i] & 15] != expected[2*i + 1]) return nullptr;
    // Load through the same descriptor even if the path has been replaced.
    char verified[48];
    std::snprintf(verified, sizeof(verified), "/proc/self/fd/%d", file.fd);
    return ::dlopen(verified, RTLD_NOW | RTLD_LOCAL);
#else
    // Standalone dn2cpp projects have no WindAOT package manifest.
    return dn2cpp_native_library_load_name("libSystem.Security.Cryptography.Native.OpenSsl.so", 0, 0, 0);
#endif
}

struct Provider {
    void* handle;
    bool available;
};
const Provider& provider()
{
    // C++11 initialization is thread safe and delayed until the first crypto
    // call. Keep the handle alive for the whole process: keys/contexts must
    // never be freed by another backend.
    static const Provider p = []() -> Provider {
        void* h = load_crypto_pal();
        if (!h) return {nullptr, false};
        using Available = int32_t (*)();
        auto available = reinterpret_cast<Available>(dlsym(h, "CryptoNative_OpenSslAvailable"));
        // The official distro-agnostic PAL's availability check uses its own
        // nonfatal OpenLibrary probe. Never enter its aborting initializer
        // when libssl is absent.
        if (!available || available() != 1) {
            dn2cpp_native_library_free(h);
            return {nullptr, false};
        }
        return {h, true};
    }();
    return p;
}
}

bool dn2cpp_crypto_openssl_available()
{
    return provider().available;
}

void* dn2cpp_crypto_openssl_resolve(const char* entry)
{
    const Provider& p = provider();
    if (!p.available)
        dn2cpp_throw_platform_not_supported(
            "WindAOT OpenSSL backend unavailable: missing or mismatched .NET crypto PAL, or unusable system libssl");
    void* fn = dlsym(p.handle, entry);
    if (!fn) dn2cpp_throw_platform_not_supported(entry);
    return fn;
}
#endif
