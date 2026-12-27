// Native CultureData queries, following the ICU contracts in dotnet/runtime's
// System.Globalization.Native/pal_locale.c and pal_localeStringData.c.
#include "platform/dn2cpp_icu_locale.h"

#include <algorithm>
#include <cstdio>
#include <cstring>
#include <vector>

#if defined(_WIN32)
#include <windows.h>
#elif defined(__linux__) && !defined(__ANDROID__) && !defined(__EMSCRIPTEN__)
#include <dlfcn.h>
#endif

namespace dn2cpp_icu_locale
{
namespace
{
// ICU's public C ABI uses int32_t lengths, a signed UErrorCode and native
// UTF-16 code units. No development headers or import library are required.
constexpr int32_t localeCapacity = 157;
constexpr int32_t languageCapacity = 12;
constexpr int32_t bufferOverflow = 15;
static_assert(sizeof(char16_t) == 2, "ICU requires UTF-16 code units");

#if defined(_WIN32)
#define DN2CPP_ICU_CALL __cdecl
using Module = HMODULE;
#else
#define DN2CPP_ICU_CALL
using Module = void*;
#endif

struct Api
{
    using Locale = int32_t (DN2CPP_ICU_CALL *)(const char*, char*, int32_t, int32_t*);
    using Display = int32_t (DN2CPP_ICU_CALL *)(const char*, const char*, char16_t*, int32_t, int32_t*);
    using Open = void* (DN2CPP_ICU_CALL *)(const char*, const char*, int32_t*);
    using Close = void (DN2CPP_ICU_CALL *)(void*);
    Locale name = nullptr;
    Locale language = nullptr;
    Locale canonicalize = nullptr;
    Locale getParent = nullptr;
    Display display = nullptr;
    Open open = nullptr;
    Close close = nullptr;
};
#undef DN2CPP_ICU_CALL

template<class Function>
Function load(Module module, const char* symbol, int major)
{
#if defined(_WIN32)
    (void)major;
    auto proc = ::GetProcAddress(module, symbol);
#elif defined(__linux__) && !defined(__ANDROID__) && !defined(__EMSCRIPTEN__)
    char renamed[64];
    if (major != 0)
    {
        std::snprintf(renamed, sizeof(renamed), "%s_%d", symbol, major);
        symbol = renamed;
    }
    auto proc = ::dlsym(module, symbol);
#else
    (void)module;
    (void)symbol;
    (void)major;
    void* proc = nullptr;
#endif
    static_assert(sizeof(Function) == sizeof(proc), "unsupported dynamic function pointer ABI");
    Function result;
    std::memcpy(&result, &proc, sizeof(result));
    return result;
}

bool bind(Api& api, Module module, int major)
{
    api.name = load<Api::Locale>(module, "uloc_getName", major);
    if (api.name == nullptr)
        return false;
    api.language = load<Api::Locale>(module, "uloc_getLanguage", major);
    api.canonicalize = load<Api::Locale>(module, "uloc_canonicalize", major);
    api.getParent = load<Api::Locale>(module, "uloc_getParent", major);
    api.display = load<Api::Display>(module, "uloc_getDisplayName", major);
    api.open = load<Api::Open>(module, "ures_open", major);
    api.close = load<Api::Close>(module, "ures_close", major);
    return api.language && api.canonicalize && api.getParent && api.display && api.open && api.close;
}

Api resolve()
{
    // Keep a successful module resident for the lifetime of its function table.
#if defined(_WIN32)
    HMODULE module = ::LoadLibraryExW(L"icu.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (module != nullptr)
    {
        Api api;
        if (bind(api, module, 0))
            return api;
        ::FreeLibrary(module);
    }
#elif defined(__linux__) && !defined(__ANDROID__) && !defined(__EMSCRIPTEN__)
    // Runtime-only distributions typically provide libicuuc.so.N and suffix
    // the exported C names with the same major. Try one consistent set.
    Api api;
    if (Module module = ::dlopen("libicuuc.so", RTLD_NOW | RTLD_LOCAL))
    {
        if (bind(api, module, 0))
            return api;
        for (int major = 100; major >= 50; --major)
            if (bind(api, module, major))
                return api;
        ::dlclose(module);
    }
    for (int major = 100; major >= 50; --major)
    {
        char soname[32];
        std::snprintf(soname, sizeof(soname), "libicuuc.so.%d", major);
        if (Module module = ::dlopen(soname, RTLD_NOW | RTLD_LOCAL))
        {
            if (bind(api, module, major) || bind(api, module, 0))
                return api;
            ::dlclose(module);
        }
    }
#endif
    return Api{};
}

const Api& systemIcu()
{
    static const Api api = resolve();
    return api;
}

bool convert(const Api& api, Api::Locale operation, const char* input, char* output)
{
    int32_t status = 0;
    int32_t count = operation(input, output, localeCapacity, &status);
    if (status > 0 || count < 0 || count >= localeCapacity)
        return false;
    // A full language buffer leaves no room for the trailing NUL and is
    // rejected by the CoreLib PAL even if ICU reports a warning.
    char language[languageCapacity];
    count = api.language(input, language, languageCapacity, &status);
    return status <= 0 && count >= 0 && count < languageCapacity;
}

Status locale(const Api& api, const char16_t* name, int32_t length, bool display, char* output)
{
    if (!api.name)
        return Status::unavailable;
    std::string raw;
    for (int32_t i = 0; i < length && name[i] != 0; ++i)
    {
        if (name[i] > 0x7f || name[i] == u'/' || i >= localeCapacity - 1)
            return Status::invalid;
        raw.push_back(static_cast<char>(name[i]));
    }
    if (display)
    {
        // CultureData uses its ICU resource name for EnglishDisplayName.
        // The managed sort suffix is a collation keyword, not a territory.
        const size_t sort = raw.find('_');
        if (sort != std::string::npos)
            raw.replace(sort, 1, "@collation=");
        char resources[localeCapacity];
        if (!convert(api, api.canonicalize, raw.c_str(), resources))
            return Status::invalid;
        raw = resources;
        std::replace(raw.begin(), raw.end(), '_', '-');
    }
    return convert(api, api.name, raw.c_str(), output) ? Status::ok : Status::invalid;
}
}

Status predefined(const char16_t* name, int32_t length, bool& result)
{
    const Api& api = systemIcu();
    char id[localeCapacity];
    Status status = locale(api, name, length, false, id);
    if (status != Status::ok)
        return status;
    int32_t error = 0;
    void* bundle = api.open(nullptr, id, &error);
    // ICU may successfully open the parent or root resource with a
    // warning. Only an exact resource match is predefined.
    result = bundle != nullptr && error == 0;
    if (bundle != nullptr)
        api.close(bundle);
    return Status::ok;
}

Status parent(const char16_t* realName, int32_t length, std::u16string& result)
{
    const Api& api = systemIcu();
    char id[localeCapacity];
    Status status = locale(api, realName, length, false, id);
    if (status != Status::ok)
        return status;
    char buffer[localeCapacity];
    int32_t error = 0;
    int32_t count = api.getParent(id, buffer, localeCapacity, &error);
    if (error > 0 || count < 0 || count >= localeCapacity)
        return Status::invalid;
    result.assign(buffer, buffer + count);
    std::replace(result.begin(), result.end(), u'_', u'-');
    return Status::ok;
}

Status english(const char16_t* requested, int32_t length, std::u16string& result)
{
    const Api& api = systemIcu();
    char id[localeCapacity];
    Status status = locale(api, requested, length, true, id);
    if (status != Status::ok)
        return status;
    int32_t error = 0;
    char16_t buffer[256];
    int32_t count = api.display(id, "en", buffer, 256, &error);
    if (error == bufferOverflow && count > 0 && count < INT32_MAX)
    {
        std::vector<char16_t> more(static_cast<size_t>(count) + 1);
        error = 0;
        count = api.display(id, "en", more.data(), static_cast<int32_t>(more.size()), &error);
        if (error > 0 || count <= 0 || static_cast<size_t>(count) >= more.size())
            return Status::invalid;
        result.assign(more.data(), static_cast<size_t>(count));
        return Status::ok;
    }
    if (error > 0 || count <= 0 || count > 256)
        return Status::invalid;
    result.assign(buffer, static_cast<size_t>(count));
    return Status::ok;
}
}
