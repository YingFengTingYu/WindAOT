#include "policy.h"
#include <mbedtls/asn1.h>
#include <mbedtls/md.h>
#include <mbedtls/oid.h>
#include <mbedtls/threading.h>
#include <cstring>
#include <limits>
#include <mutex>
#include <new>

#if !defined(MBEDTLS_HAVE_TIME_DATE) || !defined(MBEDTLS_PLATFORM_TIME_MACRO) || !defined(MBEDTLS_THREADING_C)
#error "The managed Mbed TLS adapter requires date checks, scoped time and thread safety."
#endif

namespace {
thread_local bool override_active = false;
thread_local time_t verification_time = 0;

#if defined(MBEDTLS_THREADING_ALT)
void init_mutex(mbedtls_threading_mutex_t* m) {
    m->value = nullptr;
    try { m->value = new std::mutex(); } catch (...) {}
}
void free_mutex(mbedtls_threading_mutex_t* m) {
    delete static_cast<std::mutex*>(m->value);
    m->value = nullptr;
}
int lock_mutex(mbedtls_threading_mutex_t* m) {
    if (!m || !m->value) return MBEDTLS_ERR_THREADING_MUTEX_ERROR;
    try { static_cast<std::mutex*>(m->value)->lock(); return 0; }
    catch (...) { return MBEDTLS_ERR_THREADING_MUTEX_ERROR; }
}
int unlock_mutex(mbedtls_threading_mutex_t* m) {
    if (!m || !m->value) return MBEDTLS_ERR_THREADING_MUTEX_ERROR;
    static_cast<std::mutex*>(m->value)->unlock();
    return 0;
}
// This TU supplies the clock referenced by the entire Mbed archive. Install
// lock callbacks before the application (including curl or PSA) can use it.
struct Threading {
    Threading() { mbedtls_threading_set_alt(init_mutex, free_mutex, lock_mutex, unlock_mutex); }
    ~Threading() { mbedtls_threading_free_alt(); }
} threading;
#endif

bool equal(const mbedtls_x509_buf& a, const mbedtls_x509_buf& b) {
    return a.len && a.len == b.len && a.p && b.p && std::memcmp(a.p, b.p, a.len) == 0;
}
}

// Only a synchronous chain verification runs under this scope. Other threads,
// TLS handshakes and all calls outside the scope read the real system clock.
extern "C" time_t wa_mbed_time(time_t* out) {
    const time_t value = override_active ? verification_time : std::time(nullptr);
    if (out) *out = value;
    return value;
}

#if defined(MBEDTLS_THREADING_ALT)
// A key-only static link may not otherwise reference the certificate clock
// above. Keep the initializer in the image and never generate a key if the
// threading callbacks have not actually been installed.
extern "C" bool wa_mbed_threading_ready() {
    return mbedtls_mutex_init == init_mutex && mbedtls_mutex_free == free_mutex &&
           mbedtls_mutex_lock == lock_mutex && mbedtls_mutex_unlock == unlock_mutex;
}
#endif

#if defined(DN2CPP_LEGACY_WINDOWS)
// Loading a certificate is distinct from accepting its extensions for
// authentication. The chain and TLS adapters apply their own policy later.
extern "C" int32_t wa_app_certificate_validate(const uint8_t* der, int32_t size) {
    if (!der || size <= 0 || size > wa_security::max_der) return WA_INVALID;
    wa_security::Certificates parsed;
    int rc = mbedtls_x509_crt_parse_der(&parsed.head, der, static_cast<size_t>(size));
    if (rc == MBEDTLS_ERR_X509_UNKNOWN_SIG_ALG || rc == MBEDTLS_ERR_X509_FEATURE_UNAVAILABLE)
        return WA_UNSUPPORTED;
    return !rc && parsed.head.raw.len == static_cast<size_t>(size) ? WA_SUCCESS : WA_INVALID;
}
#endif

namespace wa_security {
VerificationTime::VerificationTime(int64_t seconds)
    : previous_active(override_active), previous_value(verification_time), valid(false) {
    const time_t value = static_cast<time_t>(seconds);
    if ((!std::numeric_limits<time_t>::is_signed && seconds < 0) ||
        static_cast<int64_t>(value) != seconds) return;
    mbedtls_x509_time date = {};
    if (mbedtls_x509_time_gmtime(value, &date) != 0 || date.year < 1 || date.year > 9999) return;
    verification_time = value;
    override_active = true;
    valid = true;
}
VerificationTime::~VerificationTime() {
    override_active = previous_active;
    verification_time = previous_value;
}

#ifdef DN2CPP_WINDOWS_APP
namespace {
// Borrow slices from the parsed certificate. Bound both stack space and
// comparison work for extension OIDs and for id-ce-certificatePolicies.
class OfflineOids {
    mbedtls_asn1_buf seen[32];
    size_t count = 0;
public:
    bool add(const mbedtls_asn1_buf& oid) {
        if (!oid.p || !oid.len || (oid.p[oid.len - 1] & 0x80) ||
            count == sizeof(seen) / sizeof(seen[0])) return false;
        // Each base-128 subidentifier must use its shortest encoding.
        for (size_t i = 0; i < oid.len; ++i)
            if (oid.p[i] == 0x80 && (!i || !(oid.p[i - 1] & 0x80))) return false;
        for (size_t i = 0; i < count; ++i)
            if (seen[i].len == oid.len && !std::memcmp(seen[i].p, oid.p, oid.len)) return false;
        seen[count++] = oid;
        return true;
    }
};

template<size_t N>
bool in_oid_arc(const mbedtls_asn1_buf& oid, const char (&prefix)[N]) {
    return oid.len >= N - 1 && !std::memcmp(oid.p, prefix, N - 1);
}

bool offline_metadata(const mbedtls_asn1_buf& oid, unsigned char* p, const unsigned char* end) {
    // Mbed TLS has already parsed the Extension envelope. Only an omitted
    // critical field (DER DEFAULT FALSE) is allowed for additional metadata.
    size_t length = 0;
    if (mbedtls_asn1_get_tag(&p, end, &length, MBEDTLS_ASN1_OCTET_STRING) ||
        !length || p + length != end) return false;
    if (!MBEDTLS_OID_CMP(MBEDTLS_OID_PKIX "\x01\x01", &oid) ||  // authorityInfoAccess
        !MBEDTLS_OID_CMP(MBEDTLS_OID_CRL_DISTRIBUTION_POINTS, &oid) ||
        !MBEDTLS_OID_CMP(MBEDTLS_OID_CERTIFICATE_POLICIES, &oid)) {
        // The only supported chain policy disables downloads, does not
        // request revocation checking, and has no required issuance policy.
        // These lists provide neither issuers nor trust to this verifier.
        return !mbedtls_asn1_get_tag(&p, end, &length, MBEDTLS_ASN1_CONSTRUCTED | MBEDTLS_ASN1_SEQUENCE)
            && length && p + length == end;
    }
    // RFC 6962 embedded SCTs are informational for this offline policy.
    // The adjacent precertificate poison extension is never accepted.
    if (!MBEDTLS_OID_CMP("\x2b\x06\x01\x04\x01\xd6\x79\x02\x04\x02", &oid)) {
        if (mbedtls_asn1_get_tag(&p, end, &length, MBEDTLS_ASN1_OCTET_STRING) ||
            length < 5 || p + length != end || size_t(256 * p[0] + p[1]) != length - 2) return false;
        p += 2;
        while (p < end) {
            if (end - p < 2) return false;
            size_t entry = 256 * p[0] + p[1];
            p += 2;
            if (!entry || entry > static_cast<size_t>(end - p)) return false;
            p += entry;
        }
        return true;
    }

    // Never treat an unimplemented constraint as an unknown private field.
    // Includes name/policy constraints, policy mappings, inhibitAnyPolicy,
    // TLS Feature, Microsoft application policies and Netscape cert types.
    if (in_oid_arc(oid, MBEDTLS_OID_ID_CE) || in_oid_arc(oid, MBEDTLS_OID_PKIX) ||
        in_oid_arc(oid, "\x2b\x06\x01\x04\x01\x82\x37") ||
        in_oid_arc(oid, "\x2b\x06\x01\x04\x01\xd6\x79\x02\x04") ||
        in_oid_arc(oid, MBEDTLS_OID_NETSCAPE)) return false;
    int type = 0;
    return mbedtls_oid_get_x509_ext_type(&oid, &type) == MBEDTLS_ERR_OID_NOT_FOUND;
}
}
#endif

// Reject constraints outside the admitted subset, including noncritical
// ones Mbed TLS might otherwise skip. Never clear a library verification flag.
bool supported_extensions(const mbedtls_x509_crt& cert) {
    if (!cert.v3_ext.len) return true;
    if (!cert.v3_ext.p || cert.v3_ext.len > static_cast<size_t>(max_der)) return false;
    unsigned char* p = cert.v3_ext.p;
    const unsigned char* end = p + cert.v3_ext.len;
    const int sequence = MBEDTLS_ASN1_CONSTRUCTED | MBEDTLS_ASN1_SEQUENCE;
    size_t length = 0;
    if (mbedtls_asn1_get_tag(&p, end, &length, sequence) || p + length != end) return false;
    uint64_t seen = 0;
#ifdef DN2CPP_WINDOWS_APP
    // RFC 5280 section 4.2.1.4 forbids duplicate policy identifiers even
    // when the caller has not requested a particular issuance policy.
    OfflineOids policies, metadata;
    for (auto* item = &cert.certificate_policies; item && item->buf.p; item = item->next)
        if (!policies.add(item->buf)) return false;
#endif
    while (p < end) {
        if (mbedtls_asn1_get_tag(&p, end, &length, sequence)) return false;
        unsigned char* next = p + length;
        if (mbedtls_asn1_get_tag(&p, next, &length, MBEDTLS_ASN1_OID) || !length) return false;
        // Subject key ID, key usage, SAN, basic constraints, authority key ID, EKU.
        switch (length == 3 && p[0] == 0x55 && p[1] == 0x1d ? p[2] : -1) {
            case 14: case 15: case 17: case 19: case 35: case 37: {
                const uint64_t bit = UINT64_C(1) << p[2];
                if (seen & bit) return false;
                seen |= bit;
                break;
            }
#ifdef DN2CPP_WINDOWS_APP
            default: {
                mbedtls_asn1_buf oid = {MBEDTLS_ASN1_OID, length, p};
                if (!metadata.add(oid) || !offline_metadata(oid, p + length, next)) return false;
                break;
            }
#else
            default: return false;
#endif
        }
        p = next;
    }
    return p == end;
}

int32_t Certificates::add(const uint8_t* der, int32_t length) {
    if (!der || length <= 0 || length > max_der || count >= max_certs) return WA_INVALID;
    if (mbedtls_x509_crt_parse_der(&head, der, static_cast<size_t>(length))) return WA_INVALID;
    auto* added = &head;
    while (added->next) added = added->next;
    if (added->raw.len != static_cast<size_t>(length)) return WA_INVALID;
    if (!supported_extensions(*added)) return WA_UNSUPPORTED;
    ++count;
    return WA_SUCCESS;
}
mbedtls_x509_crt* Certificates::find(const mbedtls_x509_crt& cert) {
    for (auto* item = &head; item; item = item->next)
        if (equal(item->raw, cert.raw)) return item;
    return nullptr;
}
bool self_issued(const mbedtls_x509_crt& cert) {
    return equal(cert.subject_raw, cert.issuer_raw);
}
bool before_expiry(const mbedtls_x509_crt& cert) {
    // The .NET OpenSSL policy uses an exclusive notAfter. Mbed TLS can
    // otherwise accept equality for one more second. Never extend validity.
    mbedtls_x509_time now = {};
    if (mbedtls_x509_time_gmtime(wa_mbed_time(nullptr), &now) != 0) return false;
    const auto& expiry = cert.valid_to;
    const int a[] = {now.year, now.mon, now.day, now.hour, now.min, now.sec};
    const int b[] = {expiry.year, expiry.mon, expiry.day, expiry.hour, expiry.min, expiry.sec};
    for (int i = 0; i < 6; ++i) if (a[i] != b[i]) return a[i] < b[i];
    return false;
}
bool root_authority(const mbedtls_x509_crt& cert) {
    return self_issued(cert) && mbedtls_x509_crt_get_ca_istrue(&cert) &&
        mbedtls_x509_crt_check_key_usage(&cert, MBEDTLS_X509_KU_KEY_CERT_SIGN) == 0;
}
bool valid_signature(const mbedtls_x509_crt& cert, mbedtls_x509_crt& issuer) {
    const auto alg = cert.MBEDTLS_PRIVATE(sig_md);
    if (alg != MBEDTLS_MD_SHA256 && alg != MBEDTLS_MD_SHA384 && alg != MBEDTLS_MD_SHA512)
        return false;
    const auto* md = mbedtls_md_info_from_type(alg);
    const auto& sig = cert.MBEDTLS_PRIVATE(sig);
    unsigned char digest[MBEDTLS_MD_MAX_SIZE] = {};
    return md && mbedtls_md(md, cert.tbs.p, cert.tbs.len, digest) == 0 &&
        mbedtls_pk_verify_ext(cert.MBEDTLS_PRIVATE(sig_pk), cert.MBEDTLS_PRIVATE(sig_opts),
            &issuer.pk, alg, digest, mbedtls_md_get_size(md), sig.p, sig.len) == 0;
}
bool valid_anchor(mbedtls_x509_crt& cert) {
    return root_authority(cert) && valid_signature(cert, cert);
}
int32_t copy_der(const mbedtls_x509_crt* cert, uint8_t* output, int32_t capacity) {
    if (!cert || !cert->raw.p || !cert->raw.len || cert->raw.len > static_cast<size_t>(max_der)) return WA_INVALID;
    const int32_t length = static_cast<int32_t>(cert->raw.len);
    if (output) {
        if (capacity < length) return WA_INVALID;
        std::memcpy(output, cert->raw.p, cert->raw.len);
    } else if (capacity != 0) return WA_INVALID;
    return length;
}
}
