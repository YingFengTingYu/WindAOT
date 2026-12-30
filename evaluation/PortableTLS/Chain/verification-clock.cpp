// Isolated clock experiment, not linked into the production portable provider.
#include "verification-clock.h"
#include <limits>

#ifndef MBEDTLS_PLATFORM_TIME_MACRO
#error "This evaluation requires the compile-time Mbed TLS clock hook"
#endif
#ifndef MBEDTLS_HAVE_TIME_DATE
#error "Certificate date checks must be enabled"
#endif

namespace {
thread_local bool active=false;
thread_local time_t selected=0;
}
extern "C" time_t windchain_eval_clock(time_t* out) {
    const time_t value=active?selected:time(nullptr);
    if(out)*out=value;
    return value;
}
namespace chain_eval {
bool representable_instant(int64_t seconds,time_t& result) {
    static_assert(std::numeric_limits<time_t>::is_integer,"POSIX integral time required");
    if(std::numeric_limits<time_t>::is_signed) {
        if(sizeof(time_t)<sizeof(int64_t) &&
           (seconds<static_cast<int64_t>(std::numeric_limits<time_t>::min()) ||
            seconds>static_cast<int64_t>(std::numeric_limits<time_t>::max())))return false;
    } else {
        if(seconds<0)return false;
        if(sizeof(time_t)<=sizeof(uint64_t) &&
           static_cast<uint64_t>(seconds)>static_cast<uint64_t>(std::numeric_limits<time_t>::max()))return false;
    }
    const time_t converted=static_cast<time_t>(seconds);
    mbedtls_x509_time parsed{};
    // The original BCL DateTime supports years 1..9999. Do not accept a
    // wider native clock interval or a failed conversion.
    if(mbedtls_x509_time_gmtime(converted,&parsed)!=0||parsed.year<1||parsed.year>9999)return false;
    result=converted;
    return true;
}
VerificationClockScope::VerificationClockScope(int64_t seconds)
    :previous_active_(active),previous_value_(selected),valid_(false) {
    time_t converted=0;
    if(representable_instant(seconds,converted)) {
        active=true;selected=converted;valid_=true;
    }
}
VerificationClockScope::~VerificationClockScope() {
    if(valid_) {active=previous_active_;selected=previous_value_;}
}
bool validity_at(const mbedtls_x509_time& not_before,const mbedtls_x509_time& not_after,int64_t seconds) {
    time_t converted=0;
    mbedtls_x509_time instant{};
    if(!representable_instant(seconds,converted)||mbedtls_x509_time_gmtime(converted,&instant)!=0)return false;
    return mbedtls_x509_time_cmp(&not_before,&instant)<=0 &&
        mbedtls_x509_time_cmp(&not_after,&instant)>0;
}
}
