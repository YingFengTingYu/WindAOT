// Private System.Security.Cryptography imports for Windows 8.x app families.
// The BCL owns padding and SafeHandle lifetimes. Never expose adapter handles
// to a real CNG function or resolve a desktop DLL in an application package.
#include <windows.h>
#include <stdint.h>
#include <cstring>
#include <cwchar>
#include <memory>
#include <new>
#if defined(WIND_APP_PORTABLE_CRYPTO)
#include <mbedtls/md.h>
#include <mbedtls/aes.h>
#include <mbedtls/gcm.h>
#include <mbedtls/ccm.h>
#include <mbedtls/pkcs5.h>
#elif !defined(WIND_PHONE80)
#include "LegacyCryptoWinRT.h"
#include <windows.security.cryptography.core.h>
#define WIND_CRYPTO_WINRT
#endif

namespace {
enum : uint32_t {
    invalid = 0xc000000d, unsupported = 0xc00000bb, failure = 0xc0000001,
    noMemory = 0xc0000017, tooSmall = 0xc0000023
};
const int hmac = 8, reusable = 0x20;

enum class Mode { Digest, Cbc, Ecb, Cfb8, Cfb128, Gcm, Ccm, Pbkdf2 };

// Buffer owned only by an adapter. Wipe the old allocation on growth as
// well as destruction. All callers have checked the signed BCL lengths.
struct Secret {
    BYTE* data;
    int32_t length;
    int32_t capacity;

    Secret() : data(nullptr), length(0), capacity(0) {}
    ~Secret() { clear(); delete[] data; }
    Secret(const Secret&) = delete;
    Secret& operator=(const Secret&) = delete;

    void clear()
    {
        if (length) SecureZeroMemory(data, length);
        length = 0;
    }

    bool append(const void* bytes, int32_t n)
    {
        if (n > INT32_MAX - length) return false;
        if (length + n > capacity) {
            int32_t size = length + n;
            if (capacity <= INT32_MAX / 2 && size < capacity * 2) size = capacity * 2;
            BYTE* resized = new (std::nothrow) BYTE[size];
            if (!resized) return false;
            if (length) {
                memcpy(resized, data, length);
                SecureZeroMemory(data, length);
            }
            delete[] data;
            data = resized;
            capacity = size;
        }
        if (n) memcpy(data + length, bytes, n);
        length += n;
        return true;
    }
};

#if defined(WIND_APP_PORTABLE_CRYPTO)
mbedtls_md_type_t digestType(const wchar_t* name)
{
    if (!wcscmp(name, L"MD5")) return MBEDTLS_MD_MD5;
    if (!wcscmp(name, L"SHA1")) return MBEDTLS_MD_SHA1;
    if (!wcscmp(name, L"SHA256")) return MBEDTLS_MD_SHA256;
    if (!wcscmp(name, L"SHA384")) return MBEDTLS_MD_SHA384;
    if (!wcscmp(name, L"SHA512")) return MBEDTLS_MD_SHA512;
    if (!wcscmp(name, L"SHA3-256")) return MBEDTLS_MD_SHA3_256;
    if (!wcscmp(name, L"SHA3-384")) return MBEDTLS_MD_SHA3_384;
    if (!wcscmp(name, L"SHA3-512")) return MBEDTLS_MD_SHA3_512;
    return MBEDTLS_MD_NONE;
}
#elif defined(WIND_CRYPTO_WINRT)
using namespace wind_crypto;
using namespace ABI::Windows::Security::Cryptography::Core;
using Microsoft::WRL::Wrappers::HString;

bool makeBuffer(ICryptographicBufferStatics* factory, void* bytes, int32_t size, ComPtr<IBuffer>& buffer)
{
    if (size)
        return SUCCEEDED(factory->CreateFromByteArray(size, static_cast<BYTE*>(bytes), &buffer)) && buffer;
    // Windows 10 ARM build 15035 returns S_OK and a null IBuffer for
    // CreateFromByteArray(0, ...). An empty key/message is still an input.
    ComPtr<ABI::Windows::Storage::Streams::IBufferFactory> streams;
    return SUCCEEDED(RoGetActivationFactory(HStringReference(
        L"Windows.Storage.Streams.Buffer").Get(), IID_PPV_ARGS(&streams))) && streams
        && SUCCEEDED(streams->Create(0, &buffer)) && buffer;
}

bool macName(const wchar_t* name, HSTRING* value)
{
    ComPtr<IMacAlgorithmNamesStatics> names;
    if (FAILED(RoGetActivationFactory(HStringReference(
        L"Windows.Security.Cryptography.Core.MacAlgorithmNames").Get(), IID_PPV_ARGS(&names)))) return false;
    if (!wcscmp(name, L"MD5")) return SUCCEEDED(names->get_HmacMd5(value));
    if (!wcscmp(name, L"SHA1")) return SUCCEEDED(names->get_HmacSha1(value));
    if (!wcscmp(name, L"SHA256")) return SUCCEEDED(names->get_HmacSha256(value));
    if (!wcscmp(name, L"SHA384")) return SUCCEEDED(names->get_HmacSha384(value));
    if (!wcscmp(name, L"SHA512")) return SUCCEEDED(names->get_HmacSha512(value));
    return false;
}

bool engine(ComPtr<ICryptographicEngineStatics>& factory)
{
    return SUCCEEDED(RoGetActivationFactory(HStringReference(
        L"Windows.Security.Cryptography.Core.CryptographicEngine").Get(), IID_PPV_ARGS(&factory))) && factory;
}
#endif

struct Provider {
    Mode mode;
    bool keyed;
    uint32_t length;
#if defined(WIND_APP_PORTABLE_CRYPTO)
    const mbedtls_md_info_t* info;
#elif defined(WIND_CRYPTO_WINRT)
    ComPtr<IHashAlgorithmProvider> digest;
    ComPtr<IMacAlgorithmProvider> mac;
#endif
};

struct Hash {
    bool keyed, reuse, finished;
    uint32_t length;
#if defined(WIND_APP_PORTABLE_CRYPTO)
    mbedtls_md_context_t state;
    Secret key;
    Hash() { mbedtls_md_init(&state); }
    ~Hash() { mbedtls_md_free(&state); }

    uint32_t start(const mbedtls_md_info_t* info, const void* secret, int32_t size)
    {
        if (mbedtls_md_setup(&state, info, keyed)) return failure;
        if (!keyed) return mbedtls_md_starts(&state) ? failure : 0;
        if (!key.append(secret, size)) return noMemory;
        const BYTE empty = 0;
        return mbedtls_md_hmac_starts(&state, size ? key.data : &empty, size) ? failure : 0;
    }
#elif defined(WIND_CRYPTO_WINRT)
    ComPtr<IHashComputation> state;
#if WIND_CRT_VERSION == 1700
    // The 8.0 WinRT MAC surface has Sign but no incremental CreateHash.
    ComPtr<ICryptographicKey> macKey;
    Secret message;
#endif
#endif
};
}

extern "C" uint32_t WINAPI windaot_BCryptOpenAlgorithmProvider(void* out, void* name, void* implementation, int32_t flags)
{
    if (!out || !name) return invalid;
    *static_cast<Provider**>(out) = nullptr;
    if (implementation || (flags & ~(hmac | reusable))) return unsupported;
#if defined(WIND_PHONE80) && !defined(WIND_APP_PORTABLE_CRYPTO)
    return unsupported;
#else
    const wchar_t* id = static_cast<const wchar_t*>(name);
    std::unique_ptr<Provider> p(new (std::nothrow) Provider());
    if (!p) return noMemory;
    p->mode = Mode::Digest;
    p->keyed = (flags & hmac) != 0;
    if (!flags && !wcscmp(id, L"AES")) p->mode = Mode::Cbc;
    else if (!flags && !wcscmp(id, L"PBKDF2")) p->mode = Mode::Pbkdf2;
#if defined(WIND_APP_PORTABLE_CRYPTO)
    else {
        p->info = mbedtls_md_info_from_type(digestType(id));
        if (!p->info) return unsupported;
        p->length = mbedtls_md_get_size(p->info);
    }
#else
    else {
        Apartment apartment;
        if (!apartment.ready()) return failure;
        HString algorithm;
        if (p->keyed) {
            ComPtr<IMacAlgorithmProviderStatics> factory;
            if (!macName(id, algorithm.GetAddressOf())) return unsupported;
            if (FAILED(RoGetActivationFactory(HStringReference(
                L"Windows.Security.Cryptography.Core.MacAlgorithmProvider").Get(), IID_PPV_ARGS(&factory)))) return failure;
            if (FAILED(factory->OpenAlgorithm(algorithm.Get(), &p->mac))) return unsupported;
            if (FAILED(p->mac->get_MacLength(&p->length))) return failure;
        } else {
            ComPtr<IHashAlgorithmProviderStatics> factory;
            if (FAILED(algorithm.Set(id))) return invalid;
            if (FAILED(RoGetActivationFactory(HStringReference(
                L"Windows.Security.Cryptography.Core.HashAlgorithmProvider").Get(), IID_PPV_ARGS(&factory)))) return failure;
            if (FAILED(factory->OpenAlgorithm(algorithm.Get(), &p->digest))) return unsupported;
            if (FAILED(p->digest->get_HashLength(&p->length))) return failure;
        }
    }
#endif
    *static_cast<Provider**>(out) = p.release();
    return 0;
#endif
}

extern "C" uint32_t WINAPI windaot_BCryptCloseAlgorithmProvider(intptr_t handle, int32_t flags)
{
    if (!handle || flags) return invalid;
    delete reinterpret_cast<Provider*>(handle);
    return 0;
}

extern "C" uint32_t WINAPI windaot_BCryptGetProperty(intptr_t handle, void* key, void* data, int32_t size,
                                                     void* written, int32_t flags)
{
    Provider* p = reinterpret_cast<Provider*>(handle);
    if (!p || !key || !written || size < 0) return invalid;
    if (flags || p->mode != Mode::Digest || wcscmp(static_cast<const wchar_t*>(key), L"HashDigestLength"))
        return unsupported;
    *static_cast<uint32_t*>(written) = sizeof(p->length);
    if (!data) return 0;
    if (size < 4) return tooSmall;
    memcpy(data, &p->length, sizeof(p->length));
    return 0;
}

extern "C" uint32_t WINAPI windaot_BCryptCreateHash(intptr_t handle, void* out, intptr_t object, int32_t objectSize,
                                                    void* secret, int32_t secretSize, int32_t flags)
{
    Provider* p = reinterpret_cast<Provider*>(handle);
    if (!out || !p || secretSize < 0 || (secretSize && (!secret || !p->keyed))) return invalid;
    *static_cast<Hash**>(out) = nullptr;
    if (p->mode != Mode::Digest || object || objectSize || (flags & ~reusable)) return unsupported;
    std::unique_ptr<Hash> hash(new (std::nothrow) Hash());
    if (!hash) return noMemory;
    hash->keyed = p->keyed;
    hash->reuse = (flags & reusable) != 0;
    hash->finished = false;
    hash->length = p->length;
#if defined(WIND_APP_PORTABLE_CRYPTO)
    uint32_t status = hash->start(p->info, secret, secretSize);
    if (status) return status;
#elif defined(WIND_CRYPTO_WINRT)
    Apartment apartment;
    if (!apartment.ready()) return failure;
    if (p->keyed) {
        ComPtr<ICryptographicBufferStatics> factory;
        ComPtr<IBuffer> material;
        if (!buffers(factory) || !makeBuffer(factory.Get(), secret, secretSize, material)) return failure;
#if WIND_CRT_VERSION == 1700
        if (FAILED(p->mac->CreateKey(material.Get(), &hash->macKey))) return failure;
#else
        ComPtr<IMacAlgorithmProvider2> incremental;
        if (FAILED(p->mac.As(&incremental)) || FAILED(incremental->CreateHash(material.Get(), &hash->state)))
            return failure;
#endif
    } else if (FAILED(p->digest->CreateHash(&hash->state))) return failure;
#else
    return unsupported;
#endif
    *static_cast<Hash**>(out) = hash.release();
    return 0;
}

extern "C" uint32_t WINAPI windaot_BCryptDuplicateHash(intptr_t handle, void* out, intptr_t object,
                                                       int32_t objectSize, int32_t flags)
{
    Hash* source = reinterpret_cast<Hash*>(handle);
    if (!source || !out || source->finished) return invalid;
    *static_cast<Hash**>(out) = nullptr;
    if (object || objectSize || flags) return unsupported;
#if defined(WIND_APP_PORTABLE_CRYPTO)
    std::unique_ptr<Hash> hash(new (std::nothrow) Hash());
    if (!hash) return noMemory;
    hash->keyed = source->keyed;
    hash->reuse = source->reuse;
    hash->finished = false;
    hash->length = source->length;
    // md_clone copies only the digest. Initialize the destination with the
    // same key first, so that HMAC finish and reset retain their own pads.
    uint32_t status = hash->start(mbedtls_md_info_from_ctx(&source->state), source->key.data, source->key.length);
    if (status) return status;
    if (mbedtls_md_clone(&hash->state, &source->state)) return failure;
    *static_cast<Hash**>(out) = hash.release();
    return 0;
#else
    // IHashComputation has no snapshot API. Never reset the source here.
    return unsupported;
#endif
}

extern "C" uint32_t WINAPI windaot_BCryptHashData(intptr_t handle, void* data, int32_t n, int32_t flags)
{
    Hash* hash = reinterpret_cast<Hash*>(handle);
    if (!hash || hash->finished || flags || n < 0 || (n && !data)) return invalid;
    if (!n) return 0;
#if defined(WIND_APP_PORTABLE_CRYPTO)
    const BYTE* bytes = static_cast<const BYTE*>(data);
    int status = hash->keyed ? mbedtls_md_hmac_update(&hash->state, bytes, n)
                             : mbedtls_md_update(&hash->state, bytes, n);
    if (status) hash->finished = true;
    return status ? failure : 0;
#elif defined(WIND_CRYPTO_WINRT)
#if WIND_CRT_VERSION == 1700
    if (hash->keyed) return hash->message.append(data, n) ? 0 : noMemory;
#endif
    Apartment apartment;
    ComPtr<ICryptographicBufferStatics> factory;
    ComPtr<IBuffer> bytes;
    if (!apartment.ready() || !buffers(factory) || !makeBuffer(factory.Get(), data, n, bytes)) return failure;
    if (FAILED(hash->state->Append(bytes.Get()))) { hash->finished = true; return failure; }
    return 0;
#else
    return unsupported;
#endif
}

extern "C" uint32_t WINAPI windaot_BCryptFinishHash(intptr_t handle, void* out, int32_t n, int32_t flags)
{
    Hash* hash = reinterpret_cast<Hash*>(handle);
    if (!hash || hash->finished || !out || n <= 0 || static_cast<uint32_t>(n) != hash->length || flags)
        return invalid;
    hash->finished = true;
#if defined(WIND_APP_PORTABLE_CRYPTO)
    BYTE* bytes = static_cast<BYTE*>(out);
    if (hash->keyed ? mbedtls_md_hmac_finish(&hash->state, bytes) : mbedtls_md_finish(&hash->state, bytes))
        return failure;
    if (hash->reuse && (hash->keyed ? mbedtls_md_hmac_reset(&hash->state) : mbedtls_md_starts(&hash->state)))
        return failure;
#elif defined(WIND_CRYPTO_WINRT)
    Apartment apartment;
    ComPtr<ICryptographicBufferStatics> factory;
    ComPtr<IBuffer> digest;
    if (!apartment.ready() || !buffers(factory)) return failure;
#if WIND_CRT_VERSION == 1700
    if (hash->keyed) {
        ComPtr<ICryptographicEngineStatics> crypto;
        ComPtr<IBuffer> data;
        if (!engine(crypto) || !makeBuffer(factory.Get(), hash->message.data, hash->message.length, data) ||
            FAILED(crypto->Sign(hash->macKey.Get(), data.Get(), &digest))) return failure;
        hash->message.clear();
    } else
#endif
    if (FAILED(hash->state->GetValueAndReset(&digest))) return failure;
    if (!copyBytes(factory.Get(), digest.Get(), out, n)) return failure;
#else
    return unsupported;
#endif
    hash->finished = !hash->reuse;
    return 0;
}

extern "C" uint32_t WINAPI windaot_BCryptDestroyHash(intptr_t handle)
{
    if (!handle) return invalid;
    delete reinterpret_cast<Hash*>(handle);
    return 0;
}

#include "LegacyCipher.h"
