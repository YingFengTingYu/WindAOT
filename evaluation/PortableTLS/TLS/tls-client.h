#pragma once
#include <cstddef>
#include <cstdint>
#include <memory>
#include <string>
#include <vector>
namespace tls_eval {
// Evaluation-only. Explicit trust + DNS identity are mandatory; no callbacks
// may replace or suppress certificate verification.
enum class Version { Tls12, Tls13, Tls12Or13 };
// Only policy intentionally evaluated here; never convert requested revocation,
// downloads, system/user trust or mutual TLS into this policy silently.
enum class Policy { Unspecified, OfflineExplicitAnchorsNoRevocation };
enum class State { Progress, WantRead, WantWrite, Closed, Failed, Unsupported };
struct Result { State state; size_t bytes; int native_error; uint32_t verify_flags; };
enum class IoState { Progress, WantRead, WantWrite, End, Failed };
struct IoResult { IoState state; size_t bytes; };
struct Transport {
    void* context;
    IoResult (*send)(void*,const unsigned char*,size_t);
    IoResult (*receive)(void*,unsigned char*,size_t);
};
using Der = std::vector<unsigned char>;
struct Setup { std::vector<Der> roots; std::string dns_name; Version version; Policy policy; Transport transport; };
class Client {
public:
    Client(); ~Client();
    Client(const Client&)=delete; Client& operator=(const Client&)=delete;
    // Transport buffers/context must remain valid until destruction. No network
    // connection is opened by the client. One caller/thread at a time.
    Result configure(const Setup&);
    Result handshake();
    Result read(unsigned char*,size_t);
    Result write(const unsigned char*,size_t);
    Result close_notify();
    int negotiated_version() const;
private:
    struct Impl;
    std::unique_ptr<Impl> p;
};
}
