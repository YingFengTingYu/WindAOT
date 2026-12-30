// Portable .NET X509 PAL: parsing/inspection only. Never attests trust.
#ifdef DN2CPP_CRYPTO_BACKEND_PORTABLE
#include <mbedtls/asn1.h>
#include <mbedtls/oid.h>
#include <mbedtls/x509_crt.h>
#include <mbedtls/pem.h>
#include <mbedtls/sha1.h>
#include <algorithm>
#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <limits>
#include <memory>
#include <mutex>
#include <new>
#include <string>
#include <unordered_map>
#include <vector>

extern "C" void* CryptoNative_DecodeSubjectPublicKeyInfo(const uint8_t*, int32_t, int32_t);
namespace {
struct Bytes { const uint8_t* p; size_t n; Bytes(const uint8_t* ptr=nullptr,size_t len=0):p(ptr),n(len){} };
const size_t kMax = static_cast<size_t>(std::numeric_limits<int32_t>::max());
struct Reader {
    unsigned char* p; const unsigned char* end;
    explicit Reader(Bytes b): p(const_cast<unsigned char*>(b.p)), end(b.p + b.n) {}
    bool empty() const { return p == end; }
    int peek() const { return p != end ? *p : -1; }
    bool take(int tag, Bytes& data, Bytes* full = nullptr) {
        if (p == end || *p != tag) return false;
        auto* start = p; size_t n = 0;
        if (mbedtls_asn1_get_tag(&p, end, &n, tag) || n > static_cast<size_t>(end-p)) return false;
        data.p = p; data.n = n; p += n;
        if (full) { full->p = start; full->n = static_cast<size_t>(p-start); }
        return true;
    }
};
struct Oid { std::string text; };
std::mutex oid_lock;
std::unordered_map<const void*, std::string> oid_registry;
bool read_oid(Bytes in, Oid& out) {
    if (!in.p || !in.n || in.n > kMax) return false;
    mbedtls_asn1_buf b{MBEDTLS_ASN1_OID,in.n,const_cast<unsigned char*>(in.p)};
    // Each DER octet contributes at most three decimal digits plus a dot.
    if (in.n > (kMax-16)/4) return false;
    std::vector<char> text(in.n*4+16);
    int n = mbedtls_oid_get_numeric_string(text.data(), text.size(), &b);
    if (n <= 0 || static_cast<size_t>(n)>=text.size()) return false;
    out.text.assign(text.data(), static_cast<size_t>(n)); return true;
}
struct Extension { Oid oid; Bytes data; bool critical = false; };
struct Certificate {
    std::atomic<unsigned> refs{1};
    mbedtls_x509_crt crt;
    Bytes serial, serial_der, issuer, subject, notbefore, notafter, spki, key, params;
    Oid key_oid, sig_oid;
    std::vector<Extension> extensions;
    Certificate() { mbedtls_x509_crt_init(&crt); }
    ~Certificate() {
        std::lock_guard<std::mutex> lock(oid_lock);
        oid_registry.erase(&key_oid); oid_registry.erase(&sig_oid);
        for (const auto& ext: extensions) oid_registry.erase(&ext.oid);
        mbedtls_x509_crt_free(&crt);
    }
    bool parse_fields() {
        Bytes body, seq, val, tmp;
        Reader outer(Bytes{crt.raw.p,crt.raw.len});
        if (!outer.take(0x30,body) || !outer.empty()) return false;
        Reader enclosing(body);
        if (!enclosing.take(0x30,seq)) return false;
        Reader tbs(seq);
        if (tbs.peek()==0xA0 && !tbs.take(0xA0,tmp)) return false;
        if (!tbs.take(0x02,serial,&serial_der) || !tbs.take(0x30,tmp) ||
            !tbs.take(0x30,tmp,&issuer) || !tbs.take(0x30,val) ||
            !tbs.take(0x30,tmp,&subject) || !tbs.take(0x30,seq,&spki)) return false;
        Reader validity(val);
        if ((validity.peek()!=0x17 && validity.peek()!=0x18) ||
            !validity.take(validity.peek(),notbefore) ||
            (validity.peek()!=0x17 && validity.peek()!=0x18) ||
            !validity.take(validity.peek(),notafter) || !validity.empty()) return false;
        Reader pub(seq);
        if (!pub.take(0x30,val) || !pub.take(0x03,key) || !pub.empty() || key.n==0 || key.p[0]!=0) return false;
        key.p++; key.n--;
        Reader alg(val);
        if (!alg.take(0x06,tmp) || !read_oid(tmp,key_oid)) return false;
        if (!alg.empty()&&!alg.take(alg.peek(),tmp,&params)) return false;
        if (!alg.empty()) return false;
        if (!enclosing.take(0x30,val)) return false;
        Reader signature(val);
        if (!signature.take(0x06,tmp)||!read_oid(tmp,sig_oid)) return false;
        // Optional issuer/subject unique IDs are implicit BIT STRINGs.
        if (tbs.peek()==0x81&&!tbs.take(0x81,tmp)) return false;
        if (tbs.peek()==0x82&&!tbs.take(0x82,tmp)) return false;
        if (!tbs.empty()) {
            if (!tbs.take(0xA3,val)||!tbs.empty()) return false;
            Reader ext_outer(val);
            if (!ext_outer.take(0x30,seq)||!ext_outer.empty()) return false;
            Reader list(seq);
            while (!list.empty()) {
                if (!list.take(0x30,val)) return false;
                Reader e(val); Extension ext;
                if (!e.take(0x06,tmp)||!read_oid(tmp,ext.oid)) return false;
                if (e.peek()==1) {
                    if (!e.take(1,tmp)||tmp.n!=1) return false;
                    ext.critical=tmp.p[0]!=0;
                }
                if (!e.take(4,ext.data)||!e.empty()) return false;
                extensions.push_back(std::move(ext));
            }
        }
        std::lock_guard<std::mutex> lock(oid_lock);
        oid_registry.emplace(&key_oid,key_oid.text);
        oid_registry.emplace(&sig_oid,sig_oid.text);
        for (const auto& ext: extensions) oid_registry.emplace(&ext.oid,ext.oid.text);
        return true;
    }
};
Certificate* parse_cert(const uint8_t* data, int32_t len) {
    if (!data||len<=0) return nullptr;
    try {
        std::unique_ptr<Certificate> c(new Certificate);
        if (mbedtls_x509_crt_parse_der(&c->crt,data,static_cast<size_t>(len)) ||
            c->crt.raw.len!=static_cast<size_t>(len) || !c->parse_fields()) return nullptr;
        return c.release();
    } catch (...) { return nullptr; }
}
Certificate* as_cert(void* p) { return static_cast<Certificate*>(p); }
int32_t copy_bytes(Bytes b,uint8_t* buf,int32_t len) {
    if (len<0 || b.n>kMax || (!b.p && b.n)) return 0;
    if (!buf||static_cast<size_t>(len)<b.n) return -static_cast<int32_t>(b.n);
    if (b.n) std::memcpy(buf,b.p,b.n);
    return 1;
}
int32_t encode_bytes(Bytes b,uint8_t* buf) {
    if (b.n>kMax||!b.p) return -1;
    if (buf&&b.n) std::memcpy(buf,b.p,b.n);
    return static_cast<int32_t>(b.n);
}
struct Bio { std::vector<uint8_t> data; size_t pos=0; };
Bio* as_bio(void* p) { return static_cast<Bio*>(p); }
Certificate* read_bio_der(Bio* b) {
    if (!b||b->pos>=b->data.size()) return nullptr;
    Bytes body,full;
    Reader r(Bytes{b->data.data()+b->pos,b->data.size()-b->pos});
    if (!r.take(0x30,body,&full)||full.n>kMax) return nullptr;
    Certificate* c=parse_cert(full.p,static_cast<int32_t>(full.n));
    if(c) b->pos+=full.n;
    return c;
}
Certificate* read_bio_pem(Bio* b) {
    if(!b||b->pos>=b->data.size())return nullptr;
    try {
        std::vector<uint8_t> z(b->data.begin()+b->pos,b->data.end());
        // PEM decoder requires NUL termination. Reject embedded NULs.
        if(std::find(z.begin(),z.end(),0)!=z.end()) return nullptr;
        z.push_back(0);
        mbedtls_pem_context pem; mbedtls_pem_init(&pem);
        size_t consumed=0;
        int rc=mbedtls_pem_read_buffer(&pem,"-----BEGIN CERTIFICATE-----","-----END CERTIFICATE-----",z.data(),nullptr,0,&consumed);
        Certificate* cert=nullptr;
        if(!rc && consumed<=z.size()-1) {
            size_t len=0; const auto* der=mbedtls_pem_get_buffer(&pem,&len);
            if(len<=kMax) cert=parse_cert(der,static_cast<int32_t>(len));
        }
        mbedtls_pem_free(&pem);
        if(cert) b->pos+=consumed;
        return cert;
    } catch (...) { return nullptr; }
}
} // namespace
int32_t dn2cpp_portable_x509_oid_text(char* buf,int32_t len,const void* obj)
{
    if(!obj||len<0) return -1;
    std::lock_guard<std::mutex> lock(oid_lock);
    auto i=oid_registry.find(obj); if(i==oid_registry.end()) return -1;
    const auto& s=i->second;
    if(buf&&len>0){size_t n=std::min(s.size(),static_cast<size_t>(len-1));std::memcpy(buf,s.data(),n);buf[n]=0;}
    return static_cast<int32_t>(s.size());
}
extern "C" {
void* CryptoNative_DecodeX509(const uint8_t* data,int32_t len)
{ return parse_cert(data,len); }
void CryptoNative_X509Destroy(void* ptr)
{ if(ptr && as_cert(ptr)->refs.fetch_sub(1,std::memory_order_acq_rel)==1) delete as_cert(ptr); }
void* CryptoNative_X509UpRef(void* ptr)
{ if(ptr) as_cert(ptr)->refs.fetch_add(1,std::memory_order_relaxed); return ptr; }
int32_t CryptoNative_X509CheckPurpose(void* ptr,int32_t purpose,int32_t ca)
{
    // BCL uses -1 solely for initialization (NOT trust or purpose checks).
    return ptr && purpose==-1 && ca==0 ? 1 : 0;
}
int32_t CryptoNative_GetX509DerSize(void* ptr)
{ return ptr?encode_bytes(Bytes{as_cert(ptr)->crt.raw.p,as_cert(ptr)->crt.raw.len},nullptr):-1; }
int32_t CryptoNative_EncodeX509(void* ptr,uint8_t* buf)
{ return ptr&&buf?encode_bytes(Bytes{as_cert(ptr)->crt.raw.p,as_cert(ptr)->crt.raw.len},buf):-1; }
int32_t CryptoNative_GetX509SubjectPublicKeyInfoDerSize(void* ptr)
{ return ptr?encode_bytes(as_cert(ptr)->spki,nullptr):-1; }
int32_t CryptoNative_EncodeX509SubjectPublicKeyInfo(void* ptr,uint8_t* buf)
{ return ptr&&buf?encode_bytes(as_cert(ptr)->spki,buf):-1; }
void* CryptoNative_GetX509EvpPublicKey(void* ptr)
{
    if(!ptr)return nullptr;
    auto* c=as_cert(ptr);
    // PAL accepts algorithm 0 for automatic algorithm matching.
    return CryptoNative_DecodeSubjectPublicKeyInfo(c->spki.p,static_cast<int32_t>(c->spki.n),0);
}
int32_t CryptoNative_GetX509Version(void* ptr)
{ return ptr?as_cert(ptr)->crt.version-1:-1; }
int32_t CryptoNative_GetX509Thumbprint(void* ptr,uint8_t* buf,int32_t len)
{
    if(!ptr||len<0) return 0;
    if(!buf||len<20) return -20;
    auto& r=as_cert(ptr)->crt.raw;
    return mbedtls_sha1(r.p,r.len,buf)==0?1:0;
}
const void* CryptoNative_X509GetSerialNumber(void* ptr)
{ return ptr?&as_cert(ptr)->serial_der:nullptr; }
int32_t CryptoNative_GetAsn1IntegerDerSize(const void* ptr)
{ return ptr?encode_bytes(*static_cast<const Bytes*>(ptr),nullptr):-1; }
int32_t CryptoNative_EncodeAsn1Integer(const void* ptr,uint8_t* buf)
{ return ptr&&buf?encode_bytes(*static_cast<const Bytes*>(ptr),buf):-1; }
const void* CryptoNative_X509GetSubjectName(void* ptr)
{ return ptr?&as_cert(ptr)->subject:nullptr; }
const void* CryptoNative_X509GetIssuerName(void* ptr)
{ return ptr?&as_cert(ptr)->issuer:nullptr; }
int32_t CryptoNative_GetX509NameRawBytes(const void* ptr,uint8_t* buf,int32_t len)
{ return ptr?copy_bytes(*static_cast<const Bytes*>(ptr),buf,len):0; }
const void* CryptoNative_GetX509PublicKeyAlgorithm(void* ptr)
{ return ptr?&as_cert(ptr)->key_oid:nullptr; }
const void* CryptoNative_GetX509SignatureAlgorithm(void* ptr)
{ return ptr?&as_cert(ptr)->sig_oid:nullptr; }
int32_t CryptoNative_GetX509PublicKeyParameterBytes(void* ptr,uint8_t* buf,int32_t len)
{
    if(!ptr)return 0;
    auto& b=as_cert(ptr)->params;return b.p?copy_bytes(b,buf,len):2;
}
const void* CryptoNative_GetX509PublicKeyBytes(void* ptr)
{ return ptr?&as_cert(ptr)->key:nullptr; }
const void* CryptoNative_GetX509NotBefore(void* ptr)
{ return ptr?&as_cert(ptr)->notbefore:nullptr; }
const void* CryptoNative_GetX509NotAfter(void* ptr)
{ return ptr?&as_cert(ptr)->notafter:nullptr; }
int32_t CryptoNative_GetAsn1StringBytes(const void* ptr,uint8_t* buf,int32_t len)
{ return ptr?copy_bytes(*static_cast<const Bytes*>(ptr),buf,len):0; }
int32_t CryptoNative_X509GetExtCount(void* ptr)
{ return ptr?static_cast<int32_t>(as_cert(ptr)->extensions.size()):0; }
const void* CryptoNative_X509GetExt(void* ptr,int32_t i)
{
    if(!ptr||i<0||static_cast<size_t>(i)>=as_cert(ptr)->extensions.size()) return nullptr;
    return &as_cert(ptr)->extensions[static_cast<size_t>(i)];
}
const void* CryptoNative_X509ExtensionGetOid(const void* ptr)
{ return ptr?&static_cast<const Extension*>(ptr)->oid:nullptr; }
const void* CryptoNative_X509ExtensionGetData(const void* ptr)
{ return ptr?&static_cast<const Extension*>(ptr)->data:nullptr; }
int32_t CryptoNative_X509ExtensionGetCritical(const void* ptr)
{ return ptr&&static_cast<const Extension*>(ptr)->critical?1:0; }
void* CryptoNative_CreateMemoryBio(void)
{ return new(std::nothrow) Bio; }
void* CryptoNative_BioNewFile(const char* path,const char* mode)
{
    if(!path||!mode||std::strcmp(mode,"rb"))return nullptr;
    std::unique_ptr<FILE,decltype(&std::fclose)> file(std::fopen(path,"rb"),std::fclose);
    if(!file) return nullptr;
    try {
        std::unique_ptr<Bio> b(new Bio);
        uint8_t data[2048]; size_t n;
        while((n=std::fread(data,1,sizeof(data),file.get()))>0) {
            if(n>kMax-b->data.size()) return nullptr;
            b->data.insert(b->data.end(),data,data+n);
        }
        if(std::ferror(file.get()))return nullptr;
        return b.release();
    } catch (...) {return nullptr;}
}
int32_t CryptoNative_BioDestroy(void* ptr)
{delete as_bio(ptr); return 1;}
int32_t CryptoNative_BioTell(void* ptr)
{return ptr?static_cast<int32_t>(as_bio(ptr)->pos):-1;}
int32_t CryptoNative_BioSeek(void* ptr,int32_t pos)
{
    if(!ptr||pos<0||static_cast<size_t>(pos)>as_bio(ptr)->data.size())return -1;
    as_bio(ptr)->pos=static_cast<size_t>(pos);return 0;
}
int32_t CryptoNative_BioWrite(void* ptr,const void* data,int32_t len)
{
    if(!ptr||len<0||(!data&&len))return -1;
    auto* b=as_bio(ptr);if(static_cast<size_t>(len)>kMax-b->data.size())return -1;
    auto* p=static_cast<const uint8_t*>(data);
    try{if(len)b->data.insert(b->data.end(),p,p+len);return len;}catch(...){return -1;}
}
int32_t CryptoNative_GetMemoryBioSize(void* ptr)
{return ptr?static_cast<int32_t>(as_bio(ptr)->data.size()-as_bio(ptr)->pos):-1;}
int32_t CryptoNative_BioRead(void* ptr,void* dst,int32_t len)
{
    if(!ptr||!dst||len<0)return -1;
    auto* b=as_bio(ptr);
    size_t n=std::min(static_cast<size_t>(len),b->data.size()-b->pos);
    if(n)std::memcpy(dst,b->data.data()+b->pos,n);
    b->pos+=n;
    return static_cast<int32_t>(n);
}
int32_t CryptoNative_BioGets(void* ptr,char* dst,int32_t len)
{
    if(!ptr||!dst||len<=0)return -1;
    auto* b=as_bio(ptr);int32_t n=0;
    while(n<len-1 && b->pos<b->data.size()){char c=static_cast<char>(b->data[b->pos++]);dst[n++]=c;if(c=='\n')break;}
    dst[n]=0;return n;
}
void* CryptoNative_ReadX509AsDerFromBio(void* ptr)
{return read_bio_der(as_bio(ptr));}
void* CryptoNative_PemReadX509FromBio(void* ptr)
{return read_bio_pem(as_bio(ptr));}
void* CryptoNative_PemReadX509FromBioAux(void* ptr)
{return read_bio_pem(as_bio(ptr));}
} // extern C
#endif
