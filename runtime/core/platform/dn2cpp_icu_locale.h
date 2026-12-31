#pragma once

#include <cstdint>
#include <string>
#include <vector>

// Locale queries use system ICU or the target BCL's native globalization PAL.
// An unavailable provider is distinct from a rejected name.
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
// collation. Additional comparison options depend on the provider.
// The caller handles null ordering and unavailable providers.
Status compare(const char16_t* name, int32_t nameLength,
               const char16_t* left, int32_t leftLength, const char16_t* right, int32_t rightLength,
               int32_t options, int32_t& result);
// Binary keys are valid only with the same provider, sort name, options and
// collation version. Foundation keys can contain embedded zero bytes.
Status sortKey(const char16_t* name, int32_t nameLength, const char16_t* text, int32_t length,
               int32_t options, std::vector<uint8_t>& result);
}
