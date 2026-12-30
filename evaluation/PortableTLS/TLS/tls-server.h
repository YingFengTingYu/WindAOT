#pragma once
#include "tls-client.h"
namespace tls_eval {
// Single-certificate server, client authentication deliberately not requested.
// The BCL owner must reject/implement every other requested policy before use.
enum class ServerPolicy {
    Unspecified,
    SingleCertificateNoClientAuthentication,
    RequireClientAuthentication, // Explicitly unsupported by this experiment.
    RequireAlpn,                  // Explicitly unsupported by this experiment.
    UseSystemPolicy               // Explicitly unsupported by this experiment.
};
struct ServerSetup {
    std::vector<Der> certificate_chain; // Leaf first; optional intermediates.
    Der private_key_der;                 // Caller-owned, unencrypted DER only.
    Version version;
    ServerPolicy policy;
    Transport transport;
};
struct ServerNegotiated {
    int protocol_version;
    std::string cipher_suite;
    bool peer_authenticated; // false for explicitly unauthenticated client policy.
};
class ServerSession {
public:
    ServerSession(); ~ServerSession();
    ServerSession(const ServerSession&)=delete; ServerSession& operator=(const ServerSession&)=delete;
    // Reads DER during configure; parsed certificate chain and private key
    // are owned by this object afterwards. The caller retains ownership of
    // input bytes and is responsible for clearing sensitive key bytes.
    // Transport context and callbacks must remain live; one caller at a time.
    Result configure(const ServerSetup&);
    Result handshake();
    Result read(unsigned char*,size_t);
    Result write(const unsigned char*,size_t);
    Result close_notify();
    ServerNegotiated negotiated() const;
private:
    struct Impl;
    std::unique_ptr<Impl> p;
};
}
