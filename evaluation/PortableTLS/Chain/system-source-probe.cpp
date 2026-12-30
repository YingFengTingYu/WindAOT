#include "system-source.h"
#include <cstdio>
#include <cstdlib>
using namespace chain_eval;
int main(int argc,char**argv) {
    if(argc!=2)return 2;
    std::string base=argv[1]; int count=0;
    auto check=[&](bool result,const char* desc){
        if(!result){std::fprintf(stderr,"FAIL %s\n",desc);std::exit(1);}
        std::printf("PASS %s\n",desc);++count;
    };
    auto good=scan_public_ca(base+"/bundle.pem",{base+"/dir"});
    size_t root=0,ca=0;
    for(const auto& c:good.certificates){if(c.same_encoded_name)++root;else ++ca;}
    check(good.complete&&good.errors==0&&good.malformed==0,"ordinary PEM inventory");
    check(good.certificates.size()==3&&root==2&&ca==1,"candidate roots and intermediate distinguished");
    check(good.duplicate_certs==1,"same DER certificate deduplicated");
    check(good.duplicate_files==2,"symlink aliases deduplicated by actual file identity");
    check(good.non_pem==2,"non-PEM records never accepted as roots");
    auto bad=scan_public_ca(base+"/bundle.pem",{base+"/bad"});
    check(!bad.complete&&bad.aux==1,"AUX trust restrictions not interpreted as ordinary certificates");
    check(bad.malformed==1,"malformed PEM marked incomplete");
    check(bad.errors==2,"dangling link and FIFO rejected without blocking");
    check(bad.certificates.size()==2,"partial inventory never promotes failed certificate");
    auto missing=scan_public_ca(base+"/missing",{base+"/empty"});
    check(!missing.complete&&missing.certificates.empty()&&missing.errors==1,"missing file distinct from successful trust load");
    auto empty=scan_public_ca(base+"/dir/note",{base+"/empty"});
    check(empty.complete&&empty.certificates.empty()&&empty.non_pem==1,"empty inventory is not a trust decision");
    auto dir=scan_public_ca(base+"/dir",{});
    check(!dir.complete&&dir.errors==1,"file path pointing to directory rejected");
    std::printf("Native CA inventory: %d checks; roots=%zu intermediates=%zu\n",count,root,ca);
}
