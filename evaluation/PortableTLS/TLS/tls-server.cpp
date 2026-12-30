#include "tls-server.h"
#include "mbedtls/ssl.h"
#include "mbedtls/pk.h"
#include "mbedtls/entropy.h"
#include "mbedtls/ctr_drbg.h"
#include "mbedtls/x509_crt.h"
#include "psa/crypto.h"
#include <climits>
namespace tls_eval {
namespace {
const int suites[]={
 MBEDTLS_TLS1_3_AES_128_GCM_SHA256,MBEDTLS_TLS1_3_AES_256_GCM_SHA384,
 MBEDTLS_TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256,MBEDTLS_TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384,
 MBEDTLS_TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256,MBEDTLS_TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384,0};
Result status(State s,int code=0,size_t bytes=0){return{s,bytes,code,0};}
}
struct ServerSession::Impl {
    mbedtls_ssl_context ssl;mbedtls_ssl_config conf;
    mbedtls_entropy_context entropy;mbedtls_ctr_drbg_context rng;
    mbedtls_x509_crt certificates;mbedtls_pk_context key;
    enum Phase { Fresh,Setup,Ready,SentClose,PeerClosed,Finished,Error } phase=Fresh;
    Transport transport{};
    const unsigned char* pending_write=nullptr;size_t pending_size=0;
    Result failure=status(State::Failed);
    Impl(){
        mbedtls_ssl_init(&ssl);mbedtls_ssl_config_init(&conf);
        mbedtls_entropy_init(&entropy);mbedtls_ctr_drbg_init(&rng);
        mbedtls_x509_crt_init(&certificates);mbedtls_pk_init(&key);
    }
    ~Impl(){
        mbedtls_ssl_free(&ssl);mbedtls_ssl_config_free(&conf);
        mbedtls_x509_crt_free(&certificates);mbedtls_pk_free(&key);
        mbedtls_ctr_drbg_free(&rng);mbedtls_entropy_free(&entropy);
    }
    static int io_result(IoResult r,size_t n,bool recv){
        switch(r.state){
        case IoState::Progress:return r.bytes&&r.bytes<=n&&r.bytes<=INT_MAX?static_cast<int>(r.bytes):MBEDTLS_ERR_SSL_INTERNAL_ERROR;
        case IoState::WantRead:return r.bytes?MBEDTLS_ERR_SSL_INTERNAL_ERROR:MBEDTLS_ERR_SSL_WANT_READ;
        case IoState::WantWrite:return r.bytes?MBEDTLS_ERR_SSL_INTERNAL_ERROR:MBEDTLS_ERR_SSL_WANT_WRITE;
        case IoState::End:return recv&&!r.bytes?0:MBEDTLS_ERR_SSL_CONN_EOF;
        case IoState::Failed:return MBEDTLS_ERR_SSL_INTERNAL_ERROR;
        }
        return MBEDTLS_ERR_SSL_INTERNAL_ERROR;
    }
    static int send(void* arg,const unsigned char* buf,size_t n){
        auto* self=static_cast<Impl*>(arg);
        try{return io_result(self->transport.send(self->transport.context,buf,n),n,false);}
        catch(...){return MBEDTLS_ERR_SSL_INTERNAL_ERROR;}
    }
    static int receive(void* arg,unsigned char* buf,size_t n){
        auto* self=static_cast<Impl*>(arg);
        try{return io_result(self->transport.receive(self->transport.context,buf,n),n,true);}
        catch(...){return MBEDTLS_ERR_SSL_INTERNAL_ERROR;}
    }
    Result fail(int rc){phase=Error;failure=status(State::Failed,rc);return failure;}
    Result result(int rc){
        if(rc==MBEDTLS_ERR_SSL_WANT_READ)return status(State::WantRead,rc);
        if(rc==MBEDTLS_ERR_SSL_WANT_WRITE)return status(State::WantWrite,rc);
        if(rc<0)return fail(rc);
        return status(State::Progress,0,static_cast<size_t>(rc));
    }
};
ServerSession::ServerSession():p(new Impl){}
ServerSession::~ServerSession()=default;
Result ServerSession::configure(const ServerSetup& a){
    if(p->phase!=Impl::Fresh)return status(State::Unsupported);
    if(a.policy!=ServerPolicy::SingleCertificateNoClientAuthentication||
       a.certificate_chain.empty()||a.certificate_chain.size()>32||
       a.private_key_der.empty()||a.private_key_der.size()>64*1024||
       !a.transport.send||!a.transport.receive||
       (a.version!=Version::Tls12&&a.version!=Version::Tls13&&a.version!=Version::Tls12Or13))
        return status(State::Unsupported);
    if(psa_crypto_init()!=PSA_SUCCESS)return p->fail(MBEDTLS_ERR_SSL_INTERNAL_ERROR);
    const unsigned char label[]="windaot-tls-eval-server";
    int rc=mbedtls_ctr_drbg_seed(&p->rng,mbedtls_entropy_func,&p->entropy,label,sizeof(label)-1);
    if(rc)return p->fail(rc);
    for(const auto& der:a.certificate_chain){
        if(der.empty()||der.size()>4*1024*1024)return p->fail(MBEDTLS_ERR_X509_BAD_INPUT_DATA);
        rc=mbedtls_x509_crt_parse_der(&p->certificates,der.data(),der.size());
        if(rc)return p->fail(rc);
    }
    rc=mbedtls_pk_parse_key(&p->key,a.private_key_der.data(),a.private_key_der.size(),nullptr,0,mbedtls_ctr_drbg_random,&p->rng);
    if(rc)return p->fail(rc);
    rc=mbedtls_pk_check_pair(&p->certificates.pk,&p->key,mbedtls_ctr_drbg_random,&p->rng);
    if(rc)return p->fail(rc);
    rc=mbedtls_ssl_config_defaults(&p->conf,MBEDTLS_SSL_IS_SERVER,MBEDTLS_SSL_TRANSPORT_STREAM,MBEDTLS_SSL_PRESET_DEFAULT);
    if(rc)return p->fail(rc);
    // This explicit server role does not request client authentication.
    // No client identity is asserted; no mTLS admission or verification bypass.
    mbedtls_ssl_conf_rng(&p->conf,mbedtls_ctr_drbg_random,&p->rng);
    mbedtls_ssl_conf_ciphersuites(&p->conf,suites);
    mbedtls_ssl_conf_min_tls_version(&p->conf,a.version==Version::Tls13?MBEDTLS_SSL_VERSION_TLS1_3:MBEDTLS_SSL_VERSION_TLS1_2);
    mbedtls_ssl_conf_max_tls_version(&p->conf,a.version==Version::Tls12?MBEDTLS_SSL_VERSION_TLS1_2:MBEDTLS_SSL_VERSION_TLS1_3);
    rc=mbedtls_ssl_conf_own_cert(&p->conf,&p->certificates,&p->key);
    if(rc)return p->fail(rc);
    rc=mbedtls_ssl_setup(&p->ssl,&p->conf);
    if(rc)return p->fail(rc);
    p->transport=a.transport;mbedtls_ssl_set_bio(&p->ssl,p.get(),Impl::send,Impl::receive,nullptr);
    p->phase=Impl::Setup;return status(State::Progress);
}
Result ServerSession::handshake(){
    if(p->phase==Impl::Error)return p->failure;
    if(p->phase==Impl::Ready)return status(State::Progress);
    if(p->phase!=Impl::Setup)return status(State::Unsupported);
    int rc=mbedtls_ssl_handshake(&p->ssl);
    if(rc)return p->result(rc);
    p->phase=Impl::Ready;return status(State::Progress);
}
Result ServerSession::read(unsigned char* b,size_t n){
    if(p->phase==Impl::Error)return p->failure;
    if(p->phase==Impl::PeerClosed||p->phase==Impl::Finished)return status(State::Closed);
    if(p->pending_write||(p->phase!=Impl::Ready&&p->phase!=Impl::SentClose)||!b||!n||n>INT_MAX)return status(State::Unsupported);
    int rc=mbedtls_ssl_read(&p->ssl,b,n);
    if(rc==MBEDTLS_ERR_SSL_PEER_CLOSE_NOTIFY){p->phase=p->phase==Impl::SentClose?Impl::Finished:Impl::PeerClosed;return status(State::Closed);}
    if(!rc)return p->fail(MBEDTLS_ERR_SSL_CONN_EOF);
    return p->result(rc);
}
Result ServerSession::write(const unsigned char* b,size_t n){
    if(p->phase==Impl::Error)return p->failure;
    if(p->phase!=Impl::Ready||!b||!n||n>INT_MAX)return status(State::Unsupported);
    if(p->pending_write&&(p->pending_write!=b||p->pending_size!=n))return status(State::Unsupported);
    const int rc=mbedtls_ssl_write(&p->ssl,b,n);
    if(rc==MBEDTLS_ERR_SSL_WANT_READ||rc==MBEDTLS_ERR_SSL_WANT_WRITE){p->pending_write=b;p->pending_size=n;}
    else {p->pending_write=nullptr;p->pending_size=0;}
    return p->result(rc);
}
Result ServerSession::close_notify(){
    if(p->phase==Impl::Error)return p->failure;
    if(p->phase==Impl::SentClose||p->phase==Impl::Finished)return status(State::Closed);
    if(p->pending_write||(p->phase!=Impl::Ready&&p->phase!=Impl::PeerClosed))return status(State::Unsupported);
    int rc=mbedtls_ssl_close_notify(&p->ssl);
    if(rc)return p->result(rc);
    p->phase=p->phase==Impl::PeerClosed?Impl::Finished:Impl::SentClose;return status(State::Closed);
}
ServerNegotiated ServerSession::negotiated() const {
    if(p->phase!=Impl::Ready&&p->phase!=Impl::SentClose&&p->phase!=Impl::PeerClosed&&p->phase!=Impl::Finished)
        return{0,{},false};
    const char* suite=mbedtls_ssl_get_ciphersuite(&p->ssl);
    return {static_cast<int>(mbedtls_ssl_get_version_number(&p->ssl)),suite?suite:"",false};
}
}
