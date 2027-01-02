#pragma once
#include "dn2cpp_desktop_library.h"
#include "dn2cpp_xp.h"

#ifdef DN2CPP_WIN32_XP
#include <cstdint>
#include <cstring>

namespace dn2cpp_xp
{
// XP's RtlEncryptMemory / RtlDecryptMemory use NTSTATUS and permit
// smaller blocks. Keep CoreLib's CryptProtectMemory contract and scope.
template<bool protect>
inline int32_t WINAPI memory_operation(intptr_t buffer, uint32_t size, uint32_t flags)
{
    if (flags) { ::SetLastError(ERROR_NOT_SUPPORTED); return FALSE; }
    if (!buffer || size % 16) { ::SetLastError(ERROR_INVALID_PARAMETER); return FALSE; }
    using Operation = LONG (WINAPI*)(void*, ULONG, ULONG);
    DN2CPP_LOCAL_STATIC(auto, advapi, dn2cpp_desktop::system_library(L"advapi32.dll"));
    DN2CPP_LOCAL_STATIC(auto, call, advapi ? reinterpret_cast<Operation>(
        ::GetProcAddress(advapi, protect ? "SystemFunction040" : "SystemFunction041")) : nullptr);
    if (!call) { ::SetLastError(ERROR_CALL_NOT_IMPLEMENTED); return FALSE; }
    LONG status = call(reinterpret_cast<void*>(buffer), size, 0);
    if (status == 0) return TRUE;
    using Translate = ULONG (WINAPI*)(LONG);
    DN2CPP_LOCAL_STATIC(auto, translate, reinterpret_cast<Translate>(
        ::GetProcAddress(::GetModuleHandleW(L"ntdll.dll"), "RtlNtStatusToDosError")));
    ::SetLastError(translate ? translate(status) : ERROR_GEN_FAILURE);
    return FALSE;
}

inline void* memory_import(const char* name)
{
    bool protect = !std::strcmp(name, "CryptProtectMemory");
    if (!protect && std::strcmp(name, "CryptUnprotectMemory")) return nullptr;
    // XP Professional x64 SP2 already provides the Crypt32 functions.
    DN2CPP_LOCAL_STATIC(auto, crypt, dn2cpp_desktop::system_library(L"crypt32.dll"));
    if (crypt)
        if (auto native = ::GetProcAddress(crypt, name))
            return reinterpret_cast<void*>(native);
    return reinterpret_cast<void*>(protect ? &memory_operation<true> : &memory_operation<false>);
}
}
#endif
