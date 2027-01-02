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
