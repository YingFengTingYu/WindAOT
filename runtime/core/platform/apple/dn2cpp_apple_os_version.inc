// Included once by dn2cpp_marshal.cpp on Darwin.
#include "dn2cpp_apple_os_version.h"
#ifdef DN2CPP_APPLE_LEGACY_OS_VERSION
#include <objc/runtime.h>
#include <cstring>

#if defined(__ENVIRONMENT_IPHONE_OS_VERSION_MIN_REQUIRED__)
#include <objc/message.h>

// UIDevice.systemVersion is a dotted product version. uname would give
// the kernel release, which cannot be used for IsIOSVersionAtLeast.
static bool dn2cpp_apple_parse_product_version(const char* text, intptr_t* parts)
{
    if (!text) return false;
    for (int i = 0; i < 3; ++i)
    {
        if (*text < '0' || *text > '9') return false;
        int32_t value = 0;
        do
        {
            int digit = *text++ - '0';
            if (value > (INT32_MAX - digit) / 10) return false;
            value = value * 10 + digit;
        } while (*text >= '0' && *text <= '9');
        parts[i] = value;
        if (!*text) return i >= 1;
        if (*text++ != '.') return false;
    }
    return false;
}

static bool dn2cpp_apple_product_version(intptr_t* parts)
{
    auto get = reinterpret_cast<id (*)(id, SEL)>(objc_msgSend);
    id device = get(reinterpret_cast<id>(objc_getClass("UIDevice")), sel_registerName("currentDevice"));
    id version = get(device, sel_registerName("systemVersion"));
    auto bytes = reinterpret_cast<const char* (*)(id, SEL)>(objc_msgSend);
    return dn2cpp_apple_parse_product_version(bytes(version, sel_registerName("UTF8String")), parts);
}
#else
#include <dlfcn.h>

static bool dn2cpp_apple_product_version(intptr_t* parts)
{
    // Only reached on pre-Yosemite systems. Do not make CoreServices a
    // new load-time dependency or parse a localized version description.
    void* framework = dlopen("/System/Library/Frameworks/CoreServices.framework/CoreServices", RTLD_LAZY | RTLD_LOCAL);
    if (!framework) return false;
    using GestaltQuery = int16_t (*)(uint32_t, int32_t*);
    auto query = reinterpret_cast<GestaltQuery>(dlsym(framework, "Gestalt"));
    bool ok = query != nullptr;
    for (int i = 0; ok && i < 3; ++i)
    {
        int32_t value = 0;
        // gestaltSystemVersionMajor, Minor and BugFix ('sys1' to 'sys3').
        ok = query(0x73797331u + i, &value) == 0 && value >= 0;
        parts[i] = value;
    }
    dlclose(framework);
    return ok;
}
#endif

bool dn2cpp_apple_legacy_os_version(void* result, intptr_t receiver, intptr_t selector)
{
    if (class_respondsToSelector(object_getClass(reinterpret_cast<id>(receiver)), reinterpret_cast<SEL>(selector)))
        return false;
    intptr_t parts[3]{};
    if (dn2cpp_apple_product_version(parts))
        std::memcpy(result, parts, sizeof(parts));
    else
        std::memset(result, 0, sizeof(parts));
    return true;
}
#endif
