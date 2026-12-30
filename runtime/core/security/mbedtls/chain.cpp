#include "policy.h"
#include <mbedtls/x509.h>
#include <cstring>
#include <new>

namespace {
using namespace wa_security;

// The public result uses X509ChainStatusFlags. Raw Mbed TLS flags never
// masquerade as either these values or an OpenSSL error number.
enum Status {
    TimeInvalid = 1, SignatureInvalid = 8, UsageInvalid = 16,
    UntrustedRoot = 32, InvalidBasicConstraints = 0x400,
    PartialChain = 0x10000, WeakSignature = 0x100000
};
struct Element {
    mbedtls_x509_crt* cert;
    uint32_t flags;
    int32_t status;
};
struct Chain {
    Certificates candidates, trust;
    Element path[max_depth] = {};
    int32_t count = 0;
    bool sealed = false;
    bool ready = false;
};

int collect(void* opaque, mbedtls_x509_crt* cert, int index, uint32_t* flags) {
    auto& chain = *static_cast<Chain*>(opaque);
    if (!cert || !flags || index < 0 || index >= max_depth || chain.path[index].cert)
        return MBEDTLS_ERR_X509_FATAL_ERROR;
    chain.path[index].cert = cert;
    chain.path[index].flags = *flags;
    if (index >= chain.count) chain.count = index + 1;
    return 0; // Observe the exact path. Never change a verification flag.
}

bool same_name(const mbedtls_x509_buf& a, const mbedtls_x509_buf& b) {
    return a.len && a.len == b.len && !std::memcmp(a.p, b.p, a.len);
}
int32_t rejected_parent(Chain& c, const mbedtls_x509_crt& child) {
    // Distinguish invalid signatures and non-CA issuers for diagnostics only.
    // A matching subject name does not grant trust.
    if (self_issued(child)) return UntrustedRoot;
    int32_t result = PartialChain;
    for (int i = 0; i < 2; ++i) {
        auto* candidate = i ? &c.trust.head : c.candidates.head.next;
        for (; candidate; candidate = candidate->next) {
            if (!same_name(child.issuer_raw, candidate->subject_raw)) continue;
            if (!valid_signature(child, *candidate)) {
                result = SignatureInvalid;
                continue;
            }
            if (!mbedtls_x509_crt_get_ca_istrue(candidate) ||
                mbedtls_x509_crt_check_key_usage(candidate, MBEDTLS_X509_KU_KEY_CERT_SIGN) != 0)
                return InvalidBasicConstraints;
            return PartialChain;
        }
    }
    return result;
}

int32_t verify(Chain& c, int64_t seconds) {
    if (c.sealed || !c.candidates.count) return WA_INVALID;
    c.sealed = true;
    VerificationTime instant(seconds);
    if (!instant.valid) return WA_UNSUPPORTED;
    for (auto* ca = &c.trust.head; ca && ca->raw.p; ca = ca->next)
        if (!root_authority(*ca)) return WA_UNSUPPORTED;
    uint32_t flags = UINT32_MAX;
    const int rc = mbedtls_x509_crt_verify(&c.candidates.head,
        c.trust.count ? &c.trust.head : nullptr, nullptr, nullptr, &flags, collect, &c);
    if ((rc != 0 && rc != MBEDTLS_ERR_X509_CERT_VERIFY_FAILED) ||
        flags == UINT32_MAX || !c.count || (rc == 0) != (flags == 0)) return WA_ERROR;

    const uint32_t time_flags = MBEDTLS_X509_BADCERT_EXPIRED | MBEDTLS_X509_BADCERT_FUTURE;
    const uint32_t usage_flags = MBEDTLS_X509_BADCERT_KEY_USAGE | MBEDTLS_X509_BADCERT_EXT_KEY_USAGE;
    const uint32_t weak_flags = MBEDTLS_X509_BADCERT_BAD_MD | MBEDTLS_X509_BADCERT_BAD_KEY | MBEDTLS_X509_BADCERT_BAD_PK;
    if (flags & ~(time_flags | usage_flags | weak_flags | MBEDTLS_X509_BADCERT_NOT_TRUSTED)) return WA_UNSUPPORTED;
    uint32_t observed = 0;
    int32_t all = 0;
    for (int i = 0; i < c.count; ++i) {
        auto& e = c.path[i];
        if (!e.cert) return WA_ERROR;
        observed |= e.flags;
        if ((e.flags & time_flags) || !before_expiry(*e.cert)) e.status |= TimeInvalid;
        if (e.flags & usage_flags) e.status |= UsageInvalid;
        if (e.flags & weak_flags) e.status |= WeakSignature;
        if (e.flags & MBEDTLS_X509_BADCERT_NOT_TRUSTED)
            e.status |= rejected_parent(c, *e.cert);
        all |= e.status;
    }
    if (flags != observed || (rc && !all)) return WA_ERROR;

    auto& last = c.path[c.count - 1];
    if (auto* ca = c.trust.find(*last.cert)) {
        if (!valid_anchor(*ca)) last.status |= SignatureInvalid;
    } else if (!(last.flags & MBEDTLS_X509_BADCERT_NOT_TRUSTED)) {
        last.status |= self_issued(*last.cert) ? UntrustedRoot : PartialChain;
    }
    c.ready = true;
    return all || last.status ? WA_REJECTED : WA_SUCCESS;
}
}

extern "C" {
void* wa_chain_create() {
    try { return new Chain(); } catch (...) { return nullptr; }
}
void wa_chain_destroy(void* handle) { delete static_cast<Chain*>(handle); }

int32_t wa_chain_add(void* handle, int32_t kind, const uint8_t* der, int32_t length) {
    auto* c = static_cast<Chain*>(handle);
    if (!c || c->sealed) return WA_INVALID;
    int32_t rc = WA_INVALID;
    if (kind == WA_ROOT) rc = c->trust.add(der, length);
    if ((kind == WA_LEAF && !c->candidates.count) || (kind == WA_EXTRA && c->candidates.count))
        rc = c->candidates.add(der, length);
    if (rc != WA_SUCCESS) c->sealed = true;
    return rc;
}
int32_t wa_chain_verify(void* handle, int64_t seconds) {
    if (!handle) return WA_INVALID;
    try { return verify(*static_cast<Chain*>(handle), seconds); }
    catch (...) { return WA_ERROR; }
}
int32_t wa_chain_count(void* handle) {
    auto* c = static_cast<Chain*>(handle);
    return c && c->ready ? c->count : WA_INVALID;
}
int32_t wa_chain_status(void* handle, int32_t i) {
    auto* c = static_cast<Chain*>(handle);
    return c && c->ready && i >= 0 && i < c->count ? c->path[i].status : WA_INVALID;
}
int32_t wa_chain_der(void* handle, int32_t i, uint8_t* der, int32_t length) {
    auto* c = static_cast<Chain*>(handle);
    if (!c || !c->ready || i < 0 || i >= c->count) return WA_INVALID;
    return wa_security::copy_der(c->path[i].cert, der, length);
}
}
