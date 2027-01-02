// VC11 has stdint.h but lacks the C99 formatting header. These are the
// two format macros used by the vendored Mbed TLS headers with this CRT.
#pragma once
#include <stdint.h>
#define PRId64 "I64d"
#ifdef _WIN64
#define PRIuPTR "I64u"
#else
#define PRIuPTR "u"
#endif
