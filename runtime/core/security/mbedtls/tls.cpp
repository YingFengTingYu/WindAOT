#include "policy.h"
#include <mbedtls/ssl.h>
#include <mbedtls/entropy.h>
#include <mbedtls/ctr_drbg.h>
#include <mbedtls/oid.h>
#include <psa/crypto.h>
#include <algorithm>
#include <cstring>
#include <new>
#include <string>
#include <vector>

#if !defined(MBEDTLS_SSL_KEEP_PEER_CERTIFICATE) || !defined(MBEDTLS_SSL_SERVER_NAME_INDICATION)
#error "The stream PAL requires peer certificate retention and SNI."
#endif

namespace {
using namespace wa_security;
const int suites[] = {
    MBEDTLS_TLS1_3_AES_128_GCM_SHA256, MBEDTLS_TLS1_3_AES_256_GCM_SHA384,
    MBEDTLS_TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256, MBEDTLS_TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384,
    MBEDTLS_TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256, MBEDTLS_TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384, 0
};
bool dns_name(const unsigned char* value, size_t size) {
    if (!value || !size || size > 253 || value[size - 1] == '-') return false;
    size_t label = 0;
    bool dot = false, letter = false;
    for (size_t i = 0; i < size; ++i) {
        unsigned char c = value[i];
        if (c == '.') {
            if (!label || value[i - 1] == '-') return false;
            dot = true;
            label = 0;
            continue;
        }
        if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')) letter = true;
        else if (!(c >= '0' && c <= '9') && !(label && c == '-')) return false;
        if (++label > 63) return false;
    }
    return label && dot && letter;
}

// No managed callback or pointer survives a PAL call. The caller drains the
// encrypted flight before the next step. No send can partially succeed and
// leave Mbed TLS holding a pointer into a movable managed buffer.
struct Session {
    enum Phase { Fresh, Started, Ready, Failed } phase;
    bool server, peer_closed, sent_close, anchor_seen;
    int versions;
    int32_t error;
    uint32_t flags;
    Certificates certs;
    mbedtls_ssl_context ssl;
    mbedtls_ssl_config config;
    mbedtls_entropy_context entropy;
    mbedtls_ctr_drbg_context rng;
    mbedtls_pk_context key;
    std::string hostname;
#if defined(DN2CPP_WINDOWS_APP) && defined(MBEDTLS_SSL_ALPN)
    // Mbed TLS borrows the pointer array and its strings for the lifetime
    // of the configuration. Neither allocation changes after setup.
    std::vector<char> protocol_bytes;
    std::vector<const char*> protocols;
#endif
    std::vector<uint8_t> incoming, outgoing;
    size_t consumed;

    Session(bool is_server, int allowed)
        : phase(Fresh), server(is_server), peer_closed(false), sent_close(false), anchor_seen(false),
          versions(allowed), error(0), flags(0), consumed(0) {
        mbedtls_ssl_init(&ssl);
        mbedtls_ssl_config_init(&config);
        mbedtls_ctr_drbg_init(&rng);
        mbedtls_entropy_init(&entropy);
        mbedtls_pk_init(&key);
    }
    ~Session() {
        mbedtls_ssl_free(&ssl);
        mbedtls_ssl_config_free(&config);
        mbedtls_pk_free(&key);
        mbedtls_ctr_drbg_free(&rng);
        mbedtls_entropy_free(&entropy);
    }
    int32_t fail(int32_t code, int32_t category = WA_ERROR) {
        if (phase != Failed) { phase = Failed; error = code; }
        return category;
    }
    static int send(void* ctx, const unsigned char* bytes, size_t length) {
        auto& s = *static_cast<Session*>(ctx);
        if (length > 1024 * 1024 - s.outgoing.size()) return MBEDTLS_ERR_SSL_BUFFER_TOO_SMALL;
        try { s.outgoing.insert(s.outgoing.end(), bytes, bytes + length); }
        catch (...) { return MBEDTLS_ERR_SSL_ALLOC_FAILED; }
        return static_cast<int>(length);
    }
    static int receive(void* ctx, unsigned char* bytes, size_t capacity) {
        auto& s = *static_cast<Session*>(ctx);
        const size_t n = (std::min)(capacity, s.incoming.size() - s.consumed);
        if (!n) return MBEDTLS_ERR_SSL_WANT_READ;
        std::memcpy(bytes, s.incoming.data() + s.consumed, n);
        s.consumed += n;
        return static_cast<int>(n);
    }
    static int observe(void* ctx, mbedtls_x509_crt* cert, int depth, uint32_t* errors) {
        auto& s = *static_cast<Session*>(ctx);
        if (!cert || !errors || depth < 0 || depth >= max_depth) return MBEDTLS_ERR_X509_FATAL_ERROR;
        // Mbed TLS invokes this from the selected anchor toward the leaf.
        // Reject constraints we cannot evaluate. Only add errors to its result.
        if (!supported_extensions(*cert)) *errors |= MBEDTLS_X509_BADCERT_OTHER;
        if (!before_expiry(*cert)) *errors |= MBEDTLS_X509_BADCERT_EXPIRED;
        if (mbedtls_x509_crt_check_extended_key_usage(cert, MBEDTLS_OID_SERVER_AUTH,
                MBEDTLS_OID_SIZE(MBEDTLS_OID_SERVER_AUTH)) != 0)
            *errors |= MBEDTLS_X509_BADCERT_EXT_KEY_USAGE;
        if (depth > 0 && s.certs.find(*cert)) s.anchor_seen = true;
        if (depth == 0) {
            if (!s.anchor_seen) *errors |= MBEDTLS_X509_BADCERT_NOT_TRUSTED;
            // Do not fall back to a common name in the absence of a SAN.
            if (!cert->subject_alt_names.buf.p) *errors |= MBEDTLS_X509_BADCERT_CN_MISMATCH;
        }
        s.flags |= *errors;
        return 0;
    }
    static int sni(void* ctx, mbedtls_ssl_context* ssl, const unsigned char* name, size_t size) {
        auto& s = *static_cast<Session*>(ctx);
        if (!dns_name(name, size)) return MBEDTLS_ERR_SSL_BAD_INPUT_DATA;
        try { s.hostname.assign(reinterpret_cast<const char*>(name), size); }
        catch (...) { return MBEDTLS_ERR_SSL_ALLOC_FAILED; }
        return mbedtls_ssl_set_hs_own_cert(ssl, &s.certs.head, &s.key);
    }
    int32_t start(const uint8_t* argument, int32_t n) {
        if (phase != Fresh || !certs.count || !argument || n <= 0 || n > max_der) return fail(WA_INVALID, WA_INVALID);
        const size_t length = static_cast<size_t>(n);
        if (!server) {
            if (!dns_name(argument, length)) return fail(WA_UNSUPPORTED, WA_UNSUPPORTED);
            hostname.assign(reinterpret_cast<const char*>(argument), length);
            for (auto* anchor = &certs.head; anchor; anchor = anchor->next)
                if (!valid_anchor(*anchor)) return fail(MBEDTLS_ERR_X509_CERT_VERIFY_FAILED);
        }
        if (psa_crypto_init() != PSA_SUCCESS) return fail(MBEDTLS_ERR_SSL_INTERNAL_ERROR);
        const unsigned char label[] = "WindAOT.SslStream";
        int rc = mbedtls_ctr_drbg_seed(&rng, mbedtls_entropy_func, &entropy, label, sizeof(label) - 1);
        if (rc) return fail(rc);
        rc = mbedtls_ssl_config_defaults(&config, server ? MBEDTLS_SSL_IS_SERVER : MBEDTLS_SSL_IS_CLIENT,
            MBEDTLS_SSL_TRANSPORT_STREAM, MBEDTLS_SSL_PRESET_DEFAULT);
        if (rc) return fail(rc);
        mbedtls_ssl_conf_rng(&config, mbedtls_ctr_drbg_random, &rng);
#if defined(DN2CPP_WINDOWS_APP) && defined(MBEDTLS_SSL_ALPN)
        if (!protocols.empty()) {
            rc = mbedtls_ssl_conf_alpn_protocols(&config, protocols.data());
            if (rc) return fail(rc);
        }
#endif
        mbedtls_ssl_conf_ciphersuites(&config, suites);
        mbedtls_ssl_conf_min_tls_version(&config, versions == 2 ? MBEDTLS_SSL_VERSION_TLS1_3 : MBEDTLS_SSL_VERSION_TLS1_2);
        mbedtls_ssl_conf_max_tls_version(&config, versions == 1 ? MBEDTLS_SSL_VERSION_TLS1_2 : MBEDTLS_SSL_VERSION_TLS1_3);
        mbedtls_ssl_conf_tls13_key_exchange_modes(&config, MBEDTLS_SSL_TLS1_3_KEY_EXCHANGE_MODE_EPHEMERAL);
#if defined(MBEDTLS_SSL_RENEGOTIATION)
        mbedtls_ssl_conf_renegotiation(&config, MBEDTLS_SSL_RENEGOTIATION_DISABLED);
#endif
        if (server) {
            // The only server contract here explicitly excludes client authentication.
            rc = mbedtls_pk_parse_key(&key, argument, length, nullptr, 0, mbedtls_ctr_drbg_random, &rng);
            if (rc) return fail(rc);
            rc = mbedtls_pk_check_pair(&certs.head.pk, &key, mbedtls_ctr_drbg_random, &rng);
            if (rc) return fail(rc);
            rc = mbedtls_ssl_conf_own_cert(&config, &certs.head, &key);
            if (rc) return fail(rc);
            mbedtls_ssl_conf_sni(&config, sni, this);
#if defined(MBEDTLS_SSL_SESSION_TICKETS)
            mbedtls_ssl_conf_new_session_tickets(&config, 0);
#endif
        } else {
            mbedtls_ssl_conf_authmode(&config, MBEDTLS_SSL_VERIFY_REQUIRED);
            mbedtls_ssl_conf_ca_chain(&config, &certs.head, nullptr);
            mbedtls_ssl_conf_verify(&config, observe, this);
#if defined(MBEDTLS_SSL_SESSION_TICKETS)
            mbedtls_ssl_conf_session_tickets(&config, MBEDTLS_SSL_SESSION_TICKETS_DISABLED);
#endif
        }
        rc = mbedtls_ssl_setup(&ssl, &config);
        if (rc) return fail(rc);
        if (!server) {
            rc = mbedtls_ssl_set_hostname(&ssl, hostname.c_str());
            if (rc) return fail(rc);
        }
        mbedtls_ssl_set_bio(&ssl, this, send, receive, nullptr);
        phase = Started;
        return WA_SUCCESS;
    }

    int32_t step(int32_t operation, uint8_t* data, int32_t length, int32_t* transferred) {
        if (!transferred || !outgoing.empty() || phase == Failed) return WA_INVALID;
        *transferred = 0;
        int rc = 0;
        if (operation == WA_HANDSHAKE) {
            if (phase != Started || length != 0) return WA_INVALID;
            rc = mbedtls_ssl_handshake(&ssl);
            if (rc == MBEDTLS_ERR_SSL_WANT_READ) return WA_NEED_INPUT;
            if (rc) return fail(rc);
            if (!server) {
                flags |= mbedtls_ssl_get_verify_result(&ssl);
                if (flags || !anchor_seen || !mbedtls_ssl_get_peer_cert(&ssl))
                    return fail(MBEDTLS_ERR_X509_CERT_VERIFY_FAILED);
            }
            phase = Ready;
            return WA_SUCCESS;
        }
        if (phase != Ready) return WA_INVALID;
        if (operation == WA_SHUTDOWN) {
            if (sent_close || length != 0) return WA_INVALID;
            rc = mbedtls_ssl_close_notify(&ssl);
            if (rc) return fail(rc);
            sent_close = true;
            return WA_SUCCESS;
        }
        if (!data || length <= 0 || length > 16384) return WA_INVALID;
        if (operation == WA_READ) {
            if (peer_closed) return WA_PEER_CLOSED;
            rc = mbedtls_ssl_read(&ssl, data, static_cast<size_t>(length));
            if (rc == MBEDTLS_ERR_SSL_WANT_READ) return WA_NEED_INPUT;
            if (rc == MBEDTLS_ERR_SSL_PEER_CLOSE_NOTIFY) {
                peer_closed = true;
                return WA_PEER_CLOSED;
            }
        } else if (operation == WA_WRITE && !sent_close && !peer_closed) {
            rc = mbedtls_ssl_write(&ssl, data, static_cast<size_t>(length));
        } else return WA_INVALID;
        if (rc <= 0 || rc > length) return fail(rc ? rc : MBEDTLS_ERR_SSL_CONN_EOF);
        *transferred = rc;
        return WA_SUCCESS;
    }
};
}

extern "C" {
void* wa_tls_create(int32_t server, int32_t versions) {
    if ((server != 0 && server != 1) || versions < 1 || versions > 3) return nullptr;
    try { return new Session(server != 0, versions); } catch (...) { return nullptr; }
}
void wa_tls_destroy(void* handle) { delete static_cast<Session*>(handle); }
int32_t wa_tls_certificate(void* handle, int32_t kind, const uint8_t* der, int32_t length) {
    auto* s = static_cast<Session*>(handle);
    if (!s || s->phase != Session::Fresh) return WA_INVALID;
    if (kind != (s->server ? (s->certs.count ? WA_EXTRA : WA_LEAF) : WA_ROOT))
        return s->fail(WA_INVALID, WA_INVALID);
    int32_t rc = s->certs.add(der, length);
    return rc == WA_SUCCESS ? rc : s->fail(rc, rc);
}
int32_t wa_tls_set_alpn(void* handle, const uint8_t* input, int32_t length) {
    auto* s = static_cast<Session*>(handle);
    if (!s || s->phase != Session::Fresh || !input || length < 2 || length > 65533) return WA_INVALID;
#if defined(DN2CPP_WINDOWS_APP) && defined(MBEDTLS_SSL_ALPN)
    if (!s->protocols.empty()) return WA_INVALID;
    try {
        // Replace each length byte by a trailing NUL in our own copy.
        // Reject embedded NULs instead of silently shortening a protocol.
        s->protocol_bytes.resize(static_cast<size_t>(length));
        for (int32_t i = 0; i < length;) {
            int32_t n = input[i++];
            if (!n || n > length - i) return s->fail(WA_INVALID, WA_INVALID);
            if (std::memchr(input + i, 0, n)) return s->fail(WA_UNSUPPORTED, WA_UNSUPPORTED);
            char* name = s->protocol_bytes.data() + i - 1;
            std::memcpy(name, input + i, n);
            name[n] = 0;
            s->protocols.push_back(name);
            i += n;
        }
        s->protocols.push_back(nullptr);
        return WA_SUCCESS;
    } catch (...) { return s->fail(MBEDTLS_ERR_SSL_ALLOC_FAILED); }
#else
    return WA_UNSUPPORTED;
#endif
}
int32_t wa_tls_get_alpn(void* handle, uint8_t* output, int32_t capacity) {
    auto* s = static_cast<Session*>(handle);
    if (!s || s->phase != Session::Ready || !output || capacity < 0) return WA_INVALID;
#if defined(DN2CPP_WINDOWS_APP) && defined(MBEDTLS_SSL_ALPN)
    const char* selected = mbedtls_ssl_get_alpn_protocol(&s->ssl);
    if (!selected) return 0;
    const size_t size = std::strlen(selected);
    if (!size || size > 255 || size > static_cast<size_t>(capacity)) return WA_INVALID;
    std::memcpy(output, selected, size);
    return static_cast<int32_t>(size);
#else
    return WA_UNSUPPORTED;
#endif
}
int32_t wa_tls_start(void* handle, const uint8_t* arg, int32_t n) {
    auto* s = static_cast<Session*>(handle);
    if (!s) return WA_INVALID;
    try { return s->start(arg, n); }
    catch (...) { return s->fail(MBEDTLS_ERR_SSL_ALLOC_FAILED); }
}
int32_t wa_tls_feed(void* handle, const uint8_t* data, int32_t length) {
    auto* s = static_cast<Session*>(handle);
    if (!s || (s->phase != Session::Started && s->phase != Session::Ready) || !data ||
        length < 1 || length > 65536 || s->incoming.size() != s->consumed) return WA_INVALID;
    try {
        s->incoming.assign(data, data + length);
        s->consumed = 0;
        return WA_SUCCESS;
    } catch (...) { return s->fail(MBEDTLS_ERR_SSL_ALLOC_FAILED); }
}
int32_t wa_tls_drain(void* handle, uint8_t* data, int32_t capacity) {
    auto* s = static_cast<Session*>(handle);
    if (!s) return WA_INVALID;
    int32_t size = static_cast<int32_t>(s->outgoing.size());
    if (!data && !capacity) return size;
    if (!data || capacity < size) return WA_INVALID;
    if (size) std::memcpy(data, s->outgoing.data(), s->outgoing.size());
    s->outgoing.clear();
    return size;
}
int32_t wa_tls_step(void* handle, int32_t op, uint8_t* data, int32_t n, int32_t* transferred) {
    auto* s = static_cast<Session*>(handle);
    if (!s) return WA_INVALID;
    try { return s->step(op, data, n, transferred); }
    catch (...) { return s->fail(MBEDTLS_ERR_SSL_ALLOC_FAILED); }
}
int32_t wa_tls_peer(void* handle, uint8_t* data, int32_t capacity) {
    auto* s = static_cast<Session*>(handle);
    if (!s || s->phase != Session::Ready || s->server) return WA_INVALID;
    return wa_security::copy_der(mbedtls_ssl_get_peer_cert(&s->ssl), data, capacity);
}
int32_t wa_tls_server_name(void* handle, uint8_t* data, int32_t capacity) {
    auto* s = static_cast<Session*>(handle);
    if (!s || s->phase != Session::Ready || !data || capacity < static_cast<int32_t>(s->hostname.size()))
        return WA_INVALID;
    if (!s->hostname.empty()) std::memcpy(data, s->hostname.data(), s->hostname.size());
    return static_cast<int32_t>(s->hostname.size());
}
int32_t wa_tls_version(void* handle) {
    auto* s = static_cast<Session*>(handle);
    if (!s || s->phase != Session::Ready) return WA_INVALID;
    const auto version = mbedtls_ssl_get_version_number(&s->ssl);
    return version == MBEDTLS_SSL_VERSION_TLS1_2 ? 1 : version == MBEDTLS_SSL_VERSION_TLS1_3 ? 2 : WA_ERROR;
}
int32_t wa_tls_cipher(void* handle) {
    auto* s = static_cast<Session*>(handle);
    return s && s->phase == Session::Ready ? mbedtls_ssl_get_ciphersuite_id_from_ssl(&s->ssl) : WA_INVALID;
}
int32_t wa_tls_error(void* handle) {
    return handle ? static_cast<Session*>(handle)->error : WA_INVALID;
}
uint32_t wa_tls_verify_flags(void* handle) {
    return handle ? static_cast<Session*>(handle)->flags : UINT32_MAX;
}
}
