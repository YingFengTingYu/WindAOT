// The public managed interface transports unprojected pointers. Only owned
// handles cross the boundary from these constructors to the managed caller.
#include <windows.h>
#include <roapi.h>
#include <winstring.h>
#include <wrl/wrappers/corewrappers.h>
#include <stdint.h>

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
