#include <cassert>
#include <cstdio>
#include <cstdint>
#include <cstring>
extern "C" {
void* CryptoNative_EvpAes128Cbc();
void* CryptoNative_EvpAes128Gcm();
void* CryptoNative_EvpAes128Ccm();
void* CryptoNative_EvpCipherCreatePartial(void*);
void* CryptoNative_EvpCipherCreate2(void*,uint8_t*,int32_t,uint8_t*,int32_t);
int32_t CryptoNative_EvpCipherCtxSetPadding(void*,int32_t);
int32_t CryptoNative_EvpCipherSetKeyAndIV(void*,uint8_t*,uint8_t*,int32_t);
int32_t CryptoNative_EvpCipherSetGcmNonceLength(void*,int32_t);
int32_t CryptoNative_EvpCipherSetCcmNonceLength(void*,int32_t);
int32_t CryptoNative_EvpCipherGetGcmTag(void*,uint8_t*,int32_t);
int32_t CryptoNative_EvpCipherSetGcmTag(void*,uint8_t*,int32_t);
int32_t CryptoNative_EvpCipherGetCcmTag(void*,uint8_t*,int32_t);
int32_t CryptoNative_EvpCipherSetCcmTag(void*,uint8_t*,int32_t);
int32_t CryptoNative_EvpCipherUpdate(void*,uint8_t*,int32_t*,uint8_t*,int32_t);
int32_t CryptoNative_EvpCipherFinalEx(void*,uint8_t*,int32_t*);
void CryptoNative_EvpCipherDestroy(void*);
}
int main() {
    uint8_t key[16]={},nonce[12]={},in[17]={},out[17]={},tag[16]={},plain[17]={};
    int32_t n;
    void* c=CryptoNative_EvpCipherCreatePartial(CryptoNative_EvpAes128Gcm());
    assert(c); assert(CryptoNative_EvpCipherSetKeyAndIV(c,key,nullptr,-1)); assert(CryptoNative_EvpCipherSetGcmNonceLength(c,12));
    assert(CryptoNative_EvpCipherSetKeyAndIV(c,nullptr,nonce,1));
    assert(CryptoNative_EvpCipherUpdate(c,out,&n,in,16) && n==16);
    assert(CryptoNative_EvpCipherFinalEx(c,out+16,&n)&&n==0);
    assert(CryptoNative_EvpCipherGetGcmTag(c,tag,16));
    uint8_t expected_cipher[16]={0x03,0x88,0xda,0xce,0x60,0xb6,0xa3,0x92,0xf3,0x28,0xc2,0xb9,0x71,0xb2,0xfe,0x78};
    uint8_t expected_tag[16]={0xab,0x6e,0x47,0xd4,0x2c,0xec,0x13,0xbd,0xf5,0x3a,0x67,0xb2,0x12,0x57,0xbd,0xdf};
    assert(!memcmp(out,expected_cipher,16)); assert(!memcmp(tag,expected_tag,16));
    assert(CryptoNative_EvpCipherSetKeyAndIV(c,nullptr,nonce,0)); assert(CryptoNative_EvpCipherUpdate(c,plain,&n,out,16));
    assert(CryptoNative_EvpCipherSetGcmTag(c,tag,16)); assert(CryptoNative_EvpCipherFinalEx(c,plain+16,&n)); assert(!memcmp(plain,in,16));
    assert(CryptoNative_EvpCipherSetKeyAndIV(c,nullptr,nonce,0)); assert(CryptoNative_EvpCipherUpdate(c,plain,&n,out,16));
    tag[0]^=1; assert(CryptoNative_EvpCipherSetGcmTag(c,tag,16)); assert(!CryptoNative_EvpCipherFinalEx(c,plain+16,&n));
    // Empty GCM is authenticated by final, including AAD with no payload.
    uint8_t ad[3]={1,2,3};
    nonce[0]=1;
    assert(CryptoNative_EvpCipherSetKeyAndIV(c,nullptr,nonce,1));
    assert(CryptoNative_EvpCipherUpdate(c,nullptr,&n,ad,3));
    assert(CryptoNative_EvpCipherUpdate(c,nullptr,&n,nullptr,0));
    assert(CryptoNative_EvpCipherFinalEx(c,nullptr,&n));
    assert(CryptoNative_EvpCipherGetGcmTag(c,tag,16));
    assert(CryptoNative_EvpCipherSetKeyAndIV(c,nullptr,nonce,0));
    assert(CryptoNative_EvpCipherUpdate(c,nullptr,&n,ad,3));
    assert(CryptoNative_EvpCipherUpdate(c,nullptr,&n,nullptr,0));
    assert(CryptoNative_EvpCipherSetGcmTag(c,tag,16));
    assert(CryptoNative_EvpCipherFinalEx(c,nullptr,&n));
    assert(CryptoNative_EvpCipherSetKeyAndIV(c,nullptr,nonce,0)); ad[0]^=1;
    assert(CryptoNative_EvpCipherUpdate(c,nullptr,&n,ad,3)); ad[0]^=1;
    assert(CryptoNative_EvpCipherUpdate(c,nullptr,&n,nullptr,0));
    assert(CryptoNative_EvpCipherSetGcmTag(c,tag,16));
    assert(!CryptoNative_EvpCipherFinalEx(c,nullptr,&n));
    CryptoNative_EvpCipherDestroy(c);
    nonce[0]=2;
    auto ccm=[&](int enc){
        void* c=CryptoNative_EvpCipherCreatePartial(CryptoNative_EvpAes128Ccm()); assert(c);
        assert(CryptoNative_EvpCipherSetCcmNonceLength(c,12)); assert(CryptoNative_EvpCipherSetCcmTag(c,enc?nullptr:tag,8));
        assert(CryptoNative_EvpCipherSetKeyAndIV(c,key,nonce,enc));
        return c;
    };
    c=ccm(1); assert(CryptoNative_EvpCipherUpdate(c,nullptr,&n,nullptr,17)); assert(CryptoNative_EvpCipherUpdate(c,nullptr,&n,ad,3));
    assert(CryptoNative_EvpCipherUpdate(c,out,&n,in,17)&&n==17); assert(CryptoNative_EvpCipherFinalEx(c,out+17,&n));
    assert(CryptoNative_EvpCipherGetCcmTag(c,tag,8)); CryptoNative_EvpCipherDestroy(c);
    c=ccm(0); assert(CryptoNative_EvpCipherUpdate(c,nullptr,&n,nullptr,17)); assert(CryptoNative_EvpCipherUpdate(c,nullptr,&n,ad,3));
    assert(CryptoNative_EvpCipherUpdate(c,plain,&n,out,17)&&n==17); assert(!memcmp(in,plain,17)); CryptoNative_EvpCipherDestroy(c);
    c=ccm(0); assert(CryptoNative_EvpCipherUpdate(c,nullptr,&n,nullptr,17)); ad[0]^=1; assert(CryptoNative_EvpCipherUpdate(c,nullptr,&n,ad,3)); assert(!CryptoNative_EvpCipherUpdate(c,plain,&n,out,17)); CryptoNative_EvpCipherDestroy(c);
    c=ccm(0); assert(!CryptoNative_EvpCipherUpdate(c,nullptr,&n,nullptr,0)); CryptoNative_EvpCipherDestroy(c);
    // A non-null zero-sized buffer is distinguishable from SetInputLength.
    nonce[0]=3;
    uint8_t empty=0;
    c=ccm(1); assert(CryptoNative_EvpCipherUpdate(c,&empty,&n,&empty,0)&&n==0);
    assert(CryptoNative_EvpCipherFinalEx(c,nullptr,&n)); assert(CryptoNative_EvpCipherGetCcmTag(c,tag,8));
    CryptoNative_EvpCipherDestroy(c);
    c=ccm(0); assert(CryptoNative_EvpCipherUpdate(c,&empty,&n,&empty,0)&&n==0); CryptoNative_EvpCipherDestroy(c);
    tag[0]^=1; c=ccm(0); assert(!CryptoNative_EvpCipherUpdate(c,&empty,&n,&empty,0)); CryptoNative_EvpCipherDestroy(c);
    puts("native AESGCM + AESCCM positive/tamper/fail-closed PASS");
}
