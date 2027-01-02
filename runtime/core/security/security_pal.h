#pragma once
#include <stdint.h>

// Private ABI between the compiler-supplied managed adapter and its target PAL.
// No target-native key, certificate, socket or provider structures cross it.
// Inputs are borrowed for one call. Every successful create has one destroy.
#if defined(_WIN32) && defined(WINDAOT_SECURITY_SHARED)
#define WA_SECURITY __declspec(dllexport)
#else
#define WA_SECURITY
#endif

#ifdef __cplusplus
extern "C" {
#endif

enum wa_security_result {
    WA_SUCCESS = 0, WA_NEED_INPUT = 1, WA_PEER_CLOSED = 2, WA_REJECTED = 3,
    WA_ERROR = -1, WA_UNSUPPORTED = -2, WA_INVALID = -3
};
enum wa_cert_kind { WA_LEAF = 0, WA_EXTRA = 1, WA_ROOT = 2 };
enum wa_tls_operation { WA_HANDSHAKE = 0, WA_READ = 1, WA_WRITE = 2, WA_SHUTDOWN = 3 };

// One offline build with a fixed UTC verification instant. The only trusted
// certificates are explicit anchors. All policy admission happens before use.
WA_SECURITY void* wa_chain_create(void);
WA_SECURITY void wa_chain_destroy(void*);
WA_SECURITY int32_t wa_chain_add(void*, int32_t kind, const uint8_t* der, int32_t length);
WA_SECURITY int32_t wa_chain_verify(void*, int64_t unix_seconds);
WA_SECURITY int32_t wa_chain_count(void*);
WA_SECURITY int32_t wa_chain_status(void*, int32_t index);
WA_SECURITY int32_t wa_chain_der(void*, int32_t index, uint8_t* output, int32_t capacity);

// The managed stream owns transport, cancellation and framing of asynchronous
// calls. Only complete, authenticated records yield plaintext. Version bits
// are 1 (TLS 1.2), 2 (TLS 1.3) or both. No automatic protocol downgrade.
WA_SECURITY void* wa_tls_create(int32_t server, int32_t versions);
WA_SECURITY void wa_tls_destroy(void*);
WA_SECURITY int32_t wa_tls_certificate(void*, int32_t kind, const uint8_t* der, int32_t length);
// Length-prefixed opaque names, without the outer two-byte TLS list size.
WA_SECURITY int32_t wa_tls_set_alpn(void*, const uint8_t* protocols, int32_t length);
WA_SECURITY int32_t wa_tls_get_alpn(void*, uint8_t* protocol, int32_t capacity);
WA_SECURITY int32_t wa_tls_start(void*, const uint8_t* dns_or_key, int32_t length);
WA_SECURITY int32_t wa_tls_feed(void*, const uint8_t* data, int32_t length);
WA_SECURITY int32_t wa_tls_drain(void*, uint8_t* data, int32_t capacity);
WA_SECURITY int32_t wa_tls_step(void*, int32_t operation, uint8_t* data, int32_t length, int32_t* transferred);
WA_SECURITY int32_t wa_tls_peer(void*, uint8_t* data, int32_t capacity);
WA_SECURITY int32_t wa_tls_server_name(void*, uint8_t* data, int32_t capacity);
WA_SECURITY int32_t wa_tls_version(void*);
WA_SECURITY int32_t wa_tls_cipher(void*);
WA_SECURITY int32_t wa_tls_error(void*);
WA_SECURITY uint32_t wa_tls_verify_flags(void*);

#ifdef __cplusplus
}
#endif
