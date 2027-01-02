#pragma once
#include <time.h>

// All consumers of this Mbed TLS archive must use identical structure layouts.
#define MBEDTLS_THREADING_C
#ifdef _WIN32
#define MBEDTLS_THREADING_ALT
#else
#define MBEDTLS_THREADING_PTHREAD
#endif

#ifdef __cplusplus
extern "C" {
#endif
time_t wa_mbed_time(time_t*);
#ifdef __cplusplus
}
#endif
#define MBEDTLS_PLATFORM_TIME_MACRO wa_mbed_time

#if defined(DN2CPP_WINDOWS_APP)
// TLS records, DER and key material arrive through explicit buffers only.
#undef MBEDTLS_NET_C
#undef MBEDTLS_FS_IO
#undef MBEDTLS_PSA_ITS_FILE_C
#undef MBEDTLS_PSA_CRYPTO_STORAGE_C
#undef MBEDTLS_TIMING_C
#endif

#if defined(DN2CPP_LEGACY_WINDOWS)
// ARM32 uses a recent compiler with the VC11/12 CRT. Select the library's
// existing pre-UCRT formatters based on that CRT, not the compiler version.
#if defined(_MSC_VER) && _MSC_VER > 1900
#define MBEDTLS_PLATFORM_HAS_NON_CONFORMING_SNPRINTF
#define MBEDTLS_PLATFORM_HAS_NON_CONFORMING_VSNPRINTF
#endif
// clang-cl's MS compatibility headers filter out the AES intrinsics on
// x86. Include their declarations without changing the required CPU ISA.
#if defined(__clang__) && defined(_M_IX86)
#include <wmmintrin.h>
#endif
#endif
