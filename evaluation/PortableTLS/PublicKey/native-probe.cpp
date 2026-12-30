// Native boundary smoke. Uses the actual portable adapter and Mbed TLS, with
// system entropy (getrandom) in place of the runtime's existing entropy shim.
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <vector>
#include <sys/random.h>
#include <cerrno>
extern "C" {
int32_t CryptoNative_GetRandomBytes(uint8_t* dst, int32_t n)
{
    while (n > 0) {
        ssize_t got = getrandom(dst, static_cast<size_t>(n), 0);
        if (got < 0 && errno == EINTR) continue;
        if (got <= 0) return 0;
        dst += got; n -= got;
    }
    return 1;
}
void* CryptoNative_RsaGenerateKey(int32_t bits);
void CryptoNative_EvpPkeyDestroy(void*);
int32_t CryptoNative_EvpPKeyBits(void*);
int32_t CryptoNative_EvpPKeyType(void*);
int32_t CryptoNative_EvpPKeyFamily(const void*);
int32_t CryptoNative_UpRefEvpPkey(void*);
int32_t CryptoNative_GetPkcs8PrivateKeySize(void*,int32_t*);
int32_t CryptoNative_EncodePkcs8PrivateKey(void*,uint8_t*);
int32_t CryptoNative_GetSubjectPublicKeyInfoSize(void*);
int32_t CryptoNative_EncodeSubjectPublicKeyInfo(void*,uint8_t*);
void* CryptoNative_DecodePkcs8PrivateKey(const uint8_t*,int32_t,int32_t);
void* CryptoNative_DecodeSubjectPublicKeyInfo(const uint8_t*,int32_t,int32_t);
int32_t CryptoNative_RsaSignHash(void*,void*,int32_t,const void*,const uint8_t*,int32_t,uint8_t*,int32_t);
int32_t CryptoNative_RsaVerifyHash(void*,void*,int32_t,const void*,const uint8_t*,int32_t,const uint8_t*,int32_t);
int32_t CryptoNative_RsaEncrypt(void*,void*,const uint8_t*,int32_t,int32_t,const void*,uint8_t*,int32_t);
int32_t CryptoNative_RsaDecrypt(void*,void*,const uint8_t*,int32_t,int32_t,const void*,uint8_t*,int32_t);
}
static void ok(bool pass,const char* desc) { if(!pass) { std::fprintf(stderr,"FAIL: %s\n",desc); std::exit(2); } std::printf("PASS: %s\n",desc); }
int main()
{
    void* k = CryptoNative_RsaGenerateKey(2048);
    ok(k && CryptoNative_EvpPKeyType(k)==6 && CryptoNative_EvpPKeyFamily(k)==1 && CryptoNative_EvpPKeyBits(k)==2048, "RSA generation and identity");
    ok(CryptoNative_UpRefEvpPkey(k)==1, "upref"); CryptoNative_EvpPkeyDestroy(k);
    int32_t p8size=0;
    ok(CryptoNative_GetPkcs8PrivateKeySize(k,&p8size)==1 && p8size>0, "PKCS8 size");
    std::vector<uint8_t> p8(p8size);
    ok(CryptoNative_EncodePkcs8PrivateKey(k,p8.data())==p8size,"PKCS8 export");
    int32_t spkisize=CryptoNative_GetSubjectPublicKeyInfoSize(k);
    ok(spkisize>0,"SPKI size"); std::vector<uint8_t> spki(spkisize);
    ok(CryptoNative_EncodeSubjectPublicKeyInfo(k,spki.data())==spkisize,"SPKI export");
    void* priv=CryptoNative_DecodePkcs8PrivateKey(p8.data(),p8size,6);
    void* pub=CryptoNative_DecodeSubjectPublicKeyInfo(spki.data(),spkisize,6);
    ok(priv && pub,"key import");
    ok(!CryptoNative_DecodeSubjectPublicKeyInfo(spki.data(),spkisize,408),"reject mismatched algorithm");
    ok(CryptoNative_GetPkcs8PrivateKeySize(pub,&p8size)==-2,"reject exporting absent private key");
    int32_t sha256=3; uint8_t hash[32]={7},sig[256],encrypted[256],decrypted[256],msg[]={1,2,3,4};
    for(int32_t pad=0;pad<=1;++pad) {
        ok(CryptoNative_RsaSignHash(priv,nullptr,pad,&sha256,hash,32,sig,256)==256,"sign hash");
        ok(CryptoNative_RsaVerifyHash(pub,nullptr,pad,&sha256,hash,32,sig,256)==1,"verify hash");
        sig[3]^=1;
        ok(CryptoNative_RsaVerifyHash(pub,nullptr,pad,&sha256,hash,32,sig,256)==0,"reject modified signature");
        ok(CryptoNative_RsaVerifyHash(pub,nullptr,pad,&sha256,hash,32,sig,255)==0,"reject truncated signature");
        ok(CryptoNative_RsaEncrypt(pub,nullptr,msg,4,pad,&sha256,encrypted,256)==256,"encrypt");
        ok(CryptoNative_RsaDecrypt(priv,nullptr,encrypted,256,pad,&sha256,decrypted,256)==4 && std::memcmp(decrypted,msg,4)==0,"decrypt");
    }
    ok(CryptoNative_RsaSignHash(pub,nullptr,0,&sha256,hash,32,sig,256)==-1,"reject public-only sign");
    ok(CryptoNative_RsaDecrypt(pub,nullptr,encrypted,256,1,&sha256,decrypted,256)==-1,"reject public-only decrypt");
    ok(CryptoNative_RsaEncrypt(pub,nullptr,msg,4,1,&sha256,encrypted,255)==-1,"reject undersized destination");
    CryptoNative_EvpPkeyDestroy(pub); CryptoNative_EvpPkeyDestroy(priv); CryptoNative_EvpPkeyDestroy(k);
}
