#include "tls-client.h"
#include "mbedtls/ssl.h"
#include "mbedtls/entropy.h"
#include "mbedtls/ctr_drbg.h"
#include "mbedtls/pk.h"
#include "psa/crypto.h"
#include <algorithm>
#include <cstdlib>
#include <cstdio>
#include <deque>
#include <fstream>
#include <iterator>
#include <memory>
#include <string>
#include <vector>
using namespace tls_eval;
static int checks=0;
static void check(bool okay,const char* label){if(!okay){std::fprintf(stderr,"FAIL %s\n",label);std::exit(1);}std::printf("PASS %s\n",label);++checks;}
struct Pipe{std::deque<unsigned char> data;bool eof=false;};
struct Endpoint{Pipe* in;Pipe* out;size_t send_count=0,recv_count=0,blocked=0;Endpoint(Pipe* i,Pipe* o):in(i),out(o){} };
static int send_cb(void* ctx,const unsigned char* data,size_t n) {
    auto& e=*static_cast<Endpoint*>(ctx);
    const size_t available=257-e.out->data.size();
    if(!available){++e.blocked;return MBEDTLS_ERR_SSL_WANT_WRITE;}
    size_t len=std::min(std::min(n,available),size_t(23));
    for(size_t i=0;i<len;++i)e.out->data.push_back(data[i]);
    ++e.send_count;return static_cast<int>(len);
}
static int recv_cb(void* ctx,unsigned char* data,size_t n){
    auto& e=*static_cast<Endpoint*>(ctx);
    if(e.in->data.empty()){if(e.in->eof)return 0;return MBEDTLS_ERR_SSL_WANT_READ;}
    size_t len=std::min(std::min(n,e.in->data.size()),size_t(17));
    for(size_t i=0;i<len;++i){data[i]=e.in->data.front();e.in->data.pop_front();}
    ++e.recv_count;return static_cast<int>(len);
}
static IoResult neutral_result(int rc) {
    if(rc>0)return{IoState::Progress,static_cast<size_t>(rc)};
    if(rc==0)return{IoState::End,0};
    if(rc==MBEDTLS_ERR_SSL_WANT_READ)return{IoState::WantRead,0};
    if(rc==MBEDTLS_ERR_SSL_WANT_WRITE)return{IoState::WantWrite,0};
    return{IoState::Failed,0};
}
static IoResult neutral_send(void* e,const unsigned char* data,size_t n){return neutral_result(send_cb(e,data,n));}
static IoResult neutral_receive(void* e,unsigned char* data,size_t n){return neutral_result(recv_cb(e,data,n));}
static bool want(int e){return e==MBEDTLS_ERR_SSL_WANT_READ||e==MBEDTLS_ERR_SSL_WANT_WRITE;}
static bool want(State s){return s==State::WantRead||s==State::WantWrite;}
struct Server {
    mbedtls_ssl_context ssl;mbedtls_ssl_config conf;
    mbedtls_x509_crt cert;mbedtls_pk_context key;
    mbedtls_entropy_context entropy;mbedtls_ctr_drbg_context rng;
    Server(const std::string& fixture,Endpoint& e,Version ver){
        mbedtls_ssl_init(&ssl);mbedtls_ssl_config_init(&conf);
        mbedtls_x509_crt_init(&cert);mbedtls_pk_init(&key);
        mbedtls_entropy_init(&entropy);mbedtls_ctr_drbg_init(&rng);
        const unsigned char label[]="windaot-tls-eval-server";
        if(mbedtls_ctr_drbg_seed(&rng,mbedtls_entropy_func,&entropy,label,sizeof(label)-1)||
           mbedtls_x509_crt_parse_file(&cert,(fixture+"/leaf.pem").c_str())||
           mbedtls_pk_parse_keyfile(&key,(fixture+"/leaf.key").c_str(),nullptr,mbedtls_ctr_drbg_random,&rng)||
           mbedtls_ssl_config_defaults(&conf,MBEDTLS_SSL_IS_SERVER,MBEDTLS_SSL_TRANSPORT_STREAM,MBEDTLS_SSL_PRESET_DEFAULT)){
            std::fprintf(stderr,"server setup failed\n");std::exit(1);}
        mbedtls_ssl_conf_rng(&conf,mbedtls_ctr_drbg_random,&rng);
        mbedtls_ssl_conf_min_tls_version(&conf,ver==Version::Tls13?MBEDTLS_SSL_VERSION_TLS1_3:MBEDTLS_SSL_VERSION_TLS1_2);
        mbedtls_ssl_conf_max_tls_version(&conf,ver==Version::Tls12?MBEDTLS_SSL_VERSION_TLS1_2:MBEDTLS_SSL_VERSION_TLS1_3);
        // This is a server-only fixture; no client identity is requested.
        if(mbedtls_ssl_conf_own_cert(&conf,&cert,&key)||mbedtls_ssl_setup(&ssl,&conf)){std::exit(1);}
        mbedtls_ssl_set_bio(&ssl,&e,send_cb,recv_cb,nullptr);
    }
    ~Server(){mbedtls_ssl_free(&ssl);mbedtls_ssl_config_free(&conf);mbedtls_x509_crt_free(&cert);mbedtls_pk_free(&key);mbedtls_ctr_drbg_free(&rng);mbedtls_entropy_free(&entropy);}
};
static Der read_file(const std::string& p){std::ifstream f(p,std::ios::binary);return Der(std::istreambuf_iterator<char>(f),{});}
struct Session {
    Pipe a,b;Endpoint client_io{&b,&a};Endpoint server_io{&a,&b};
    Client client; std::unique_ptr<Server> server;
    Result init; bool client_done=false,server_done=false;
    Session(const std::string& fixture,const Der& trust,const std::string& host,Version ver,Version server_ver)
        : server(new Server(fixture,server_io,server_ver)){
        init=client.configure({{trust},host,ver,Policy::OfflineExplicitAnchorsNoRevocation,{&client_io,neutral_send,neutral_receive}});
    }
    Result connect(){
        Result r=init;
        if(init.state!=State::Progress)return init;
        for(int k=0;k<10000;++k){
            if(!client_done){r=client.handshake(); if(r.state==State::Progress)client_done=true;else if(!want(r.state))return r;}
            if(!server_done){
                int e=mbedtls_ssl_handshake(&server->ssl);
                if(!e)server_done=true;
                else if(!want(e)){std::fprintf(stderr,"server handshake result %d\n",e);return r;}
            }
            if(client_done&&server_done)return r;
        }
        return {State::Failed,0,0,0};
    }
};
static void exercise(const std::string& base,const Der& trust,Version ver){
    std::unique_ptr<Session> s(new Session(base,trust,"portable.example.test",ver,ver));
    check(s->client.read(nullptr,7).state==State::Unsupported,"plaintext unavailable before authenticated handshake");
    auto result=s->connect();
    if(!s->client_done||!s->server_done){std::fprintf(stderr,"handshake failed %d flags %u\n",result.native_error,result.verify_flags);std::exit(1);}
    check(result.state==State::Progress&&s->client.negotiated_version()==(ver==Version::Tls12?0x0303:0x0304),
        ver==Version::Tls12?"TLS 1.2 secure handshake":"TLS 1.3 secure handshake");
    std::vector<unsigned char> expected(6000),received;for(size_t i=0;i<expected.size();++i)expected[i]=static_cast<unsigned char>(i*37);
    size_t offset=0;bool observed_retry=false;
    for(int k=0;k<100000&&received.size()<expected.size();++k){
        if(offset<expected.size()){
            auto r=s->client.write(expected.data()+offset,expected.size()-offset);
            if(want(r.state)&&!observed_retry){
                observed_retry=s->client.write(expected.data(),1).state==State::Unsupported;
            }
            if(r.state==State::Progress)offset+=r.bytes;
            else if(!want(r.state)){std::fprintf(stderr,"client write %d\n",r.native_error);std::exit(1);}
        }
        unsigned char buf[113];
        int e=mbedtls_ssl_read(&s->server->ssl,buf,sizeof(buf));
        if(e>0)received.insert(received.end(),buf,buf+e);
        else if(!want(e)){std::fprintf(stderr,"server read %d\n",e);std::exit(1);}
    }
    check(received==expected&&offset==expected.size(),"segmented client to server exact payload");
    check(observed_retry&&s->client_io.blocked>0,"bounded backpressure and retry contract");
    received.clear();offset=0;
    for(int k=0;k<100000&&received.size()<expected.size();++k){
        if(offset<expected.size()){
            int e=mbedtls_ssl_write(&s->server->ssl,expected.data()+offset,expected.size()-offset);
            if(e>0)offset+=static_cast<size_t>(e);
            else if(!want(e)){std::fprintf(stderr,"server write %d\n",e);std::exit(1);}
        }
        unsigned char buf[131];auto r=s->client.read(buf,sizeof(buf));
        if(r.state==State::Progress)received.insert(received.end(),buf,buf+r.bytes);
        else if(!want(r.state)){std::fprintf(stderr,"client read %d\n",r.native_error);std::exit(1);}
    }
    check(received==expected&&offset==expected.size(),"segmented server to client exact payload");
    bool client_closed=false,server_closed=false;
    for(int i=0;i<10000&&!server_closed;++i){
        if(!client_closed){
            auto r=s->client.close_notify();if(r.state==State::Closed)client_closed=true;else if(!want(r.state))std::exit(1);
        }
        unsigned char buf[16];int e=mbedtls_ssl_read(&s->server->ssl,buf,sizeof(buf));
        if(e==MBEDTLS_ERR_SSL_PEER_CLOSE_NOTIFY)server_closed=true;else if(!want(e))std::exit(1);
    }
    check(client_closed&&server_closed,"client close_notify received by server");
    client_closed=false;server_closed=false;
    for(int i=0;i<10000&&!client_closed;++i){
        if(!server_closed){int e=mbedtls_ssl_close_notify(&s->server->ssl);if(!e)server_closed=true;else if(!want(e))std::exit(1);}
        unsigned char buf[16];auto r=s->client.read(buf,sizeof(buf));
        if(r.state==State::Closed)client_closed=true;else if(!want(r.state))std::exit(1);
    }
    check(client_closed&&server_closed,"server close_notify received; read closed");
}
int main(int argc,char**argv){
    if(argc!=3)return 2;
    if(psa_crypto_init()!=PSA_SUCCESS)return 1;
    const std::string fixture=argv[1];Der trust=read_file(fixture+"/root.der"),wrong=read_file(argv[2]);
    check(!trust.empty()&&!wrong.empty(),"local test trust anchors present");
    exercise(fixture,trust,Version::Tls12);
    exercise(fixture,trust,Version::Tls13);
    for(auto ver:{Version::Tls12,Version::Tls13}){
        std::unique_ptr<Session> wrong_name(new Session(fixture,trust,"wrong.example.test",ver,ver));
        auto r=wrong_name->connect();
        check(!wrong_name->client_done&&r.state==State::Failed&&(r.verify_flags&MBEDTLS_X509_BADCERT_CN_MISMATCH),"wrong DNS identity rejected");
        std::unique_ptr<Session> wrong_root(new Session(fixture,wrong,"portable.example.test",ver,ver));
        r=wrong_root->connect();
        check(!wrong_root->client_done&&r.state==State::Failed&&(r.verify_flags&MBEDTLS_X509_BADCERT_NOT_TRUSTED),"wrong trust anchor rejected");
        std::unique_ptr<Session> truncated(new Session(fixture,trust,"portable.example.test",ver,ver));
        r=truncated->connect();check(truncated->client_done&&truncated->server_done,"authenticated truncation test handshake");
        truncated->b.eof=true;
        unsigned char one[1];r=truncated->client.read(one,1);
        check(r.state==State::Failed&&truncated->client.read(one,1).state==State::Failed,"transport EOF is sticky failure, not clean close");
    }
    Pipe a,b;Endpoint e{&a,&b};Client missing;
    check(missing.configure({{}, "portable.example.test",Version::Tls12Or13,Policy::OfflineExplicitAnchorsNoRevocation,{&e,neutral_send,neutral_receive}}).state==State::Unsupported,"missing trust cannot configure");
    check(missing.configure({{trust},"",Version::Tls12Or13,Policy::OfflineExplicitAnchorsNoRevocation,{&e,neutral_send,neutral_receive}}).state==State::Unsupported,"missing hostname cannot configure");
    check(missing.configure({{trust},"127.0.0.1",Version::Tls12Or13,Policy::OfflineExplicitAnchorsNoRevocation,{&e,neutral_send,neutral_receive}}).state==State::Unsupported,"IP hostname policy unsupported");
    check(missing.configure({{trust},"portable.example.test",Version::Tls12Or13,Policy::Unspecified,{&e,neutral_send,neutral_receive}}).state==State::Unsupported,"unspecified policy cannot configure");
    Der bad_signature=trust;bad_signature.back()^=1;Client tampered;
    check(tampered.configure({{bad_signature},"portable.example.test",Version::Tls12Or13,Policy::OfflineExplicitAnchorsNoRevocation,{&e,neutral_send,neutral_receive}}).state==State::Failed,"invalid explicit root self-signature rejected");
    Client invalid_io;
    auto over=[](void*,const unsigned char*,size_t n)->IoResult{return{IoState::Progress,n+1};};
    auto no_read=[](void*,unsigned char*,size_t)->IoResult{return{IoState::WantRead,0};};
    check(invalid_io.configure({{trust},"portable.example.test",Version::Tls12Or13,Policy::OfflineExplicitAnchorsNoRevocation,{nullptr,over,no_read}}).state==State::Progress,
          "neutral transport contract configured");
    check(invalid_io.handshake().state==State::Failed&&invalid_io.handshake().state==State::Failed,"invalid transport progress count rejected and sticky");
    std::printf("Native authenticated memory TLS: %d checks\n",checks);
}
