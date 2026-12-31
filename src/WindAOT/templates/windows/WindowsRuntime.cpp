// The public managed interface transports unprojected pointers. Only owned
// handles cross the boundary from these constructors to the managed caller.
#include <windows.h>
#include <objbase.h>
#include <roapi.h>
#include <winstring.h>
#include <wrl/wrappers/corewrappers.h>
#include <stdint.h>

#ifndef DN2CPP_LEGACY_WINDOWS
#include <windows.system.profile.h>
#include <wrl/client.h>

// CoreLib requests the 276-byte OSVERSIONINFOW layout. DeviceFamilyVersion
// is decimal text containing four unsigned 16-bit fields, major first.
extern "C" int32_t WINAPI windaot_windows_version(void* output)
{
    using namespace ABI::Windows::System::Profile;
    using namespace Microsoft::WRL;
    using namespace Microsoft::WRL::Wrappers;
    DWORD* fields = static_cast<DWORD*>(output);
    if (!fields || fields[0] < 276) return static_cast<int32_t>(0xC000000D);
    ComPtr<IAnalyticsInfoStatics> factory;
    ComPtr<IAnalyticsVersionInfo> info;
    HString text;
    if (FAILED(RoGetActivationFactory(HStringReference(L"Windows.System.Profile.AnalyticsInfo").Get(),
                                      IID_PPV_ARGS(&factory))) ||
        FAILED(factory->get_VersionInfo(&info)) ||
        FAILED(info->get_DeviceFamilyVersion(text.GetAddressOf())))
        return static_cast<int32_t>(0xC0000001);
    UINT32 length;
    const wchar_t* digits = text.GetRawBuffer(&length);
    uint64_t version = 0;
    for (UINT32 i = 0; i < length; i++)
    {
        unsigned d = digits[i] - L'0';
        if (d > 9 || version > (UINT64_MAX - d) / 10) return static_cast<int32_t>(0xC0000001);
        version = 10 * version + d;
    }
    if (!version) return static_cast<int32_t>(0xC0000001);
    fields[1] = static_cast<DWORD>(version >> 48);
    fields[2] = static_cast<DWORD>((version >> 32) & 0xffff);
    fields[3] = static_cast<DWORD>((version >> 16) & 0xffff);
    fields[4] = 2; // PlatformID.Win32NT
    fields[5] = 0;
    return 0;
}
#endif

extern "C" int32_t __cdecl windaot_winrt_object(const wchar_t* text, int32_t length,
                                                int32_t activate, intptr_t* result)
{
    if (!text || length < 1 || !result) return E_INVALIDARG;
    *result = 0;
    Microsoft::WRL::Wrappers::HString name;
    HRESULT hr = name.Set(text, static_cast<UINT32>(length));
    if (FAILED(hr)) return hr;
    IInspectable* value = nullptr;
    if (activate) hr = RoActivateInstance(name.Get(), &value);
    else hr = RoGetActivationFactory(name.Get(), __uuidof(IActivationFactory),
                                     reinterpret_cast<void**>(&value));
    if (SUCCEEDED(hr)) *result = reinterpret_cast<intptr_t>(value);
    return hr;
}

extern "C" int32_t __cdecl windaot_winrt_string(const wchar_t* text, int32_t length, intptr_t* result)
{
    if (!result || length < 0) return E_INVALIDARG;
    HSTRING value = nullptr;
    HRESULT hr = WindowsCreateString(text, static_cast<UINT32>(length), &value);
    *result = reinterpret_cast<intptr_t>(value);
    return hr;
}

extern "C" intptr_t __cdecl windaot_winrt_buffer(intptr_t value, int32_t* length)
{
    UINT32 size = 0;
    const wchar_t* text = WindowsGetStringRawBuffer(reinterpret_cast<HSTRING>(value), &size);
    *length = static_cast<int32_t>(size);
    return reinterpret_cast<intptr_t>(text);
}

extern "C" void __cdecl windaot_winrt_delete(intptr_t value)
{
    WindowsDeleteString(reinterpret_cast<HSTRING>(value));
}

extern "C" void __cdecl windaot_winrt_release(intptr_t instance)
{
    if (instance) reinterpret_cast<IUnknown*>(instance)->Release();
}

extern "C" void __cdecl windaot_winrt_free_array(intptr_t buffer)
{
    CoTaskMemFree(reinterpret_cast<void*>(buffer));
}
