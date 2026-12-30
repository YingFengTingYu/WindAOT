// Test executable: TLS records ONLY on anonymous stdin/stdout pipes;
// diagnostics on stderr. No network connection.
#include "tls-client.h"
#include "tls-server.h"
#include "mbedtls/platform_util.h"
#include <algorithm>
#include <cerrno>
#include <csignal>
#include <cstdio>
#include <fstream>
#include <iterator>
#include <string>
#include <vector>
#include <unistd.h>
using namespace tls_eval;
static IoResult put(void*,const unsigned char* b,size_t n){
    ssize_t rc;do {rc=::write(STDOUT_FILENO,b,std::min(n,size_t(23)));}while(rc<0&&errno==EINTR);
    return rc>0?IoResult{IoState::Progress,static_cast<size_t>(rc)}:IoResult{IoState::Failed,0};
}
static IoResult take(void*,unsigned char* b,size_t n){
    ssize_t rc;do {rc=::read(STDIN_FILENO,b,std::min(n,size_t(17)));}while(rc<0&&errno==EINTR);
    if(rc>0)return{IoState::Progress,static_cast<size_t>(rc)};
    return{rc==0?IoState::End:IoState::Failed,0};
}
static Der load(const std::string& p){std::ifstream f(p,std::ios::binary);return Der(std::istreambuf_iterator<char>(f),{});}
static bool want(State s){return s==State::WantRead||s==State::WantWrite;}
template<class T> static bool handshake(T& t){
    for(;;){auto r=t.handshake();
        if(r.state==State::Progress)return true;
        if(!want(r.state)){std::fprintf(stderr,"REJECT handshake %d flags %u\n",r.native_error,r.verify_flags);return false;}
    }
}
template<class T> static bool write_all(T& t,const Der& b){
    size_t offset=0;
    while(offset<b.size()){
        auto r=t.write(b.data()+offset,b.size()-offset);
        if(r.state==State::Progress&&r.bytes)offset+=r.bytes;
        else if(!want(r.state)){std::fprintf(stderr,"ERROR write %d\n",r.native_error);return false;}
    }return true;
}
template<class T> static bool read_all(T& t,const Der& expected){
    Der received(expected.size());size_t offset=0;
    while(offset<received.size()){
        auto r=t.read(received.data()+offset,std::min(received.size()-offset,size_t(131)));
        if(r.state==State::Progress&&r.bytes)offset+=r.bytes;
        else if(!want(r.state)){std::fprintf(stderr,"ERROR read %d\n",r.native_error);return false;}
    }return received==expected;
}
template<class T> static bool send_close(T& t){
    for(;;){auto r=t.close_notify();if(r.state==State::Closed)return true;
        if(!want(r.state)){std::fprintf(stderr,"ERROR close %d\n",r.native_error);return false;}}
}
template<class T> static bool receive_close(T& t){
    unsigned char b[1];for(;;){auto r=t.read(b,1);if(r.state==State::Closed)return true;
        if(!want(r.state)){std::fprintf(stderr,"ERROR close receive %d\n",r.native_error);return false;}}
}
int main(int argc,char**argv){
    // SIGPIPE only in this disposable test peer: allow I/O failure reporting.
    std::signal(SIGPIPE,SIG_IGN);
    if(argc!=7)return 2;
    const std::string role=argv[1],dir=argv[2],key=argv[3],protocol=argv[4],host=argv[5],trust=argv[6];
    if(trust!="root"&&trust!="other")return 2;
    if(protocol!="12"&&protocol!="13")return 2;
    const Version v=protocol=="12"?Version::Tls12:Version::Tls13;
    const Transport transport{nullptr,put,take};
    Der first(6000),second(4000);
    for(size_t i=0;i<first.size();++i)first[i]=static_cast<unsigned char>(i*29);
    for(size_t i=0;i<second.size();++i)second[i]=static_cast<unsigned char>(i*17+1);
    if(role=="server"){
        if(key!="leaf"&&key!="ec")return 2; // owned fixture identity only
        ServerSession server;
        ServerSetup config{{load(dir+"/"+key+".der"),load(dir+"/inter.der")},load(dir+"/"+key+"-key.der"),v,
            ServerPolicy::SingleCertificateNoClientAuthentication,transport};
        auto setup=server.configure(config);
        mbedtls_platform_zeroize(config.private_key_der.data(),config.private_key_der.size());
        config.private_key_der.clear();
        if(setup.state!=State::Progress){std::fprintf(stderr,"ERROR setup %d\n",setup.native_error);return 2;}
        if(!handshake(server))return 3;
        const auto n=server.negotiated();std::fprintf(stderr,"NEGOTIATED server %x %s\n",n.protocol_version,n.cipher_suite.c_str());
        if(!read_all(server,first)||!write_all(server,second)||!send_close(server)||!receive_close(server))return 4;
    }else if(role=="client"){
        Client client;
        if(client.configure({{load(dir+"/"+trust+".der")},host,v,Policy::OfflineExplicitAnchorsNoRevocation,transport}).state!=State::Progress)return 2;
        if(!handshake(client))return 3;
        std::fprintf(stderr,"NEGOTIATED client %x\n",client.negotiated_version());
        if(!write_all(client,first)||!read_all(client,second)||!receive_close(client)||!send_close(client))return 4;
    }else return 2;
    std::fprintf(stderr,"PASS native wire peer complete\n");return 0;
}
