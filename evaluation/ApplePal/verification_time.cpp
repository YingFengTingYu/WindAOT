// Check both native thread_local and the old Darwin pthread fallback with
// the actual clock used by the vendored verifier. No fixture or trust store.
#include "policy.h"
#include <mbedtls/platform_time.h>
#include <cstdio>
#include <limits>
#include <pthread.h>
#include <unistd.h>

using wa_security::VerificationTime;

static bool same_time(time_t expected)
{
    time_t output = 0;
    return wa_mbed_time(&output) == expected && output == expected;
}

static bool realtime()
{
    time_t before = std::time(nullptr);
    time_t now = wa_mbed_time(nullptr);
    return before <= now && now <= std::time(nullptr);
}

static void* worker(void* result)
{
    if (!realtime()) return nullptr;
    VerificationTime first(123456);
    if (!first.valid || !same_time(123456)) return nullptr;
    {
        VerificationTime nested(654321);
        if (!nested.valid || !same_time(654321)) return nullptr;
        VerificationTime invalid((std::numeric_limits<int64_t>::max)());
        if (invalid.valid || !same_time(654321)) return nullptr;
    }
    return same_time(123456) ? result : nullptr;
}

int main()
{
    if (!realtime()) return 1;
    const auto start = mbedtls_ms_time();
    {
        VerificationTime outer(0);
        if (!outer.valid || !same_time(0)) return 2;
        pthread_t thread;
        void* observed = nullptr;
        if (pthread_create(&thread, nullptr, worker, &thread) != 0 ||
            pthread_join(thread, &observed) != 0 || observed != &thread || !same_time(0)) return 3;
        usleep(5000);
        if (mbedtls_ms_time() <= start || !same_time(0)) return 4;
    }
    if (!realtime()) return 5;
    std::puts("PASS scoped certificate time, thread isolation and monotonic timer");
    return 0;
}
