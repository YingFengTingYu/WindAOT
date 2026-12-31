#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <stdint.h>
#include <cstring>
#include <cwchar>
#pragma comment(lib, "ole32.lib")

#define ENTRY extern "C" __declspec(dllexport)
struct Value
{
    int32_t id, gap1, enabled, gap2;
    char* label;
};
struct Entry
{
    int16_t kind;
    Value data;
    wchar_t* title;
};

static bool valid(const Entry& e, int32_t id)
{
    return e.kind == 12 && e.data.id == id && e.data.enabled == 1
        && e.data.label && !std::strcmp(e.data.label, "a\xe9\x9b\xaa")
        && e.title && !std::wcscmp(e.title, L"\u0394a");
}

static char* replacement()
{
    auto* label = static_cast<char*>(CoTaskMemAlloc(4));
    if (label) std::memcpy(label, "new", 4);
    return label;
}

ENTRY int32_t __stdcall Inspect(Entry e)
{
    if (!valid(e, 7)) return 0;
    e.data.label[0] = 'c';
    return 1;
}

ENTRY int32_t __stdcall Change(Entry* e)
{
    if (!e || !valid(*e, e->data.id)) return 0;
    CoTaskMemFree(e->data.label);
    e->data.label = replacement();
    e->data.enabled = 0;
    e->data.id += 10;
    e->title[1] = L'b';
    return 1;
}

ENTRY void __stdcall Fill(Entry* e)
{
    e->kind = 11;
    e->data.id = 90;
    e->data.enabled = -1;
    e->data.label = replacement();
    e->title = nullptr;
}

ENTRY int32_t __stdcall Many(Entry* data, int32_t length)
{
    if (!data) return length == -1;
    if (!length) return 1;
    if (length != 2 || !valid(data[0], 3) || !valid(data[1], 4)) return 0;
    data[0].data.label[0] = 'b';
    return Change(data + 1);
}
