#include "tls-client.h"
#include "mbedtls/ssl.h"
#include "mbedtls/md.h"
#include "mbedtls/entropy.h"
#include "mbedtls/ctr_drbg.h"
#include "mbedtls/x509_crt.h"
#include "psa/crypto.h"
#include <climits>
#include <cstring>
#include <stdexcept>
namespace tls_eval {
namespace {
const int suites[]={
 MBEDTLS_TLS1_3_AES_128_GCM_SHA256,MBEDTLS_TLS1_3_AES_256_GCM_SHA384,
 MBEDTLS_TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256,MBEDTLS_TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384,
 MBEDTLS_TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256,MBEDTLS_TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384,0};
bool supported_dns_name(const std::string& value) {
    if(value.empty()||value.size()>253||value.front()=='.'||value.back()=='.')return false;
    size_t count=0; bool dot=false; char previous=0;
    for(char c:value) {
        if(c=='.') {if(!count||count>63||previous=='-')return false;count=0;dot=true;previous=c;continue;}
        if(!((c>='a'&&c<='z')||(c>='A'&&c<='Z')||(c>='0'&&c<='9')||c=='-'))return false;
        if(!count&&c=='-')return false;
        ++count;previous=c;
    }
    // Only unambiguous ASCII DNS hostnames; caller must normalize IDN, IP
    // identity is unsupported until its own verification contract exists.
    if(!dot||!count||count>63||value.back()=='-')return false;
    bool letters=false;for(char c:value)letters|=(c>='a'&&c<='z')||(c>='A'&&c<='Z');
    return letters;
}
// Explicit fixture anchors follow the same strict self-signature admission
// rule as the isolated chain experiment. Never improve a verification result.
bool root_anchor(mbedtls_x509_crt& cert) {
    if(!mbedtls_x509_crt_get_ca_istrue(&cert)||
        mbedtls_x509_crt_check_key_usage(&cert,MBEDTLS_X509_KU_KEY_CERT_SIGN)!=0||
        !cert.subject_raw.len||cert.subject_raw.len!=cert.issuer_raw.len||
        std::memcmp(cert.subject_raw.p,cert.issuer_raw.p,cert.subject_raw.len)!=0)return false;
    const auto md=cert.MBEDTLS_PRIVATE(sig_md);
    if(md!=MBEDTLS_MD_SHA256&&md!=MBEDTLS_MD_SHA384&&md!=MBEDTLS_MD_SHA512)return false;
    const auto* info=mbedtls_md_info_from_type(md);
    unsigned char digest[MBEDTLS_MD_MAX_SIZE];
    return info&&mbedtls_md(info,cert.tbs.p,cert.tbs.len,digest)==0&&
        mbedtls_pk_verify_ext(cert.MBEDTLS_PRIVATE(sig_pk),cert.MBEDTLS_PRIVATE(sig_opts),&cert.pk,md,
            digest,mbedtls_md_get_size(info),cert.MBEDTLS_PRIVATE(sig).p,cert.MBEDTLS_PRIVATE(sig).len)==0;
}
Result status(State s,int code=0,uint32_t flags=0,size_t bytes=0){return{s,bytes,code,flags};}
}
struct Client::Impl {
    mbedtls_ssl_context ssl;
    mbedtls_ssl_config conf;
    mbedtls_entropy_context entropy;
    mbedtls_ctr_drbg_context rng;
    mbedtls_x509_crt trust;
    enum Phase { Fresh, Setup, Ready, SentClose, PeerClosed, Finished, Error } phase=Fresh;
    // Copy transport function pointers; the opaque transport is caller-owned.
    Transport transport{};
    const unsigned char* pending_write=nullptr; size_t pending_size=0;
    Result failure=status(State::Failed);
    static int io_result(IoResult r,size_t requested,bool recv) {
        switch(r.state) {
        case IoState::Progress:
            return r.bytes&&r.bytes<=requested&&r.bytes<=INT_MAX?static_cast<int>(r.bytes):MBEDTLS_ERR_SSL_INTERNAL_ERROR;
        case IoState::WantRead:return r.bytes?MBEDTLS_ERR_SSL_INTERNAL_ERROR:MBEDTLS_ERR_SSL_WANT_READ;
        case IoState::WantWrite:return r.bytes?MBEDTLS_ERR_SSL_INTERNAL_ERROR:MBEDTLS_ERR_SSL_WANT_WRITE;
        case IoState::End:return recv&&!r.bytes?0:MBEDTLS_ERR_SSL_CONN_EOF;
        case IoState::Failed:return MBEDTLS_ERR_SSL_INTERNAL_ERROR;
        }
        return MBEDTLS_ERR_SSL_INTERNAL_ERROR;
    }
    static int send(void* arg,const unsigned char* buf,size_t n) {
        auto* self=static_cast<Impl*>(arg);
        try{return io_result(self->transport.send(self->transport.context,buf,n),n,false);}
        catch(...){return MBEDTLS_ERR_SSL_INTERNAL_ERROR;}
    }
    static int receive(void* arg,unsigned char* buf,size_t n) {
        auto* self=static_cast<Impl*>(arg);
        try{return io_result(self->transport.receive(self->transport.context,buf,n),n,true);}
        catch(...){return MBEDTLS_ERR_SSL_INTERNAL_ERROR;}
    }
    Impl(){
        mbedtls_ssl_init(&ssl);mbedtls_ssl_config_init(&conf);
        mbedtls_entropy_init(&entropy);mbedtls_ctr_drbg_init(&rng);mbedtls_x509_crt_init(&trust);
    }
    ~Impl(){
        mbedtls_ssl_free(&ssl);mbedtls_ssl_config_free(&conf);mbedtls_x509_crt_free(&trust);
        mbedtls_ctr_drbg_free(&rng);mbedtls_entropy_free(&entropy);
    }
    Result fail(int rc){
        phase=Error;
        failure=status(State::Failed,rc,mbedtls_ssl_get_verify_result(&ssl));
        return failure;
    }
    Result result(int rc) {
        if(rc==MBEDTLS_ERR_SSL_WANT_READ)return status(State::WantRead,rc);
        if(rc==MBEDTLS_ERR_SSL_WANT_WRITE)return status(State::WantWrite,rc);
        if(rc<0)return fail(rc);
        return status(State::Progress,0,0,static_cast<size_t>(rc));
    }
};
Client::Client():p(new Impl){}
Client::~Client()=default;
Result Client::configure(const Setup& a){
    if(p->phase!=Impl::Fresh)return status(State::Unsupported);
    if(a.policy!=Policy::OfflineExplicitAnchorsNoRevocation)return status(State::Unsupported);
    if(a.roots.empty()||a.roots.size()>1024||!supported_dns_name(a.dns_name)||!a.transport.send||!a.transport.receive)
        return status(State::Unsupported);
    if(a.version!=Version::Tls12&&a.version!=Version::Tls13&&a.version!=Version::Tls12Or13)
        return status(State::Unsupported);
    if(psa_crypto_init()!=PSA_SUCCESS)return p->fail(MBEDTLS_ERR_SSL_INTERNAL_ERROR);
    for(const auto& der:a.roots) {
        if(der.empty()||der.size()>4*1024*1024)return p->fail(MBEDTLS_ERR_X509_BAD_INPUT_DATA);
        int rc=mbedtls_x509_crt_parse_der(&p->trust,der.data(),der.size());
        if(rc)return p->fail(rc);
    }
    for(auto* anchor=&p->trust;anchor;anchor=anchor->next)
        if(!root_anchor(*anchor))return p->fail(MBEDTLS_ERR_X509_CERT_VERIFY_FAILED);
    const unsigned char label[]="windaot-tls-eval-client";
    int rc=mbedtls_ctr_drbg_seed(&p->rng,mbedtls_entropy_func,&p->entropy,label,sizeof(label)-1);
    if(rc)return p->fail(rc);
    rc=mbedtls_ssl_config_defaults(&p->conf,MBEDTLS_SSL_IS_CLIENT,MBEDTLS_SSL_TRANSPORT_STREAM,MBEDTLS_SSL_PRESET_DEFAULT);
    if(rc)return p->fail(rc);
    mbedtls_ssl_conf_authmode(&p->conf,MBEDTLS_SSL_VERIFY_REQUIRED);
    mbedtls_ssl_conf_ca_chain(&p->conf,&p->trust,nullptr);
    mbedtls_ssl_conf_rng(&p->conf,mbedtls_ctr_drbg_random,&p->rng);
    mbedtls_ssl_conf_ciphersuites(&p->conf,suites);
    mbedtls_ssl_conf_min_tls_version(&p->conf,a.version==Version::Tls13?MBEDTLS_SSL_VERSION_TLS1_3:MBEDTLS_SSL_VERSION_TLS1_2);
    mbedtls_ssl_conf_max_tls_version(&p->conf,a.version==Version::Tls12?MBEDTLS_SSL_VERSION_TLS1_2:MBEDTLS_SSL_VERSION_TLS1_3);
    rc=mbedtls_ssl_setup(&p->ssl,&p->conf);
    if(rc)return p->fail(rc);
    rc=mbedtls_ssl_set_hostname(&p->ssl,a.dns_name.c_str());
    if(rc)return p->fail(rc);
    p->transport=a.transport;
    mbedtls_ssl_set_bio(&p->ssl,p.get(),Impl::send,Impl::receive,nullptr);
    p->phase=Impl::Setup;
    return status(State::Progress);
}
Result Client::handshake(){
    if(p->phase==Impl::Error)return p->failure;
    if(p->phase==Impl::Ready)return status(State::Progress);
    if(p->phase!=Impl::Setup)return status(State::Unsupported);
    int rc=mbedtls_ssl_handshake(&p->ssl);
    if(rc)return p->result(rc);
    if(mbedtls_ssl_get_verify_result(&p->ssl)!=0 || !mbedtls_ssl_get_peer_cert(&p->ssl))
        return p->fail(MBEDTLS_ERR_X509_CERT_VERIFY_FAILED);
    p->phase=Impl::Ready;
    return status(State::Progress);
}
Result Client::read(unsigned char* data,size_t size){
    if(p->phase==Impl::Error)return p->failure;
    if(p->phase==Impl::PeerClosed||p->phase==Impl::Finished)return status(State::Closed);
    if(p->pending_write)return status(State::Unsupported);
    if((p->phase!=Impl::Ready&&p->phase!=Impl::SentClose)||!data||!size||size>INT_MAX)return status(State::Unsupported);
    const int rc=mbedtls_ssl_read(&p->ssl,data,size);
    if(rc==MBEDTLS_ERR_SSL_PEER_CLOSE_NOTIFY){
        p->phase=p->phase==Impl::SentClose?Impl::Finished:Impl::PeerClosed;
        return status(State::Closed);
    }
    // Unauthenticated transport truncation is not a clean TLS close.
    if(!rc)return p->fail(MBEDTLS_ERR_SSL_CONN_EOF);
    return p->result(rc);
}
Result Client::write(const unsigned char* data,size_t size){
    if(p->phase==Impl::Error)return p->failure;
    if(p->phase!=Impl::Ready||!data||!size||size>INT_MAX)return status(State::Unsupported);
    if(p->pending_write&&(data!=p->pending_write||size!=p->pending_size))return status(State::Unsupported);
    const int rc=mbedtls_ssl_write(&p->ssl,data,size);
    if(rc==MBEDTLS_ERR_SSL_WANT_READ||rc==MBEDTLS_ERR_SSL_WANT_WRITE){p->pending_write=data;p->pending_size=size;}
    else {p->pending_write=nullptr;p->pending_size=0;}
    return p->result(rc);
}
Result Client::close_notify(){
    if(p->phase==Impl::Error)return p->failure;
    if(p->phase==Impl::SentClose||p->phase==Impl::Finished)return status(State::Closed);
    if(p->pending_write)return status(State::Unsupported);
    if(p->phase!=Impl::Ready&&p->phase!=Impl::PeerClosed)return status(State::Unsupported);
    const int rc=mbedtls_ssl_close_notify(&p->ssl);
    if(rc)return p->result(rc);
    p->phase=p->phase==Impl::PeerClosed?Impl::Finished:Impl::SentClose;
    return status(State::Closed);
}
int Client::negotiated_version() const {
    return p->phase==Impl::Ready||p->phase==Impl::SentClose||p->phase==Impl::PeerClosed||p->phase==Impl::Finished
        ?static_cast<int>(mbedtls_ssl_get_version_number(&p->ssl)):0;
}
}
