#pragma once

#if defined(__ANDROID__) && defined(DN2CPP_HAS_GLOBALIZATION_PAL) && !defined(DN2CPP_INVARIANT_GLOBALIZATION)
#define DN2CPP_ANDROID_ICU 1

#include <cstdint>
#include <string>

// Android pack System.Globalization.Native, using the UTF-16 and int32_t
// contracts of CoreLib's Interop.Globalization. Keep this private to the PAL.
extern "C"
{
int32_t dn2cpp_android_load_icu();
int32_t GlobalizationNative_GetDefaultLocaleName(char16_t*, int32_t);
int32_t GlobalizationNative_GetLocaleName(const char16_t*, char16_t*, int32_t);
int32_t GlobalizationNative_GetLocaleInfoString(const char16_t*, uint32_t, char16_t*, int32_t, const char16_t*);
int32_t GlobalizationNative_GetLocaleInfoInt(const char16_t*, uint32_t, int32_t*);
int32_t GlobalizationNative_GetLocaleInfoGroupingSizes(const char16_t*, uint32_t, int32_t*, int32_t*);
void GlobalizationNative_ChangeCase(const char16_t*, int32_t, char16_t*, int32_t, int32_t);
void GlobalizationNative_ChangeCaseInvariant(const char16_t*, int32_t, char16_t*, int32_t, int32_t);
void GlobalizationNative_ChangeCaseTurkish(const char16_t*, int32_t, char16_t*, int32_t, int32_t);
}

namespace dn2cpp_android_icu
{
// CultureData.InitIcuCultureDataCore obtains a separate ICU name for
// resources. CultureInfo.Name and the managed sort name stay unchanged.
bool resourceName(const char16_t* name, int32_t length, std::u16string& result);
}
#endif
