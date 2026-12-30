// Standalone X509 PAL probe. Generate public fixture with run-linux.sh,
// or use an independent equivalent RSA 2048 self-signed cert. No trust assertion.
#include <mbedtls/sha256.h>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <fstream>
#include <iterator>
#include <vector>
#include <string>
#include <stdexcept>
extern "C" {
void* CryptoNative_DecodeX509(const uint8_t*,int32_t);
void CryptoNative_X509Destroy(void*);
void* CryptoNative_X509UpRef(void*);
int32_t CryptoNative_X509CheckPurpose(void*,int32_t,int32_t);
int32_t CryptoNative_GetX509DerSize(void*);
int32_t CryptoNative_EncodeX509(void*,uint8_t*);
int32_t CryptoNative_GetX509Version(void*);
int32_t CryptoNative_GetX509Thumbprint(void*,uint8_t*,int32_t);
const void* CryptoNative_GetX509PublicKeyAlgorithm(void*);
const void* CryptoNative_GetX509SignatureAlgorithm(void*);
int32_t CryptoNative_ObjObj2Txt(char*,int32_t,const void*);
int32_t CryptoNative_GetX509PublicKeyParameterBytes(void*,uint8_t*,int32_t);
const void* CryptoNative_GetX509NotBefore(void*);
const void* CryptoNative_GetX509NotAfter(void*);
int32_t CryptoNative_GetAsn1StringBytes(const void*,uint8_t*,int32_t);
const void* CryptoNative_X509GetIssuerName(void*);
const void* CryptoNative_X509GetSubjectName(void*);
int32_t CryptoNative_GetX509NameRawBytes(const void*,uint8_t*,int32_t);
const void* CryptoNative_X509GetSerialNumber(void*);
int32_t CryptoNative_GetAsn1IntegerDerSize(const void*);
int32_t CryptoNative_EncodeAsn1Integer(const void*,uint8_t*);
int32_t CryptoNative_X509GetExtCount(void*);
const void* CryptoNative_X509GetExt(void*,int32_t);
const void* CryptoNative_X509ExtensionGetOid(const void*);
const void* CryptoNative_X509ExtensionGetData(const void*);
int32_t CryptoNative_X509ExtensionGetCritical(const void*);
void* CryptoNative_GetX509EvpPublicKey(void*);
int32_t CryptoNative_EvpPKeyBits(void*);
void CryptoNative_EvpPkeyDestroy(void*);
void* CryptoNative_CreateMemoryBio();
int32_t CryptoNative_BioWrite(void*,const void*,int32_t);
int32_t CryptoNative_BioRead(void*,void*,int32_t);
int32_t CryptoNative_GetMemoryBioSize(void*);
int32_t CryptoNative_BioTell(void*);
int32_t CryptoNative_BioSeek(void*,int32_t);
int32_t CryptoNative_BioDestroy(void*);
void* CryptoNative_PemReadX509FromBioAux(void*);
}
static int checks=0;
static void check(bool b,const char* s) {
    if(!b)throw std::runtime_error(s);
    ++checks;std::printf("PASS %s\n",s);
}
static std::vector<uint8_t> read(const char* p) {
    std::ifstream f(p,std::ios::binary);
    if(!f)throw std::runtime_error("fixture unavailable");
    return std::vector<uint8_t>(std::istreambuf_iterator<char>(f),{});
}
static std::string oid(const void* p) {
    char s[128]={};
    int n=CryptoNative_ObjObj2Txt(s,sizeof(s),p);
    return n>0&&n<(int)sizeof(s)?s:"";
}
int main(int argc,char** argv) {
    try {
        if(argc!=3)throw std::runtime_error("usage: native-probe cert.der cert.pem");
        auto der=read(argv[1]); auto pem=read(argv[2]); int len=(int)der.size();
        auto* x=CryptoNative_DecodeX509(der.data(),len);
        check(x!=nullptr,"valid DER");
        check(CryptoNative_X509CheckPurpose(x,-1,0)==1,"initialization only");
        check(CryptoNative_X509CheckPurpose(x,1,0)==0,"unsupported purpose fails closed");
        check(CryptoNative_DecodeX509(der.data(),len-1)==nullptr,"truncated DER rejected");
        check(CryptoNative_DecodeX509(nullptr,len)==nullptr,"null DER rejected");
        auto trailing=der;trailing.push_back(0);
        check(CryptoNative_DecodeX509(trailing.data(),(int)trailing.size())==nullptr,"trailing DER rejected");
        std::vector<uint8_t> out(der.size());
        check(CryptoNative_GetX509DerSize(x)==len&&CryptoNative_EncodeX509(x,out.data())==len&&out==der,"DER roundtrip");
        check(CryptoNative_GetX509Version(x)==2,"version 3");
        uint8_t fp[20];
        check(CryptoNative_GetX509Thumbprint(x,nullptr,0)==-20&&CryptoNative_GetX509Thumbprint(x,fp,20)==1,"thumbprint query/read");
        check(oid(CryptoNative_GetX509PublicKeyAlgorithm(x))=="1.2.840.113549.1.1.1","RSA OID");
        check(oid(CryptoNative_GetX509SignatureAlgorithm(x))=="1.2.840.113549.1.1.11","SHA256-RSA OID");
        uint8_t p[2];
        check(CryptoNative_GetX509PublicKeyParameterBytes(x,p,2)==1&&p[0]==5&&p[1]==0,"RSA params DER");
        uint8_t serial[6]={};
        auto s=CryptoNative_X509GetSerialNumber(x);
        check(CryptoNative_GetAsn1IntegerDerSize(s)==6&&CryptoNative_EncodeAsn1Integer(s,serial)==6&&serial[0]==2&&serial[1]==4&&serial[2]==0x12&&serial[5]==0x78,"serial DER");
        check(CryptoNative_GetAsn1StringBytes(CryptoNative_GetX509NotBefore(x),nullptr,0)==-13&&CryptoNative_GetAsn1StringBytes(CryptoNative_GetX509NotAfter(x),nullptr,0)==-13,"UTC time fields");
        auto i=CryptoNative_X509GetIssuerName(x);
        auto j=CryptoNative_X509GetSubjectName(x);
        int ni=-CryptoNative_GetX509NameRawBytes(i,nullptr,0);
        int nj=-CryptoNative_GetX509NameRawBytes(j,nullptr,0);
        std::vector<uint8_t> issuer(ni),subject(nj);
        check(ni>0&&ni==nj&&CryptoNative_GetX509NameRawBytes(i,issuer.data(),ni)==1&&CryptoNative_GetX509NameRawBytes(j,subject.data(),nj)==1&&issuer==subject,"issuer and subject DER");
        bool basic=false;
        for(int k=0;k<CryptoNative_X509GetExtCount(x);++k){
            auto ext=CryptoNative_X509GetExt(x,k);
            if(oid(CryptoNative_X509ExtensionGetOid(ext))=="2.5.29.19")
                basic=CryptoNative_X509ExtensionGetCritical(ext)&&CryptoNative_GetAsn1StringBytes(CryptoNative_X509ExtensionGetData(ext),nullptr,0)<0;
        }
        check(basic,"critical BasicConstraints extension");
        check(CryptoNative_X509GetExt(x,-1)==nullptr&&CryptoNative_X509GetExt(x,9999)==nullptr,"extension index bounds");
        auto* key=CryptoNative_GetX509EvpPublicKey(x);
        check(key&&CryptoNative_EvpPKeyBits(key)==2048,"extract independently owned RSA public key");
        auto* dup=CryptoNative_X509UpRef(x);
        check(dup==x,"reference increment");
        CryptoNative_X509Destroy(x);
        check(CryptoNative_GetX509DerSize(dup)==len,"duplicate survives original disposal");
        CryptoNative_X509Destroy(dup);
        check(CryptoNative_EvpPKeyBits(key)==2048,"public key survives certificate disposal");
        CryptoNative_EvpPkeyDestroy(key);
        void* bio=CryptoNative_CreateMemoryBio();
        check(bio&&CryptoNative_BioWrite(bio,pem.data(),(int)pem.size())==(int)pem.size(),"memory BIO write");
        check(CryptoNative_BioSeek(bio,-1)==-1&&CryptoNative_BioSeek(bio,(int)pem.size()+1)==-1,"BIO seek bounds");
        x=CryptoNative_PemReadX509FromBioAux(bio);
        check(x&&CryptoNative_GetX509DerSize(x)==len,"PEM read");
        check(CryptoNative_BioSeek(bio,0)==0&&CryptoNative_BioTell(bio)==0&&CryptoNative_GetMemoryBioSize(bio)==(int)pem.size(),"BIO rewind");
        char first=0;
        check(CryptoNative_BioRead(bio,&first,1)==1&&first=='-',"BIO read");
        CryptoNative_BioDestroy(bio);
        check(CryptoNative_GetX509DerSize(x)==len,"PEM certificate survives BIO disposal");
        CryptoNative_X509Destroy(x);
        std::printf("Native X509: %d checks\n",checks);
        return 0;
    }catch(const std::exception& e){std::fprintf(stderr,"%s\n",e.what());return 1;}
}
