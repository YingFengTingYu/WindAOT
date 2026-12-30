// Compile-time Mbed TLS clock hook for isolated verification experiments.
// Forced-included into every C/C++ translation unit of the alternate build.
#ifndef WINDAOT_EVAL_CLOCK_HOOK_H
#define WINDAOT_EVAL_CLOCK_HOOK_H
#include <time.h>
#ifdef __cplusplus
extern "C" {
#endif
time_t windchain_eval_clock(time_t*);
#ifdef __cplusplus
}
#endif
#endif
