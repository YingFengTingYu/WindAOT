// Header-only fixture. Use oversized backing buffers even on the rejection
// path. A missing check must fail an assertion without accessing invalid memory.
#include "dn2cpp_core.h"
#include <cstdio>
#include <cstring>

Dn2CppTypeInfo dn2cpp_invalid_program_exception_type{};
[[noreturn]] void dn2cpp_throw_of(const Dn2CppTypeInfo* type)
{
    throw type;
}

template<class Test>
bool rejected(Test test)
{
    try { test(); }
    catch (const Dn2CppTypeInfo* type) { return type == &dn2cpp_invalid_program_exception_type; }
    return false;
}

int main()
{
    uint8_t source[32], buffer[32], initial[32];
    std::memset(source, 0x55, sizeof(source));
    std::memset(buffer, 0xaa, sizeof(buffer));
    std::memcpy(initial, buffer, sizeof(buffer));
    if (!rejected([&] { Dn2CppSlotAccess<8, 16>::copy(buffer, source, true); }) ||
        !rejected([&] { Dn2CppSlotAccess<1, 2>::copy(buffer, source, false); }) ||
        !rejected([&] { (void)Dn2CppSlotAccess<2, 4>::address(source); }) ||
        !rejected([] { (void)dn2cpp_checked_slot_bytes(9, 8); }) ||
        !rejected([] { (void)dn2cpp_checked_slot_bytes(static_cast<size_t>(-1), 4); }) ||
        !rejected([&] { (void)dn2cpp_checked_slot_field(source, 4, 4, 4); }) ||
        !rejected([&] { (void)dn2cpp_checked_slot_field(source, 4, 8, 0); }) ||
        std::memcmp(initial, buffer, sizeof(buffer)) != 0)
        return 1;
    Dn2CppSlotAccess<16, 8>::copy(buffer, source, true);
    Dn2CppSlotAccess<8, 8>::copy(buffer + 8, source, false);
    if (std::memcmp(source, buffer, 16) != 0 || std::memcmp(initial + 16, buffer + 16, 16) != 0 ||
        Dn2CppSlotAccess<4, 4>::address(source) != source || dn2cpp_checked_slot_field(source, 8, 4, 4) != source + 4 ||
        dn2cpp_checked_slot_bytes(0, 0) != 0 || dn2cpp_checked_slot_bytes(4, 4) != 4)
        return 2;
    std::puts("PASS slot bounds");
}
