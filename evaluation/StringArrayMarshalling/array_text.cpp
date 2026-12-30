#include <cstdlib>
#include <cstring>
#include <cstdint>
#ifdef _WIN32
#include <objbase.h>
#define EXPORT extern "C" __declspec(dllexport)
#else
#define EXPORT extern "C" __attribute__((visibility("default")))
#endif

static const char16_t expected_text[] = u"Az文字🐣";

#ifdef _WIN32
using AutoChar = uint16_t;
static const AutoChar expected_marker = u'文';
static const char16_t expected_auto[] = u"Az文字🐣";
#else
using AutoChar = uint8_t;
static const AutoChar expected_marker = 'Q';
static const char expected_auto[] = u8"Az文字🐣";
#endif

EXPORT int32_t inspect_auto(const void* value, AutoChar marker)
{
    if (marker != expected_marker) return -1;
    if (!value) return 0;
    // Reject the wrong encoding using just the first two bytes.
    if (std::memcmp(value, expected_auto, 2) != 0) return -2;
    return std::memcmp(value, expected_auto, sizeof(expected_auto)) == 0 ? 1 : -3;
}

EXPORT int32_t inspect_text(const void* value)
{
    if (!value)
        return 0;
    const char16_t first[] = u"Az";
    if (std::memcmp(value, first, 2 * sizeof(char16_t)))
        return -1;
    return std::memcmp(value, expected_text, sizeof(expected_text)) == 0 ? 1 : -2;
}

struct TextField { const void* text; };
EXPORT int32_t inspect_field(const TextField* field)
{
    return field ? inspect_text(field->text) : -1;
}

EXPORT void* copy_text(const void* value)
{
    if (inspect_text(value) != 1)
        return nullptr;
#ifdef _WIN32
    void* result = CoTaskMemAlloc(sizeof(expected_text));
#else
    void* result = std::malloc(sizeof(expected_text));
#endif
    if (result)
        std::memcpy(result, value, sizeof(expected_text));
    return result;
}

EXPORT void fill_text(void** dest)
{
    *dest = copy_text(expected_text);
}

// Use an ASCII prefix to distinguish a byte string from UTF-16 on either endian.
EXPORT int32_t inspect_array(intptr_t a, intptr_t b, intptr_t c, const void* const* values,
                             int32_t count, int32_t scalar)
{
    if (a != 11 || b != 22 || c != 33 || scalar != 0x1f423)
        return -1;
    if (values == nullptr)
        return count == -1 ? 10 : -2;
    if (count == 0)
        return 20;
    if (count != 4 || !values[0] || values[1] || !values[2] || !values[3])
        return -3;
    const unsigned char* bytes = static_cast<const unsigned char*>(values[0]);
    if (bytes[0] && bytes[1])
    {
        if (std::strcmp(static_cast<const char*>(values[2]), "") ||
            std::strcmp(static_cast<const char*>(values[3]), "en-US"))
            return -4;
#ifdef _WIN32
        char expectedAnsi[64];
        if (!WideCharToMultiByte(CP_ACP, 0, L"Az文字🐣", -1, expectedAnsi, sizeof(expectedAnsi), nullptr, nullptr))
            return -6;
#else
        const char expectedAnsi[] = u8"Az文字🐣";
#endif
        return std::strcmp(static_cast<const char*>(values[0]), expectedAnsi) == 0 ? 30 : 31;
    }
    const char16_t expected[] = u"Az文字🐣";
    const char16_t tag[] = u"en-US";
    if (*static_cast<const char16_t*>(values[2]) != 0 ||
        std::memcmp(values[3], tag, sizeof(tag)) != 0)
        return -5;
    return std::memcmp(values[0], expected, sizeof(expected)) == 0 ? 40 : 41;
}

EXPORT int32_t update_array(void** values, int32_t count, int32_t width)
{
    if (!values || count != 2 || values[1])
        return -1;
    if (width == 0 && values[0])
        return -2;
    if (width != 0 && !values[0])
        return -3;
    const char16_t wide[] = u"回写🐣";
    const char narrow[] = "edited";
    const size_t length = width == 2 ? sizeof(wide) : sizeof(narrow);
#ifdef _WIN32
    void* copy = CoTaskMemAlloc(length);
#else
    void* copy = std::malloc(length);
#endif
    if (copy == nullptr)
        return -4;
    if (width == 2)
        std::memcpy(copy, wide, length);
    else
        std::memcpy(copy, narrow, length);
    values[1] = copy;
    return 1;
}
