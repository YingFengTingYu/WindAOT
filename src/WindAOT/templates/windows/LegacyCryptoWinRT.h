#pragma once

// Windows Store 8.x and Windows Phone 8.1 expose these WinRT interfaces.
// Windows Phone 8.0 Native has no Windows.Security.Cryptography metadata.
#include <roapi.h>
#include <windows.security.cryptography.h>
#include <wrl.h>
#include <wrl/wrappers/corewrappers.h>

namespace wind_crypto {
using Microsoft::WRL::ComPtr;
using Microsoft::WRL::Wrappers::HStringReference;
using ABI::Windows::Security::Cryptography::ICryptographicBufferStatics;
using ABI::Windows::Storage::Streams::IBuffer;

// WindowsHost keeps the MTA alive until exit. A worker may temporarily
// join it, and an application STA may use its existing apartment.
struct Apartment {
    HRESULT hr;
    Apartment() : hr(RoInitialize(RO_INIT_MULTITHREADED)) {}
    ~Apartment() { if (SUCCEEDED(hr)) RoUninitialize(); }
    bool ready() const { return SUCCEEDED(hr) || hr == RPC_E_CHANGED_MODE; }
};

inline bool buffers(ComPtr<ICryptographicBufferStatics>& factory)
{
    return SUCCEEDED(RoGetActivationFactory(
        HStringReference(L"Windows.Security.Cryptography.CryptographicBuffer").Get(),
        IID_PPV_ARGS(&factory))) && factory;
}

inline bool copyBytes(ICryptographicBufferStatics* factory, IBuffer* data, void* out, UINT32 count)
{
    UINT32 size = 0;
    BYTE* bytes = nullptr;
    if (!data || FAILED(factory->CopyToByteArray(data, &size, &bytes))) return false;
    bool ok = size == count && (!size || (bytes && out));
    if (ok && size) memcpy(out, bytes, size);
    if (bytes) SecureZeroMemory(bytes, size);
    CoTaskMemFree(bytes);
    return ok;
}
}
