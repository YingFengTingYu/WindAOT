#pragma once

#include <cstdint>
#include <string>
#include <vector>

// The locale queries share the system ICU ABI. A missing library is distinct
// from ICU rejecting a name or resolving it through a fallback resource.
namespace dn2cpp_icu_locale
{
enum class Status { ok, invalid, unavailable };
Status predefined(const char16_t* name, int32_t length, bool& result);
Status parent(const char16_t* realName, int32_t length, std::u16string& result);
Status english(const char16_t* requested, int32_t length, std::u16string& result);

// Match the desktop Unicode version without changing ordinal comparison.
// Unsupported backends and widths use the caller's CoreLib mapping.
uint32_t supplementaryCase(uint32_t scalar, bool upper, uint32_t fallback);

// Culture sort names use native UTF-16. An empty name selects invariant
// collation. Only CompareOptions.None and IgnoreCase are supported here.
// The caller handles null ordering and unavailable providers.
Status compare(const char16_t* name, int32_t nameLength,
               const char16_t* left, int32_t leftLength, const char16_t* right, int32_t rightLength,
               int32_t options, int32_t& result);
// Includes the terminating zero. Keys are valid only with the same backend,
// sort name, options and collation version.
Status sortKey(const char16_t* name, int32_t nameLength, const char16_t* text, int32_t length,
               int32_t options, std::vector<uint8_t>& result);
}
