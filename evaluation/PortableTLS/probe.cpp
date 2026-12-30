// Linux native feasibility probe, not a production .NET PAL.
#include <algorithm>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <stdexcept>
#include <string>
#include <vector>
#include "mbedtls/ssl.h"
#include "mbedtls/error.h"
#include "mbedtls/ctr_drbg.h"
#include "mbedtls/entropy.h"
#include "mbedtls/pk.h"
#include "mbedtls/x509_crt.h"
#include "mbedtls/md.h"
#include "mbedtls/gcm.h"
#include "psa/crypto.h"

static void check(bool ok, const char* name) {
    if (!ok) throw std::runtime_error(name);
}
static void require(int rc, const char* name) {
    if (rc == 0) return;
    char msg[256]; mbedtls_strerror(rc, msg, sizeof(msg));
    throw std::runtime_error(std::string(name) + ": " + msg);
}
static bool transient(int rc) {
    return rc == MBEDTLS_ERR_SSL_WANT_READ || rc == MBEDTLS_ERR_SSL_WANT_WRITE;
}

struct Random {
    mbedtls_entropy_context entropy;
    mbedtls_ctr_drbg_context drbg;
    Random() {
        mbedtls_entropy_init(&entropy); mbedtls_ctr_drbg_init(&drbg);
        static const unsigned char label[] = "WindAOT native TLS probe";
        require(mbedtls_ctr_drbg_seed(&drbg, mbedtls_entropy_func, &entropy,
                                     label, sizeof(label)-1), "entropy");
    }
    ~Random() { mbedtls_ctr_drbg_free(&drbg); mbedtls_entropy_free(&entropy); }
};

struct Endpoint {
    mbedtls_ssl_config config;
    mbedtls_ssl_context ssl;
    Endpoint() { mbedtls_ssl_config_init(&config); mbedtls_ssl_init(&ssl); }
    ~Endpoint() { mbedtls_ssl_free(&ssl); mbedtls_ssl_config_free(&config); }
};

// Bounded, fragmented, nonblocking, in-memory transport. No network access.
struct Wire {
    std::deque<unsigned char> client_to_server, server_to_client;
    struct Port {
        std::deque<unsigned char>* in;
        std::deque<unsigned char>* out;
        unsigned want_read, want_write;
    };
    Port client, server;
    Wire() : client{&server_to_client, &client_to_server, 0, 0},
             server{&client_to_server, &server_to_client, 0, 0} {}
};
static int wire_send(void* state, const unsigned char* bytes, size_t len) {
    auto& p = *static_cast<Wire::Port*>(state);
    const size_t n = std::min(len, std::min<size_t>(37, 512-p.out->size()));
    if (!n) { ++p.want_write; return MBEDTLS_ERR_SSL_WANT_WRITE; }
    p.out->insert(p.out->end(), bytes, bytes+n);
    return static_cast<int>(n);
}
static int wire_recv(void* state, unsigned char* bytes, size_t len) {
    auto& p = *static_cast<Wire::Port*>(state);
    size_t n = std::min(len, std::min<size_t>(29, p.in->size()));
    if (!n) { ++p.want_read; return MBEDTLS_ERR_SSL_WANT_READ; }
    for (size_t i=0; i<n; ++i) {
        bytes[i]=p.in->front(); p.in->pop_front();
    }
    return static_cast<int>(n);
}
struct Cert {
    mbedtls_x509_crt crt;
    explicit Cert(const char* path) {
        mbedtls_x509_crt_init(&crt);
        require(mbedtls_x509_crt_parse_file(&crt, path), "parse cert");
    }
    ~Cert() { mbedtls_x509_crt_free(&crt); }
};
struct Key {
    mbedtls_pk_context pk;
    Key(const char* path, Random& rng) {
        mbedtls_pk_init(&pk);
        require(mbedtls_pk_parse_keyfile(&pk, path, nullptr,
                                        mbedtls_ctr_drbg_random, &rng.drbg), "parse key");
    }
    ~Key() { mbedtls_pk_free(&pk); }
};

static void setup(Endpoint& side, int mode, mbedtls_ssl_protocol_version min,
                  mbedtls_ssl_protocol_version max, Random& rng,
                  Wire::Port& wire, Cert& trusted, Cert* server, Key* key,
                  const char* host) {
    require(mbedtls_ssl_config_defaults(&side.config, mode, MBEDTLS_SSL_TRANSPORT_STREAM,
                                         MBEDTLS_SSL_PRESET_DEFAULT), "config");
    mbedtls_ssl_conf_rng(&side.config, mbedtls_ctr_drbg_random, &rng.drbg);
    mbedtls_ssl_conf_min_tls_version(&side.config, min);
    mbedtls_ssl_conf_max_tls_version(&side.config, max);
    static const char* alpn[] = {"h2", "http/1.1", nullptr};
    require(mbedtls_ssl_conf_alpn_protocols(&side.config, alpn), "ALPN");
    if (mode == MBEDTLS_SSL_IS_CLIENT) {
        mbedtls_ssl_conf_authmode(&side.config, MBEDTLS_SSL_VERIFY_REQUIRED);
        mbedtls_ssl_conf_ca_chain(&side.config, &trusted.crt, nullptr);
    } else {
        // Ordinary server-authenticated TLS: no requirement for client cert.
        mbedtls_ssl_conf_authmode(&side.config, MBEDTLS_SSL_VERIFY_NONE);
        require(mbedtls_ssl_conf_own_cert(&side.config, &server->crt, &key->pk), "own cert");
#if defined(MBEDTLS_SSL_SESSION_TICKETS) && defined(MBEDTLS_SSL_PROTO_TLS1_3)
        mbedtls_ssl_conf_new_session_tickets(&side.config, 0);
#endif
    }
    require(mbedtls_ssl_setup(&side.ssl, &side.config), "ssl setup");
    if (mode == MBEDTLS_SSL_IS_CLIENT)
        require(mbedtls_ssl_set_hostname(&side.ssl, host), "hostname");
    mbedtls_ssl_set_bio(&side.ssl, &wire, wire_send, wire_recv, nullptr);
}

static void exchange(Endpoint& sender, Endpoint& receiver, size_t length) {
    std::vector<unsigned char> input(length), result;
    for (size_t i=0; i<length; ++i) input[i]=static_cast<unsigned char>((i*17+29) % 251);
    size_t sent=0, pending=0;
    unsigned char buf[257];
    for (unsigned i=0; i<200000 && result.size()<length; ++i) {
        if (sent<length) {
            // Preserve the exact input pointer and length during pending writes.
            if (!pending) pending=std::min<size_t>(length-sent,4096);
            int rc=mbedtls_ssl_write(&sender.ssl, input.data()+sent,pending);
            if (rc>0) { sent+=static_cast<size_t>(rc); pending=0; }
            else if (!transient(rc)) require(rc ? rc : -1, "write");
        }
        int rc=mbedtls_ssl_read(&receiver.ssl,buf,sizeof(buf));
        if (rc>0) result.insert(result.end(),buf,buf+rc);
        else if (!transient(rc)) require(rc ? rc : -1, "read");
    }
    check(sent==length && result==input,"payload mismatch");
}

static void close_cleanly(Endpoint& sender, Endpoint& receiver) {
    bool sent=false, received=false;
    unsigned char b[64];
    for (unsigned i=0; i<10000 && (!sent || !received); ++i) {
        if (!sent) {
            int rc=mbedtls_ssl_close_notify(&sender.ssl);
            if (rc==0) sent=true; else if (!transient(rc)) require(rc,"close_notify");
        }
        if (!received) {
            int rc=mbedtls_ssl_read(&receiver.ssl,b,sizeof(b));
            if (rc==MBEDTLS_ERR_SSL_PEER_CLOSE_NOTIFY) received=true;
            else if (!transient(rc)) throw std::runtime_error("missing close alert");
        }
    }
    check(sent && received,"close timeout");
}

static void tls_case(const char* label, Random& rng, Cert& ca, Cert& server,
                     Key& key, mbedtls_ssl_protocol_version clientver,
                     mbedtls_ssl_protocol_version serverver,
                     const char* host, uint32_t expected_flags, bool mismatch=false) {
    Endpoint c,s; Wire wire;
    setup(c,MBEDTLS_SSL_IS_CLIENT,clientver,clientver,rng,wire.client,ca,nullptr,nullptr,host);
    setup(s,MBEDTLS_SSL_IS_SERVER,serverver,serverver,rng,wire.server,ca,&server,&key,nullptr);
    bool cdone=false, sdone=false; int failure=0;
    for (unsigned i=0;i<100000 && (!cdone || !sdone);++i) {
        if (!cdone) {
            int rc=mbedtls_ssl_handshake(&c.ssl);
            if (rc==0) cdone=true;
            else if (!transient(rc)) {failure=rc; break;}
        }
        if (!sdone) {
            int rc=mbedtls_ssl_handshake(&s.ssl);
            if (rc==0) sdone=true;
            else if (!transient(rc)) {failure=rc; break;}
        }
    }
    if (expected_flags || mismatch) {
        check(failure!=0 && !(cdone&&sdone),"negative handshake accepted or timed out");
        if (expected_flags)
            check((mbedtls_ssl_get_verify_result(&c.ssl)&expected_flags)==expected_flags,
                  "unexpected certificate failure reason");
        std::printf("PASS %s rejected\n",label); return;
    }
    if (failure) require(failure,"handshake");
    check(cdone && sdone,"handshake timeout");
    check(mbedtls_ssl_get_verify_result(&c.ssl)==0,"certificate verification");
    check(mbedtls_ssl_get_version_number(&c.ssl)==clientver,"negotiated protocol");
    const char* alpn=mbedtls_ssl_get_alpn_protocol(&c.ssl);
    check(alpn && std::strcmp(alpn,"h2")==0,"ALPN protocol");
    exchange(c,s,65536); exchange(s,c,65537);
    close_cleanly(c,s); close_cleanly(s,c);
    check(wire.client.want_read && wire.server.want_read &&
          wire.client.want_write && wire.server.want_write,"nonblocking not exercised");
    std::printf("PASS %s %s %s, 131073 bytes, verified peer, ALPN, close_notify, WANT_READ/WRITE\n",
                label,mbedtls_ssl_get_version(&c.ssl),mbedtls_ssl_get_ciphersuite(&c.ssl));
}

static void signature(const char* label, Random& rng, Key& key, Cert& cert) {
    unsigned char hash[32], sig[MBEDTLS_PK_SIGNATURE_MAX_SIZE];
    static const unsigned char msg[] = "portable crypto ABI probe";
    auto md=mbedtls_md_info_from_type(MBEDTLS_MD_SHA256);
    check(md!=nullptr,"SHA256");
    require(mbedtls_md(md,msg,sizeof(msg)-1,hash),"hash");
    size_t len=0;
    require(mbedtls_pk_sign(&key.pk,MBEDTLS_MD_SHA256,hash,sizeof(hash),
                             sig,sizeof(sig),&len,mbedtls_ctr_drbg_random,&rng.drbg),"sign");
    require(mbedtls_pk_verify(&cert.crt.pk,MBEDTLS_MD_SHA256,hash,sizeof(hash),sig,len),"verify");
    hash[0]^=1;
    check(mbedtls_pk_verify(&cert.crt.pk,MBEDTLS_MD_SHA256,hash,sizeof(hash),sig,len)!=0,"tampered signature accepted");
    std::printf("PASS %s sign/verify/tamper\n",label);
}

static void gcm_vector() {
    mbedtls_gcm_context ctx;
    mbedtls_gcm_init(&ctx);
    unsigned char key[16]={},nonce[12]={},plain[16]={},cipher[16],tag[16],back[16];
    const unsigned char expected_c[16]={0x03,0x88,0xda,0xce,0x60,0xb6,0xa3,0x92,0xf3,0x28,0xc2,0xb9,0x71,0xb2,0xfe,0x78};
    const unsigned char expected_t[16]={0xab,0x6e,0x47,0xd4,0x2c,0xec,0x13,0xbd,0xf5,0x3a,0x67,0xb2,0x12,0x57,0xbd,0xdf};
    require(mbedtls_gcm_setkey(&ctx,MBEDTLS_CIPHER_ID_AES,key,128),"GCM key");
    require(mbedtls_gcm_crypt_and_tag(&ctx,MBEDTLS_GCM_ENCRYPT,16,nonce,12,nullptr,0,plain,cipher,16,tag),"GCM encrypt");
    check(!std::memcmp(cipher,expected_c,16) && !std::memcmp(tag,expected_t,16),"GCM known answer");
    require(mbedtls_gcm_auth_decrypt(&ctx,16,nonce,12,nullptr,0,tag,16,cipher,back),"GCM decrypt");
    check(!std::memcmp(back,plain,16),"GCM plaintext");
    tag[0]^=1;
    check(mbedtls_gcm_auth_decrypt(&ctx,16,nonce,12,nullptr,0,tag,16,cipher,back)==MBEDTLS_ERR_GCM_AUTH_FAILED,"GCM invalid tag accepted");
    mbedtls_gcm_free(&ctx);
    std::puts("PASS AES-128-GCM known-answer and invalid-tag rejection");
}

int main(int argc,char** argv) {
    try {
        check(argc==7,"usage: probe ca otherca rsa-cert rsa-key ec-cert ec-key");
        check(psa_crypto_init()==PSA_SUCCESS,"PSA init");
        Random rng; Cert ca(argv[1]), other(argv[2]), rsa(argv[3]), ec(argv[5]);
        Key rsa_key(argv[4],rng), ec_key(argv[6],rng);
        const auto v12=MBEDTLS_SSL_VERSION_TLS1_2,v13=MBEDTLS_SSL_VERSION_TLS1_3;
        tls_case("RSA TLS1.2",rng,ca,rsa,rsa_key,v12,v12,"localhost",0);
        tls_case("ECDSA TLS1.3",rng,ca,ec,ec_key,v13,v13,"localhost",0);
        tls_case("wrong host TLS1.2",rng,ca,rsa,rsa_key,v12,v12,"wrong.invalid",MBEDTLS_X509_BADCERT_CN_MISMATCH);
        tls_case("unknown CA TLS1.3",rng,other,ec,ec_key,v13,v13,"localhost",MBEDTLS_X509_BADCERT_NOT_TRUSTED);
        tls_case("protocol mismatch",rng,ca,rsa,rsa_key,v13,v12,"localhost",0,true);
        signature("RSA",rng,rsa_key,rsa); signature("ECDSA",rng,ec_key,ec);
        gcm_vector(); return 0;
    } catch (const std::exception& ex) { std::fprintf(stderr,"FAIL %s\n",ex.what()); return 1; }
}
