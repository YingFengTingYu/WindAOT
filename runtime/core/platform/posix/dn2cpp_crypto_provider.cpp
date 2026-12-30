// Optional OpenSSL PAL resolution. Explicit OPENSSL builds never link the
// PAL into the executable. Its version must match the managed framework.
#include "dn2cpp_core.h"
#if defined(DN2CPP_CRYPTO_BACKEND_OPENSSL)
#include <dlfcn.h>

namespace {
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
        void* h = dn2cpp_native_library_load_name(
            "libSystem.Security.Cryptography.Native.OpenSsl.so", 0, 0, 0);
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
            "WindAOT OpenSSL backend unavailable: matching .NET crypto PAL or usable system libssl is missing");
    void* fn = dlsym(p.handle, entry);
    if (!fn) dn2cpp_throw_platform_not_supported(entry);
    return fn;
}
#endif
