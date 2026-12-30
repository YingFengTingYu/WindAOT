#include "verification-clock.h"
#include <mbedtls/platform_time.h>
#include <mbedtls/x509_crt.h>
#include <atomic>
#include <cstdint>
#include <cstdio>
#include <fstream>
#include <iterator>
#include <limits>
#include <stdexcept>
#include <string>
#include <thread>
#include <vector>
using namespace chain_eval;
namespace {
int count=0;
void check(bool ok,const char* label) {
    if(!ok)throw std::runtime_error(label);
    std::printf("PASS %s\n",label);++count;
}
using Bytes=std::vector<uint8_t>;
Bytes read(const std::string& file) {
    std::ifstream stream(file,std::ios::binary);
    if(!stream)throw std::runtime_error("fixture read");
    return Bytes(std::istreambuf_iterator<char>(stream),{});
}
struct Cert {
    mbedtls_x509_crt crt;
    Cert(){mbedtls_x509_crt_init(&crt);}
    ~Cert(){mbedtls_x509_crt_free(&crt);}
    Cert(const Cert&)=delete;
    Cert& operator=(const Cert&)=delete;
    void append(const Bytes& der) {
        if(mbedtls_x509_crt_parse_der(&crt,der.data(),der.size())!=0)
            throw std::runtime_error("certificate parse");
    }
};
int64_t unix_time(const mbedtls_x509_time& t) {
    struct tm tm{};
    tm.tm_year=t.year-1900;tm.tm_mon=t.mon-1;tm.tm_mday=t.day;
    tm.tm_hour=t.hour;tm.tm_min=t.min;tm.tm_sec=t.sec;
    return static_cast<int64_t>(timegm(&tm)); // Linux fixture conversion only
}
struct Evidence {int64_t instant;bool exclusive;int seen;};
int observe(void* arg,mbedtls_x509_crt* cert,int,uint32_t*) {
    auto* ev=static_cast<Evidence*>(arg);
    ++ev->seen;
    // Never touch the library's error flags. Additional validity check only
    // rejects at exact notAfter even when Mbed TLS considers equality valid.
    if(!validity_at(cert->valid_from,cert->valid_to,ev->instant))ev->exclusive=false;
    return 0;
}
struct Result {bool accepted;uint32_t flags;bool exclusive;};
Result verify(const Bytes& leaf,const Bytes& intermediate,const Bytes& root,int64_t instant) {
    VerificationClockScope scope(instant);
    if(!scope.valid())return {false,UINT32_MAX,false};
    Cert chain,trust;
    chain.append(leaf);
    if(!intermediate.empty())chain.append(intermediate);
    trust.append(root);
    Evidence ev{instant,true,0};
    uint32_t flags=UINT32_MAX;
    int rc=mbedtls_x509_crt_verify(&chain.crt,&trust.crt,nullptr,nullptr,&flags,observe,&ev);
    return {rc==0&&flags==0&&ev.exclusive&&ev.seen>0,flags,ev.exclusive};
}
bool near_real_clock() {
    time_t real=time(nullptr),observed=mbedtls_time(nullptr);
    return observed>=real-1&&observed<=real+1;
}
}
int main(int argc,char** argv) {
    try {
        if(argc!=2)return 2;
        const std::string d=std::string(argv[1])+"/";
        const Bytes root=read(d+"root.der"),leaf=read(d+"leaf.der"),inter=read(d+"inter.der"),empty;
        Cert cert; cert.append(root);
        const int64_t from=unix_time(cert.crt.valid_from),until=unix_time(cert.crt.valid_to);
        time_t t=0;
        check(representable_instant(from,t)&&static_cast<int64_t>(t)==from,"exact caller Unix instant representable");
        check(!representable_instant(std::numeric_limits<int64_t>::max(),t)&&
            !representable_instant(std::numeric_limits<int64_t>::min(),t),"unrepresentable/out-of-BCL-range instant rejected");
        check(near_real_clock(),"outside scope real host clock");
        {
            VerificationClockScope outer(from);
            check(outer.valid()&&static_cast<int64_t>(mbedtls_time(nullptr))==from,"explicit scope clock exact");
            {
                VerificationClockScope nested(until);
                check(nested.valid()&&static_cast<int64_t>(mbedtls_time(nullptr))==until,"nested explicit time");
            }
            check(static_cast<int64_t>(mbedtls_time(nullptr))==from,"nested scope restoration");
            {
                VerificationClockScope invalid(std::numeric_limits<int64_t>::max());
                check(!invalid.valid()&&static_cast<int64_t>(mbedtls_time(nullptr))==from,"invalid scope does not alter prior instant");
            }
            std::atomic<bool> real(false);
            std::thread worker([&](){real.store(near_real_clock());});
            worker.join();
            check(real.load(),"other thread outside scope unaffected");
        }
        check(near_real_clock(),"host clock restored after scope");
        auto test=[&](const char* label,int64_t instant,bool expected) {
            auto result=verify(root,empty,root,instant);
            check(result.accepted==expected,label);
            std::printf("CASE %s %lld %d %u %d\n",label,static_cast<long long>(instant),
                expected?1:0,result.flags,result.exclusive?1:0);
        };
        test("before-notBefore",from-1,false);
        test("at-notBefore",from,true);
        test("after-notBefore",from+1,true);
        test("before-notAfter",until-1,true);
        test("at-notAfter",until,false);
        test("after-notAfter",until+1,false);
        // An unchanged genuine chain verified concurrently at two instants
        // using independently allocated Mbed TLS contexts.
        Cert l; l.append(leaf);
        const int64_t leaf_from=unix_time(l.crt.valid_from);
        std::atomic<bool> positive(false),negative(false);
        std::thread a([&](){positive.store(verify(leaf,inter,root,leaf_from).accepted);});
        std::thread b([&](){negative.store(!verify(leaf,inter,root,leaf_from-60).accepted);});
        a.join();b.join();
        check(positive.load()&&negative.load(),"parallel actual chain verification uses independent caller instants");
        check(near_real_clock(),"parallel verification leaves host time untouched");
        std::printf("Verification clock: %d checks\n",count);
        return 0;
    }catch(const std::exception& e){std::fprintf(stderr,"FAIL %s\n",e.what());return 1;}
}
