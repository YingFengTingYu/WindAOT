#pragma once

// Included by LegacyHash.cpp. These private handles cover only the locked
// BCL's AES KeyDataBlob and PBKDF2 paths. No CNG key object crosses the ABI.
namespace {
struct Key {
    Mode mode;
    Secret material;
#if defined(WIND_CRYPTO_WINRT)
    ComPtr<ICryptographicKey> native;
#endif
};

template<size_t N>
bool property(void* data, int32_t size, const wchar_t (&value)[N])
{
    return static_cast<size_t>(size) == sizeof(value) && !memcmp(data, value, sizeof(value));
}

#if defined(WIND_APP_PORTABLE_CRYPTO) || defined(WIND_CRYPTO_WINRT)
// Corresponds to Interop.BCrypt.BCRYPT_AUTHENTICATED_CIPHER_MODE_INFO.
// The Phone 8.0 SDK does not ship bcrypt.h.
struct AuthInfo {
    uint32_t size, version;
    BYTE* nonce;
    int32_t nonceSize;
    BYTE* aad;
    int32_t aadSize;
    BYTE* tag;
    int32_t tagSize;
    BYTE* context;
    int32_t contextSize, aadCount;
    uint64_t dataCount;
    uint32_t flags;
};
static_assert(sizeof(AuthInfo) == 40 + 6 * sizeof(void*), "BCL authenticated cipher layout");

uint32_t authenticated(Key& key, bool encrypt, intptr_t info, BYTE* in, int32_t n, BYTE* out)
{
    if (!info) return invalid;
    AuthInfo a;
    memcpy(&a.size, reinterpret_cast<void*>(info), sizeof(a.size));
    if (a.size != sizeof(a)) return invalid;
    memcpy(&a, reinterpret_cast<void*>(info), sizeof(a));
    if (a.version != 1 || !a.nonce || !a.tag || a.aadSize < 0 ||
        (a.aadSize && !a.aad)) return invalid;
    if (a.context || a.contextSize || a.aadCount || a.dataCount || a.flags) return unsupported;
    if (key.mode == Mode::Gcm) {
        if (a.nonceSize != 12 || a.tagSize < 12 || a.tagSize > 16) return invalid;
    } else if (a.nonceSize < 7 || a.nonceSize > 13 || a.tagSize < 4 || a.tagSize > 16 || (a.tagSize & 1))
        return invalid;
#if defined(WIND_APP_PORTABLE_CRYPTO)
    const unsigned bits = key.material.length * 8;
    int status;
    if (key.mode == Mode::Gcm) {
        mbedtls_gcm_context ctx;
        mbedtls_gcm_init(&ctx);
        status = mbedtls_gcm_setkey(&ctx, MBEDTLS_CIPHER_ID_AES, key.material.data, bits);
        if (!status) {
            status = encrypt ? mbedtls_gcm_crypt_and_tag(&ctx, MBEDTLS_GCM_ENCRYPT, n,
                a.nonce, a.nonceSize, a.aad, a.aadSize, in, out, a.tagSize, a.tag)
                : mbedtls_gcm_auth_decrypt(&ctx, n, a.nonce, a.nonceSize, a.aad, a.aadSize,
                    a.tag, a.tagSize, in, out);
        }
        mbedtls_gcm_free(&ctx);
    } else {
        mbedtls_ccm_context ctx;
        mbedtls_ccm_init(&ctx);
        status = mbedtls_ccm_setkey(&ctx, MBEDTLS_CIPHER_ID_AES, key.material.data, bits);
        if (!status) {
            status = encrypt ? mbedtls_ccm_encrypt_and_tag(&ctx, n, a.nonce, a.nonceSize,
                a.aad, a.aadSize, in, out, a.tag, a.tagSize)
                : mbedtls_ccm_auth_decrypt(&ctx, n, a.nonce, a.nonceSize,
                    a.aad, a.aadSize, in, out, a.tag, a.tagSize);
        }
        mbedtls_ccm_free(&ctx);
    }
    if (!status) return 0;
    if (!encrypt) SecureZeroMemory(out, n);
    return status == MBEDTLS_ERR_GCM_AUTH_FAILED || status == MBEDTLS_ERR_CCM_AUTH_FAILED
        ? 0xc000a002 /* STATUS_AUTH_TAG_MISMATCH */ : failure;
#else
    // The WinRT encrypt method chooses the tag size. It cannot be used
    // to generate the shorter tags accepted by the portable provider.
    if (a.tagSize != 16) return unsupported;
    Apartment apartment;
    ComPtr<ICryptographicBufferStatics> factory;
    ComPtr<ICryptographicEngineStatics> crypto;
    ComPtr<IBuffer> data, nonce, aad, tag, result;
    if (!apartment.ready() || !buffers(factory) || !engine(crypto) ||
        !makeBuffer(factory.Get(), in, n, data) ||
        !makeBuffer(factory.Get(), a.nonce, a.nonceSize, nonce) ||
        (a.aadSize && !makeBuffer(factory.Get(), a.aad, a.aadSize, aad))) return failure;
    if (encrypt) {
        ComPtr<IEncryptedAndAuthenticatedData> encrypted;
        if (FAILED(crypto->EncryptAndAuthenticate(key.native.Get(), data.Get(), nonce.Get(), aad.Get(), &encrypted)) ||
            FAILED(encrypted->get_EncryptedData(&result)) || FAILED(encrypted->get_AuthenticationTag(&tag)) ||
            !copyBytes(factory.Get(), tag.Get(), a.tag, a.tagSize)) return failure;
    } else {
        if (!makeBuffer(factory.Get(), a.tag, a.tagSize, tag)) return failure;
        HRESULT hr = crypto->DecryptAndAuthenticate(key.native.Get(), data.Get(), nonce.Get(), tag.Get(), aad.Get(), &result);
        if (FAILED(hr)) {
            SecureZeroMemory(out, n);
            // CryptographicEngine reports a mismatched authentication
            // tag as ERROR_CRC. Preserve other errors as provider failures.
            return hr == HRESULT_FROM_WIN32(ERROR_CRC) ? 0xc000a002 : failure;
        }
    }
    return copyBytes(factory.Get(), result.Get(), out, n) ? 0 : failure;
#endif
}
#endif

#if defined(WIND_APP_PORTABLE_CRYPTO)
uint32_t blocks(Key& key, bool encrypt, BYTE* in, int32_t n, BYTE* iv, BYTE* out)
{
    mbedtls_aes_context ctx;
    mbedtls_aes_init(&ctx);
    const unsigned bits = key.material.length * 8;
    const int direction = encrypt ? MBEDTLS_AES_ENCRYPT : MBEDTLS_AES_DECRYPT;
    int status = encrypt || key.mode == Mode::Cfb8 || key.mode == Mode::Cfb128
        ? mbedtls_aes_setkey_enc(&ctx, key.material.data, bits)
        : mbedtls_aes_setkey_dec(&ctx, key.material.data, bits);
    if (!status) {
        if (key.mode == Mode::Ecb) {
            for (int32_t offset = 0; !status && offset < n; offset += 16)
                status = mbedtls_aes_crypt_ecb(&ctx, direction, in + offset, out + offset);
        } else if (key.mode == Mode::Cbc) {
            status = mbedtls_aes_crypt_cbc(&ctx, direction, n, iv, in, out);
        } else if (key.mode == Mode::Cfb8) {
            status = mbedtls_aes_crypt_cfb8(&ctx, direction, n, iv, in, out);
        } else {
            size_t offset = 0;
            status = mbedtls_aes_crypt_cfb128(&ctx, direction, n, &offset, iv, in, out);
        }
    }
    mbedtls_aes_free(&ctx);
    return status ? failure : 0;
}
#elif defined(WIND_CRYPTO_WINRT)
uint32_t importKey(Key& key, BYTE* bytes, int32_t size)
{
    Apartment apartment;
    ComPtr<ICryptographicBufferStatics> factory;
    ComPtr<IBuffer> material;
    ComPtr<ISymmetricAlgorithmNamesStatics> names;
    ComPtr<ISymmetricKeyAlgorithmProviderStatics> algorithms;
    ComPtr<ISymmetricKeyAlgorithmProvider> provider;
    HString algorithm;
    if (!apartment.ready() || !buffers(factory) || !makeBuffer(factory.Get(), bytes, size, material) ||
        FAILED(RoGetActivationFactory(HStringReference(
            L"Windows.Security.Cryptography.Core.SymmetricAlgorithmNames").Get(), IID_PPV_ARGS(&names))) ||
        FAILED(RoGetActivationFactory(HStringReference(
            L"Windows.Security.Cryptography.Core.SymmetricKeyAlgorithmProvider").Get(), IID_PPV_ARGS(&algorithms))))
        return failure;
    HRESULT hr;
    switch (key.mode) {
    case Mode::Cbc: hr = names->get_AesCbc(algorithm.GetAddressOf()); break;
    case Mode::Ecb: hr = names->get_AesEcb(algorithm.GetAddressOf()); break;
    case Mode::Gcm: hr = names->get_AesGcm(algorithm.GetAddressOf()); break;
    case Mode::Ccm: hr = names->get_AesCcm(algorithm.GetAddressOf()); break;
    default: return unsupported;
    }
    if (FAILED(hr) || FAILED(algorithms->OpenAlgorithm(algorithm.Get(), &provider))) return unsupported;
    return FAILED(provider->CreateSymmetricKey(material.Get(), &key.native)) ? failure : 0;
}

uint32_t blocks(Key& key, bool encrypt, BYTE* in, int32_t n, BYTE* iv, BYTE* out)
{
    Apartment apartment;
    ComPtr<ICryptographicBufferStatics> factory;
    ComPtr<ICryptographicEngineStatics> crypto;
    ComPtr<IBuffer> data, vector, result;
    if (!apartment.ready() || !buffers(factory) || !engine(crypto) || !makeBuffer(factory.Get(), in, n, data) ||
        (iv && !makeBuffer(factory.Get(), iv, 16, vector))) return failure;
    HRESULT hr = encrypt ? crypto->Encrypt(key.native.Get(), data.Get(), vector.Get(), &result)
                         : crypto->Decrypt(key.native.Get(), data.Get(), vector.Get(), &result);
    if (FAILED(hr) || !copyBytes(factory.Get(), result.Get(), out, n)) return failure;
    // WinRT processes a complete buffer. CNG updates the caller's IV for
    // TransformBlock. The input is preserved even for in-place decryption.
    if (iv) memcpy(iv, (encrypt ? out : in) + n - 16, 16);
    return 0;
}
#endif

uint32_t transform(bool encrypt, intptr_t handle, void* input, int32_t n, intptr_t info,
                   void* iv, int32_t ivSize, void* output, int32_t capacity, void* written, int32_t flags)
{
    Key* key = reinterpret_cast<Key*>(handle);
    if (!key || !written || n < 0 || capacity < 0 || (n && (!input || !output))) return invalid;
    *static_cast<int32_t*>(written) = 0;
    if (flags || key->mode == Mode::Pbkdf2 || key->mode == Mode::Digest) return unsupported;
    if (capacity < n) return tooSmall;
#if defined(WIND_APP_PORTABLE_CRYPTO) || defined(WIND_CRYPTO_WINRT)
    const bool aead = key->mode == Mode::Gcm || key->mode == Mode::Ccm;
    if (aead || key->mode == Mode::Ecb) {
        if (iv || ivSize) return invalid;
    } else if (!iv || ivSize != 16) return invalid;
    if (!aead && (info || (key->mode != Mode::Cfb8 && n % 16))) return invalid;
    if (!aead && !n) return 0;

    // Mbed TLS authenticated decryption requires disjoint buffers. CBC
    // decryption must also preserve the last ciphertext block as the next IV.
    BYTE empty = 0;
    BYTE* in = n ? static_cast<BYTE*>(input) : &empty;
    BYTE* out = n ? static_cast<BYTE*>(output) : &empty;
    uintptr_t a = reinterpret_cast<uintptr_t>(in), b = reinterpret_cast<uintptr_t>(out);
    Secret scratch;
    if ((a < b ? b - a : a - b) < static_cast<uintptr_t>(n)) {
        if (!scratch.append(in, n)) return noMemory;
        in = scratch.data;
    }
    uint32_t status = aead ? authenticated(*key, encrypt, info, in, n, out)
                           : blocks(*key, encrypt, in, n, static_cast<BYTE*>(iv), out);
    if (!status) *static_cast<int32_t*>(written) = n;
    return status;
#else
    return unsupported;
#endif
}
}

extern "C" uint32_t WINAPI windaot_BCryptSetProperty(intptr_t handle, void* key, void* data,
                                                     int32_t size, int32_t flags)
{
    Provider* p = reinterpret_cast<Provider*>(handle);
    if (!p || !key || !data || size < 0) return invalid;
    if (p->mode == Mode::Digest || p->mode == Mode::Pbkdf2 || flags) return unsupported;
    const wchar_t* name = static_cast<const wchar_t*>(key);
#if defined(WIND_APP_PORTABLE_CRYPTO)
    if (p->mode == Mode::Cfb8 && !wcscmp(name, L"MessageBlockLength") && size == 4) {
        int32_t feedback;
        memcpy(&feedback, data, sizeof(feedback));
        if (feedback != 1 && feedback != 16) return unsupported;
        if (feedback == 16) p->mode = Mode::Cfb128;
        return 0;
    }
#endif
    if (wcscmp(name, L"ChainingMode")) return unsupported;
    if (property(data, size, L"ChainingModeCBC")) p->mode = Mode::Cbc;
    else if (property(data, size, L"ChainingModeECB")) p->mode = Mode::Ecb;
#if defined(WIND_APP_PORTABLE_CRYPTO)
    else if (property(data, size, L"ChainingModeCFB")) p->mode = Mode::Cfb8;
#endif
    else if (property(data, size, L"ChainingModeGCM")) p->mode = Mode::Gcm;
    else if (property(data, size, L"ChainingModeCCM")) p->mode = Mode::Ccm;
    else return unsupported;
    return 0;
}

extern "C" uint32_t WINAPI windaot_BCryptImportKey(intptr_t handle, intptr_t wrapping, void* type,
    void* out, intptr_t object, int32_t size, void* input, int32_t length, int32_t flags)
{
    Provider* p = reinterpret_cast<Provider*>(handle);
    if (!p || !out || !type || !input || length < 12) return invalid;
    *static_cast<Key**>(out) = nullptr;
    if (p->mode == Mode::Digest || p->mode == Mode::Pbkdf2 || flags || wrapping || object || size ||
        wcscmp(static_cast<const wchar_t*>(type), L"KeyDataBlob")) return unsupported;
    uint32_t header[3];
    memcpy(header, input, sizeof(header));
    if (header[0] != 0x4d42444b || header[1] != 1 || header[2] != static_cast<uint32_t>(length - 12) ||
        (header[2] != 16 && header[2] != 24 && header[2] != 32)) return invalid;
#if defined(WIND_APP_PORTABLE_CRYPTO) || defined(WIND_CRYPTO_WINRT)
    std::unique_ptr<Key> key(new (std::nothrow) Key());
    if (!key) return noMemory;
    key->mode = p->mode;
    BYTE* bytes = static_cast<BYTE*>(input) + sizeof(header);
#if defined(WIND_APP_PORTABLE_CRYPTO)
    if (!key->material.append(bytes, header[2])) return noMemory;
#else
    uint32_t status = importKey(*key, bytes, header[2]);
    if (status) return status;
#endif
    *static_cast<Key**>(out) = key.release();
    return 0;
#else
    return unsupported;
#endif
}

extern "C" uint32_t WINAPI windaot_BCryptDestroyKey(intptr_t handle)
{
    if (!handle) return invalid;
    delete reinterpret_cast<Key*>(handle);
    return 0;
}

extern "C" uint32_t WINAPI windaot_BCryptEncrypt(intptr_t handle, void* input, int32_t n, intptr_t info,
    void* iv, int32_t ivSize, void* output, int32_t capacity, void* written, int32_t flags)
{
    return transform(true, handle, input, n, info, iv, ivSize, output, capacity, written, flags);
}

extern "C" uint32_t WINAPI windaot_BCryptDecrypt(intptr_t handle, void* input, int32_t n, intptr_t info,
    void* iv, int32_t ivSize, void* output, int32_t capacity, void* written, int32_t flags)
{
    return transform(false, handle, input, n, info, iv, ivSize, output, capacity, written, flags);
}

extern "C" uint32_t WINAPI windaot_BCryptGenerateSymmetricKey(intptr_t handle, void* out, intptr_t object,
    int32_t objectSize, void* secret, int32_t n, uint32_t flags)
{
    if (!handle || !out || n < 0 || (n && !secret)) return invalid;
    *static_cast<Key**>(out) = nullptr;
#if defined(WIND_APP_PORTABLE_CRYPTO) || defined(WIND_CRYPTO_WINRT)
    if (object || objectSize || flags || (handle & 1) /* pseudo handle */ ||
        reinterpret_cast<Provider*>(handle)->mode != Mode::Pbkdf2) return unsupported;
    std::unique_ptr<Key> key(new (std::nothrow) Key());
    if (!key || !key->material.append(secret, n)) return noMemory;
    key->mode = Mode::Pbkdf2;
    *static_cast<Key**>(out) = key.release();
    return 0;
#else
    return unsupported;
#endif
}

extern "C" uint32_t WINAPI windaot_BCryptKeyDerivation(intptr_t handle, void* parameters, void* output,
    int32_t n, void* written, int32_t flags)
{
    if (!handle || !parameters || !output || n <= 0 || !written) return invalid;
    *static_cast<uint32_t*>(written) = 0;
#if defined(WIND_APP_PORTABLE_CRYPTO) || defined(WIND_CRYPTO_WINRT)
    Key* key = reinterpret_cast<Key*>(handle);
    if (flags || key->mode != Mode::Pbkdf2) return unsupported;
    // The locked Pbkdf2Implementation supplies exactly iteration count,
    // salt and a null-terminated UTF-16 hash name, in that order.
    struct Buffer { int32_t size, type; BYTE* data; };
    struct Descriptor { int32_t version, count; Buffer* buffers; };
    Descriptor d;
    memcpy(&d, parameters, sizeof(d));
    if (d.version || d.count != 3 || !d.buffers) return invalid;
    Buffer b[3];
    memcpy(b, d.buffers, sizeof(b));
    wchar_t name[9] = {}; // longest supported name is SHA3-512 plus its terminator
    if (b[0].type != 16 || !b[0].data || b[0].size != 8 || b[1].type != 15 ||
        b[1].size < 0 || (b[1].size && !b[1].data) || b[2].type || !b[2].data ||
        b[2].size < 4 || static_cast<size_t>(b[2].size) > sizeof(name) || (b[2].size & 1)) return invalid;
    uint64_t iterations;
    memcpy(&iterations, b[0].data, sizeof(iterations));
    if (!iterations || iterations > INT32_MAX) return invalid;
    memcpy(name, b[2].data, b[2].size);
    if (name[b[2].size / 2 - 1] || wcslen(name) + 1 != static_cast<size_t>(b[2].size / 2)) return invalid;
#if defined(WIND_APP_PORTABLE_CRYPTO)
    mbedtls_md_type_t type = digestType(name);
    if (type == MBEDTLS_MD_NONE || type == MBEDTLS_MD_MD5) return unsupported;
    const BYTE empty = 0;
    if (mbedtls_pkcs5_pbkdf2_hmac_ext(type, key->material.length ? key->material.data : &empty,
        key->material.length, b[1].size ? b[1].data : &empty, b[1].size,
        static_cast<unsigned>(iterations), n, static_cast<BYTE*>(output))) {
        SecureZeroMemory(output, n);
        return failure;
    }
#else
    Apartment apartment;
    ComPtr<ICryptographicBufferStatics> factory;
    ComPtr<ICryptographicEngineStatics> crypto;
    ComPtr<IKeyDerivationAlgorithmNamesStatics> names;
    ComPtr<IKeyDerivationAlgorithmProviderStatics> algorithms;
    ComPtr<IKeyDerivationParametersStatics> parametersFactory;
    ComPtr<IKeyDerivationAlgorithmProvider> provider;
    ComPtr<IKeyDerivationParameters> params;
    ComPtr<ICryptographicKey> password;
    ComPtr<IBuffer> material, salt, result;
    HString algorithm;
    if (!apartment.ready() || !buffers(factory) || !engine(crypto) ||
        FAILED(RoGetActivationFactory(HStringReference(
            L"Windows.Security.Cryptography.Core.KeyDerivationAlgorithmNames").Get(), IID_PPV_ARGS(&names))) ||
        FAILED(RoGetActivationFactory(HStringReference(
            L"Windows.Security.Cryptography.Core.KeyDerivationAlgorithmProvider").Get(), IID_PPV_ARGS(&algorithms))) ||
        FAILED(RoGetActivationFactory(HStringReference(
            L"Windows.Security.Cryptography.Core.KeyDerivationParameters").Get(), IID_PPV_ARGS(&parametersFactory))))
        return failure;
    HRESULT hr;
    if (!wcscmp(name, L"SHA1")) hr = names->get_Pbkdf2Sha1(algorithm.GetAddressOf());
    else if (!wcscmp(name, L"SHA256")) hr = names->get_Pbkdf2Sha256(algorithm.GetAddressOf());
    else if (!wcscmp(name, L"SHA384")) hr = names->get_Pbkdf2Sha384(algorithm.GetAddressOf());
    else if (!wcscmp(name, L"SHA512")) hr = names->get_Pbkdf2Sha512(algorithm.GetAddressOf());
    else return unsupported;
    if (FAILED(hr) || FAILED(algorithms->OpenAlgorithm(algorithm.Get(), &provider))) return unsupported;
    if (!makeBuffer(factory.Get(), key->material.data, key->material.length, material) ||
        !makeBuffer(factory.Get(), b[1].data, b[1].size, salt) ||
        FAILED(provider->CreateKey(material.Get(), &password)) ||
        FAILED(parametersFactory->BuildForPbkdf2(salt.Get(), static_cast<uint32_t>(iterations), &params)) ||
        FAILED(crypto->DeriveKeyMaterial(password.Get(), params.Get(), n, &result)) ||
        !copyBytes(factory.Get(), result.Get(), output, n)) return failure;
#endif
    *static_cast<uint32_t*>(written) = n;
    return 0;
#else
    return unsupported;
#endif
}
