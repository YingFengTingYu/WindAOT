#include <cstdio>
#include <cstdint>
#include <gnu/libc-version.h>
#include <immintrin.h>
#include <link.h>
#include <string>
#include <thread>
#include "../../runtime/core/dn2cpp_metadata.h"

#if !defined(__GLIBC__) || !defined(__x86_64__)
#error Expected x86-64 glibc headers
#endif

extern "C" int c_headers(void);
// dotnet/runtime, src/native/libs/System.Security.Cryptography.Native/openssl.h
extern "C" int32_t CryptoNative_EnsureOpenSslInitialized(void);
extern "C" int64_t CryptoNative_OpenSslVersionNumber(void);

int main()
{
    std::printf("glibc headers %d.%d, loaded %s\n", __GLIBC__, __GLIBC_MINOR__, gnu_get_libc_version());
    std::fflush(stdout);
    if (c_headers() != __GLIBC__ * 1000 + __GLIBC_MINOR__)
    {
        std::fputs("C and C++ selected different glibc headers\n", stderr);
        return 1;
    }

    std::string value;
    std::thread worker([&] {
        thread_local std::string name("thread");
        value = name;
    });
    worker.join();
    if (value != "thread") return 2;

    // The PAL loads libssl dynamically. ELF version checks alone cannot test it.
    if (CryptoNative_EnsureOpenSslInitialized() != 0) return 3;
    std::printf("OpenSSL 0x%llx\n", static_cast<unsigned long long>(CryptoNative_OpenSslVersionNumber()));
    return dl_iterate_phdr([](dl_phdr_info* info, size_t, void*) {
        if (info->dlpi_name && *info->dlpi_name) std::puts(info->dlpi_name);
        return 0;
    }, nullptr);
}
