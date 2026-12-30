#include "chain-context.h"
#include <mbedtls/x509.h>
#include <cstdint>
#include <cstdio>
#include <fstream>
#include <iterator>
#include <memory>
#include <stdexcept>
#include <string>
#include <vector>
using namespace chain_eval;

extern "C" {
void* CryptoNative_DecodeX509(const uint8_t*, int32_t);
void CryptoNative_X509Destroy(void*);
void* CryptoNative_X509UpRef(void*);
int32_t CryptoNative_GetX509DerSize(void*);
int32_t CryptoNative_EncodeX509(void*,uint8_t*);
void* CryptoNative_NewX509Stack();
void CryptoNative_RecursiveFreeX509Stack(void*);
int32_t CryptoNative_PushX509StackField(void*,void*);
}
namespace {
using Bytes=std::vector<uint8_t>;
struct CertFree {void operator()(void* p)const{CryptoNative_X509Destroy(p);}};
struct StackFree {void operator()(void* p)const{CryptoNative_RecursiveFreeX509Stack(p);}};
using Cert=std::unique_ptr<void,CertFree>;
using Stack=std::unique_ptr<void,StackFree>;
using StorePtr=std::unique_ptr<Store,decltype(&destroy_store)>;
using ContextPtr=std::unique_ptr<Context,decltype(&destroy_context)>;
const Policy strict{TrustMode::ExplicitRoots,TimeMode::HostCurrentTime,
    RevocationMode::NoCheck,DownloadMode::Disabled,
    PolicyMode::NoExplicitPurposeOrCertificatePolicy,FlagsMode::Strict};
int checks=0;
void check(bool ok,const char* label) {
    if(!ok)throw std::runtime_error(label);
    std::printf("PASS %s\n",label);++checks;
}
Bytes read(const std::string& path) {
    std::ifstream stream(path,std::ios::binary);
    if(!stream)throw std::runtime_error("fixture read");
    return Bytes(std::istreambuf_iterator<char>(stream),{});
}
Cert decode(const Bytes& b) {
    return Cert(CryptoNative_DecodeX509(b.data(),static_cast<int32_t>(b.size())));
}
Stack stack_of(std::initializer_list<void*> certs) {
    Stack s(CryptoNative_NewX509Stack());
    if(!s)throw std::runtime_error("stack allocation");
    for(void* ptr:certs) {
        Cert ref(CryptoNative_X509UpRef(ptr));
        if(!ref||CryptoNative_PushX509StackField(s.get(),ref.get())!=1)
            throw std::runtime_error("stack push");
        ref.release();
    }
    return s;
}
bool same(void* ptr,const Bytes& b) {
    if(!ptr||CryptoNative_GetX509DerSize(ptr)!=static_cast<int32_t>(b.size()))return false;
    Bytes encoded(b.size());
    return CryptoNative_EncodeX509(ptr,encoded.data())==static_cast<int32_t>(encoded.size()) && encoded==b;
}
bool chain_matches(Context* ctx,const Bytes& leaf,const Bytes& inter,const Bytes& root) {
    if(element_count(ctx)!=3)return false;
    const Bytes* expected[]={&leaf,&inter,&root};
    for(int i=0;i<3;++i) {
        Cert c(retain_element(ctx,i));
        if(!same(c.get(),*expected[i])||element_flags(ctx,i)!=0)return false;
    }
    return true;
}
ContextPtr context(void* root,void* leaf,void* parent,Policy p=strict) {
    auto roots=stack_of({root});
    StorePtr store(create_store(roots.get()),destroy_store);
    if(!store)throw std::runtime_error("store");
    auto extra=parent?stack_of({parent}):stack_of({});
    return ContextPtr(create_context(store.get(),leaf,extra.get(),p),destroy_context);
}
}
int main(int argc,char** argv) {
    try {
        if(argc!=2)return 2;
        const std::string d=std::string(argv[1])+"/";
        const Bytes root_der=read(d+"root.der"),other_der=read(d+"other.der"),
            inter_der=read(d+"inter.der"),leaf_der=read(d+"leaf.der"),
            expired_der=read(d+"expired.der"),nonca_der=read(d+"non-ca.der"),
            nonca_leaf_der=read(d+"non-ca-leaf.der");
        auto root=decode(root_der),other=decode(other_der),inter=decode(inter_der),
            leaf=decode(leaf_der),expired=decode(expired_der),nonca=decode(nonca_der),
            nonca_leaf=decode(nonca_leaf_der);
        check(root&&other&&inter&&leaf&&expired&&nonca&&nonca_leaf,"fixture certificate handles parsed");
        check(!create_store(nullptr),"no supplied trust stack rejected");
        auto empty=stack_of({});
        check(!create_store(empty.get()),"explicit empty trust stack rejected");
        Bytes malformed{0x30,0x02,0,0};
        check(!decode(malformed),"malformed DER rejected");

        // Store and context retain independent references, not borrowed ones.
        ContextPtr valid(nullptr,destroy_context);
        {
            auto r=decode(root_der),i=decode(inter_der),l=decode(leaf_der);
            auto roots=stack_of({r.get()}),extras=stack_of({i.get()});
            StorePtr store(create_store(roots.get()),destroy_store);
            check(store!=nullptr,"store retained explicit root");
            roots.reset();r.reset();
            check(!create_context(store.get(),nullptr,extras.get(),strict),"null leaf rejected");
            valid.reset(create_context(store.get(),l.get(),extras.get(),strict));
            check(valid!=nullptr,"context created with independently held root/leaf/extra");
        }
        check(verify(valid.get())==Result::Accepted&&verification_flags(valid.get())==0,"valid chain after caller store and every original reference released");
        check(chain_matches(valid.get(),leaf_der,inter_der,root_der),"actual selected chain leaf/intermediate/root order and per-element flags");
        check(!retain_element(valid.get(),-1)&&!retain_element(valid.get(),3)&&element_flags(valid.get(),3)==UINT32_MAX,"chain index bounds");
        check(verify(valid.get())==Result::Accepted&&chain_matches(valid.get(),leaf_der,inter_der,root_der),"repeat verification clears previous path");
        Cert retained(retain_element(valid.get(),1));
        valid.reset();
        check(same(retained.get(),inter_der),"independent element reference survives context destruction");

        auto wrong=context(other.get(),leaf.get(),inter.get());
        check(verify(wrong.get())==Result::Rejected&&verification_flags(wrong.get())!=0,"wrong trust root rejected");
        auto missing=context(root.get(),leaf.get(),nullptr);
        check(verify(missing.get())==Result::Rejected&&verification_flags(missing.get())!=0,"missing intermediate rejected");
        auto invalidRoot=context(leaf.get(),leaf.get(),inter.get());
        check(verify(invalidRoot.get())==Result::Rejected&&verification_flags(invalidRoot.get())!=0,"non-CA leaf anchor rejected");
        auto badParent=context(root.get(),nonca_leaf.get(),nonca.get());
        check(verify(badParent.get())==Result::Rejected&&verification_flags(badParent.get())!=0,"non-CA intermediate rejected");
        auto old=context(root.get(),expired.get(),nullptr);
        check(verify(old.get())==Result::Rejected&&(verification_flags(old.get())&MBEDTLS_X509_BADCERT_EXPIRED),"expired certificate rejected with real library flag");
        Bytes tampered=leaf_der;tampered.back()^=1;
        auto bad=decode(tampered);
        check(bad!=nullptr,"modified signature structurally parseable");
        auto invalidSignature=context(root.get(),bad.get(),inter.get());
        check(verify(invalidSignature.get())==Result::Rejected&&verification_flags(invalidSignature.get())!=0,"modified signature rejected by verifier");

        Bytes tamperedRoot=root_der;tamperedRoot.back()^=1;
        auto badRoot=decode(tamperedRoot);
        check(badRoot!=nullptr,"modified trusted root signature structurally parseable");
        auto invalidRootSignature=context(badRoot.get(),leaf.get(),inter.get());
        check(verify(invalidRootSignature.get())==Result::Rejected&&verification_flags(invalidRootSignature.get())!=0,"modified trust anchor self-signature rejected");
        auto roots=stack_of({other.get(),root.get()});
        auto extras=stack_of({other.get(),inter.get()});
        StorePtr multiple(create_store(roots.get()),destroy_store);
        ContextPtr selected(create_context(multiple.get(),leaf.get(),extras.get(),strict),destroy_context);
        check(selected&&verify(selected.get())==Result::Accepted&&chain_matches(selected.get(),leaf_der,inter_der,root_der),"multiple roots and irrelevant extras return actual selected path");

        auto unsupported=[&](Policy p,const char* label){
            auto c=context(root.get(),leaf.get(),inter.get(),p);
            check(c&&verify(c.get())==Result::Unsupported&&verification_flags(c.get())==UINT32_MAX&&element_count(c.get())==0,label);
        };
        Policy p=strict;p.trust=TrustMode::SystemOrUser;unsupported(p,"system/user trust explicitly unsupported");
        p=strict;p.time=TimeMode::ExplicitInstant;unsupported(p,"arbitrary verification time explicitly unsupported");
        p=strict;p.revocation=RevocationMode::Required;unsupported(p,"required revocation explicitly unsupported");
        p=strict;p.downloads=DownloadMode::Allowed;unsupported(p,"certificate downloads explicitly unsupported");
        p=strict;p.policy=PolicyMode::Required;unsupported(p,"explicit purpose or certificate policy unsupported");
        p=strict;p.flags=FlagsMode::IgnoreErrors;unsupported(p,"ignored verification errors unsupported");
        check(verify(nullptr)==Result::Error&&verification_flags(nullptr)==UINT32_MAX,"invalid context fails closed");
        std::printf("Chain context: %d checks\n",checks);
        return 0;
    }catch(const std::exception& e){std::fprintf(stderr,"FAIL %s\n",e.what());return 1;}
}
