// Native-only fixture. The handles are deliberately absent from the managed
// type registry. Repeated receiver runs and duplicate aliases must retain
// the first selected row, even for a hole or a slot outside that row.
#include "dn2cpp_itf_impl_index.h"
#include <cstdio>

int main()
{
    const uint32_t words[] = { 0, 0x1234abcdu, 0xffffffffu };
    const Dn2CppMethodIndexRows<Dn2CppVirtualMethodRow> packed = { words, nullptr };
    const Dn2CppMethodIndexRows<Dn2CppInterfaceMethodRow> selected = { words, nullptr };
    const Dn2CppVirtualMethodRow rows32[] = { { 65536, 1 }, { 0, 65537 } };
    const Dn2CppMethodIndexRows<Dn2CppVirtualMethodRow> wide = { nullptr, rows32 };
    if (packed[0].owner || packed[1].owner != 0xabcdu || packed[1].description != 0x1234u ||
        selected[0].owner || selected[2].owner != 65535 || selected[2].method != 65535 ||
        wide[0].owner != 65536 || wide[1].description != 65537)
        return 3;
    const Dn2CppTypeInfo type[4] = {};
    const Dn2CppTypeInfo itf[5] = {};
    const Dn2CppTypeInfo* const interfaces[] = { itf, itf + 1, itf + 2, itf, itf + 3 };
    const int32_t left[] = { 31, -1, 17 };
    const int32_t right[] = { 9, 10, 55, 57 };
    const int32_t object[] = { 0, 3, -1, 5 };
    const Dn2CppItfImplSlots maps[] = { { left, 3 }, { right, 4 }, { object, 4 } };
    const Dn2CppItfImplRow rows[] = {
        { 0, 0 }, { 1, 1 }, { 3, 1 },
        { 2, 1 }, { 1, 0 }, { 4, 2 }
    };
    const Dn2CppItfImplRange ranges[] = {
        { type + 2, 0, 3 }, { nullptr, 5, 1 }, { type, 0, 3 },
        { type + 2, 3, 2 }, { type + 1, 3, 2 }
    };
    const Dn2CppItfImplImage image = { ranges, 5, interfaces, rows, maps };
    const Dn2CppItfImplIndex index(image);
    const Dn2CppItfImplImage noRows = {};
    const Dn2CppItfImplIndex empty(noRows);
    const Dn2CppTypeInfo* const receivers[] = { nullptr, type, type + 1, type + 2, type + 3 };
    int checks = 0;
    for (const auto* receiver : receivers)
        for (const auto& target : itf)
            for (int32_t slot = -1; slot <= 4; ++slot)
            {
                int calls = 0;
                auto resolve = [&]() { ++calls; return &target; };
                if (empty.lookup(receiver, slot, resolve) != -1 || calls != 0)
                    return 1;
                int32_t expected = -1;
                const bool valid = slot >= 0 && receiver != type + 3;
                if (valid)
                {
                    if (receiver == nullptr)
                        expected = &target == itf + 3 && slot < 4 ? object[slot] : -1;
                    else if (receiver == type + 1)
                    {
                        if (&target == itf + 1 && slot < 3) expected = left[slot];
                        if (&target == itf + 2 && slot < 4) expected = right[slot];
                    }
                    else
                    {
                        if (&target == itf && slot < 3) expected = left[slot];
                        if (&target == itf + 1 && slot < 4) expected = right[slot];
                        if (receiver == type + 2 && &target == itf + 2 && slot < 4) expected = right[slot];
                    }
                }
                if (index.lookup(receiver, slot, resolve) != expected || calls != (valid ? 1 : 0))
                    return 2;
                ++checks;
            }
    std::printf("PASS %d implementation slot lookups and empty directory checks\n", checks);
}
