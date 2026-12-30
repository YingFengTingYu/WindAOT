// Portable implementation of the .NET 11 OpenSSL PAL public-key subset.
// ABI/return semantics: dotnet/runtime ee358105ac01d75539f3b08a5afd8230664af4ff,
// pal_evp_pkey.{h,c}, pal_evp_pkey_rsa.{h,c}, pal_evp_pkey_ecdsa.{h,c},
// pal_evp_pkey_ecdh.{h,c}, pal_ecc_import_export.{h,c}.
// Keys belong to Mbed TLS, not OpenSSL. Never share these handles across
// providers or reinterpret external ENGINE / provider / platform key handles.
#if defined(DN2CPP_CRYPTO_BACKEND_PORTABLE)

#include <mbedtls/asn1.h>
#include <mbedtls/asn1write.h>
#include <mbedtls/bignum.h>
#include <mbedtls/ecdh.h>
#include <mbedtls/ecdsa.h>
#include <mbedtls/ecp.h>
#include <mbedtls/md.h>
#include <mbedtls/oid.h>
#include <mbedtls/pk.h>
#include <mbedtls/platform_util.h>
#include <mbedtls/rsa.h>
#include <atomic>
#include <cstdint>
#include <cstring>
#include <limits>
#include <memory>
#include <mutex>
#include <new>

extern "C" int32_t CryptoNative_GetRandomBytes(uint8_t*, int32_t);

namespace {
// The existing portable digest selectors return stable PAL algorithm IDs.
// Use Mbed TLS' algorithms for cryptography, not a homegrown implementation.
mbedtls_md_type_t digest_id(const void* digest)
{
    if (!digest) return MBEDTLS_MD_NONE;
    switch (*static_cast<const int32_t*>(digest)) {
        case 1: return MBEDTLS_MD_MD5;
        case 2: return MBEDTLS_MD_SHA1;
        case 3: return MBEDTLS_MD_SHA256;
        case 4: return MBEDTLS_MD_SHA384;
        case 5: return MBEDTLS_MD_SHA512;
        default: return MBEDTLS_MD_NONE;
    }
}
int secure_rng(void*, unsigned char* out, size_t size)
{
    if (size > static_cast<size_t>(INT32_MAX)) return MBEDTLS_ERR_RSA_RNG_FAILED;
    return CryptoNative_GetRandomBytes(out, static_cast<int32_t>(size)) == 1
        ? 0 : MBEDTLS_ERR_RSA_RNG_FAILED;
}

const int32_t kRsa = 6;
const int32_t kEc = 408;
const int32_t kUnknown = 0;

struct PublicKey {
    mbedtls_pk_context pk;
    std::atomic<int32_t> refs{1};
    // Mbed TLS private-key operations mutate blinding/cached state; also
    // serialize padding selection and the subsequent operation on that key.
    std::mutex lock;
    bool has_private = false;
    PublicKey() { mbedtls_pk_init(&pk); }
    ~PublicKey() { mbedtls_pk_free(&pk); }
    PublicKey(const PublicKey&) = delete;
    PublicKey& operator=(const PublicKey&) = delete;
};

// Secret-containing DER buffers are wiped on all exit paths. Keep large
// working buffers off the stack (WindAOT targets constrained stacks).
struct SecureBuffer {
    static constexpr size_t capacity = 8 * MBEDTLS_MPI_MAX_SIZE + 512;
    std::unique_ptr<uint8_t[]> data{new (std::nothrow) uint8_t[capacity]};
    ~SecureBuffer() { if (data) mbedtls_platform_zeroize(data.get(), capacity); }
};
PublicKey* as_key(void* p) { return static_cast<PublicKey*>(p); }
const PublicKey* as_key(const void* p) { return static_cast<const PublicKey*>(p); }
int32_t key_type(const PublicKey* p)
{
    if (!p) return kUnknown;
    switch (mbedtls_pk_get_type(&p->pk)) {
        case MBEDTLS_PK_RSA: return kRsa;
        case MBEDTLS_PK_ECKEY:
        case MBEDTLS_PK_ECDSA: return kEc;
        default: return kUnknown;
    }
}
mbedtls_rsa_context* as_rsa(PublicKey* p)
{
    return key_type(p) == kRsa ? mbedtls_pk_rsa(p->pk) : nullptr;
}
mbedtls_ecp_keypair* as_ec(PublicKey* p)
{
    return key_type(p) == kEc ? mbedtls_pk_ec(p->pk) : nullptr;
}
std::unique_ptr<PublicKey> new_key(mbedtls_pk_type_t type)
{
    std::unique_ptr<PublicKey> p(new (std::nothrow) PublicKey);
    const auto* info = mbedtls_pk_info_from_type(type);
    if (!p || !info || mbedtls_pk_setup(&p->pk, info) != 0) return nullptr;
    return p;
}

// Verify the expected outer DER container. The full algorithm, parameters,
// key data and consistency checks are delegated to Mbed TLS' parser. Reject
// PEM and raw PKCS#1/SEC1 blobs at the PAL's SPKI/PKCS#8 entrypoints.
bool has_der_container(const uint8_t* src, int32_t len, bool private_key)
{
    if (!src || len <= 0) return false;
    const auto* end = src + len;
    auto* p = const_cast<uint8_t*>(src);
    size_t n = 0;
    const int seq = MBEDTLS_ASN1_CONSTRUCTED | MBEDTLS_ASN1_SEQUENCE;
    if (mbedtls_asn1_get_tag(&p, end, &n, seq) != 0 || n != static_cast<size_t>(end - p)) return false;
    if (private_key) {
        int version = -1;
        if (mbedtls_asn1_get_int(&p, end, &version) != 0 || version != 0) return false;
    }
    if (mbedtls_asn1_get_tag(&p, end, &n, seq) != 0) return false;
    p += n;
    return mbedtls_asn1_get_tag(&p, end, &n,
        private_key ? MBEDTLS_ASN1_OCTET_STRING : MBEDTLS_ASN1_BIT_STRING) == 0;
}
PublicKey* decode_key(const uint8_t* buf, int32_t len, int32_t alg, bool private_key)
{
    if (!has_der_container(buf, len, private_key)) return nullptr;
    std::unique_ptr<PublicKey> p(new (std::nothrow) PublicKey);
    if (!p) return nullptr;
    const int rc = private_key
        ? mbedtls_pk_parse_key(&p->pk, buf, static_cast<size_t>(len), nullptr, 0, secure_rng, nullptr)
        : mbedtls_pk_parse_public_key(&p->pk, buf, static_cast<size_t>(len));
    const int32_t actual = key_type(p.get());
    if (rc != 0 || actual == kUnknown || (alg != kUnknown && alg != actual)) return nullptr;
    if (actual == kRsa) {
        auto* ctx = as_rsa(p.get());
        if (!ctx || (private_key ? mbedtls_rsa_check_privkey(ctx) : mbedtls_rsa_check_pubkey(ctx)) != 0)
            return nullptr;
    }
    p->has_private = private_key;
    return p.release();
}

// Mbed TLS writes SPKI as-is, but writes a bare RSA PKCS#1 / EC SEC1 private
// key. Wrap that library-produced DER with the library ASN.1 writers in the
// standard unencrypted PKCS#8 container expected by the .NET PAL.
int32_t encode_key(PublicKey* p, bool private_key, uint8_t* output)
{
    if (!p || key_type(p) == kUnknown) return -1;
    std::lock_guard<std::mutex> guard(p->lock);
    SecureBuffer raw;
    if (!raw.data) return -1;
    if (!private_key) {
        const int n = mbedtls_pk_write_pubkey_der(&p->pk, raw.data.get(), SecureBuffer::capacity);
        if (n < 0) return -1;
        if (output) std::memcpy(output, raw.data.get() + SecureBuffer::capacity - n, static_cast<size_t>(n));
        return n;
    }
    if (!p->has_private) return -2;
    const int n = mbedtls_pk_write_key_der(&p->pk, raw.data.get(), SecureBuffer::capacity);
    if (n <= 0) return -1;
    SecureBuffer der;
    if (!der.data) return -1;
    const auto* start = der.data.get();
    auto* cursor = der.data.get() + SecureBuffer::capacity;
    const auto* end = cursor;
    int rc = mbedtls_asn1_write_octet_string(&cursor, start,
        raw.data.get() + SecureBuffer::capacity - n, static_cast<size_t>(n));
    if (rc < 0) return -1;
    const char* oid = nullptr;
    size_t oid_len = 0;
    size_t params_len = 0;
    const mbedtls_pk_type_t type = key_type(p) == kRsa ? MBEDTLS_PK_RSA : MBEDTLS_PK_ECKEY;
    if (mbedtls_oid_get_oid_by_pk_alg(type, &oid, &oid_len) != 0) return -1;
    if (type == MBEDTLS_PK_ECKEY) {
        auto grp = mbedtls_ecp_keypair_get_group_id(as_ec(p));
        const char* curve_oid = nullptr;
        size_t curve_len = 0;
        if (mbedtls_oid_get_oid_by_ec_grp(grp, &curve_oid, &curve_len) != 0) return -1;
        rc = mbedtls_asn1_write_oid(&cursor, start, curve_oid, curve_len);
        if (rc < 0) return -1;
        params_len = static_cast<size_t>(rc);
    }
    if (mbedtls_asn1_write_algorithm_identifier(&cursor, start, oid, oid_len, params_len) < 0 ||
        mbedtls_asn1_write_int(&cursor, start, 0) < 0 ||
        mbedtls_asn1_write_len(&cursor, start, static_cast<size_t>(end - cursor)) < 0 ||
        mbedtls_asn1_write_tag(&cursor, start, MBEDTLS_ASN1_CONSTRUCTED | MBEDTLS_ASN1_SEQUENCE) < 0) return -1;
    const size_t len = static_cast<size_t>(end - cursor);
    if (output) std::memcpy(output, cursor, len);
    return static_cast<int32_t>(len);
}
bool validate_digest(const void* digest, int32_t hash_len, mbedtls_md_type_t& md)
{
    md = digest_id(digest);
    const auto* info = mbedtls_md_info_from_type(md);
    return hash_len > 0 && info && hash_len == mbedtls_md_get_size(info);
}
bool rsa_padding(mbedtls_rsa_context* ctx, int32_t padding, const void* digest)
{
    const mbedtls_md_type_t md = digest_id(digest);
    if (padding == 0) return mbedtls_rsa_set_padding(ctx, MBEDTLS_RSA_PKCS_V15, MBEDTLS_MD_NONE) == 0;
    if (padding != 1 || !mbedtls_md_info_from_type(md)) return false;
    return mbedtls_rsa_set_padding(ctx, MBEDTLS_RSA_PKCS_V21, md) == 0;
}
} // namespace

extern "C" {

// SafeEvpPKeyHandle in the real BCL reads this in its type initializer.
// Zero reports that no OpenSSL is installed/used; do not claim an OpenSSL
// version or enable its version-specific provider capabilities.
uint64_t CryptoNative_OpenSslVersionNumber(void)
{
    return 0;
}

void* CryptoNative_EvpPkeyCreate(void)
{
    return new (std::nothrow) PublicKey;
}
void CryptoNative_EvpPkeyDestroy(void* ptr)
{
    auto* p = as_key(ptr);
    if (p && p->refs.fetch_sub(1, std::memory_order_acq_rel) == 1) delete p;
}
int32_t CryptoNative_UpRefEvpPkey(void* ptr)
{
    auto* p = as_key(ptr);
    if (!p) return 0;
    int32_t n = p->refs.load(std::memory_order_relaxed);
    while (n > 0 && n < INT32_MAX) {
        if (p->refs.compare_exchange_weak(n, n + 1, std::memory_order_relaxed)) return 1;
    }
    return 0;
}
int32_t CryptoNative_EvpPKeyBits(void* ptr)
{
    auto* p = as_key(ptr);
    return p ? static_cast<int32_t>(mbedtls_pk_get_bitlen(&p->pk)) : 0;
}
int32_t CryptoNative_EvpPKeyType(void* ptr)
{
    return key_type(as_key(ptr));
}
int32_t CryptoNative_EvpPKeyFamily(const void* ptr)
{
    const int32_t type = key_type(as_key(ptr));
    return type == kRsa ? 1 : type == kEc ? 3 : 0;
}
void* CryptoNative_DecodeSubjectPublicKeyInfo(const uint8_t* buf, int32_t len, int32_t alg)
{
    return decode_key(buf, len, alg, false);
}
void* CryptoNative_DecodePkcs8PrivateKey(const uint8_t* buf, int32_t len, int32_t alg)
{
    return decode_key(buf, len, alg, true);
}
int32_t CryptoNative_GetSubjectPublicKeyInfoSize(void* ptr)
{
    return encode_key(as_key(ptr), false, nullptr);
}
int32_t CryptoNative_EncodeSubjectPublicKeyInfo(void* ptr, uint8_t* output)
{
    return output ? encode_key(as_key(ptr), false, output) : -1;
}
int32_t CryptoNative_GetPkcs8PrivateKeySize(void* ptr, int32_t* size)
{
    if (!size) return -1;
    *size = 0;
    int32_t n = encode_key(as_key(ptr), true, nullptr);
    if (n < 0) return n;
    *size = n;
    return 1;
}
int32_t CryptoNative_EncodePkcs8PrivateKey(void* ptr, uint8_t* output)
{
    if (!output) return -1;
    const int32_t n = encode_key(as_key(ptr), true, output);
    return n < 0 ? -1 : n;
}

void* CryptoNative_RsaGenerateKey(int32_t bits)
{
    if (bits < 512 || bits > MBEDTLS_MPI_MAX_BITS || bits % 8 != 0) return nullptr;
    auto p = new_key(MBEDTLS_PK_RSA);
    if (!p || mbedtls_rsa_gen_key(as_rsa(p.get()), secure_rng, nullptr, static_cast<unsigned int>(bits), 65537) != 0)
        return nullptr;
    p->has_private = true;
    return p.release();
}
int32_t CryptoNative_RsaEncrypt(void* ptr, void* extra, const uint8_t* src, int32_t len,
    int32_t padding, const void* digest, uint8_t* dst, int32_t dst_len)
{
    auto* p = as_key(ptr);
    auto* ctx = as_rsa(p);
    if (!ctx || extra || len < 0 || (len > 0 && !src) || !dst || dst_len < 0) return -1;
    std::lock_guard<std::mutex> guard(p->lock);
    const size_t n = mbedtls_rsa_get_len(ctx);
    if (static_cast<size_t>(dst_len) < n || !rsa_padding(ctx, padding, digest)) return -1;
    return mbedtls_rsa_pkcs1_encrypt(ctx, secure_rng, nullptr, static_cast<size_t>(len), src, dst) == 0
        ? static_cast<int32_t>(n) : -1;
}
int32_t CryptoNative_RsaDecrypt(void* ptr, void* extra, const uint8_t* src, int32_t len,
    int32_t padding, const void* digest, uint8_t* dst, int32_t dst_len)
{
    auto* p = as_key(ptr);
    auto* ctx = as_rsa(p);
    if (!ctx || !p->has_private || extra || len < 0 || !src || !dst || dst_len < 0) return -1;
    std::lock_guard<std::mutex> guard(p->lock);
    if (static_cast<size_t>(len) != mbedtls_rsa_get_len(ctx) || !rsa_padding(ctx, padding, digest)) return -1;
    size_t written = 0;
    return mbedtls_rsa_pkcs1_decrypt(ctx, secure_rng, nullptr, &written, src, dst, static_cast<size_t>(dst_len)) == 0
        ? static_cast<int32_t>(written) : -1;
}
int32_t CryptoNative_RsaSignHash(void* ptr, void* extra, int32_t padding, const void* digest,
    const uint8_t* hash, int32_t hash_len, uint8_t* dst, int32_t dst_len)
{
    auto* p = as_key(ptr);
    auto* ctx = as_rsa(p);
    mbedtls_md_type_t md;
    if (!ctx || !p->has_private || extra || !hash || !dst || dst_len < 0 || !validate_digest(digest, hash_len, md)) return -1;
    std::lock_guard<std::mutex> guard(p->lock);
    const size_t n = mbedtls_rsa_get_len(ctx);
    if (static_cast<size_t>(dst_len) < n || !rsa_padding(ctx, padding, digest)) return -1;
    // .NET's explicit PSS contract fixes the salt length to the digest size.
    const int rc = padding == 0
        ? mbedtls_rsa_rsassa_pkcs1_v15_sign(ctx, secure_rng, nullptr, md, static_cast<unsigned int>(hash_len), hash, dst)
        : mbedtls_rsa_rsassa_pss_sign_ext(ctx, secure_rng, nullptr, md, static_cast<unsigned int>(hash_len), hash, hash_len, dst);
    return rc == 0 ? static_cast<int32_t>(n) : -1;
}
int32_t CryptoNative_RsaVerifyHash(void* ptr, void* extra, int32_t padding, const void* digest,
    const uint8_t* hash, int32_t hash_len, const uint8_t* sig, int32_t sig_len)
{
    auto* p = as_key(ptr);
    auto* ctx = as_rsa(p);
    mbedtls_md_type_t md;
    if (!ctx || extra || !hash || !sig || sig_len < 0 || !validate_digest(digest, hash_len, md)) return -1;
    std::lock_guard<std::mutex> guard(p->lock);
    if (!rsa_padding(ctx, padding, digest)) return -1;
    if (static_cast<size_t>(sig_len) != mbedtls_rsa_get_len(ctx)) return 0;
    const int rc = padding == 0
        ? mbedtls_rsa_rsassa_pkcs1_v15_verify(ctx, md, static_cast<unsigned int>(hash_len), hash, sig)
        : mbedtls_rsa_rsassa_pss_verify_ext(ctx, md, static_cast<unsigned int>(hash_len), hash, md, hash_len, sig);
    return rc == 0 ? 1 : 0;
}

} // extern "C"
#endif
