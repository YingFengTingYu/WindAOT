#pragma once

// Private implementation of the AES calls used by BasicSymmetricCipherLiteBCrypt.
// Included only by dn2cpp_desktop_crypto.cpp. The Windows CSP performs
// the block transforms. The managed caller performs all padding.
namespace
{
struct AesAlgorithm
{
    HCRYPTPROV context;
    DWORD mode;
};
struct AesKey
{
    HCRYPTPROV context;
    HCRYPTKEY key;
    DWORD mode;
};

uint32_t open_aes(void* out)
{
    auto alg = new (std::nothrow) AesAlgorithm{0, CRYPT_MODE_CBC};
    if (!alg) return noMemory;
    if (!::CryptAcquireContextW(&alg->context, nullptr, nullptr, PROV_RSA_AES,
                                 CRYPT_VERIFYCONTEXT | CRYPT_SILENT))
    {
        delete alg;
        return unsupported;
    }
    *static_cast<AesAlgorithm**>(out) = alg;
    return 0;
}

uint32_t close_aes(intptr_t handle, int32_t flags)
{
    if (!handle || flags) return invalid;
    auto alg = reinterpret_cast<AesAlgorithm*>(handle);
    BOOL released = ::CryptReleaseContext(alg->context, 0);
    delete alg;
    return released ? 0 : failure;
}

template<size_t N>
bool mode_name(void* data, int32_t size, const wchar_t (&name)[N])
{
    return (size == sizeof(name) || size == sizeof(name) - sizeof(wchar_t)) &&
        !std::memcmp(data, name, size);
}

uint32_t aes_blocks(bool encrypt, intptr_t handle, void* input, int32_t length, intptr_t padding,
    void* iv, int32_t ivSize, void* output, int32_t capacity, void* written, int32_t flags)
{
    if (padding || flags) return unsupported;
    if (!handle || !written || length < 0 || length % 16 || (length && !input)) return invalid;
    auto key = reinterpret_cast<AesKey*>(handle);
    bool cbc = key->mode == CRYPT_MODE_CBC;
    if (cbc ? !iv || ivSize != 16 : ivSize != 0) return invalid;
    *static_cast<int32_t*>(written) = length;
    if (!output || !length) return 0;
    if (capacity < length) return tooSmall;
    // Duplicate a pristine key for this call. CNG uses the caller's IV
    // for chaining, while CryptoAPI keeps feedback inside the key.
    HCRYPTKEY work;
    if (!::CryptDuplicateKey(key->key, nullptr, 0, &work)) return failure;
    BYTE last[16];
    if (cbc && !encrypt) std::memcpy(last, static_cast<BYTE*>(input) + length - 16, 16);
    DWORD bytes = length;
    auto data = static_cast<BYTE*>(output);
    BOOL ok = !cbc || ::CryptSetKeyParam(work, KP_IV, static_cast<BYTE*>(iv), 0);
    if (ok)
    {
        std::memmove(data, input, length);
        ok = encrypt ? ::CryptEncrypt(work, 0, FALSE, 0, data, &bytes, capacity)
                     : ::CryptDecrypt(work, 0, FALSE, 0, data, &bytes);
    }
    ::CryptDestroyKey(work);
    if (!ok || bytes != static_cast<DWORD>(length)) return failure;
    if (cbc) std::memcpy(iv, encrypt ? data + length - 16 : last, 16);
    return 0;
}
}

extern "C" uint32_t WINAPI dn2cpp_win_BCryptSetProperty(intptr_t handle, void* key, void* data,
    int32_t size, int32_t flags)
{
    static auto call = reinterpret_cast<decltype(&dn2cpp_win_BCryptSetProperty)>(bcrypt_entry("BCryptSetProperty"));
    if (call) return call(handle, key, data, size, flags);
    if (!handle || !key || !data) return invalid;
    if (provider(handle) || flags || std::wcscmp(static_cast<LPCWSTR>(key), L"ChainingMode")) return unsupported;
    auto alg = reinterpret_cast<AesAlgorithm*>(handle);
    if (mode_name(data, size, L"ChainingModeCBC")) alg->mode = CRYPT_MODE_CBC;
    else if (mode_name(data, size, L"ChainingModeECB")) alg->mode = CRYPT_MODE_ECB;
    else return unsupported;
    return 0;
}

extern "C" uint32_t WINAPI dn2cpp_win_BCryptImportKey(intptr_t handle, intptr_t wrapping, void* type,
    void* out, intptr_t object, int32_t size, void* input, int32_t length, int32_t flags)
{
    static auto call = reinterpret_cast<decltype(&dn2cpp_win_BCryptImportKey)>(bcrypt_entry("BCryptImportKey"));
    if (call) return call(handle, wrapping, type, out, object, size, input, length, flags);
    if (!handle || !out || !type || !input || length < 12) return invalid;
    if (provider(handle) || flags || wrapping || object || size ||
        std::wcscmp(static_cast<LPCWSTR>(type), L"KeyDataBlob")) return unsupported;
    DWORD header[3];
    std::memcpy(header, input, sizeof(header));
    DWORD bytes = header[2];
    if (header[0] != 0x4d42444b || header[1] != 1 || bytes != static_cast<DWORD>(length - 12) ||
        (bytes != 16 && bytes != 24 && bytes != 32)) return invalid;
    auto alg = reinterpret_cast<AesAlgorithm*>(handle);
    auto key = new (std::nothrow) AesKey{alg->context, 0, alg->mode};
    if (!key) return noMemory;
    if (!::CryptContextAddRef(key->context, nullptr, 0)) { delete key; return failure; }
    struct Blob { BLOBHEADER header; DWORD size; BYTE content[32]; };
    Blob blob{};
    blob.header.bType = PLAINTEXTKEYBLOB;
    blob.header.bVersion = CUR_BLOB_VERSION;
    blob.header.aiKeyAlg = bytes == 16 ? CALG_AES_128 : bytes == 24 ? CALG_AES_192 : CALG_AES_256;
    blob.size = bytes;
    std::memcpy(blob.content, static_cast<BYTE*>(input) + sizeof(header), bytes);
    BOOL imported = ::CryptImportKey(key->context, reinterpret_cast<BYTE*>(&blob),
                                     offsetof(Blob, content) + bytes, 0, 0, &key->key);
    ::SecureZeroMemory(&blob, sizeof(blob));
    if (!imported || !::CryptSetKeyParam(key->key, KP_MODE, reinterpret_cast<BYTE*>(&key->mode), 0))
    {
        if (imported) ::CryptDestroyKey(key->key);
        ::CryptReleaseContext(key->context, 0);
        delete key;
        return failure;
    }
    *static_cast<AesKey**>(out) = key;
    return 0;
}

extern "C" uint32_t WINAPI dn2cpp_win_BCryptDestroyKey(intptr_t handle)
{
    static auto call = reinterpret_cast<decltype(&dn2cpp_win_BCryptDestroyKey)>(bcrypt_entry("BCryptDestroyKey"));
    if (call) return call(handle);
    if (!handle) return invalid;
    auto key = reinterpret_cast<AesKey*>(handle);
    BOOL destroyed = ::CryptDestroyKey(key->key);
    BOOL released = ::CryptReleaseContext(key->context, 0);
    delete key;
    return destroyed && released ? 0 : failure;
}

extern "C" uint32_t WINAPI dn2cpp_win_BCryptEncrypt(intptr_t handle, void* input, int32_t length,
    intptr_t padding, void* iv, int32_t ivSize, void* output, int32_t capacity, void* written, int32_t flags)
{
    static auto call = reinterpret_cast<decltype(&dn2cpp_win_BCryptEncrypt)>(bcrypt_entry("BCryptEncrypt"));
    if (call) return call(handle, input, length, padding, iv, ivSize, output, capacity, written, flags);
    return aes_blocks(true, handle, input, length, padding, iv, ivSize, output, capacity, written, flags);
}

extern "C" uint32_t WINAPI dn2cpp_win_BCryptDecrypt(intptr_t handle, void* input, int32_t length,
    intptr_t padding, void* iv, int32_t ivSize, void* output, int32_t capacity, void* written, int32_t flags)
{
    static auto call = reinterpret_cast<decltype(&dn2cpp_win_BCryptDecrypt)>(bcrypt_entry("BCryptDecrypt"));
    if (call) return call(handle, input, length, padding, iv, ivSize, output, capacity, written, flags);
    return aes_blocks(false, handle, input, length, padding, iv, ivSize, output, capacity, written, flags);
}
