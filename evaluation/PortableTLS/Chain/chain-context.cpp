// Explicit-root, strict, host-current-time evaluation context only.
// This file must never be linked as the BCL/native X509Chain PAL.
#include "chain-context.h"
#include <mbedtls/x509_crt.h>
#include <mbedtls/md.h>
#include <mbedtls/pk.h>
#include <algorithm>
#include <cstring>
#include <memory>
#include <new>
#include <vector>

extern "C" {
void* CryptoNative_DecodeX509(const uint8_t*, int32_t);
void* CryptoNative_X509UpRef(void*);
void CryptoNative_X509Destroy(void*);
int32_t CryptoNative_GetX509DerSize(void*);
int32_t CryptoNative_EncodeX509(void*, uint8_t*);
int32_t CryptoNative_X509GetExtCount(void*);
const void* CryptoNative_X509GetExt(void*, int32_t);
const void* CryptoNative_X509ExtensionGetOid(const void*);
int32_t CryptoNative_ObjObj2Txt(char*, int32_t, const void*);
void* CryptoNative_NewX509Stack();
void CryptoNative_RecursiveFreeX509Stack(void*);
int32_t CryptoNative_X509StackAddMultiple(void*, void*);
int32_t CryptoNative_GetX509StackFieldCount(void*);
void* CryptoNative_GetX509StackField(void*, int32_t);
}
namespace chain_eval {
namespace {
constexpr int32_t kMaxCert = 1024 * 1024;
constexpr int32_t kMaxStack = 64;
constexpr int32_t kMaxDepth = 16;
struct CertFree {
    void operator()(void* ptr) const { CryptoNative_X509Destroy(ptr); }
};
struct StackFree {
    void operator()(void* ptr) const { CryptoNative_RecursiveFreeX509Stack(ptr); }
};
using Cert = std::unique_ptr<void, CertFree>;
using Stack = std::unique_ptr<void, StackFree>;
using Bytes = std::vector<uint8_t>;

Stack copy_stack(void* source, bool require_nonempty) {
    const int32_t n = source ? CryptoNative_GetX509StackFieldCount(source) : 0;
    if (n < 0 || n > kMaxStack || (require_nonempty && n == 0)) return Stack{};
    Stack copy(CryptoNative_NewX509Stack());
    if (!copy || CryptoNative_X509StackAddMultiple(copy.get(), source) != 1)
        return Stack{};
    return copy;
}
struct Parsed {
    mbedtls_x509_crt value;
    Parsed() { mbedtls_x509_crt_init(&value); }
    ~Parsed() { mbedtls_x509_crt_free(&value); }
    Parsed(const Parsed&) = delete;
    Parsed& operator=(const Parsed&) = delete;
};

bool raw_cert(void* cert, Bytes& bytes) {
    int32_t len = cert ? CryptoNative_GetX509DerSize(cert) : -1;
    if (len <= 0 || len > kMaxCert) return false;
    bytes.resize(static_cast<size_t>(len));
    return CryptoNative_EncodeX509(cert, bytes.data()) == len;
}
bool equal_raw(void* cert, const Bytes& expected) {
    Bytes data;
    return raw_cert(cert, data) && data == expected;
}

// The evaluation contract explicitly excludes policy-bearing or otherwise
// unimplemented extensions. Mbed TLS parses these six and enforces its
// own signature, validity, basic constraints and key-usage checks.
// No application/EKU purpose is requested by this contract; SAN is not a
// hostname assertion. Unknown/non-admitted ext is not silently ignored.
bool admitted(void* cert) {
    const int n = cert ? CryptoNative_X509GetExtCount(cert) : -1;
    if (n < 0 || n > 64) return false;
    const char* allowed[] = {
        "2.5.29.14", // subject key identifier
        "2.5.29.15", // key usage
        "2.5.29.17", // subject alternative names, no identity assertion
        "2.5.29.19", // basic constraints
        "2.5.29.35", // authority key identifier
        "2.5.29.37", // extended key usage, no explicit purpose
    };
    for(int i=0;i<n;++i) {
        const void* ext = CryptoNative_X509GetExt(cert,i);
        const void* oid = ext ? CryptoNative_X509ExtensionGetOid(ext) : nullptr;
        char text[64] = {};
        const int32_t size = oid ? CryptoNative_ObjObj2Txt(text,sizeof text,oid) : -1;
        if (size <= 0 || size >= static_cast<int32_t>(sizeof text)) return false;
        bool known = false;
        for(const char* value : allowed) if(std::strcmp(value,text)==0) known = true;
        if(!known) return false;
    }
    return true;
}
mbedtls_x509_crt* append(Parsed& certs, void* cert) {
    Bytes der;
    if (!raw_cert(cert,der)) return nullptr;
    mbedtls_x509_crt* tail = &certs.value;
    while (tail->next) tail = tail->next;
    if (mbedtls_x509_crt_parse_der(&certs.value,der.data(),der.size()) != 0) return nullptr;
    if(tail->next) tail=tail->next;
    return tail->raw.len == der.size() ? tail : nullptr;
}
bool root_anchor(const mbedtls_x509_crt& cert) {
    return mbedtls_x509_crt_get_ca_istrue(&cert) &&
        mbedtls_x509_crt_check_key_usage(&cert, MBEDTLS_X509_KU_KEY_CERT_SIGN)==0 &&
        cert.subject_raw.len == cert.issuer_raw.len &&
        cert.subject_raw.len != 0 &&
        std::memcmp(cert.subject_raw.p,cert.issuer_raw.p,cert.subject_raw.len)==0;
}
// The stock Linux chain context requests CHECK_SS_SIGNATURE. Mbed TLS
// verification treats explicitly trusted certificates as anchors; separately
// check the chosen self-issued anchor using its actual signed fields and
// the library's digest/signature verification API. Never check an unrelated
// unused root instead of the actual selected path anchor.
bool root_self_signature(mbedtls_x509_crt& root) {
    const auto sig_md = root.MBEDTLS_PRIVATE(sig_md);
    const auto sig_pk = root.MBEDTLS_PRIVATE(sig_pk);
    const auto* md = mbedtls_md_info_from_type(sig_md);
    if (!md || !mbedtls_pk_can_do(&root.pk,sig_pk)) return false;
    unsigned char hash[MBEDTLS_MD_MAX_SIZE] = {};
    const size_t hash_len = mbedtls_md_get_size(md);
    if (hash_len == 0 || hash_len > sizeof(hash) ||
        mbedtls_md(md,root.tbs.p,root.tbs.len,hash) != 0) return false;
    const auto& signature = root.MBEDTLS_PRIVATE(sig);
    return mbedtls_pk_verify_ext(sig_pk,root.MBEDTLS_PRIVATE(sig_opts),&root.pk,
        sig_md,hash,hash_len,signature.p,signature.len)==0;
}
bool admitted_policy(const Policy& p) {
    return p.trust == TrustMode::ExplicitRoots &&
        p.time == TimeMode::HostCurrentTime &&
        p.revocation == RevocationMode::NoCheck &&
        p.downloads == DownloadMode::Disabled &&
        p.policy == PolicyMode::NoExplicitPurposeOrCertificatePolicy &&
        p.flags == FlagsMode::Strict;
}

struct Element {
    Cert cert;
    uint32_t flags = UINT32_MAX;
};
} // namespace

struct Store { Stack roots; explicit Store(Stack r): roots(std::move(r)) {} };
struct Context {
    Stack roots, extras;
    Cert leaf;
    Policy policy;
    std::vector<Element> elements;
    uint32_t flags = UINT32_MAX;
    Context(Stack r, Stack e, Cert l, Policy p)
        : roots(std::move(r)), extras(std::move(e)), leaf(std::move(l)), policy(p) {}
};

Store* create_store(void* explicit_roots) {
    try {
        Stack roots = copy_stack(explicit_roots,true);
        return roots ? new Store(std::move(roots)) : nullptr;
    } catch (...) { return nullptr; }
}
void destroy_store(Store* s) { delete s; }
Context* create_context(const Store* store, void* leaf, void* extra, Policy p) {
    if (!store || !leaf) return nullptr;
    try {
        Stack roots = copy_stack(store->roots.get(),true), extras = copy_stack(extra,false);
        Cert retained(CryptoNative_X509UpRef(leaf));
        if (!roots || !extras || !retained) return nullptr;
        return new Context(std::move(roots),std::move(extras),std::move(retained),p);
    } catch (...) { return nullptr; }
}
void destroy_context(Context* ctx) { delete ctx; }

namespace {
// Mbed TLS's callback reports the actual chosen path, top-down. Depth 0 is
// the leaf. Copy independently owned public certificates into our native
// handle type. Never clear flags or turn an error into success.
int collect(void* arg, mbedtls_x509_crt* cert, int depth, uint32_t* flags) {
    if (!arg || !cert || !flags || depth < 0 || depth >= kMaxDepth ||
        cert->raw.len == 0 || cert->raw.len > static_cast<size_t>(kMaxCert))
        return MBEDTLS_ERR_X509_FATAL_ERROR;
    auto* ctx = static_cast<Context*>(arg);
    try {
        const size_t index = static_cast<size_t>(depth);
        if(ctx->elements.size() <= index) ctx->elements.resize(index+1);
        if(ctx->elements[index].cert) return MBEDTLS_ERR_X509_FATAL_ERROR;
        Cert retained(CryptoNative_DecodeX509(cert->raw.p,static_cast<int32_t>(cert->raw.len)));
        if(!retained) return MBEDTLS_ERR_X509_FATAL_ERROR;
        ctx->elements[index].cert=std::move(retained);
        ctx->elements[index].flags=*flags;
        return 0;
    } catch (...) { return MBEDTLS_ERR_X509_FATAL_ERROR; }
}
} // namespace

Result verify(Context* ctx) {
    if(!ctx) return Result::Error;
    ctx->elements.clear();
    ctx->flags=UINT32_MAX;
    if(!admitted_policy(ctx->policy)) return Result::Unsupported;
    try {
        Parsed chain, trust;
        if(!admitted(ctx->leaf.get())) return Result::Unsupported;
        if(!append(chain,ctx->leaf.get())) return Result::Error;
        const int32_t extras = CryptoNative_GetX509StackFieldCount(ctx->extras.get());
        const int32_t roots = CryptoNative_GetX509StackFieldCount(ctx->roots.get());
        if(extras<0 || roots<=0 || extras>kMaxStack || roots>kMaxStack) return Result::Error;
        for(int32_t i=0;i<extras;++i) {
            auto* cert=CryptoNative_GetX509StackField(ctx->extras.get(),i);
            if(!admitted(cert)) return Result::Unsupported;
            if(!append(chain,cert)) return Result::Error;
        }
        for(int32_t i=0;i<roots;++i) {
            auto* cert=CryptoNative_GetX509StackField(ctx->roots.get(),i);
            if(!admitted(cert)) return Result::Unsupported;
            auto* parsed=append(trust,cert);
            if(!parsed) return Result::Error;
            if(!root_anchor(*parsed)) {
                ctx->flags=MBEDTLS_X509_BADCERT_NOT_TRUSTED;
                return Result::Rejected;
            }
        }
        // This uses the library's normal host-current validity checks and
        // default security profile; no alternate clock, CRL or opaque callback.
        uint32_t flags=UINT32_MAX;
        const int rc=mbedtls_x509_crt_verify(&chain.value,&trust.value,nullptr,nullptr,&flags,collect,ctx);
        ctx->flags=flags;
        for(const auto& e:ctx->elements)
            if(!e.cert) { ctx->elements.clear();ctx->flags=UINT32_MAX;return Result::Error; }
        if(rc!=0 || flags!=0) {
            if(rc==MBEDTLS_ERR_X509_CERT_VERIFY_FAILED && flags!=0 && flags!=UINT32_MAX)
                return Result::Rejected;
            ctx->flags=UINT32_MAX;
            return Result::Error;
        }
        if(ctx->elements.empty()) {ctx->flags=UINT32_MAX;return Result::Error;}
        for(const auto& e:ctx->elements)
            if(e.flags!=0) {ctx->flags=UINT32_MAX;return Result::Error;}
        // Confirm the returned path terminates at one explicitly provided
        // trusted anchor, never a certificate supplied only as untrusted extra.
        Bytes last;
        if(!raw_cert(ctx->elements.back().cert.get(),last)) {ctx->flags=UINT32_MAX;return Result::Error;}
        bool explicit_anchor=false;
        for(int32_t i=0;i<roots;++i)
            if(equal_raw(CryptoNative_GetX509StackField(ctx->roots.get(),i),last)) explicit_anchor=true;
        if(!explicit_anchor) {
            ctx->flags=MBEDTLS_X509_BADCERT_NOT_TRUSTED;
            return Result::Rejected;
        }
        mbedtls_x509_crt* terminal=nullptr;
        for(auto* anchor=&trust.value; anchor; anchor=anchor->next)
            if(anchor->raw.len==last.size() &&
                std::memcmp(anchor->raw.p,last.data(),last.size())==0) {
                terminal=anchor;break;
            }
        if(!terminal) {ctx->flags=UINT32_MAX;return Result::Error;}
        if(!root_self_signature(*terminal)) {
            // Conservative evaluation-only rejection marker for this
            // additional required anchor signature check, not a claim of
            // direct OpenSSL error-code equivalence.
            ctx->flags=MBEDTLS_X509_BADCERT_NOT_TRUSTED;
            ctx->elements.back().flags |= MBEDTLS_X509_BADCERT_NOT_TRUSTED;
            return Result::Rejected;
        }
        return Result::Accepted;
    } catch (...) { ctx->elements.clear();ctx->flags=UINT32_MAX;return Result::Error; }
}
uint32_t verification_flags(const Context* ctx) {return ctx?ctx->flags:UINT32_MAX;}
int32_t element_count(const Context* ctx) {return ctx?static_cast<int32_t>(ctx->elements.size()):0;}
void* retain_element(const Context* ctx,int32_t i) {
    if(!ctx || i<0 || static_cast<size_t>(i)>=ctx->elements.size()) return nullptr;
    return CryptoNative_X509UpRef(ctx->elements[static_cast<size_t>(i)].cert.get());
}
uint32_t element_flags(const Context* ctx,int32_t i) {
    if(!ctx || i<0 || static_cast<size_t>(i)>=ctx->elements.size()) return UINT32_MAX;
    return ctx->elements[static_cast<size_t>(i)].flags;
}
} // namespace chain_eval
