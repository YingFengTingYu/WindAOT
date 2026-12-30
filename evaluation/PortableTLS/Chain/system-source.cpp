#include "system-source.h"
#include "mbedtls/x509_crt.h"
#include <algorithm>
#include <cerrno>
#include <cstring>
#include <dirent.h>
#include <fcntl.h>
#include <memory>
#include <set>
#include <sys/stat.h>
#include <unistd.h>
namespace chain_eval {
namespace {
const size_t max_file = 16 * 1024 * 1024;
const size_t max_candidates = 16384;
using FileId = std::pair<dev_t,ino_t>;
struct Fd { int v; ~Fd(){if(v>=0)close(v);} };
struct DirFree { void operator()(DIR* d)const{if(d)closedir(d);} };
struct Cert { mbedtls_x509_crt v; Cert(){mbedtls_x509_crt_init(&v);} ~Cert(){mbedtls_x509_crt_free(&v);} };
void bad(SystemSnapshot& s){s.complete=false;++s.errors;}
void malformed(SystemSnapshot& s){s.complete=false;++s.malformed;}
bool equal(const mbedtls_x509_buf& a,const mbedtls_x509_buf& b){
    return a.len==b.len && (!a.len || !std::memcmp(a.p,b.p,a.len));
}
void parse(SystemSnapshot& s,const std::string& data) {
    static const char begin[]="-----BEGIN CERTIFICATE-----";
    static const char end[]="-----END CERTIFICATE-----";
    static const char aux[]="-----BEGIN TRUSTED CERTIFICATE-----";
    size_t offset=0; bool found=false;
    if(data.find(aux)!=std::string::npos) {++s.aux;s.complete=false;}
    while((offset=data.find(begin,offset))!=std::string::npos) {
        found=true;
        const size_t next=data.find(begin,offset+sizeof(begin)-1);
        const size_t last=data.find(end,offset+sizeof(begin)-1);
        if(last==std::string::npos || (next!=std::string::npos && next<last)) {
            malformed(s);
            if(next==std::string::npos)break;
            offset=next;continue;
        }
        const size_t limit=last+sizeof(end)-1;
        std::string pem=data.substr(offset,limit-offset);
        pem.push_back('\n');
        offset=limit;
        if(pem.find('\0')!=std::string::npos){malformed(s);continue;}
        Cert c;
        const int rc=mbedtls_x509_crt_parse(&c.v,
            reinterpret_cast<const unsigned char*>(pem.c_str()),pem.size()+1);
        if(rc || !c.v.raw.p || !c.v.raw.len || c.v.next) {malformed(s);continue;}
        if(s.certificates.size()>=max_candidates){bad(s);break;}
        CertCandidate candidate{
            std::vector<unsigned char>(c.v.raw.p,c.v.raw.p+c.v.raw.len),
            equal(c.v.subject_raw,c.v.issuer_raw)
        };
        if(std::find_if(s.certificates.begin(),s.certificates.end(),[&](const CertCandidate& a){
            return a.der==candidate.der;
        })!=s.certificates.end()) ++s.duplicate_certs;
        else s.certificates.push_back(std::move(candidate));
    }
    if(!found)++s.non_pem;
}
void process_file(SystemSnapshot& s,std::set<FileId>& seen,int dir,const char* name) {
    // Nonblocking avoids hanging on a non-regular target replaced during traversal.
    Fd file{openat(dir,name,O_RDONLY|O_NONBLOCK|O_CLOEXEC)};
    if(file.v<0){bad(s);return;}
    struct stat st{};
    if(fstat(file.v,&st)!=0||!S_ISREG(st.st_mode)||st.st_size<0||
        static_cast<unsigned long long>(st.st_size)>max_file){bad(s);return;}
    if(!seen.insert({st.st_dev,st.st_ino}).second){++s.duplicate_files;return;}
    std::string data;
    char* raw=new char[8192];
    std::unique_ptr<char[]> buffer(raw);
    for(;;) {
        ssize_t n=read(file.v,buffer.get(),8192);
        if(n<0&&errno==EINTR)continue;
        if(n<0){bad(s);return;}
        if(!n)break;
        if(static_cast<size_t>(n)>max_file-data.size()){bad(s);return;}
        data.append(buffer.get(),static_cast<size_t>(n));
    }
    parse(s,data);
}
}
SystemSnapshot scan_public_ca(const std::string& bundle,const std::vector<std::string>& dirs) {
    SystemSnapshot result;
    std::set<FileId> seen;
    if(bundle.empty()||bundle.find('\0')!=std::string::npos)bad(result);
    else process_file(result,seen,AT_FDCWD,bundle.c_str());
    for(const auto& path:dirs) {
        if(path.empty()||path.find('\0')!=std::string::npos){bad(result);continue;}
        std::unique_ptr<DIR,DirFree> dir(opendir(path.c_str()));
        if(!dir){bad(result);continue;}
        const int fd=dirfd(dir.get());
        if(fd<0){bad(result);continue;}
        for(;;) {
            errno=0;
            const dirent* e=readdir(dir.get());
            if(!e){if(errno)bad(result);break;}
            if(!std::strcmp(e->d_name,".")||!std::strcmp(e->d_name,".."))continue;
            struct stat st{};
            if(fstatat(fd,e->d_name,&st,0)!=0){bad(result);continue;}
            if(S_ISDIR(st.st_mode))continue;
            if(!S_ISREG(st.st_mode)){bad(result);continue;}
            process_file(result,seen,fd,e->d_name);
        }
    }
    return result;
}
}
