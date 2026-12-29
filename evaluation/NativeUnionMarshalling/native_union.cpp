#include <cstdint>
#include <cstring>
#ifdef _WIN32
#include <windows.h>
#define EXPORT extern "C" __declspec(dllexport)
#else
#include <cerrno>
#define EXPORT extern "C" __attribute__((visibility("default")))
#endif

// Pack=1: the managed stride is four bytes and the native stride is seven.
EXPORT int32_t edit(unsigned char* data)
{
    if (!data) return 0;
    for (int i = 0; i != 2; ++i)
    {
        unsigned char* row = data + i * 7;
        int32_t flag;
        uint16_t tag;
        std::memcpy(&flag, row + 1, sizeof flag);
        std::memcpy(&tag, row + 5, sizeof tag);
        if (row[0] != 7 + i || flag != 1 - i || tag != 18 + i) return -1;
        flag = i ? 0x200 : 0;
        tag = 999;
        std::memcpy(row + 1, &flag, sizeof flag);
        std::memcpy(row + 5, &tag, sizeof tag);
    }
#ifdef _WIN32
    SetLastError(73);
#else
    errno = 73;
#endif
    return 1;
}

EXPORT int32_t cells(unsigned char* data)
{
    int32_t first, second;
    std::memcpy(&first, data, sizeof first);
    std::memcpy(&second, data + 5, sizeof second);
    if (first != 1 || second != 0 || data[4] != 17 || data[9] != 35) return 0;
    std::memcpy(data + 5, &first, sizeof first);
    data[9] = 42;
    return 1;
}

EXPORT void assign(unsigned char* first, unsigned char* second)
{
    first[4] = 11;
    second[4] = 22;
}

EXPORT void update_message(intptr_t token, void* data)
{
    intptr_t slots[24];
    std::memcpy(slots, data, sizeof slots);
    const int32_t kind = token == 77 && slots[1] == 52 && slots[2] == 0x0200 && slots[23] == 71 ? 1 : -1;
    std::memset(slots, 0, sizeof slots);
    std::memcpy(slots, &kind, sizeof kind);
    slots[1] = 39;
    slots[2] = 0x0300;
    slots[3] = 41;
    slots[4] = 43;
    slots[23] = 987;
    std::memcpy(data, slots, sizeof slots);
}

struct Fields
{
    uint32_t flag;
    uint16_t count, code, scan, symbol;
    uint32_t state;
};

struct Record
{
    uint16_t kind, reserved;
    Fields fields;
};

static_assert(sizeof(Fields) == 16 && sizeof(Record) == 20, "field sizes");

EXPORT int32_t fill_records(intptr_t token, void* output, uint32_t count, uint32_t* written)
{
    *written = 0;
    if (token != 9 || !output || count != 2)
        return 0;
    uint16_t initial;
    std::memcpy(&initial, output, sizeof initial);
    if (initial != 0)
        return 0;
    const Record items[2] = {
        {11, 12, {0x0200, 13, 14, 15, 0x4e2d, 0x12345678}},
        {21, 22, {0x01000001, 23, 24, 25, 0x6162, 0x44221155}}
    };
    std::memcpy(output, items, sizeof items);
    *written = count;
    return 1;
}

EXPORT uint32_t update_reversed(void* data)
{
    uint32_t sent;
    std::memcpy(&sent, data, sizeof sent);
    const Fields result = {0x0200, 13, 14, 15, 0x4e2d, 0x12345678};
    std::memcpy(data, &result, sizeof result);
    return sent;
}

// A one-byte encoding places the marker in the second byte. Both layouts hold at least two bytes.
EXPORT int32_t read_width(unsigned char* data)
{
    const int32_t width = data[1] == 126 ? 1 : 2;
    data[0] = 'Y';
    data[1] = 'K';
    return width;
}
