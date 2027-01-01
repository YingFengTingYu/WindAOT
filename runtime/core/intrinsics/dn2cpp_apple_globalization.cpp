// CoreLib's native CultureInfo payload shares the same target pack as managed
// calendar and formatting code. iOS uses the Foundation hybrid API, even
// though its static archive also exports compatibility stubs for desktop ICU.
#if defined(WINDAOT_LOCKED_APPLE_PAL) && !defined(DN2CPP_INVARIANT_GLOBALIZATION)

#include "dn2cpp_core.h"
#include "dn2cpp_collator_cache.h"
#include "platform/dn2cpp_icu_locale.h"
#include <TargetConditionals.h>
#include <algorithm>
#include <cstdlib>
#include <cstring>
#include <memory>

extern "C"
{
#if TARGET_OS_IPHONE
int32_t GlobalizationNative_IsPredefinedLocaleNative(const char*);
char* GlobalizationNative_GetLocaleInfoStringNative(const char*, uint32_t, const char*);
int32_t GlobalizationNative_ChangeCaseInvariantNative(const char16_t*, int32_t, char16_t*, int32_t, int32_t);
int32_t GlobalizationNative_CompareStringNative(const char16_t*, int32_t, const char16_t*, int32_t,
                                                const char16_t*, int32_t, int32_t);
int32_t GlobalizationNative_GetSortKeyNative(const char16_t*, int32_t, const char16_t*, int32_t,
                                             uint8_t*, int32_t, int32_t);
#else
int32_t GlobalizationNative_LoadICU();
int32_t GlobalizationNative_GetLocaleName(const char16_t*, char16_t*, int32_t);
int32_t GlobalizationNative_IsPredefinedLocale(const char16_t*);
int32_t GlobalizationNative_GetLocaleInfoString(const char16_t*, uint32_t, char16_t*, int32_t, const char16_t*);
void GlobalizationNative_ChangeCaseInvariant(const char16_t*, int32_t, char16_t*, int32_t, int32_t);
int32_t GlobalizationNative_GetSortHandle(const char*, void**);
void GlobalizationNative_CloseSortHandle(void*);
int32_t GlobalizationNative_CompareString(void*, const char16_t*, int32_t, const char16_t*, int32_t, int32_t);
int32_t GlobalizationNative_GetSortKey(void*, const char16_t*, int32_t, uint8_t*, int32_t, int32_t);
#endif
}

#if !TARGET_OS_IPHONE
// LoadICU writes process-wide function pointers in the target PAL. Use the
// same initialization guard for startup, calendar probes and locale queries.
extern "C" int32_t dn2cpp_apple_load_icu()
{
    static const int32_t available = GlobalizationNative_LoadICU();
    return available;
}
#endif

namespace dn2cpp_icu_locale
{
namespace
{
constexpr int32_t localeCapacity = 157;

bool validLocale(const char16_t* name, int32_t length)
{
    if (length < 0 || length >= localeCapacity || (!name && length)) return false;
    for (int32_t i = 0; i < length; i++)
        if (!name[i] || name[i] > 0x7f || name[i] == u'/') return false;
    return true;
}

#if !TARGET_OS_IPHONE
bool resourceName(std::u16string& id)
{
    if (id.empty()) return true;
    // CoreLib uses a distinct ICU resource name for alternate sort orders.
    const auto sort = id.find(u'_');
    if (sort != std::u16string::npos)
        id.replace(sort, 1, u"@collation=");
    char16_t buffer[localeCapacity] = {};
    if (!GlobalizationNative_GetLocaleName(id.c_str(), buffer, localeCapacity)) return false;
    id.assign(buffer, std::find(buffer, buffer + localeCapacity, u'\0'));
    return true;
}
#endif

Status localeInfo(const char16_t* name, int32_t length, bool displayName, std::u16string& result)
{
    if (!validLocale(name, length)) return Status::invalid;
    if (!length) name = u"";
    // LocaleStringData.EnglishDisplayName and ParentName
    const uint32_t type = displayName ? 0x72 : 0x6d;
#if TARGET_OS_IPHONE
    std::string id(name, name + length);
    // pal_locale.m returns a strdup copy, owned by the caller.
    std::unique_ptr<char, decltype(&std::free)> text(
        GlobalizationNative_GetLocaleInfoStringNative(id.c_str(), type, nullptr), &std::free);
    if (!text) return Status::invalid;
    const int32_t bytes = static_cast<int32_t>(std::strlen(text.get()));
    result.resize(static_cast<size_t>(bytes) + 1);
    result.resize(static_cast<size_t>(dn2cpp_utf8_to_utf16(text.get(), bytes, &result[0])));
#else
    if (!dn2cpp_apple_load_icu()) return Status::unavailable;
    std::u16string id(name, static_cast<size_t>(length));
    if (displayName && !resourceName(id)) return Status::invalid;
    char16_t text[100] = {};
    if (!GlobalizationNative_GetLocaleInfoString(id.c_str(), type, text, 100, nullptr))
        text[0] = 0;
    result.assign(text, std::find(text, text + 100, u'\0'));
#endif
    return Status::ok;
}

Status collate(const char16_t* name, int32_t nameLength,
               const char16_t* left, int32_t leftLength, const char16_t* right, int32_t rightLength,
               int32_t options, int32_t* order, std::vector<uint8_t>* key)
{
    if (!validLocale(name, nameLength) || leftLength < 0 || rightLength < 0 ||
        (!left && leftLength) || (!right && rightLength))
        return Status::invalid;
    if (!nameLength) name = u"";
    if (!leftLength) left = u"";
    if (!rightLength) right = u"";
#if TARGET_OS_IPHONE
    if (order)
    {
        *order = GlobalizationNative_CompareStringNative(name, nameLength, left, leftLength,
                                                        right, rightLength, options);
        // The hybrid PAL reports unsupported comparison options with -2.
        return *order == -2 ? Status::unavailable : Status::ok;
    }
    auto getKey = [&](uint8_t* out, int32_t length) {
        return GlobalizationNative_GetSortKeyNative(name, nameLength, left, leftLength, out, length, options);
    };
#else
    if (!dn2cpp_apple_load_icu()) return Status::unavailable;
    // The PAL stores option-specific collators inside each SortHandle. In
    // particular, constructing an ICU tailoring for every calendar token
    // comparison can make even a single date parse take several minutes.
    auto handle = acquire(name, nameLength, false, [&]() -> Collator {
        std::u16string locale(name, static_cast<size_t>(nameLength));
        if (!resourceName(locale)) return {};
        std::string id(locale.begin(), locale.end());
        void* sort = nullptr;
        if (GlobalizationNative_GetSortHandle(id.c_str(), &sort) != 0 || !sort) return {};
        return Collator(sort, &GlobalizationNative_CloseSortHandle);
    });
    if (!handle) return Status::unavailable;
    if (order)
    {
        *order = GlobalizationNative_CompareString(handle.get(), left, leftLength, right, rightLength, options);
        return Status::ok;
    }
    auto getKey = [&](uint8_t* out, int32_t length) {
        return GlobalizationNative_GetSortKey(handle.get(), left, leftLength, out, length, options);
    };
#endif
    // Foundation returns binary UTF-16 keys. Only ICU guarantees a trailing zero.
    const int32_t count = getKey(nullptr, 0);
    if (count <= 0) return Status::unavailable;
    std::vector<uint8_t> bytes(static_cast<size_t>(count));
    if (getKey(bytes.data(), count) != count) return Status::unavailable;
    key->swap(bytes);
    return Status::ok;
}
}

Status predefined(const char16_t* name, int32_t length, bool& result)
{
    if (!validLocale(name, length)) return Status::invalid;
    if (!length) name = u"";
#if TARGET_OS_IPHONE
    const std::string id(name, name + length);
    result = GlobalizationNative_IsPredefinedLocaleNative(id.c_str()) != 0;
#else
    if (!dn2cpp_apple_load_icu()) return Status::unavailable;
    const std::u16string id(name, static_cast<size_t>(length));
    result = GlobalizationNative_IsPredefinedLocale(id.c_str()) != 0;
#endif
    return Status::ok;
}

Status parent(const char16_t* name, int32_t length, std::u16string& result)
{
    return localeInfo(name, length, false, result);
}

Status english(const char16_t* name, int32_t length, std::u16string& result)
{
    return localeInfo(name, length, true, result);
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

uint32_t supplementaryCase(uint32_t scalar, bool upper, uint32_t fallback)
{
    if (scalar < 0x10000u || scalar > 0x10ffffu) return fallback;
    scalar -= 0x10000u;
    char16_t input[] = {static_cast<char16_t>(0xd800u + (scalar >> 10)),
                        static_cast<char16_t>(0xdc00u + (scalar & 1023))};
    char16_t output[2] = {};
#if TARGET_OS_IPHONE
    if (GlobalizationNative_ChangeCaseInvariantNative(input, 2, output, 2, upper) != 0) return fallback;
#else
    if (!dn2cpp_apple_load_icu()) return fallback;
    GlobalizationNative_ChangeCaseInvariant(input, 2, output, 2, upper);
#endif
    if ((output[0] & 0xfc00) != 0xd800 || (output[1] & 0xfc00) != 0xdc00) return fallback;
    return 0x10000u + ((output[0] - 0xd800u) << 10) + (output[1] - 0xdc00u);
}
}
#endif
