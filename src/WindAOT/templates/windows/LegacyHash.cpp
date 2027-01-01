// Private .NET hash and RNG imports for Windows Store 8.x. Use the WinRT
// providers in the app partition. No desktop bcrypt.dll or software RNG.
#include <windows.h>
#include <roapi.h>
#include <windows.security.cryptography.h>
#include <windows.security.cryptography.core.h>
#include <wrl.h>
#include <wrl/wrappers/corewrappers.h>
#include <stdint.h>
#include <cstring>
#include <cwchar>

using namespace Microsoft::WRL;
using namespace Microsoft::WRL::Wrappers;
using namespace ABI::Windows::Security::Cryptography;
using namespace ABI::Windows::Security::Cryptography::Core;
using ABI::Windows::Storage::Streams::IBuffer;

namespace {
const uint32_t invalid = 0xc000000d, unsupported = 0xc00000bb, failure = 0xc0000001;
const int reusable = 0x20;

// WindowsHost keeps the process MTA alive from before CoreApplication.Run
// through exit. A worker can join it temporarily. Never let a provider
// outlive the last apartment in a process without that host.
struct Apartment {
    HRESULT hr;
    Apartment() : hr(RoInitialize(RO_INIT_MULTITHREADED)) {}
    ~Apartment() { if (SUCCEEDED(hr)) RoUninitialize(); }
};

HRESULT buffers(ComPtr<ICryptographicBufferStatics>& factory)
{
    return RoGetActivationFactory(HStringReference(L"Windows.Security.Cryptography.CryptographicBuffer").Get(),
                                  IID_PPV_ARGS(&factory));
}

uint32_t copy(IBuffer* data, void* out, int32_t count)
{
    ComPtr<ICryptographicBufferStatics> factory;
    UINT32 size = 0;
    BYTE* bytes = nullptr;
    if (FAILED(buffers(factory)) || FAILED(factory->CopyToByteArray(data, &size, &bytes))) return failure;
    bool ok = size == static_cast<UINT32>(count) && (!size || (bytes && out));
    if (ok && size) memcpy(out, bytes, size);
    CoTaskMemFree(bytes);
    return ok ? 0 : invalid;
}
}

extern "C" uint32_t WINAPI windaot_BCryptGenRandom(intptr_t algorithm, void* out, int32_t n, int32_t flags)
{
    if (algorithm || flags != 2 /* BCRYPT_USE_SYSTEM_PREFERRED_RNG */) return unsupported;
    if (n < 0 || (n && !out)) return invalid;
    if (!n) return 0;
    Apartment apartment;
    ComPtr<ICryptographicBufferStatics> factory;
    ComPtr<IBuffer> data;
    if (FAILED(buffers(factory)) || FAILED(factory->GenerateRandom(n, &data))) return failure;
    return copy(data.Get(), out, n);
}

extern "C" uint32_t WINAPI windaot_BCryptOpenAlgorithmProvider(void* out, void* name, void* implementation, int32_t flags)
{
    if (!out || !name) return invalid;
    if (implementation || (flags & ~reusable)) return unsupported;
    APTTYPE type;
    APTTYPEQUALIFIER qualifier;
    if (FAILED(CoGetApartmentType(&type, &qualifier))) return failure;
    Apartment apartment;
    ComPtr<IHashAlgorithmProviderStatics> factory;
    if (FAILED(RoGetActivationFactory(HStringReference(L"Windows.Security.Cryptography.Core.HashAlgorithmProvider").Get(),
                                      IID_PPV_ARGS(&factory)))) return failure;
    HString algorithm;
    ComPtr<IHashAlgorithmProvider> provider;
    if (FAILED(algorithm.Set(static_cast<const wchar_t*>(name)))) return invalid;
    if (FAILED(factory->OpenAlgorithm(algorithm.Get(), &provider))) return unsupported;
    *static_cast<IHashAlgorithmProvider**>(out) = provider.Detach();
    return 0;
}

extern "C" uint32_t WINAPI windaot_BCryptCloseAlgorithmProvider(intptr_t handle, int32_t flags)
{
    if (!handle || flags) return invalid;
    reinterpret_cast<IHashAlgorithmProvider*>(handle)->Release();
    return 0;
}

extern "C" uint32_t WINAPI windaot_BCryptGetProperty(intptr_t handle, void* key, void* data, int32_t size,
                                                     void* written, int32_t flags)
{
    if (!handle || !key || !written) return invalid;
    if (flags || wcscmp(static_cast<const wchar_t*>(key), L"HashDigestLength")) return unsupported;
    *static_cast<UINT32*>(written) = sizeof(UINT32);
    if (!data) return 0;
    if (size < 4) return 0xc0000023; // STATUS_BUFFER_TOO_SMALL
    Apartment apartment;
    UINT32 length;
    if (FAILED(reinterpret_cast<IHashAlgorithmProvider*>(handle)->get_HashLength(&length))) return failure;
    memcpy(data, &length, sizeof(length));
    return 0;
}

extern "C" uint32_t WINAPI windaot_BCryptCreateHash(intptr_t handle, void* out, intptr_t object, int32_t objectSize,
                                                    void* secret, int32_t secretSize, int32_t flags)
{
    if (!out || !handle) return invalid;
    if (object || objectSize || secret || secretSize || (flags & ~reusable)) return unsupported;
    Apartment apartment;
    ComPtr<IHashComputation> hash;
    if (FAILED(reinterpret_cast<IHashAlgorithmProvider*>(handle)->CreateHash(&hash))) return failure;
    *static_cast<IHashComputation**>(out) = hash.Detach();
    return 0;
}

extern "C" uint32_t WINAPI windaot_BCryptHashData(intptr_t handle, void* data, int32_t n, int32_t flags)
{
    if (!handle || flags || n < 0 || (n && !data)) return invalid;
    if (!n) return 0;
    Apartment apartment;
    ComPtr<ICryptographicBufferStatics> factory;
    ComPtr<IBuffer> bytes;
    if (FAILED(buffers(factory)) || FAILED(factory->CreateFromByteArray(n, static_cast<BYTE*>(data), &bytes)))
        return failure;
    return FAILED(reinterpret_cast<IHashComputation*>(handle)->Append(bytes.Get())) ? failure : 0;
}

extern "C" uint32_t WINAPI windaot_BCryptFinishHash(intptr_t handle, void* out, int32_t n, int32_t flags)
{
    if (!handle || !out || n <= 0 || flags) return invalid;
    Apartment apartment;
    ComPtr<IBuffer> digest;
    if (FAILED(reinterpret_cast<IHashComputation*>(handle)->GetValueAndReset(&digest))) return failure;
    return copy(digest.Get(), out, n);
}

extern "C" uint32_t WINAPI windaot_BCryptDestroyHash(intptr_t handle)
{
    if (!handle) return invalid;
    reinterpret_cast<IHashComputation*>(handle)->Release();
    return 0;
}

// BCryptHash with a pseudo handle is behind the BCL's Windows 10 check.
// 8.x takes the OpenAlgorithmProvider / CreateHash path above.
extern "C" uint32_t WINAPI windaot_BCryptHash(uintptr_t, void*, int32_t, void*, int32_t, void*, int32_t)
{
    return unsupported;
}
