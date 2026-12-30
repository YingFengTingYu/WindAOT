#include "tls-server.h"
#include "mbedtls/platform_util.h"
#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <deque>
#include <fstream>
#include <iterator>
using namespace tls_eval;
static int checks=0;
static void check(bool b,const char* desc){if(!b){std::fprintf(stderr,"FAIL %s\n",desc);std::exit(1);}std::printf("PASS %s\n",desc);++checks;}
struct Pipe{std::deque<unsigned char> q;bool eof=false;};
struct Endpoint{Pipe* in;Pipe* out;int blocked=0;Endpoint(Pipe* a,Pipe*b):in(a),out(b){}};
static IoResult send(void* context,const unsigned char*b,size_t n){
    auto& e=*static_cast<Endpoint*>(context);size_t avail=257-e.out->q.size();
    if(!avail){++e.blocked;return{IoState::WantWrite,0};}
    n=std::min(std::min(n,avail),size_t(23));for(size_t i=0;i<n;++i)e.out->q.push_back(b[i]);return{IoState::Progress,n};
}
static IoResult recv(void* context,unsigned char*b,size_t n){
    auto& e=*static_cast<Endpoint*>(context);if(e.in->q.empty())return{e.in->eof?IoState::End:IoState::WantRead,0};
    n=std::min(std::min(n,e.in->q.size()),size_t(17));for(size_t i=0;i<n;++i){b[i]=e.in->q.front();e.in->q.pop_front();}
    return{IoState::Progress,n};
}
static bool want(State s){return s==State::WantRead||s==State::WantWrite;}
static Der load(const std::string& p){std::ifstream f(p,std::ios::binary);return Der(std::istreambuf_iterator<char>(f),{});}
struct Fixture{std::string base;Der root,inter;Fixture(const std::string& p):base(p),root(load(p+"/root.der")),inter(load(p+"/inter.der")){}};
struct Session{
    Pipe a,b;Endpoint c_io{&b,&a},s_io{&a,&b};
    Client c;ServerSession s;Result ci,si;
    Result cr{State::Unsupported,0,0,0},sr{State::Unsupported,0,0,0};
    bool cd=false,sd=false;
    Session(const Fixture& f,const char* key,Version ver,Version sv,const char* host,bool use_inter=true){
        auto leaf=load(f.base+"/"+key+".der");auto priv=load(f.base+"/"+key+"-key.der");
        ServerSetup setup{{leaf},std::move(priv),sv,ServerPolicy::SingleCertificateNoClientAuthentication,{&s_io,send,recv}};
        if(use_inter)setup.certificate_chain.push_back(f.inter);
        si=s.configure(setup);
        // Destroy caller-owned input immediately; successful handshake proves
        // server retained its own parsed certificate/key, not input pointers.
        mbedtls_platform_zeroize(setup.private_key_der.data(),setup.private_key_der.size());
        setup.private_key_der.clear();setup.private_key_der.shrink_to_fit();
        setup.certificate_chain.clear();
        ci=c.configure({{f.root},host,ver,Policy::OfflineExplicitAnchorsNoRevocation,{&c_io,send,recv}});
    }
    bool connect(){
        if(ci.state!=State::Progress||si.state!=State::Progress)return false;
        for(int k=0;k<100000;++k){
            if(!cd){cr=c.handshake();if(cr.state==State::Progress)cd=true;else if(!want(cr.state))return false;}
            if(!sd){sr=s.handshake();if(sr.state==State::Progress)sd=true;else if(!want(sr.state))return false;}
            if(cd&&sd)return true;
        }
        return false;
    }
};
template<class Sender,class Receiver> static bool transfer(Sender& from, Receiver& to,const Der& expected){
    size_t offset=0;Der data;bool resisted=false;
    for(int k=0;k<100000&&data.size()<expected.size();++k){
        if(offset<expected.size()){
            auto r=from.write(expected.data()+offset,expected.size()-offset);
            if(r.state==State::Progress)offset+=r.bytes;
            else if(want(r.state)){
                if(!resisted)resisted=from.write(expected.data(),1).state==State::Unsupported;
            }else return false;
        }
        unsigned char buf[111];auto r=to.read(buf,sizeof(buf));
        if(r.state==State::Progress)data.insert(data.end(),buf,buf+r.bytes);
        else if(!want(r.state))return false;
    }
    return offset==expected.size()&&data==expected&&resisted;
}
template<class Sender,class Receiver> static bool close(Sender& from,Receiver& to){
    bool sent=false,recv=false;
    for(int k=0;k<10000&&!(sent&&recv);++k){
        if(!sent){auto r=from.close_notify();if(r.state==State::Closed)sent=true;else if(!want(r.state))return false;}
        if(!recv){unsigned char b[1];auto r=to.read(b,1);if(r.state==State::Closed)recv=true;else if(!want(r.state))return false;}
    }
    return sent&&recv;
}
static void exercise(const Fixture& f,const char* key,Version v){
    Session s(f,key,v,v,"portable.example.test");
    unsigned char plain[1]={1};
    check(s.si.state==State::Progress&&s.s.negotiated().protocol_version==0,"server owns parsed input; no pre-handshake negotiation");
    check(s.s.write(plain,1).state==State::Unsupported&&s.s.read(plain,1).state==State::Unsupported,"server plaintext unavailable before handshake");
    bool done=s.connect();if(!done)std::fprintf(stderr,"connection failure C=%d/%u S=%d\n",s.cr.native_error,s.cr.verify_flags,s.sr.native_error);
    check(done,"client and server TLS handshake with transmitted intermediate succeeds");
    auto n=s.s.negotiated();
    check(n.protocol_version==(v==Version::Tls12?0x303:0x304)&&n.protocol_version==s.c.negotiated_version()&&!n.cipher_suite.empty()&&!n.peer_authenticated,"server negotiated version/cipher; peer auth not requested");
    std::printf("NEGOTIATED %s %x %s\n",key,n.protocol_version,n.cipher_suite.c_str());
    Der data(5000);for(size_t i=0;i<data.size();++i)data[i]=static_cast<unsigned char>(i*29);
    check(transfer(s.c,s.s,data)&&s.c_io.blocked>0,"server reads segmented application data and backpressure");
    check(transfer(s.s,s.c,data)&&s.s_io.blocked>0,"server writes segmented application data and backpressure");
    check(close(s.s,s.c)&&close(s.c,s.s),"server-initiated mutual authenticated close_notify");
}
int main(int argc,char**argv){
    if(argc!=2)return 2;
    Fixture f(argv[1]);check(!f.root.empty()&&!f.inter.empty(),"local fixture root and intermediate present");
    for(auto key:{"leaf","ec"})for(auto ver:{Version::Tls12,Version::Tls13})exercise(f,key,ver);
    Session preferred(f,"leaf",Version::Tls12Or13,Version::Tls12Or13,"portable.example.test");
    check(preferred.connect()&&preferred.s.negotiated().protocol_version==0x304,"modern secure range negotiates TLS1.3");
    Session missing(f,"leaf",Version::Tls12Or13,Version::Tls12Or13,"portable.example.test",false);
    check(!missing.connect()&&!missing.cd&&missing.cr.state==State::Failed,"client rejects missing transmitted intermediate");
    Session wrong(f,"leaf",Version::Tls12,Version::Tls12,"wrong.example.test");
    check(!wrong.connect()&&!wrong.cd&&wrong.cr.state==State::Failed,"client rejects wrong hostname for native server");
    Session cut(f,"leaf",Version::Tls13,Version::Tls13,"portable.example.test");
    check(cut.connect(),"server truncation handshake");cut.a.eof=true;
    unsigned char one[1];auto cut_result=cut.s.read(one,1);
    check(cut_result.state==State::Failed&&cut.s.read(one,1).state==State::Failed,"server abrupt EOF is sticky failure");
    Pipe a,b;Endpoint e(&a,&b);Transport transport{&e,send,recv};
    Der leaf=load(f.base+"/leaf.der"),priv=load(f.base+"/leaf-key.der"),other=load(f.base+"/root-key.der");
    ServerSession incomplete;
    check(incomplete.configure({{},priv,Version::Tls12,ServerPolicy::SingleCertificateNoClientAuthentication,transport}).state==State::Unsupported,"missing certificate rejected");
    check(incomplete.configure({{leaf},{},Version::Tls12,ServerPolicy::SingleCertificateNoClientAuthentication,transport}).state==State::Unsupported,"missing private key rejected");
    check(incomplete.configure({{leaf},priv,Version::Tls12,ServerPolicy::Unspecified,transport}).state==State::Unsupported,"unknown or unspecified server policy rejected");
    check(incomplete.configure({{leaf},priv,Version::Tls12,ServerPolicy::RequireClientAuthentication,transport}).state==State::Unsupported,"mutual TLS request explicitly unsupported");
    check(incomplete.configure({{leaf},priv,Version::Tls12,ServerPolicy::RequireAlpn,transport}).state==State::Unsupported,"ALPN request explicitly unsupported");
    check(incomplete.configure({{leaf},priv,Version::Tls12,ServerPolicy::UseSystemPolicy,transport}).state==State::Unsupported,"unimplemented system policy explicitly unsupported");
    ServerSession mismatch;
    check(mismatch.configure({{leaf},other,Version::Tls12,ServerPolicy::SingleCertificateNoClientAuthentication,transport}).state==State::Failed,"certificate and private key mismatch rejected");
    ServerSession invalid;
    check(invalid.configure({{{1,2,3}},priv,Version::Tls12,ServerPolicy::SingleCertificateNoClientAuthentication,transport}).state==State::Failed,"malformed own certificate rejected");
    mbedtls_platform_zeroize(priv.data(),priv.size());mbedtls_platform_zeroize(other.data(),other.size());
    std::printf("Native TLS server: %d checks\n",checks);
}
