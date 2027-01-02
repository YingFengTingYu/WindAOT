#include "dn2cpp_core.h"
#include "dn2cpp_desktop_library.h"
#include "dn2cpp_xp.h"

#if !defined(DN2CPP_WINDOWS_APP) && _WIN32_WINNT < 0x0602
namespace
{
FARPROC bcrypt_entry(const char* name)
{
    DN2CPP_LOCAL_STATIC(auto, library, dn2cpp_desktop::system_library(L"bcrypt.dll"));
    return library ? ::GetProcAddress(library, name) : nullptr;
}
}

extern "C" void* dn2cpp_win_require_bcrypt(const char* name)
{
    auto entry = bcrypt_entry(name);
    if (!entry) dn2cpp_throw_platform_not_supported("The requested CNG operation is unavailable on this Windows version");
    return reinterpret_cast<void*>(entry);
}

#include "../../intrinsics/dn2cpp_hash_cores.h"
#include <new>
#include <wincrypt.h>

namespace
{
constexpr uint32_t invalid = 0xc000000d, unsupported = 0xc00000bb, failure = 0xc0000001;
constexpr uint32_t noMemory = 0xc0000017, tooSmall = 0xc0000023;
constexpr int hmacFlag = 8, reusableFlag = 0x20;

// CoreLib expects provider-allocated storage (Windows 7) and reusable
// hashes (Windows 8). Keep one consistent handle family through reset,
// duplication and destruction. BCryptKeyDerivation arrived in Windows 8.
bool portable_hashes()
{
    DN2CPP_LOCAL_STATIC(bool, legacy, !bcrypt_entry("BCryptKeyDerivation"));
    return legacy;
}

struct Provider
{
    const wchar_t* name;
    int algorithm;
    bool keyed;
    LONG references;
};

Provider providers[] = {
    {L"MD5", PAL_Md5, false}, {L"MD5", PAL_Md5, true},
    {L"SHA1", PAL_Sha1, false}, {L"SHA1", PAL_Sha1, true},
    {L"SHA256", PAL_Sha256, false}, {L"SHA256", PAL_Sha256, true},
    {L"SHA384", PAL_Sha384, false}, {L"SHA384", PAL_Sha384, true},
    {L"SHA512", PAL_Sha512, false}, {L"SHA512", PAL_Sha512, true}
};

Provider* provider(intptr_t handle)
{
    for (auto& p : providers)
        if (handle == reinterpret_cast<intptr_t>(&p)) return &p;
    return nullptr;
}

struct Hash
{
    HmacCtx state;
    DigestCtx initial;
    bool keyed, reusable, finished;
};
}

#ifdef DN2CPP_WIN32_XP
#include "dn2cpp_xp_cipher.h"
#endif

extern "C" uint32_t WINAPI dn2cpp_win_BCryptGenRandom(intptr_t algorithm, void* data, int32_t size, int32_t flags)
{
    if (!portable_hashes())
    {
        DN2CPP_LOCAL_STATIC(auto, call, reinterpret_cast<decltype(&dn2cpp_win_BCryptGenRandom)>(
            dn2cpp_win_require_bcrypt("BCryptGenRandom")));
        return call(algorithm, data, size, flags);
    }
    if (algorithm || flags != 2 /* BCRYPT_USE_SYSTEM_PREFERRED_RNG */) return unsupported;
    if (size < 0 || (!data && size)) return invalid;
    HCRYPTPROV context;
    if (!::CryptAcquireContextW(&context, nullptr, nullptr, PROV_RSA_FULL, CRYPT_VERIFYCONTEXT | CRYPT_SILENT))
        return failure;
    BOOL ok = ::CryptGenRandom(context, size, static_cast<BYTE*>(data));
    ::CryptReleaseContext(context, 0);
    return ok ? 0 : failure;
}

extern "C" uint32_t WINAPI dn2cpp_win_BCryptOpenAlgorithmProvider(void* out, void* name, void* implementation, int32_t flags)
{
    if (!out || !name) return invalid;
    if (portable_hashes())
    {
        for (auto& p : providers)
        {
            if (p.keyed != ((flags & hmacFlag) != 0) || _wcsicmp(static_cast<LPCWSTR>(name), p.name)) continue;
            if (implementation || (flags & ~(hmacFlag | reusableFlag))) return unsupported;
            ::InterlockedIncrement(&p.references);
            *static_cast<Provider**>(out) = &p;
            return 0;
        }
    }
    DN2CPP_LOCAL_STATIC(auto, call, reinterpret_cast<decltype(&dn2cpp_win_BCryptOpenAlgorithmProvider)>(
        bcrypt_entry("BCryptOpenAlgorithmProvider")));
#ifdef DN2CPP_WIN32_XP
    if (!call && !implementation && !flags && !_wcsicmp(static_cast<LPCWSTR>(name), L"AES"))
        return open_aes(out);
#endif
    return call ? call(out, name, implementation, flags) : unsupported;
}

extern "C" uint32_t WINAPI dn2cpp_win_BCryptCloseAlgorithmProvider(intptr_t handle, int32_t flags)
{
    if (Provider* p = provider(handle))
    {
        if (flags) return invalid;
        ::InterlockedDecrement(&p->references);
        return 0;
    }
    DN2CPP_LOCAL_STATIC(auto, call, reinterpret_cast<decltype(&dn2cpp_win_BCryptCloseAlgorithmProvider)>(
        bcrypt_entry("BCryptCloseAlgorithmProvider")));
#ifdef DN2CPP_WIN32_XP
    if (!call) return close_aes(handle, flags);
#endif
    return call ? call(handle, flags) : unsupported;
}

extern "C" uint32_t WINAPI dn2cpp_win_BCryptGetProperty(intptr_t handle, void* key, void* data, int32_t size,
    void* written, int32_t flags)
{
    if (Provider* p = provider(handle))
    {
        if (!written || !key) return invalid;
        if (flags || std::wcscmp(static_cast<LPCWSTR>(key), L"HashDigestLength")) return unsupported;
        *static_cast<int32_t*>(written) = sizeof(int32_t);
        if (!data) return 0;
        if (size < static_cast<int32_t>(sizeof(int32_t))) return tooSmall;
        int32_t length = digest_size(p->algorithm);
        std::memcpy(data, &length, sizeof(length));
        return 0;
    }
    DN2CPP_LOCAL_STATIC(auto, call, reinterpret_cast<decltype(&dn2cpp_win_BCryptGetProperty)>(
        bcrypt_entry("BCryptGetProperty")));
    return call ? call(handle, key, data, size, written, flags) : unsupported;
}

#if _WIN32_WINNT < 0x0601
#include "dn2cpp_vista_keys.h"
#endif

extern "C" uint32_t WINAPI dn2cpp_win_BCryptCreateHash(intptr_t handle, void* out, intptr_t object,
    int32_t objectSize, void* secret, int32_t length, int32_t flags)
{
    if (!portable_hashes())
    {
        DN2CPP_LOCAL_STATIC(auto, call, reinterpret_cast<decltype(&dn2cpp_win_BCryptCreateHash)>(
            dn2cpp_win_require_bcrypt("BCryptCreateHash")));
        return call(handle, out, object, objectSize, secret, length, flags);
    }
    auto p = provider(handle);
    if (!p || object || objectSize || (flags & ~reusableFlag)) return unsupported;
    if (!out || length < 0 || (length && (!p->keyed || !secret))) return invalid;
    auto hash = new (std::nothrow) Hash{};
    if (!hash) return noMemory;
    hash->keyed = p->keyed;
    hash->reusable = (flags & reusableFlag) != 0;
    hash->state.alg = hash->state.inner.alg = p->algorithm;
    if (p->keyed) hmac_init(hash->state, static_cast<const uint8_t*>(secret), length);
    else digest_init(hash->state.inner);
    hash->initial = hash->state.inner;
    *static_cast<Hash**>(out) = hash;
    return 0;
}

extern "C" uint32_t WINAPI dn2cpp_win_BCryptDuplicateHash(intptr_t handle, void* out, intptr_t object,
    int32_t size, int32_t flags)
{
    if (!portable_hashes())
    {
        DN2CPP_LOCAL_STATIC(auto, call, reinterpret_cast<decltype(&dn2cpp_win_BCryptDuplicateHash)>(
            dn2cpp_win_require_bcrypt("BCryptDuplicateHash")));
        return call(handle, out, object, size, flags);
    }
    if (!handle || !out) return invalid;
    if (object || size || flags) return unsupported;
    auto hash = new (std::nothrow) Hash(*reinterpret_cast<Hash*>(handle));
    if (!hash) return noMemory;
    *static_cast<Hash**>(out) = hash;
    return 0;
}

extern "C" uint32_t WINAPI dn2cpp_win_BCryptHashData(intptr_t handle, void* data, int32_t size, int32_t flags)
{
    if (!portable_hashes())
    {
        DN2CPP_LOCAL_STATIC(auto, call, reinterpret_cast<decltype(&dn2cpp_win_BCryptHashData)>(
            dn2cpp_win_require_bcrypt("BCryptHashData")));
        return call(handle, data, size, flags);
    }
    auto hash = reinterpret_cast<Hash*>(handle);
    if (!hash || hash->finished || size < 0 || (size && !data) || flags) return invalid;
    if (size) digest_update(hash->state.inner, static_cast<const uint8_t*>(data), size);
    return 0;
}

extern "C" uint32_t WINAPI dn2cpp_win_BCryptFinishHash(intptr_t handle, void* out, int32_t size, int32_t flags)
{
    if (!portable_hashes())
    {
        DN2CPP_LOCAL_STATIC(auto, call, reinterpret_cast<decltype(&dn2cpp_win_BCryptFinishHash)>(
            dn2cpp_win_require_bcrypt("BCryptFinishHash")));
        return call(handle, out, size, flags);
    }
    auto hash = reinterpret_cast<Hash*>(handle);
    if (!hash || hash->finished || !out || size != digest_size(hash->state.alg) || flags) return invalid;
    if (hash->keyed) hmac_final(hash->state, static_cast<uint8_t*>(out));
    else digest_final(hash->state.inner, static_cast<uint8_t*>(out));
    if (hash->reusable) hash->state.inner = hash->initial;
    else hash->finished = true;
    return 0;
}

extern "C" uint32_t WINAPI dn2cpp_win_BCryptDestroyHash(intptr_t handle)
{
    if (!portable_hashes())
    {
        DN2CPP_LOCAL_STATIC(auto, call, reinterpret_cast<decltype(&dn2cpp_win_BCryptDestroyHash)>(
            dn2cpp_win_require_bcrypt("BCryptDestroyHash")));
        return call(handle);
    }
    if (!handle) return invalid;
    auto hash = reinterpret_cast<Hash*>(handle);
    ::SecureZeroMemory(hash, sizeof(Hash));
    delete hash;
    return 0;
}
#endif
