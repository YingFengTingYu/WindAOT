#pragma once

#include <cstdint>
#include <string>

// The three queries share the system ICU ABI. A missing library is distinct
// from ICU rejecting a name or resolving it through a fallback resource.
namespace dn2cpp_icu_locale
{
enum class Status { ok, invalid, unavailable };
Status predefined(const char16_t* name, int32_t length, bool& result);
Status parent(const char16_t* realName, int32_t length, std::u16string& result);
Status english(const char16_t* requested, int32_t length, std::u16string& result);
}
