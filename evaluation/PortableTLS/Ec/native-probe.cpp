#include <cstdio>
#include <cstdlib>
#include <cstdint>
#include <cstring>
#include <cerrno>
#include <sys/random.h>
#include <vector>
extern "C" {
int32_t CryptoNative_GetRandomBytes(uint8_t* dst,int32_t n) { while(n) { ssize_t got=getrandom(dst,n,0); if(got<0&&errno==EINTR)continue; if(got<=0)return 0; dst+=got;n-=got;} return 1; }
void CryptoNative_EvpPkeyDestroy(void*);
int32_t CryptoNative_EvpPKeyGenerateByEcCurveOid(void**,const char*,int32_t*);
int32_t CryptoNative_EvpPKeyCreateByEcParameters(void**,const char*,const uint8_t*,int32_t,const uint8_t*,int32_t,const uint8_t*,int32_t,int32_t*);
int32_t CryptoNative_EvpPKeyGetEcKeyParameters(void*,int32_t,void**,int32_t*,void**,int32_t*,void**,int32_t*);
int32_t CryptoNative_BigNumToBinary(const void*,uint8_t*);
void CryptoNative_BigNumDestroy(void*);
int32_t CryptoNative_EcDsaSignHash(void*,void*,const uint8_t*,int32_t,uint8_t*,int32_t);
int32_t CryptoNative_EcDsaVerifyHash(void*,void*,const uint8_t*,int32_t,const uint8_t*,int32_t);
int32_t CryptoNative_EvpPKeyDeriveSecretAgreement(void*,void*,void*,uint8_t*,uint32_t);
int32_t CryptoNative_GetSubjectPublicKeyInfoSize(void*);
int32_t CryptoNative_EncodeSubjectPublicKeyInfo(void*,uint8_t*);
int32_t CryptoNative_GetPkcs8PrivateKeySize(void*,int32_t*);
int32_t CryptoNative_EncodePkcs8PrivateKey(void*,uint8_t*);
void* CryptoNative_DecodePkcs8PrivateKey(const uint8_t*,int32_t,int32_t);
void* CryptoNative_DecodeSubjectPublicKeyInfo(const uint8_t*,int32_t,int32_t);
}
static void ok(bool pass,const char* desc) { if(!pass) { std::fprintf(stderr,"FAIL: %s\n",desc); std::exit(2); } std::printf("PASS: %s\n",desc); }
int main() {
 for(const char* curve:{"nistP256","nistP384","nistP521"}) {
  void *a=nullptr,*b=nullptr; int32_t bits=0;
  ok(CryptoNative_EvpPKeyGenerateByEcCurveOid(&a,curve,&bits)==1,"EC key generation");
  ok(CryptoNative_EvpPKeyGenerateByEcCurveOid(&b,curve,nullptr)==1,"EC second key");
  int32_t p8size=0;
  ok(CryptoNative_GetPkcs8PrivateKeySize(a,&p8size)==1 && p8size>0,"EC PKCS8 size");
  std::vector<uint8_t> p8(p8size); ok(CryptoNative_EncodePkcs8PrivateKey(a,p8.data())==p8size,"EC PKCS8 export");
  int32_t pubsize=CryptoNative_GetSubjectPublicKeyInfoSize(a); ok(pubsize>0,"EC SPKI size");
  std::vector<uint8_t> spki(pubsize); ok(CryptoNative_EncodeSubjectPublicKeyInfo(a,spki.data())==pubsize,"EC SPKI export");
  void* priv=CryptoNative_DecodePkcs8PrivateKey(p8.data(),p8size,408); void* pub=CryptoNative_DecodeSubjectPublicKeyInfo(spki.data(),pubsize,408);
  ok(priv && pub,"EC DER roundtrip");
  void *x=nullptr,*y=nullptr,*d=nullptr; int32_t xn=0,yn=0,dn=0;
  ok(CryptoNative_EvpPKeyGetEcKeyParameters(priv,1,&x,&xn,&y,&yn,&d,&dn)==1,"EC export parameters");
  std::vector<uint8_t> xb(xn),yb(yn),db(dn); ok(CryptoNative_BigNumToBinary(x,xb.data())==xn&&CryptoNative_BigNumToBinary(y,yb.data())==yn&&CryptoNative_BigNumToBinary(d,db.data())==dn,"EC parameter binary export");
  CryptoNative_BigNumDestroy(x); CryptoNative_BigNumDestroy(y); CryptoNative_BigNumDestroy(d);
  void* imported=nullptr;
  ok(CryptoNative_EvpPKeyCreateByEcParameters(&imported,curve,xb.data(),xn,yb.data(),yn,db.data(),dn,nullptr)==1,"EC parameter import");
  uint8_t hash[32]={3},sig[256],sa[128],sb[128];
  int32_t siglen=CryptoNative_EcDsaSignHash(imported,nullptr,hash,32,sig,256); ok(siglen>0,"ECDSA sign");
  ok(CryptoNative_EcDsaVerifyHash(pub,nullptr,hash,32,sig,siglen)==1,"ECDSA verify");
  hash[2]^=1; ok(CryptoNative_EcDsaVerifyHash(pub,nullptr,hash,32,sig,siglen)==0,"ECDSA tamper reject");
  int bytes=(bits+7)/8;
  ok(CryptoNative_EvpPKeyDeriveSecretAgreement(a,nullptr,b,sa,sizeof(sa))==bytes&&CryptoNative_EvpPKeyDeriveSecretAgreement(b,nullptr,pub,sb,sizeof(sb))==bytes&&std::memcmp(sa,sb,bytes)==0,"ECDH raw shared secret");
  ok(CryptoNative_EcDsaSignHash(pub,nullptr,hash,32,sig,256)==-1,"ECDSA public-only signing reject");
  db.back()^=1; void* mismatch=nullptr;
  ok(CryptoNative_EvpPKeyCreateByEcParameters(&mismatch,curve,xb.data(),xn,yb.data(),yn,db.data(),dn,nullptr)==0 && !mismatch,"reject inconsistent EC private/public point");
  CryptoNative_EvpPkeyDestroy(a); CryptoNative_EvpPkeyDestroy(b);CryptoNative_EvpPkeyDestroy(priv);CryptoNative_EvpPkeyDestroy(pub);CryptoNative_EvpPkeyDestroy(imported);
 }
}
