// Run against a real, version-suffixed Linux ICU. GNU ld --wrap simulates
// packages built with U_DISABLE_RENAMING without changing the installed ICU.
#include "platform/dn2cpp_icu_locale.h"
#include <cstring>
#include <iostream>

extern "C" void* __real_dlopen(const char*, int);
extern "C" void* __real_dlsym(void*, const char*);

static std::string major;
static bool renamed, missing;

extern "C" void* __wrap_dlopen(const char* name, int flags)
{
    // No unversioned development symlinks. Only this pair is installed.
    if ("libicuuc.so." + major == name || (!missing && "libicui18n.so." + major == name))
        return __real_dlopen(name, flags);
    return nullptr;
}

extern "C" void* __wrap_dlsym(void* module, const char* name)
{
    if (renamed) return __real_dlsym(module, name);
    return __real_dlsym(module, (std::string(name) + "_" + major).c_str());
}

int main(int argc, char** argv)
{
    if (argc != 3) return 2;
    major = argv[1];
    renamed = !std::strcmp(argv[2], "renamed");
    missing = !std::strcmp(argv[2], "missing");
    if (!renamed && !missing && std::strcmp(argv[2], "plain")) return 2;
    using namespace dn2cpp_icu_locale;
    bool available = false;
    if (predefined(u"en-US", 5, available) != Status::ok || !available) return 3;
    int32_t result = 0;
    Status status = compare(u"en-US", 5, u"a", 1, u"b", 1, 0, result);
    if (missing ? status != Status::unavailable : status != Status::ok || result >= 0) return 4;
    std::cout << "PASS ICU " << major << " " << argv[2] << '\n';
}
