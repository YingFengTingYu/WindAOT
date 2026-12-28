#pragma once

// Linux IPAddress ABI adapted from .NET 11.0.1
// dotnet/dotnet d203efbcc95e6e682202de9bfe890a1bfd20a3f9,
// src/runtime/src/native/libs/System.Native/pal_networking.{c,h}.
// Copyright (c) .NET Foundation and Contributors. MIT (DOTNET-FOUNDATION-LICENSE.txt).
#if defined(__linux__)
#include <cstddef>
#include <cstdint>

struct Dn2CppIPAddress
{
    uint8_t address[16];
    uint32_t isIPv6;
    uint32_t scopeId;
};

static_assert(sizeof(Dn2CppIPAddress) == 24 && offsetof(Dn2CppIPAddress, scopeId) == 20, "Interop.Sys.IPAddress");
#endif
