#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <stdint.h>
#include <cstring>
#include <cwchar>
#pragma comment(lib, "ole32.lib")

#define ENTRY extern "C" __declspec(dllexport)
struct Item
{
    int32_t id, selected;
    wchar_t* name;
};
struct Group
{
    int32_t number;
    Item first;
};

ENTRY int32_t __stdcall Update(Item* item)
{
    if (!item) return -1;
    if (item->id != 21 || item->selected || !item->name || std::wcscmp(item->name, L"alpha")) return 0;
    item->id++;
    item->selected = -1;
    item->name[0] = L'A';
    return 1;
}

ENTRY int32_t __stdcall Edit(Group* group)
{
    if (!group || group->number != 9 || group->first.id != 22 || !group->first.selected
        || !group->first.name || std::wcscmp(group->first.name, L"Alpha")) return 0;
    group->first.id++;
    group->first.selected = 0;
    return 1;
}

ENTRY int32_t __stdcall Seed(Group* group)
{
    if (!group) return 0;
    group->number = 4;
    group->first.id = 81;
    group->first.selected = 1;
    group->first.name = static_cast<wchar_t*>(CoTaskMemAlloc(sizeof(L"hello")));
    if (!group->first.name) return 0;
    std::memcpy(group->first.name, L"hello", sizeof(L"hello"));
    return 1;
}

ENTRY DECIMAL __stdcall ReverseSign(DECIMAL value)
{
    value.sign ^= DECIMAL_NEG;
    return value;
}
