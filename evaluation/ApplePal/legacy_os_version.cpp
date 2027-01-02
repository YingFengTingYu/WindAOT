// Build this test alone with a legacy deployment target, or force the
// compatibility path for this translation unit when testing a new simulator.
#include "platform/apple/dn2cpp_apple_os_version.inc"
#include <cstdio>
#include <pthread.h>

#ifndef DN2CPP_APPLE_LEGACY_OS_VERSION
#error Expected a legacy deployment or -DDN2CPP_APPLE_LEGACY_OS_VERSION=1
#endif

struct Version { intptr_t major, minor, patch; };
static int calls;
static Version direct(intptr_t type, intptr_t selector)
{
    ++calls;
    return {type, selector, 42};
}

static void indirect(void* dest, intptr_t type, intptr_t selector)
{
    Version value = direct(type, selector);
    std::memcpy(dest, &value, sizeof(value));
}

static int verify()
{
    calls = 0;
    // NSObject's class object responds to "class", but not to the
    // NSProcessInfo instance selector. Never send an unknown message.
    intptr_t receiver = reinterpret_cast<intptr_t>(objc_getClass("NSObject"));
    intptr_t yes = reinterpret_cast<intptr_t>(sel_registerName("class"));
    intptr_t no = reinterpret_cast<intptr_t>(sel_registerName("operatingSystemVersion"));
    if (!receiver || !yes || !no) return 1;
    Version a = dn2cpp_objc_os_version(direct, receiver, yes);
    Version b{};
    dn2cpp_objc_os_version(indirect, &b, receiver, yes);
    if (calls != 2 || a.major != receiver || a.minor != yes || a.patch != 42 ||
        std::memcmp(&a, &b, sizeof(a)) != 0) return 2;
    a = dn2cpp_objc_os_version(direct, receiver, no);
    dn2cpp_objc_os_version(indirect, &b, receiver, no);
    if (calls != 2 || a.major <= 0 || a.minor < 0 || a.patch < 0 ||
        std::memcmp(&a, &b, sizeof(a)) != 0) return 3;
#if defined(__ENVIRONMENT_IPHONE_OS_VERSION_MIN_REQUIRED__)
    intptr_t parts[3]{};
    if (!dn2cpp_apple_parse_product_version("7.1", parts) ||
        parts[0] != 7 || parts[1] != 1 || parts[2] != 0) return 4;
    if (!dn2cpp_apple_parse_product_version("10.0.2", parts) ||
        parts[0] != 10 || parts[1] != 0 || parts[2] != 2) return 5;
    const char* invalid[] = {nullptr, "", "-1.0", "1.", "1..2", "1.2.", "1.2.3.4", "1.2b", "2147483648.1"};
    for (const char* text : invalid)
        if (dn2cpp_apple_parse_product_version(text, parts)) return 6;
#endif
    std::printf("PASS selector dispatch and product version fallback %d.%d.%d on %s\n",
        static_cast<int>(a.major), static_cast<int>(a.minor), static_cast<int>(a.patch),
        pthread_main_np() ? "main" : "worker");
    return 0;
}

int main()
{
    // UIKit's console entry runs managed Main on a worker. Exercise the
    // first query there, before a main-thread request can warm a cache.
    pthread_t worker;
    int status = -1;
    if (pthread_create(&worker, nullptr, [](void* result) -> void* {
            *static_cast<int*>(result) = verify();
            return nullptr;
        }, &status) != 0 || pthread_join(worker, nullptr) != 0) return 7;
    return status == 0 ? verify() : status;
}
