// Portable .NET OpenSSL PAL AES/AEAD adapter. Crypto operations are provided
// by vendored Mbed TLS; the opaque selectors/contexts translate the original
// .NET 11 BCL's EVP-shaped protocol. The managed BasicSymmetricCipher performs
// block padding itself and explicitly configures the native EVP context with
// padding disabled. Unsupported native padding or custom-IV key wrapping
// fails closed, rather than silently changing the requested algorithm.
//
// ABI source: dotnet/runtime v11.0.1 pal_evp_cipher.h, pal_evp_cipher.c and
// AesImplementation.OpenSsl.cs / AesGcm.OpenSsl.cs / AesCcm.OpenSsl.cs.
#if defined(DN2CPP_CRYPTO_BACKEND_PORTABLE)
#include <mbedtls/aes.h>
#include <mbedtls/gcm.h>
#include <mbedtls/ccm.h>
#include <mbedtls/nist_kw.h>
#include <mbedtls/chachapoly.h>
extern "C" {
#include <mbedtls/constant_time.h>
}
#include <mbedtls/platform_util.h>

#include <cstdint>
#include <cstring>
#include <climits>
#include <new>
#include <vector>

namespace {
enum class Mode { ECB, CBC, CFB8, CFB128, GCM, CCM, KW, KWP, ChaChaPoly };
struct CipherType { Mode mode; unsigned bits; };
const CipherType kTypes[][8] = {
    {{Mode::ECB,128},{Mode::CBC,128},{Mode::CFB8,128},{Mode::CFB128,128},
     {Mode::GCM,128},{Mode::CCM,128},{Mode::KW,128},{Mode::KWP,128}},
    {{Mode::ECB,192},{Mode::CBC,192},{Mode::CFB8,192},{Mode::CFB128,192},
     {Mode::GCM,192},{Mode::CCM,192},{Mode::KW,192},{Mode::KWP,192}},
    {{Mode::ECB,256},{Mode::CBC,256},{Mode::CFB8,256},{Mode::CFB128,256},
     {Mode::GCM,256},{Mode::CCM,256},{Mode::KW,256},{Mode::KWP,256}}
};
const CipherType kChaCha = {Mode::ChaChaPoly,256};
void* selector(unsigned row, unsigned col) {
    return const_cast<CipherType*>(&kTypes[row][col]);
}
const CipherType* checked_type(void* p) {
    for (unsigned i=0;i<3;++i) for(unsigned j=0;j<8;++j)
        if (p == &kTypes[i][j]) return &kTypes[i][j];
    return p == &kChaCha ? &kChaCha : nullptr;
}
bool is_block(Mode mode) {
    return mode == Mode::ECB || mode == Mode::CBC || mode == Mode::CFB8 || mode == Mode::CFB128;
}
bool is_wrap(Mode mode) { return mode == Mode::KW || mode == Mode::KWP; }
bool valid_ccm_tag(int32_t n) { return n >= 4 && n <= 16 && n % 2 == 0; }

struct Scratch {
    // Input copied only when the underlying primitive requires nonoverlapping
    // buffers. Wipe it on all return paths, including exceptions.
    std::vector<uint8_t> bytes;
    ~Scratch() { if (!bytes.empty()) mbedtls_platform_zeroize(bytes.data(), bytes.size()); }
    bool copy(const uint8_t* source, size_t n) {
        try { bytes.assign(source, source+n); return true; }
        catch (...) { return false; }
    }
};
bool overlaps(const uint8_t* in, size_t ins, const uint8_t* out, size_t outs) {
    if (!ins || !outs) return false;
    // uintptr_t comparisons avoid undefined relational operations on unrelated
    // objects and subtraction avoids address+length overflow.
    const uintptr_t a = reinterpret_cast<uintptr_t>(in), b = reinterpret_cast<uintptr_t>(out);
    return a <= b ? b-a < ins : a-b < outs;
}
struct Context {
    const CipherType* type;
    mbedtls_aes_context aes;
    mbedtls_gcm_context gcm;
    mbedtls_ccm_context ccm;
    mbedtls_nist_kw_context kw;
    mbedtls_chachapoly_context chacha;
    uint8_t key[32] = {};
    uint8_t iv[16] = {};
    uint8_t working_iv[16] = {};
    uint8_t tag[16] = {};
    uint8_t expected_tag[16] = {};
    size_t iv_len = 16;
    size_t offset = 0;
    size_t tag_len = 0;
    size_t ccm_expected_len = 0;
    std::vector<uint8_t> ccm_ad;
    bool has_key = false;
    bool has_iv = false;
    bool has_tag = false;
    bool expected_length = false;
    bool ready = false;
    bool finished = false;
    bool failed = false;
    bool padding = true;
    int32_t encrypt = 0;

    explicit Context(const CipherType* t) : type(t) {
        mbedtls_aes_init(&aes); mbedtls_gcm_init(&gcm); mbedtls_ccm_init(&ccm);
        mbedtls_nist_kw_init(&kw); mbedtls_chachapoly_init(&chacha);
        switch (type->mode) {
            case Mode::ECB: case Mode::KW: case Mode::KWP: iv_len=0; has_iv=true; break;
            case Mode::GCM: case Mode::CCM: case Mode::ChaChaPoly: iv_len=12; break;
            default: break;
        }
    }
    ~Context() {
        mbedtls_aes_free(&aes); mbedtls_gcm_free(&gcm); mbedtls_ccm_free(&ccm);
        mbedtls_nist_kw_free(&kw); mbedtls_chachapoly_free(&chacha);
        mbedtls_platform_zeroize(key,sizeof key); mbedtls_platform_zeroize(iv,sizeof iv);
        mbedtls_platform_zeroize(working_iv,sizeof working_iv); mbedtls_platform_zeroize(tag,sizeof tag);
        mbedtls_platform_zeroize(expected_tag,sizeof expected_tag);
        if(!ccm_ad.empty()) mbedtls_platform_zeroize(ccm_ad.data(),ccm_ad.size());
    }
    Context(const Context&) = delete;
    Context& operator=(const Context&) = delete;

    bool restart() {
        ready=false; finished=false; failed=false; offset=0;
        expected_length=false; ccm_expected_len=0;
        if(!ccm_ad.empty()) { mbedtls_platform_zeroize(ccm_ad.data(),ccm_ad.size()); ccm_ad.clear(); }
        mbedtls_platform_zeroize(tag,sizeof tag);
        // CCM configures its expected tag before key/nonce. GCM and ChaCha
        // set it after update; do not carry it into the next operation.
        if(type->mode != Mode::CCM) {
            has_tag=false; tag_len=0; mbedtls_platform_zeroize(expected_tag,sizeof expected_tag);
        }
        if(!has_key || !has_iv) return true; // valid partial initialization
        int ret=0;
        switch(type->mode) {
            case Mode::ECB: case Mode::CBC:
                ret=encrypt ? mbedtls_aes_setkey_enc(&aes,key,type->bits)
                            : mbedtls_aes_setkey_dec(&aes,key,type->bits);
                break;
            case Mode::CFB8: case Mode::CFB128:
                ret=mbedtls_aes_setkey_enc(&aes,key,type->bits); // both directions
                break;
            case Mode::GCM:
                ret=mbedtls_gcm_setkey(&gcm,MBEDTLS_CIPHER_ID_AES,key,type->bits);
                if(!ret) ret=mbedtls_gcm_starts(&gcm,encrypt?MBEDTLS_GCM_ENCRYPT:MBEDTLS_GCM_DECRYPT,iv,iv_len);
                break;
            case Mode::CCM:
                ret=mbedtls_ccm_setkey(&ccm,MBEDTLS_CIPHER_ID_AES,key,type->bits);
                break;
            case Mode::KW: case Mode::KWP:
                ret=mbedtls_nist_kw_setkey(&kw,MBEDTLS_CIPHER_ID_AES,key,type->bits,encrypt);
                break;
            case Mode::ChaChaPoly:
                ret=mbedtls_chachapoly_setkey(&chacha,key);
                if(!ret) ret=mbedtls_chachapoly_starts(&chacha,iv,encrypt?MBEDTLS_CHACHAPOLY_ENCRYPT:MBEDTLS_CHACHAPOLY_DECRYPT);
                break;
        }
        std::memcpy(working_iv,iv,sizeof iv);
        ready=ret==0; failed=!ready;
        return ready;
    }
    bool set_key_iv(const uint8_t* new_key, const uint8_t* new_iv, int32_t enc) {
        if(enc < -1 || enc > 1) return false;
        if(enc != -1) encrypt=enc;
        if(new_key) { std::memcpy(key,new_key,type->bits/8); has_key=true; }
        if(new_iv && type->mode!=Mode::ECB) {
            if(!iv_len) return false; // only default IV for key wrapping
            std::memcpy(iv,new_iv,iv_len); has_iv=true;
        }
        return restart();
    }
    bool set_nonce_length(int32_t n, Mode mode) {
        if(type->mode!=mode) return false;
        if(mode==Mode::GCM ? n!=12 : n<7 || n>13) return false;
        iv_len=static_cast<size_t>(n); has_iv=false; ready=false;
        return true;
    }
    bool set_tag(const uint8_t* t, int32_t n, Mode mode) {
        if(type->mode!=mode || failed || finished) return false;
        if(mode==Mode::CCM) {
            if(!valid_ccm_tag(n)) return false;
            // NULL sets the requested tag length for CCM encryption.
        } else if (!t || encrypt ||
                   (mode==Mode::GCM ? n<12 || n>16 : n!=16)) return false;
        tag_len=static_cast<size_t>(n); has_tag=t != nullptr;
        if(t) std::memcpy(expected_tag,t,tag_len);
        return true;
    }
    bool get_tag(uint8_t* t,int32_t n,Mode mode) {
        if(type->mode!=mode || !encrypt || !finished || failed || !t) return false;
        if(mode==Mode::GCM ? n<12 || n>16 : mode==Mode::CCM ? n!=static_cast<int32_t>(tag_len) : n!=16) return false;
        std::memcpy(t,tag,static_cast<size_t>(n)); return true;
    }

    bool update(uint8_t* out, int32_t* outl, const uint8_t* in, int32_t inl) {
        if(!outl) return false;
        *outl=0;
        if(!ready || failed || finished || inl<0) return false;
        const size_t n=static_cast<size_t>(inl);
        uint8_t dummy_in=0, dummy_out=0;
        // The AEAD EVP convention: NULL output is AAD, except CCM NULL
        // input/output denotes an input-length announcement. The BCL may
        // also pass null/null for default empty spans. An initial null/null
        // zero-length decrypt is ambiguous and MUST fail closed: returning
        // success here would permit Decrypt to return without authentication.
        // For a subsequent empty payload after an unambiguous announcement,
        // fall through and verify the tag against the accumulated AAD.
        if(type->mode==Mode::CCM && !out && !in) {
            if(!expected_length) {
                if(!encrypt && n==0) { failed=true; return false; }
                expected_length=true; ccm_expected_len=n; return true;
            }
            if(n!=0 || ccm_expected_len!=0) return false;
        }
        if(!in && n) return false;
        if(!out && n) {
            int result=0;
            switch(type->mode) {
                case Mode::GCM: result=mbedtls_gcm_update_ad(&gcm,in,n); break;
                case Mode::ChaChaPoly: result=mbedtls_chachapoly_update_aad(&chacha,in,n); break;
                case Mode::CCM:
                    if(!expected_length) return false;
                    try { ccm_ad.insert(ccm_ad.end(),in,in+n); }
                    catch(...) { failed=true; return false; }
                    break;
                default: return false;
            }
            if(result) failed=true;
            return !failed;
        }
        if(!in) in=&dummy_in;
        if(!out) out=&dummy_out;
        const Mode mode=type->mode;
        if(is_block(mode) && padding) return false; // BCL owns padding
        if((mode==Mode::ECB || mode==Mode::CBC) && n%16) return false;
        size_t output_capacity=n;
        if(is_wrap(mode) && encrypt) {
            if(n>static_cast<size_t>(INT32_MAX)-16) return false;
            // BCL passes a buffer of at least source length + 16.
            output_capacity=n+16;
        }
        Scratch temp;
        // KW does not promise in-place behavior. Other primitives permit
        // exact in-place operation; conservatively copy partial overlaps.
        if(overlaps(in,n,out,output_capacity) && (in!=out || is_wrap(mode))) {
            if(!temp.copy(in,n)) { failed=true; return false; }
            in=temp.bytes.data();
        }
        int result=0;
        size_t written=n;
        switch(mode) {
            case Mode::ECB:
                for(size_t i=0;i<n && result==0;i+=16)
                    result=mbedtls_aes_crypt_ecb(&aes,encrypt?MBEDTLS_AES_ENCRYPT:MBEDTLS_AES_DECRYPT,in+i,out+i);
                break;
            case Mode::CBC:
                result=mbedtls_aes_crypt_cbc(&aes,encrypt?MBEDTLS_AES_ENCRYPT:MBEDTLS_AES_DECRYPT,n,working_iv,in,out); break;
            case Mode::CFB8:
                result=mbedtls_aes_crypt_cfb8(&aes,encrypt?MBEDTLS_AES_ENCRYPT:MBEDTLS_AES_DECRYPT,n,working_iv,in,out); break;
            case Mode::CFB128:
                result=mbedtls_aes_crypt_cfb128(&aes,encrypt?MBEDTLS_AES_ENCRYPT:MBEDTLS_AES_DECRYPT,n,&offset,working_iv,in,out); break;
            case Mode::GCM:
                result=mbedtls_gcm_update(&gcm,in,n,out,n,&written); break;
            case Mode::ChaChaPoly:
                result=mbedtls_chachapoly_update(&chacha,n,in,out); break;
            case Mode::CCM: {
                if(!tag_len || (!encrypt && !has_tag) || (expected_length && ccm_expected_len!=n)) return false;
                const uint8_t* ad=ccm_ad.empty()?&dummy_in:ccm_ad.data();
                if(encrypt)
                    result=mbedtls_ccm_encrypt_and_tag(&ccm,n,iv,iv_len,ad,ccm_ad.size(),in,out,tag,tag_len);
                else
                    result=mbedtls_ccm_auth_decrypt(&ccm,n,iv,iv_len,ad,ccm_ad.size(),in,out,expected_tag,tag_len);
                finished=result==0;
                break;
            }
            case Mode::KW: case Mode::KWP: {
                auto kw_mode=mode==Mode::KW?MBEDTLS_KW_MODE_KW:MBEDTLS_KW_MODE_KWP;
                if(encrypt)
                    result=mbedtls_nist_kw_wrap(&kw,kw_mode,in,n,out,&written,output_capacity);
                else
                    result=mbedtls_nist_kw_unwrap(&kw,kw_mode,in,n,out,&written,output_capacity);
                finished=result==0;
                break;
            }
        }
        if(result || written>static_cast<size_t>(INT32_MAX)) {
            failed=true; return false;
        }
        *outl=static_cast<int32_t>(written); return true;
    }
    bool final(uint8_t*,int32_t* outl) {
        if(!outl) return false;
        *outl=0;
        if(!ready || failed) return false;
        if(type->mode==Mode::CCM) {
            // If encryption used an empty default span and no payload call
            // followed the ambiguous zero-length declaration, authenticate
            // the actual empty message here. Decryption never defers.
            if(!finished && encrypt && expected_length && ccm_expected_len==0) {
                uint8_t dummy=0;
                int32_t unused=0;
                if(!update(&dummy,&unused,&dummy,0)) return false;
            }
            return finished;
        }
        if(is_wrap(type->mode)) return finished; // one-shot update
        if(finished || (is_block(type->mode) && padding)) return false;
        int result=0;
        if(type->mode==Mode::GCM) {
            size_t written=0;
            // Vendored GCM has immediate output; no pending payload bytes.
            result=mbedtls_gcm_finish(&gcm,nullptr,0,&written,tag,sizeof tag);
            if(written) result=-1;
        } else if(type->mode==Mode::ChaChaPoly) {
            result=mbedtls_chachapoly_finish(&chacha,tag);
        }
        if(result==0 && !encrypt && (type->mode==Mode::GCM || type->mode==Mode::ChaChaPoly)) {
            if(!has_tag || mbedtls_ct_memcmp(expected_tag,tag,tag_len)!=0) result=-1;
        }
        finished=result==0; failed=!finished; return finished;
    }
};
}

extern "C" {
int32_t CryptoNative_OpenSslAvailable(void) { return 1; } // BCL algorithm-family availability, provider is Mbed TLS
void* CryptoNative_EvpAes128Ecb(void) { return selector(0,0); }
void* CryptoNative_EvpAes128Cbc(void) { return selector(0,1); }
void* CryptoNative_EvpAes128Cfb8(void) { return selector(0,2); }
void* CryptoNative_EvpAes128Cfb128(void) { return selector(0,3); }
void* CryptoNative_EvpAes128Gcm(void) { return selector(0,4); }
void* CryptoNative_EvpAes128Ccm(void) { return selector(0,5); }
void* CryptoNative_EvpAes128Wrap(void) { return selector(0,6); }
void* CryptoNative_EvpAes128WrapPad(void) { return selector(0,7); }
void* CryptoNative_EvpAes192Ecb(void) { return selector(1,0); }
void* CryptoNative_EvpAes192Cbc(void) { return selector(1,1); }
void* CryptoNative_EvpAes192Cfb8(void) { return selector(1,2); }
void* CryptoNative_EvpAes192Cfb128(void) { return selector(1,3); }
void* CryptoNative_EvpAes192Gcm(void) { return selector(1,4); }
void* CryptoNative_EvpAes192Ccm(void) { return selector(1,5); }
void* CryptoNative_EvpAes192Wrap(void) { return selector(1,6); }
void* CryptoNative_EvpAes192WrapPad(void) { return selector(1,7); }
void* CryptoNative_EvpAes256Ecb(void) { return selector(2,0); }
void* CryptoNative_EvpAes256Cbc(void) { return selector(2,1); }
void* CryptoNative_EvpAes256Cfb8(void) { return selector(2,2); }
void* CryptoNative_EvpAes256Cfb128(void) { return selector(2,3); }
void* CryptoNative_EvpAes256Gcm(void) { return selector(2,4); }
void* CryptoNative_EvpAes256Ccm(void) { return selector(2,5); }
void* CryptoNative_EvpAes256Wrap(void) { return selector(2,6); }
void* CryptoNative_EvpAes256WrapPad(void) { return selector(2,7); }
void* CryptoNative_EvpChaCha20Poly1305(void) { return const_cast<CipherType*>(&kChaCha); }

void* CryptoNative_EvpCipherCreatePartial(void* type) {
    const CipherType* t=checked_type(type);
    return t ? new(std::nothrow) Context(t) : nullptr;
}
void* CryptoNative_EvpCipherCreate2(void* type,uint8_t* key,int32_t keyLength,uint8_t* iv,int32_t enc) {
    auto c=static_cast<Context*>(CryptoNative_EvpCipherCreatePartial(type));
    if(!c) return nullptr;
    if(!key || (keyLength>0 && static_cast<unsigned>(keyLength)!=c->type->bits) ||
       !c->set_key_iv(key,iv,enc) || !c->ready) { delete c; return nullptr; }
    return c;
}
void CryptoNative_EvpCipherDestroy(void* ctx) { delete static_cast<Context*>(ctx); }
int32_t CryptoNative_EvpCipherSetKeyAndIV(void* ctx,uint8_t* key,uint8_t* iv,int32_t enc) {
    return ctx && static_cast<Context*>(ctx)->set_key_iv(key,iv,enc);
}
int32_t CryptoNative_EvpCipherSetGcmNonceLength(void* ctx,int32_t n) {
    return ctx && static_cast<Context*>(ctx)->set_nonce_length(n,Mode::GCM);
}
int32_t CryptoNative_EvpCipherSetCcmNonceLength(void* ctx,int32_t n) {
    return ctx && static_cast<Context*>(ctx)->set_nonce_length(n,Mode::CCM);
}
int32_t CryptoNative_EvpCipherCtxSetPadding(void* ctx,int32_t padding) {
    auto c=static_cast<Context*>(ctx);
    if(!c || padding!=0) return 0;
    c->padding=false; return 1;
}
int32_t CryptoNative_EvpCipherReset(void* ctx,uint8_t* iv,int32_t n) {
    auto c=static_cast<Context*>(ctx);
    if(!c || n<0 || static_cast<size_t>(n)!=c->iv_len || (n && !iv)) return 0;
    return c->set_key_iv(nullptr,iv,-1) && c->ready;
}
int32_t CryptoNative_EvpCipherUpdate(void* ctx,uint8_t* out,int32_t* outl,uint8_t* in,int32_t inl) {
    if(outl) *outl=0;
    return ctx && static_cast<Context*>(ctx)->update(out,outl,in,inl);
}
int32_t CryptoNative_EvpCipherFinalEx(void* ctx,uint8_t* out,int32_t* outl) {
    if(outl) *outl=0;
    return ctx && static_cast<Context*>(ctx)->final(out,outl);
}
int32_t CryptoNative_EvpCipherGetGcmTag(void* ctx,uint8_t* tag,int32_t len) {
    return ctx && static_cast<Context*>(ctx)->get_tag(tag,len,Mode::GCM);
}
int32_t CryptoNative_EvpCipherSetGcmTag(void* ctx,uint8_t* tag,int32_t len) {
    return ctx && static_cast<Context*>(ctx)->set_tag(tag,len,Mode::GCM);
}
int32_t CryptoNative_EvpCipherGetCcmTag(void* ctx,uint8_t* tag,int32_t len) {
    return ctx && static_cast<Context*>(ctx)->get_tag(tag,len,Mode::CCM);
}
int32_t CryptoNative_EvpCipherSetCcmTag(void* ctx,uint8_t* tag,int32_t len) {
    return ctx && static_cast<Context*>(ctx)->set_tag(tag,len,Mode::CCM);
}
int32_t CryptoNative_EvpCipherGetAeadTag(void* ctx,uint8_t* tag,int32_t len) {
    return ctx && static_cast<Context*>(ctx)->get_tag(tag,len,Mode::ChaChaPoly);
}
int32_t CryptoNative_EvpCipherSetAeadTag(void* ctx,uint8_t* tag,int32_t len) {
    return ctx && static_cast<Context*>(ctx)->set_tag(tag,len,Mode::ChaChaPoly);
}
}
#endif
