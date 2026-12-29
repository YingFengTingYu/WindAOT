// Native CultureData queries, following the ICU contracts in dotnet/runtime's
// System.Globalization.Native/pal_locale.c and pal_localeStringData.c.
#ifndef DN2CPP_INVARIANT_GLOBALIZATION
#include "platform/dn2cpp_icu_locale.h"
#include "dn2cpp_android_globalization.h"

#include <algorithm>
#include <cstdio>
#include <cstring>
#include <memory>
#include <mutex>

#if defined(_WIN32)
#include <windows.h>
#elif defined(__linux__) && !defined(__ANDROID__) && !defined(__EMSCRIPTEN__)
#include <dlfcn.h>
#endif

#ifdef DN2CPP_ANDROID_ICU
#include <cstdlib>

extern "C"
{
int32_t GlobalizationNative_LoadICU();
int32_t GlobalizationNative_IsPredefinedLocale(const char16_t*);
int32_t GlobalizationNative_GetSortHandle(const char*, void**);
void GlobalizationNative_CloseSortHandle(void*);
int32_t GlobalizationNative_CompareString(void*, const char16_t*, int32_t, const char16_t*, int32_t, int32_t);
int32_t GlobalizationNative_GetSortKey(void*, const char16_t*, int32_t, uint8_t*, int32_t, int32_t);
}

// Shared by emitted P/Invokes and projected CultureInfo/CompareInfo/TextInfo.
// The pack installs process-wide ICU function pointers. Calling a locale
// function before LoadICU succeeds would dereference an uninitialized slot.
extern "C" int32_t dn2cpp_android_load_icu()
{
    static const int32_t available = GlobalizationNative_LoadICU();
    if (!available)
    {
        std::fputs("System.Globalization.Native could not load Android system ICU.\n", stderr);
        std::abort();
    }
    return available;
}

bool dn2cpp_android_icu::resourceName(const char16_t* name, int32_t length, std::u16string& result)
{
    dn2cpp_android_load_icu();
    std::u16string input(name, static_cast<size_t>(length));
    size_t sort = input.find(u'_');
    if (sort != std::u16string::npos)
        input.replace(sort, 1, u"@collation=");
    char16_t buffer[157] = {};
    if (!GlobalizationNative_GetLocaleName(input.c_str(), buffer, 157))
        return false;
    result.assign(buffer, std::find(buffer, buffer + 157, u'\0'));
    return true;
}
#endif

namespace dn2cpp_icu_locale
{
namespace
{
// ICU's public C ABI uses int32_t lengths, a signed UErrorCode and native
// UTF-16 code units. No development headers or import library are required.
constexpr int32_t localeCapacity = 157;
static_assert(sizeof(char16_t) == 2, "ICU requires UTF-16 code units");
using Collator = std::shared_ptr<void>;

#ifdef DN2CPP_ANDROID_ICU
}

uint32_t supplementaryCase(uint32_t scalar, bool upper, uint32_t fallback)
{
    if (scalar < 0x10000u || scalar > 0x10ffffu)
        return fallback;
    dn2cpp_android_load_icu();
    scalar -= 0x10000u;
    char16_t source[2] = {static_cast<char16_t>(0xd800u + (scalar >> 10)),
                          static_cast<char16_t>(0xdc00u + (scalar & 0x3ffu))};
    char16_t mapped[2] = {};
    GlobalizationNative_ChangeCase(source, 2, mapped, 2, upper);
    if ((mapped[0] & 0xfc00) != 0xd800 || (mapped[1] & 0xfc00) != 0xdc00)
        return fallback;
    return 0x10000u + ((mapped[0] - 0xd800u) << 10) + (mapped[1] - 0xdc00u);
}

Status predefined(const char16_t* name, int32_t length, bool& result)
{
    dn2cpp_android_load_icu();
    std::u16string id(name, static_cast<size_t>(length));
    result = GlobalizationNative_IsPredefinedLocale(id.c_str()) != 0;
    return Status::ok;
}

static Status localeInfo(const std::u16string& name, uint32_t type, std::u16string& result)
{
    // CultureData.IcuGetLocaleInfo uses the same keyword capacity and
    // returns String.Empty on failure, including insufficient buffer.
    char16_t buffer[100] = {};
    if (!GlobalizationNative_GetLocaleInfoString(name.c_str(), type, buffer, 100, nullptr))
        buffer[0] = 0;
    result.assign(buffer, std::find(buffer, buffer + 100, u'\0'));
    return Status::ok;
}

Status parent(const char16_t* realName, int32_t length, std::u16string& result)
{
    dn2cpp_android_load_icu();
    return localeInfo(std::u16string(realName, static_cast<size_t>(length)), 0x6d, result); // ParentName
}

Status english(const char16_t* requested, int32_t length, std::u16string& result)
{
    std::u16string resources;
    if (!dn2cpp_android_icu::resourceName(requested, length, resources))
        return Status::invalid;
    return localeInfo(resources, 0x72, result); // EnglishDisplayName
}

namespace
{
#else
constexpr int32_t languageCapacity = 12;
constexpr int32_t bufferOverflow = 15;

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
    using Case = int32_t (DN2CPP_ICU_CALL *)(int32_t);
    Case upper = nullptr;
    Case lower = nullptr;
    Module module = nullptr;
    int suffix = 0;
    Locale name = nullptr;
    Locale language = nullptr;
    Locale canonicalize = nullptr;
    Locale getParent = nullptr;
    Display display = nullptr;
    Open open = nullptr;
    Close close = nullptr;
};

struct CollationApi
{
    using Open = void* (DN2CPP_ICU_CALL *)(const char*, int32_t*);
    using Rules = const char16_t* (DN2CPP_ICU_CALL *)(const void*, int32_t*);
    using Tailor = void* (DN2CPP_ICU_CALL *)(const char16_t*, int32_t, int32_t, int32_t, void*, int32_t*);
    using Compare = int32_t (DN2CPP_ICU_CALL *)(const void*, const char16_t*, int32_t, const char16_t*, int32_t);
    using Key = int32_t (DN2CPP_ICU_CALL *)(const void*, const char16_t*, int32_t, uint8_t*, int32_t);
    Open open = nullptr;
    Api::Close close = nullptr;
    Rules rules = nullptr;
    Tailor tailor = nullptr;
    Compare compare = nullptr;
    Key key = nullptr;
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
    api.module = module;
    api.suffix = major;
    api.name = load<Api::Locale>(module, "uloc_getName", major);
    if (api.name == nullptr)
        return false;
    api.language = load<Api::Locale>(module, "uloc_getLanguage", major);
    api.canonicalize = load<Api::Locale>(module, "uloc_canonicalize", major);
    api.getParent = load<Api::Locale>(module, "uloc_getParent", major);
    api.display = load<Api::Display>(module, "uloc_getDisplayName", major);
    api.open = load<Api::Open>(module, "ures_open", major);
    api.close = load<Api::Close>(module, "ures_close", major);
    // Optional exports from the already loaded ICU module. Locale queries
    // remain available even when one of the two casing functions is absent.
    api.upper = load<Api::Case>(module, "u_toupper", major);
    api.lower = load<Api::Case>(module, "u_tolower", major);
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

uint32_t supplementaryCase(uint32_t scalar, bool upper, uint32_t fallback)
{
    if (scalar < 0x10000u || scalar > 0x10ffffu)
        return fallback;
    const Api& api = systemIcu();
    if (api.upper == nullptr || api.lower == nullptr)
        return fallback;
    uint32_t mapped = static_cast<uint32_t>((upper ? api.upper : api.lower)(static_cast<int32_t>(scalar)));
    return mapped >= 0x10000u && mapped <= 0x10ffffu ? mapped : fallback;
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

namespace
{
// Resolve collators independently so a missing i18n library does not
// disable locale queries. The ICU core module stays resident.
CollationApi resolveCollation()
{
    const Api& core = systemIcu();
    if (!core.module)
        return {};
    Module module = core.module;
#if defined(__linux__) && !defined(__ANDROID__) && !defined(__EMSCRIPTEN__)
    // Versioned ICU installations require both the soname and the same
    // suffix on every export. Do not mix collators from different versions.
    char library[40];
    if (core.suffix != 0)
        std::snprintf(library, sizeof(library), "libicui18n.so.%d", core.suffix);
    else
        std::snprintf(library, sizeof(library), "libicui18n.so");
    module = ::dlopen(library, RTLD_LOCAL | RTLD_NOW);
    if (!module)
        return {};
#endif
    CollationApi api;
    api.open = load<CollationApi::Open>(module, "ucol_open", core.suffix);
    api.close = load<Api::Close>(module, "ucol_close", core.suffix);
    api.rules = load<CollationApi::Rules>(module, "ucol_getRules", core.suffix);
    api.tailor = load<CollationApi::Tailor>(module, "ucol_openRules", core.suffix);
    api.compare = load<CollationApi::Compare>(module, "ucol_strcoll", core.suffix);
    api.key = load<CollationApi::Key>(module, "ucol_getSortKey", core.suffix);
    if (api.open && api.close && api.compare && api.key)
        return api;
#if defined(__linux__) && !defined(__ANDROID__) && !defined(__EMSCRIPTEN__)
    ::dlclose(module);
#endif
    return {};
}

const CollationApi& collation()
{
    static const CollationApi api = resolveCollation();
    return api;
}

// Adapted from dotnet/runtime v11.0.1, src/native/libs/System.Globalization.Native/
// pal_collation.c (MIT, Copyright (c) .NET Foundation and Contributors).
// ICU secondary strength discards case, width and kana differences together.
// Restore the latter two using the same ordering as CompareOptions.IgnoreCase.
void preserveWidthAndKana(std::u16string& rules)
{
    auto pair = [&](char16_t first, char16_t second) {
        rules.push_back(u'&');
        if ((first >= 0x21 && first <= 0x2f) || (first >= 0x3a && first <= 0x40) ||
            (first >= 0x5b && first <= 0x60) || (first >= 0x7b && first <= 0x7e))
            rules.push_back(u'\\');
        rules.push_back(first);
        rules.push_back(u'<');
        rules.push_back(second);
    };

    // A voiced kana's decomposition already follows its base letter.
    for (int h = 0x3041; h <= 0x309d; ++h)
    {
        if ((h >= 0x304c && h <= 0x3062 && h % 2 == 0) || h == 0x3065 || h == 0x3067 ||
            h == 0x3069 || (h >= 0x3070 && h <= 0x307d && (h - 0x306f) % 3 != 0) ||
            h == 0x3094 || (h > 0x3096 && h < 0x309d))
            continue;
        pair(static_cast<char16_t>(h), static_cast<char16_t>(h + 0x60));
    }
    for (int ch = 0x21; ch <= 0x7e; ++ch)
        if (ch != u'\\')
            pair(static_cast<char16_t>(ch), static_cast<char16_t>(ch + 0xfee0));
    const char16_t symbols[] = { 0x00a2, 0x00a3, 0x00ac, 0x00af, 0x00a6, 0x00a5, 0x20a9 };
    int code = 0xffe0;
    for (char16_t c : symbols)
        pair(c, static_cast<char16_t>(code++));
    const char16_t kana[] = {
        0x3002, 0x300c, 0x300d, 0x3001, 0x30fb, 0x30f2, 0x30a1, 0x30a3, 0x30a5, 0x30a7, 0x30a9, 0x30e3,
        0x30e5, 0x30e7, 0x30c3, 0x30a2, 0x30a4, 0x30a6, 0x30a8, 0x30aa, 0x30ab, 0x30ad, 0x30af, 0x30b1,
        0x30b3, 0x30b5, 0x30b7, 0x30b9, 0x30bb, 0x30bd, 0x30bf, 0x30c1, 0x30c4, 0x30c6, 0x30c8, 0x30ca,
        0x30cb, 0x30cc, 0x30cd, 0x30ce, 0x30cf, 0x30d2, 0x30d5, 0x30d8, 0x30db, 0x30de, 0x30df, 0x30e0,
        0x30e1, 0x30e2, 0x30e4, 0x30e6, 0x30e8, 0x30e9, 0x30ea, 0x30eb, 0x30ec, 0x30ed, 0x30ef, 0x30f3
    };
    code = 0xff61;
    for (char16_t c : kana)
    {
        if (code == 0xff70) ++code; // No pair for the prolonged sound mark.
        pair(c, static_cast<char16_t>(code++));
    }
    pair(0x3164, 0xffa0);
    code = 0x3131;
    for (int ch = 0xffa1; ch <= 0xffdc; ++ch)
        if (ch <= 0xffbe || (ch >= 0xffc2 && (ch - 0xffc2) % 8 < 6))
            pair(static_cast<char16_t>(code++), static_cast<char16_t>(ch));

    // Keep fullwidth Latin pairs case-insensitive under the added rules.
    for (int ch = 0xff21; ch <= 0xff3a; ++ch)
    {
        rules.push_back(u'&');
        rules.push_back(static_cast<char16_t>(ch + 0x20));
        rules.push_back(u'=');
        rules.push_back(static_cast<char16_t>(ch));
    }
    rules.append(u"&a=a");
}

Collator openCollator(const CollationApi& api, const char16_t* name, int32_t length, bool ignoreCase)
{
    std::string id;
    for (int32_t i = 0; i < length; ++i)
    {
        if (name[i] == u'_')
            id += "@collation=";
        else
            id.push_back(static_cast<char>(name[i]));
    }
    int32_t err = 0;
    auto release = [&api](void* p) { if (p) api.close(p); };
    Collator base(api.open(id.c_str(), &err), release);
    if (err > 0 || !base)
        return {};
    if (!ignoreCase)
        return base;
    int32_t count = 0;
    const char16_t* localeRules = api.rules(base.get(), &count);
    if (count < 0 || count > INT32_MAX - 2048 || (count != 0 && !localeRules))
        return {};
    std::u16string rules;
    rules.reserve(static_cast<size_t>(count) + 2048);
    if (count != 0)
        rules.append(localeRules, static_cast<size_t>(count));
    preserveWidthAndKana(rules);
    constexpr int32_t defaultNormalization = -1, secondaryStrength = 1;
    err = 0;
    Collator result(api.tailor(rules.data(), static_cast<int32_t>(rules.size()),
                               defaultNormalization, secondaryStrength, nullptr, &err), release);
    return err > 0 ? Collator{} : result;
}

#endif

// Published collators are immutable. Keep a bounded number of locales live,
// with a lease across calls so eviction cannot invalidate an in-flight read.
template<typename Open>
Collator acquire(const char16_t* name, int32_t length, bool ignoreCase, Open open)
{
    struct Entry
    {
        std::u16string name;
        bool ignoreCase = false;
        Collator handle;
    };
    struct Cache
    {
        std::mutex mutex;
        Entry entries[16];
        unsigned next = 0;
    };
    // Process-lifetime cache, also available to late managed finalizers.
    static Cache* const cache = new Cache;
    std::lock_guard<std::mutex> lock(cache->mutex);
    for (const auto& entry : cache->entries)
        if (entry.handle && entry.ignoreCase == ignoreCase && entry.name.size() == static_cast<size_t>(length)
            && (length == 0 || std::memcmp(entry.name.data(), name, static_cast<size_t>(length) * sizeof(char16_t)) == 0))
            return entry.handle;
    auto handle = open();
    if (handle)
    {
        Entry& entry = cache->entries[cache->next++ % 16];
        entry.name.assign(name, static_cast<size_t>(length));
        entry.ignoreCase = ignoreCase;
        entry.handle = handle;
    }
    return handle;
}

#if defined(_WIN32)
// On older Windows, fall back to the same NLS entry points as CompareInfo.Nls.
// Resolve the Vista APIs dynamically so that older loaders can still run.
struct Nls
{
    using Compare = int (WINAPI *)(LPCWSTR, DWORD, LPCWSTR, int, LPCWSTR, int, LPNLSVERSIONINFO, LPVOID, LPARAM);
    using Map = int (WINAPI *)(LPCWSTR, DWORD, LPCWSTR, int, LPWSTR, int, LPNLSVERSIONINFO, LPVOID, LPARAM);
    Compare compare;
    Map map;
    Nls()
    {
        Module module = ::GetModuleHandleW(L"kernel32.dll");
        compare = load<Compare>(module, "CompareStringEx", 0);
        map = load<Map>(module, "LCMapStringEx", 0);
    }
};

Status windowsCollation(const char16_t* name, int32_t nameLength, const char16_t* left, int32_t leftLength,
                        const char16_t* right, int32_t rightLength, int32_t options,
                        int32_t* result, std::vector<uint8_t>* key)
{
    static_assert(sizeof(wchar_t) == sizeof(char16_t), "NLS requires UTF-16");
    static const Nls nls;
    wchar_t localeName[localeCapacity];
    std::copy(name, name + nameLength, localeName);
    localeName[nameLength] = 0;
    const bool extended = nls.compare && nls.map;
    DWORD flags = options ? NORM_IGNORECASE : 0;
    LCID id = LOCALE_INVARIANT;
    if (extended)
        flags |= NORM_LINGUISTIC_CASING;
    else if (nameLength != 0)
    {
        // CompareStringW takes LCIDs. Only use the default locale when
        // it actually matches the requested name on a pre-Vista OS.
        id = ::GetUserDefaultLCID();
        wchar_t userName[32];
        int written = ::GetLocaleInfoW(id, LOCALE_SISO639LANGNAME, userName, 16);
        if (written <= 0)
            return Status::unavailable;
        userName[written - 1] = L'-';
        if (!::GetLocaleInfoW(id, LOCALE_SISO3166CTRYNAME, userName + written, 16)
            || ::lstrcmpiW(userName, localeName) != 0)
            return Status::unavailable;
    }

    LPCWSTR first = reinterpret_cast<LPCWSTR>(left);
    if (result)
    {
        LPCWSTR second = reinterpret_cast<LPCWSTR>(right);
        int rc = extended
            ? nls.compare(localeName, flags, first, leftLength, second, rightLength, nullptr, nullptr, 0)
            : ::CompareStringW(id, flags, first, leftLength, second, rightLength);
        if (!rc)
            return Status::unavailable;
        *result = rc - CSTR_EQUAL;
        return Status::ok;
    }
    // LCMapString rejects a zero character count, even for L"".
    int count = leftLength ? leftLength : -1;
    auto getKey = [&](LPWSTR out, int bytes) {
        return extended
            ? nls.map(localeName, flags | LCMAP_SORTKEY, first, count, out, bytes, nullptr, nullptr, 0)
            : ::LCMapStringW(id, flags | LCMAP_SORTKEY, first, count, out, bytes);
    };
    int needed = getKey(nullptr, 0);
    if (needed <= 0)
        return Status::unavailable;
    std::vector<uint8_t> bytes(static_cast<size_t>(needed));
    if (getKey(reinterpret_cast<LPWSTR>(bytes.data()), needed) != needed || bytes.back() != 0)
        return Status::unavailable;
    key->swap(bytes);
    return Status::ok;
}
#endif

Status collate(const char16_t* name, int32_t nameLength, const char16_t* left, int32_t leftLength,
               const char16_t* right, int32_t rightLength, int32_t options,
               int32_t* result, std::vector<uint8_t>* key)
{
#ifdef DN2CPP_ANDROID_ICU
    // CompareInfo dispatches ordinal comparisons separately. The pack PAL
    // accepts the linguistic flags through NumericOrdering and StringSort.
    if ((static_cast<uint32_t>(options) & ~0x2000003fu) != 0)
#else
    if (options != 0 && options != 1)
#endif
        return Status::unavailable;
    if (nameLength < 0 || nameLength >= localeCapacity || leftLength < 0 || rightLength < 0 ||
        (!name && nameLength) || (!left && leftLength) || (!right && rightLength))
        return Status::invalid;
    for (int32_t i = 0; i < nameLength; ++i)
        if (name[i] == u'\0' || name[i] > 0x7f || name[i] == u'/')
            return Status::invalid;
    // Invariant means root, not the machine default. An empty span may be
    // null or one-past-the-end, but ICU and NLS may read its first unit.
    if (!nameLength) name = u"";
    if (!leftLength) left = u"";
    if (!rightLength) right = u"";
#ifdef DN2CPP_ANDROID_ICU
    // The PAL caches the different CompareOptions in each SortHandle.
    dn2cpp_android_load_icu();
    auto handle = acquire(name, nameLength, false, [&]() -> Collator {
        std::u16string resources;
        if (!dn2cpp_android_icu::resourceName(name, nameLength, resources))
            return {};
        std::string id(resources.begin(), resources.end());
        void* sort = nullptr;
        if (GlobalizationNative_GetSortHandle(id.c_str(), &sort) != 0 || !sort)
            return {};
        return Collator(sort, GlobalizationNative_CloseSortHandle);
    });
    if (!handle)
        return Status::unavailable;
    if (result)
        *result = GlobalizationNative_CompareString(handle.get(), left, leftLength, right, rightLength, options);
    auto getKey = [&](uint8_t* out, int32_t length) {
        return GlobalizationNative_GetSortKey(handle.get(), left, leftLength, out, length, options);
    };
#else
    const CollationApi& api = collation();
    if (!api.open)
    {
#if defined(_WIN32)
        return windowsCollation(name, nameLength, left, leftLength, right, rightLength, options, result, key);
#else
        return Status::unavailable;
#endif
    }
    if (options && (!api.rules || !api.tailor))
        return Status::unavailable;
    auto handle = acquire(name, nameLength, options != 0, [&] {
        return openCollator(api, name, nameLength, options != 0);
    });
    if (!handle)
        return Status::unavailable;
    if (result)
        *result = api.compare(handle.get(), left, leftLength, right, rightLength);
    auto getKey = [&](uint8_t* out, int32_t length) {
        return api.key(handle.get(), left, leftLength, out, length);
    };
#endif
    if (!result)
    {
        int32_t count = getKey(nullptr, 0);
        if (count <= 0)
            return Status::unavailable;
        std::vector<uint8_t> bytes(static_cast<size_t>(count));
        if (getKey(bytes.data(), count) != count || bytes.back() != 0)
            return Status::unavailable;
        key->swap(bytes);
    }
    return Status::ok;
}
}

Status compare(const char16_t* name, int32_t nameLength,
               const char16_t* left, int32_t leftLength, const char16_t* right, int32_t rightLength,
               int32_t options, int32_t& result)
{
    return collate(name, nameLength, left, leftLength, right, rightLength, options, &result, nullptr);
}

Status sortKey(const char16_t* name, int32_t nameLength, const char16_t* text, int32_t length,
               int32_t options, std::vector<uint8_t>& result)
{
    return collate(name, nameLength, text, length, nullptr, 0, options, nullptr, &result);
}
}
#endif
