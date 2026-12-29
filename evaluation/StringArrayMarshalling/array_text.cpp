#include <cstdlib>
#include <cstring>
#include <cstdint>
#ifdef _WIN32
#include <objbase.h>
#define EXPORT extern "C" __declspec(dllexport)
#else
#define EXPORT extern "C" __attribute__((visibility("default")))
#endif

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
