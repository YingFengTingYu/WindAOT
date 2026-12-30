#ifndef WINDAOT_EVAL_VERIFICATION_CLOCK_H
#define WINDAOT_EVAL_VERIFICATION_CLOCK_H
#include "clock-hook.h"
#include <cstdint>
#include <mbedtls/x509.h>

namespace chain_eval {
// Fixed compile-time dispatch; no global time setter, no host clock change.
// Scope is thread-local and nestable. Must be used in one thread.
class VerificationClockScope {
    bool previous_active_;
    time_t previous_value_;
    bool valid_;
public:
    explicit VerificationClockScope(int64_t unix_seconds);
    ~VerificationClockScope();
    VerificationClockScope(const VerificationClockScope&)=delete;
    VerificationClockScope& operator=(const VerificationClockScope&)=delete;
    bool valid() const {return valid_;}
};
bool representable_instant(int64_t unix_seconds,time_t& result);
// Evaluate actual requested instant against parsed certificate time.
// Caller must use this only as additional rejection, never clear a verifier
// flag. Stock boundary behavior is independently tested in the probe.
bool validity_at(const mbedtls_x509_time& not_before,const mbedtls_x509_time& not_after,int64_t unix_seconds);
}
#endif
