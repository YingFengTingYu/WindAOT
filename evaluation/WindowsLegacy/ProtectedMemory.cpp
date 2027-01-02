// Compile with an XP target. Exercise both the legacy operations and
// CoreLib's provider selection using public, synthetic data only.
#include "../../runtime/core/platform/windows/dn2cpp_xp_memory.h"
#include <cstdio>

int main()
{
    using Operation = int32_t (WINAPI*)(intptr_t, uint32_t, uint32_t);
    using namespace dn2cpp_xp;
    static const char text[32] = "WindAOT public sample";
    char buffer[sizeof(text)];
    auto round_trip = [&](Operation protect, Operation unprotect) {
        std::memcpy(buffer, text, sizeof(text));
        auto data = reinterpret_cast<intptr_t>(buffer);
        return protect(data, sizeof(buffer), 0) && std::memcmp(buffer, text, sizeof(text)) != 0 &&
            unprotect(data, sizeof(buffer), 0) && std::memcmp(buffer, text, sizeof(text)) == 0;
    };
    if (!round_trip(memory_operation<true>, memory_operation<false>)) return 1;
    auto data = reinterpret_cast<intptr_t>(buffer);
    if (memory_operation<true>(data, 8, 0) || GetLastError() != ERROR_INVALID_PARAMETER) return 2;
    if (memory_operation<false>(data, 16, 1) || GetLastError() != ERROR_NOT_SUPPORTED) return 3;
    if (std::memcmp(buffer, text, sizeof(text))) return 4;
    std::puts("Legacy memory round trip and input checks passed");
    HMODULE crypt = dn2cpp_desktop::system_library(L"crypt32.dll");
    if (!crypt || memory_import("WindAOT_MissingMemoryFunction")) return 5;
    auto select = [&](const char* name, Operation fallback) {
        auto native = reinterpret_cast<Operation>(GetProcAddress(crypt, name));
        auto selected = reinterpret_cast<Operation>(memory_import(name));
        std::printf("%s %s\n", name, native ? "Crypt32" : "Advapi32");
        return selected == (native ? native : fallback) ? selected : nullptr;
    };
    auto protect = select("CryptProtectMemory", memory_operation<true>);
    auto unprotect = select("CryptUnprotectMemory", memory_operation<false>);
    if (!protect || !unprotect || !round_trip(protect, unprotect)) return 6;
    FreeLibrary(crypt);
    return 0;
}
