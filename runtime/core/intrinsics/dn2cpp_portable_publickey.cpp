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
int32_t dn2cpp_portable_x509_oid_text(char*, int32_t, const void*);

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
// Map the documented named curves, not arbitrary explicit groups. These NIDs
// are ABI constants from OpenSSL's obj_mac.h and are used only by the .NET PAL
// (not by Mbed TLS). No algorithm identity or version spoofing.
struct CurveInfo { mbedtls_ecp_group_id id; int32_t nid; const char* oid; const char* name; const char* alias; };
const CurveInfo kCurves[] = {
    { MBEDTLS_ECP_DP_SECP192R1, 409, "1.2.840.10045.3.1.1", "prime192v1", "nistP192" },
    { MBEDTLS_ECP_DP_SECP224R1, 713, "1.3.132.0.33", "secp224r1", "nistP224" },
    { MBEDTLS_ECP_DP_SECP256R1, 415, "1.2.840.10045.3.1.7", "prime256v1", "nistP256" },
    { MBEDTLS_ECP_DP_SECP384R1, 715, "1.3.132.0.34", "secp384r1", "nistP384" },
    { MBEDTLS_ECP_DP_SECP521R1, 716, "1.3.132.0.35", "secp521r1", "nistP521" },
    { MBEDTLS_ECP_DP_SECP256K1, 714, "1.3.132.0.10", "secp256k1", nullptr },
    { MBEDTLS_ECP_DP_BP256R1, 927, "1.3.36.3.3.2.8.1.1.7", "brainpoolP256r1", nullptr },
    { MBEDTLS_ECP_DP_BP384R1, 931, "1.3.36.3.3.2.8.1.1.11", "brainpoolP384r1", nullptr },
    { MBEDTLS_ECP_DP_BP512R1, 933, "1.3.36.3.3.2.8.1.1.13", "brainpoolP512r1", nullptr }
};
bool same_name(const char* a, const char* b)
{
    if (!a || !b) return false;
    while (*a && *b) {
        unsigned char aa = static_cast<unsigned char>(*a++), bb = static_cast<unsigned char>(*b++);
        if (aa >= 'A' && aa <= 'Z') aa += 'a' - 'A';
        if (bb >= 'A' && bb <= 'Z') bb += 'a' - 'A';
        if (aa != bb) return false;
    }
    return !*a && !*b;
}
const CurveInfo* curve_by_name(const char* name)
{
    if (!name) return nullptr;
    for (const auto& c : kCurves) {
        if (same_name(name, c.oid) || same_name(name, c.name) || same_name(name, c.alias))
            return mbedtls_ecp_curve_info_from_grp_id(c.id) ? &c : nullptr;
    }
    if (same_name(name, "secp256r1")) return curve_by_name("prime256v1");
    if (same_name(name, "secp192r1")) return curve_by_name("prime192v1");
    return nullptr;
}
const CurveInfo* curve_by_id(mbedtls_ecp_group_id id)
{
    for (const auto& c : kCurves) if (c.id == id) return &c;
    return nullptr;
}
const CurveInfo* curve_by_nid(int32_t nid)
{
    for (const auto& c : kCurves) if (c.nid == nid) return &c;
    return nullptr;
}
const CurveInfo* curve_of(PublicKey* k)
{
    auto* ec = as_ec(k);
    return ec ? curve_by_id(mbedtls_ecp_keypair_get_group_id(ec)) : nullptr;
}
struct Mpi {
    mbedtls_mpi value;
    Mpi() { mbedtls_mpi_init(&value); }
    ~Mpi() { mbedtls_mpi_free(&value); }
    Mpi(const Mpi&) = delete; Mpi& operator=(const Mpi&) = delete;
};
struct Group {
    mbedtls_ecp_group value;
    Group() { mbedtls_ecp_group_init(&value); }
    ~Group() { mbedtls_ecp_group_free(&value); }
};
struct Point {
    mbedtls_ecp_point value;
    Point() { mbedtls_ecp_point_init(&value); }
    ~Point() { mbedtls_ecp_point_free(&value); }
};
struct EcPair {
    mbedtls_ecp_keypair value;
    EcPair() { mbedtls_ecp_keypair_init(&value); }
    ~EcPair() { mbedtls_ecp_keypair_free(&value); }
};
struct EcdsaContext {
    mbedtls_ecdsa_context value;
    EcdsaContext() { mbedtls_ecdsa_init(&value); }
    ~EcdsaContext() { mbedtls_ecdsa_free(&value); }
};
int32_t ec_field_bits(PublicKey* p)
{
    auto c = curve_of(p);
    const auto* info = c ? mbedtls_ecp_curve_info_from_grp_id(c->id) : nullptr;
    return info ? static_cast<int32_t>(info->bit_size) : 0;
}
int32_t import_named_ec(PublicKey* p, const CurveInfo* c,
    const uint8_t* x, int32_t xn, const uint8_t* y, int32_t yn, const uint8_t* d, int32_t dn)
{
    auto* ec = as_ec(p);
    const auto* info = c ? mbedtls_ecp_curve_info_from_grp_id(c->id) : nullptr;
    if (!ec || !info || xn < 0 || yn < 0 || dn < 0 || (xn && !x) || (yn && !y) || (dn && !d)) return 0;
    const size_t bytes = (info->bit_size + 7) / 8;
    if (static_cast<size_t>(xn) > bytes || static_cast<size_t>(yn) > bytes || static_cast<size_t>(dn) > bytes ||
        (xn == 0) != (yn == 0) || (!xn && !dn)) return 0;
    EcPair public_part;
    if (xn) {
        uint8_t wire[2 * MBEDTLS_ECP_MAX_BYTES + 1] = {4}; // SEC1 uncompressed point format
        std::memcpy(wire + 1 + bytes - static_cast<size_t>(xn), x, static_cast<size_t>(xn));
        std::memcpy(wire + 1 + 2 * bytes - static_cast<size_t>(yn), y, static_cast<size_t>(yn));
        Group group;
        Point point;
        if (mbedtls_ecp_group_load(&group.value, c->id) != 0 ||
            mbedtls_ecp_point_read_binary(&group.value, &point.value, wire, 1 + 2 * bytes) != 0 ||
            mbedtls_ecp_check_pubkey(&group.value, &point.value) != 0 ||
            mbedtls_ecp_set_public_key(c->id, &public_part.value, &point.value) != 0) return 0;
        if (!dn) return mbedtls_ecp_set_public_key(c->id, ec, &point.value) == 0 ? 1 : 0;
    }
    // Private scalar only is permitted. Derive Q using the vetted primitive.
    // If the caller also supplied Q, check it matches instead of silently
    // replacing an inconsistent or attacker-controlled public point.
    if (mbedtls_ecp_read_key(c->id, ec, d, static_cast<size_t>(dn)) != 0 ||
        mbedtls_ecp_keypair_calc_public(ec, secure_rng, nullptr) != 0 ||
        (xn && mbedtls_ecp_check_pub_priv(&public_part.value, ec, secure_rng, nullptr) != 0)) return 0;
    p->has_private = true;
    return 1;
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

int32_t CryptoNative_EvpPKeyGenerateByEcCurveOid(void** dest, const char* oid, int32_t* key_size)
{
    if (!dest) return 0;
    *dest = nullptr;
    if (key_size) *key_size = 0;
    const auto* c = curve_by_name(oid);
    if (!c) return 2;
    auto p = new_key(MBEDTLS_PK_ECKEY);
    if (!p || mbedtls_ecp_gen_key(c->id, as_ec(p.get()), secure_rng, nullptr) != 0) return 0;
    p->has_private = true;
    if (key_size) *key_size = ec_field_bits(p.get());
    *dest = p.release();
    return 1;
}
int32_t CryptoNative_EvpPKeyCreateByEcParameters(void** dest, const char* oid,
    const uint8_t* x, int32_t xn, const uint8_t* y, int32_t yn,
    const uint8_t* d, int32_t dn, int32_t* key_size)
{
    if (!dest) return 0;
    *dest = nullptr;
    if (key_size) *key_size = 0;
    const auto* c = curve_by_name(oid);
    if (!c) return 2;
    auto p = new_key(MBEDTLS_PK_ECKEY);
    if (!p || !import_named_ec(p.get(), c, x, xn, y, yn, d, dn)) return 0;
    if (key_size) *key_size = ec_field_bits(p.get());
    *dest = p.release();
    return 1;
}
int32_t CryptoNative_EvpPKeyGetEcGroupNid(void* ptr, int32_t* nid)
{
    if (!nid) return 0;
    const auto* c = curve_of(as_key(ptr));
    *nid = c ? c->nid : 0;
    return c ? 1 : 0;
}
int32_t CryptoNative_EvpPKeyGetEcKeySize(void* ptr)
{
    return ec_field_bits(as_key(ptr));
}
int32_t CryptoNative_EvpPKeyEcHasExplicitEncoding(void* ptr)
{
    // Only named curves represented by this provider; explicit curves are
    // intentionally not admitted to the portable PAL.
    return curve_of(as_key(ptr)) ? 0 : -1;
}
int32_t CryptoNative_EvpPKeyGetEcKeyParameters(void* ptr, int32_t include_private,
    void** x, int32_t* sx, void** y, int32_t* sy, void** d, int32_t* sd)
{
    if (!x || !sx || !y || !sy || !d || !sd) return 0;
    *x = *y = *d = nullptr; *sx = *sy = *sd = 0;
    auto* p = as_key(ptr);
    auto* ec = as_ec(p);
    if (!curve_of(p) || !ec) return 0;
    if (include_private && !p->has_private) return -1;
    std::lock_guard<std::mutex> guard(p->lock);
    uint8_t point[2 * MBEDTLS_ECP_MAX_BYTES + 1];
    size_t written = 0;
    const size_t bytes = (static_cast<size_t>(ec_field_bits(p)) + 7) / 8;
    if (mbedtls_ecp_write_public_key(ec, MBEDTLS_ECP_PF_UNCOMPRESSED, &written, point, sizeof(point)) != 0 ||
        written != 1 + 2 * bytes || point[0] != 4) return 0;
    std::unique_ptr<Mpi> px(new (std::nothrow) Mpi), py(new (std::nothrow) Mpi), pd;
    if (!px || !py || mbedtls_mpi_read_binary(&px->value, point + 1, bytes) != 0 ||
        mbedtls_mpi_read_binary(&py->value, point + 1 + bytes, bytes) != 0) return 0;
    if (include_private) {
        pd.reset(new (std::nothrow) Mpi);
        if (!pd || mbedtls_ecp_export(ec, nullptr, &pd->value, nullptr) != 0) return 0;
        *sd = static_cast<int32_t>(mbedtls_mpi_size(&pd->value));
        *d = pd.release();
    }
    *sx = static_cast<int32_t>(mbedtls_mpi_size(&px->value));
    *sy = static_cast<int32_t>(mbedtls_mpi_size(&py->value));
    *x = px.release(); *y = py.release();
    return 1;
}
void CryptoNative_BigNumDestroy(void* p)
{
    delete static_cast<Mpi*>(p);
}
int32_t CryptoNative_GetBigNumBytes(const void* p)
{
    return p ? static_cast<int32_t>(mbedtls_mpi_size(&static_cast<const Mpi*>(p)->value)) : 0;
}
int32_t CryptoNative_BigNumToBinary(const void* p, uint8_t* dst)
{
    if (!p || !dst) return 0;
    const auto* v = &static_cast<const Mpi*>(p)->value;
    const size_t size = mbedtls_mpi_size(v);
    return mbedtls_mpi_write_binary(v, dst, size) == 0 ? static_cast<int32_t>(size) : 0;
}
const void* CryptoNative_GetObjectDefinitionByName(const char* name)
{
    return curve_by_name(name);
}
int32_t CryptoNative_LookupFriendlyNameByOid(const char* oid, const char** name)
{
    if (!name) return -1;
    *name = nullptr;
    const auto* c = curve_by_name(oid);
    if (!c || !same_name(oid, c->oid)) return 0;
    *name = c->name;
    return 1;
}
const void* CryptoNative_ObjNid2Obj(int32_t nid)
{
    return curve_by_nid(nid);
}
int32_t CryptoNative_ObjObj2Txt(char* buf, int32_t len, const void* obj)
{
    // Only accept a static, known curve OID from this portable provider.
    const CurveInfo* c = nullptr;
    for (const auto& item : kCurves) if (obj == &item) { c = &item; break; }
    if (!c) return dn2cpp_portable_x509_oid_text(buf, len, obj);
    if (len < 0) return -1;
    const size_t size = std::strlen(c->oid);
    if (buf && len > 0) {
        const size_t n = static_cast<size_t>(len - 1) < size ? static_cast<size_t>(len - 1) : size;
        std::memcpy(buf, c->oid, n); buf[n] = 0;
    }
    return static_cast<int32_t>(size);
}
int32_t CryptoNative_EcDsaSignHash(void* ptr, void* extra, const uint8_t* hash,
    int32_t hash_len, uint8_t* dst, int32_t dst_len)
{
    auto* p = as_key(ptr);
    auto* ec = as_ec(p);
    if (!curve_of(p) || !ec || !p->has_private || extra || !hash || hash_len <= 0 || !dst || dst_len < 0) return -1;
    std::lock_guard<std::mutex> guard(p->lock);
    // SignHash does not carry the original message algorithm. Use a vetted
    // random-nonce ECDSA primitive, then encode r,s with Mbed TLS ASN.1.
    Group group; Mpi d, r, s;
    if (mbedtls_ecp_export(ec, &group.value, &d.value, nullptr) != 0 ||
        mbedtls_ecdsa_sign(&group.value, &r.value, &s.value, &d.value,
                           hash, static_cast<size_t>(hash_len), secure_rng, nullptr) != 0) return -1;
    uint8_t der[MBEDTLS_ECDSA_MAX_LEN];
    auto* cursor = der + sizeof(der);
    if (mbedtls_asn1_write_mpi(&cursor, der, &s.value) < 0 ||
        mbedtls_asn1_write_mpi(&cursor, der, &r.value) < 0 ||
        mbedtls_asn1_write_len(&cursor, der, static_cast<size_t>(der + sizeof(der) - cursor)) < 0 ||
        mbedtls_asn1_write_tag(&cursor, der, MBEDTLS_ASN1_CONSTRUCTED | MBEDTLS_ASN1_SEQUENCE) < 0) return -1;
    const size_t written = static_cast<size_t>(der + sizeof(der) - cursor);
    if (written > static_cast<size_t>(dst_len)) return -1;
    std::memcpy(dst, cursor, written);
    return static_cast<int32_t>(written);
}
int32_t CryptoNative_EcDsaVerifyHash(void* ptr, void* extra, const uint8_t* hash,
    int32_t hash_len, const uint8_t* sig, int32_t sig_len)
{
    auto* p = as_key(ptr);
    auto* ec = as_ec(p);
    if (!curve_of(p) || !ec || extra || !hash || hash_len <= 0 || !sig || sig_len < 0) return -1;
    std::lock_guard<std::mutex> guard(p->lock);
    EcdsaContext ctx;
    if (mbedtls_ecdsa_from_keypair(&ctx.value, ec) != 0) return -1;
    return mbedtls_ecdsa_read_signature(&ctx.value, hash, static_cast<size_t>(hash_len), sig, static_cast<size_t>(sig_len)) == 0 ? 1 : 0;
}
int32_t CryptoNative_EvpPKeyDeriveSecretAgreement(void* key, void* extra, void* peer, uint8_t* secret, uint32_t size)
{
    auto* p = as_key(key); auto* q = as_key(peer);
    auto* ec = as_ec(p); auto* other = as_ec(q);
    const auto* c = curve_of(p);
    if (!c || c != curve_of(q) || !ec || !other || !p->has_private || extra || !secret || !size) return 0;
    std::unique_lock<std::mutex> a(p->lock, std::defer_lock), b(q->lock, std::defer_lock);
    if (p == q) a.lock(); else std::lock(a, b);
    Group group; Mpi d, shared; Point point;
    const size_t bytes = (static_cast<size_t>(ec_field_bits(p)) + 7) / 8;
    if (size < bytes || mbedtls_ecp_export(ec, &group.value, &d.value, nullptr) != 0 ||
        mbedtls_ecp_export(other, nullptr, nullptr, &point.value) != 0 ||
        mbedtls_ecp_check_pubkey(&group.value, &point.value) != 0 ||
        mbedtls_ecdh_compute_shared(&group.value, &shared.value, &point.value, &d.value, secure_rng, nullptr) != 0 ||
        mbedtls_mpi_write_binary(&shared.value, secret, bytes) != 0) return 0;
    return static_cast<int32_t>(bytes);
}

} // extern "C"
#endif
