// Native integration test against actual Portable X509 certificate handles.
#include <cstdint>
#include <cstdio>
#include <fstream>
#include <iterator>
#include <stdexcept>
#include <vector>
extern "C" {
void* CryptoNative_DecodeX509(const uint8_t*, int32_t);
void CryptoNative_X509Destroy(void*);
void* CryptoNative_X509UpRef(void*);
int32_t CryptoNative_GetX509DerSize(void*);
int32_t CryptoNative_EncodeX509(void*, uint8_t*);
const void* CryptoNative_GetX509PublicKeyAlgorithm(void*);
int32_t CryptoNative_ObjObj2Txt(char*, int32_t, const void*);
void* CryptoNative_NewX509Stack(void);
void CryptoNative_RecursiveFreeX509Stack(void*);
int32_t CryptoNative_PushX509StackField(void*, void*);
int32_t CryptoNative_GetX509StackFieldCount(void*);
void* CryptoNative_GetX509StackField(void*, int32_t);
int32_t CryptoNative_X509StackAddMultiple(void*, void*);
}
namespace {
int checks = 0;
void check(bool ok, const char* label) {
    if (!ok) throw std::runtime_error(label);
    std::printf("PASS %s\n", label);
    ++checks;
}
std::vector<uint8_t> read(const char* path) {
    std::ifstream f(path, std::ios::binary);
    if (!f) throw std::runtime_error("fixture not found");
    return {std::istreambuf_iterator<char>(f), std::istreambuf_iterator<char>()};
}
bool equals(void* cert, const std::vector<uint8_t>& der) {
    if (!cert || CryptoNative_GetX509DerSize(cert) != (int32_t)der.size()) return false;
    std::vector<uint8_t> data(der.size());
    return CryptoNative_EncodeX509(cert, data.data()) == (int32_t)data.size() && data == der;
}
}
int main(int argc, char** argv) {
    try {
        if (argc != 3) return 2;
        auto root = read(argv[1]), leaf = read(argv[2]);
        void* a = CryptoNative_DecodeX509(root.data(), (int32_t)root.size());
        void* b = CryptoNative_DecodeX509(leaf.data(), (int32_t)leaf.size());
        check(a && b, "actual distinct DER certificate handles");
        const void* oid_a = CryptoNative_GetX509PublicKeyAlgorithm(a);
        const void* oid_b = CryptoNative_GetX509PublicKeyAlgorithm(b);
        check(oid_a && oid_b && oid_a != oid_b, "certificate interior handles distinct");
        auto* first = CryptoNative_NewX509Stack();
        auto* second = CryptoNative_NewX509Stack();
        check(first && second && CryptoNative_GetX509StackFieldCount(first)==0, "owned empty certificate stack");
        check(CryptoNative_PushX509StackField(nullptr, a)==0, "failed push retains caller reference");
        check(equals(a, root), "failed push did not free certificate");
        check(CryptoNative_PushX509StackField(first, nullptr)==0, "null certificate push rejected");
        check(CryptoNative_PushX509StackField(first, a)==1 && CryptoNative_PushX509StackField(first, b)==1, "push transfers two references");
        check(CryptoNative_GetX509StackFieldCount(first)==2, "count after push");
        check(CryptoNative_GetX509StackField(first,0)==a && CryptoNative_GetX509StackField(first,1)==b, "borrowed order and identity");
        check(CryptoNative_GetX509StackField(first,-1)==nullptr && CryptoNative_GetX509StackField(first,2)==nullptr && CryptoNative_GetX509StackField(nullptr,0)==nullptr, "index and null bounds");
        check(CryptoNative_X509StackAddMultiple(second,first)==1, "copy retains source references");
        check(CryptoNative_X509StackAddMultiple(second,nullptr)==1 && CryptoNative_GetX509StackFieldCount(second)==2, "null source is no-op");
        check(CryptoNative_X509StackAddMultiple(nullptr,second)==-1, "null destination rejected");
        CryptoNative_RecursiveFreeX509Stack(first);
        check(equals(CryptoNative_GetX509StackField(second,0),root) && equals(CryptoNative_GetX509StackField(second,1),leaf), "copy survives source destruction");
        check(CryptoNative_X509StackAddMultiple(second,second)==1 && CryptoNative_GetX509StackFieldCount(second)==4, "self-copy finite and retains references");
        check(equals(CryptoNative_GetX509StackField(second,2),root) && equals(CryptoNative_GetX509StackField(second,3),leaf), "self-copy order");
        void* separately_owned = CryptoNative_X509UpRef(CryptoNative_GetX509StackField(second,1));
        CryptoNative_RecursiveFreeX509Stack(second);
        check(equals(separately_owned, leaf), "independently upref'd cert survives stack destruction");
        // OID lookup only compares registry keys; it does not dereference stale
        // pointers. Use it to check destruction without touching freed objects.
        check(CryptoNative_ObjObj2Txt(nullptr,0,oid_a)<0, "last root reference released");
        check(CryptoNative_ObjObj2Txt(nullptr,0,oid_b)>0, "separately owned leaf preserved");
        CryptoNative_X509Destroy(separately_owned);
        check(CryptoNative_ObjObj2Txt(nullptr,0,oid_b)<0, "last leaf reference released");
        CryptoNative_RecursiveFreeX509Stack(nullptr);
        std::printf("Native stack: %d checks\n", checks);
        return 0;
    } catch (const std::exception& e) {
        std::fprintf(stderr,"FAIL %s\n",e.what()); return 1;
    }
}
