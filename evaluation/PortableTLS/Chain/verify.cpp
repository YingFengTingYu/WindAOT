// Experimental explicit-root, current-time certificate verification probe.
// Not linked into WindAOT and not an implementation of the .NET X509Chain PAL.
#include <mbedtls/x509_crt.h>
#include <mbedtls/oid.h>
#include <cstdint>
#include <cstdio>
#include <fstream>
#include <stdexcept>
#include <string>
#include <vector>

namespace {
using Bytes = std::vector<uint8_t>;
struct Certificates {
    mbedtls_x509_crt value;
    Certificates() { mbedtls_x509_crt_init(&value); }
    ~Certificates() { mbedtls_x509_crt_free(&value); }
    Certificates(const Certificates&) = delete;
    Certificates& operator=(const Certificates&) = delete;
};

bool parse(Certificates& certs, const Bytes& bytes) {
    if (bytes.empty() || bytes.size() > 1024 * 1024) return false;
    mbedtls_x509_crt* tail = &certs.value;
    while (tail->next) tail = tail->next;
    if (mbedtls_x509_crt_parse_der(&certs.value, bytes.data(), bytes.size()) != 0) return false;
    if (tail->next) tail = tail->next;
    return tail->raw.len == bytes.size();
}

enum class Revocation { NoCheckExplicitlyRequested, Required };
enum class Result { Accepted, Rejected, Unsupported };
struct Verification {
    Result result;
    uint32_t flags;
};

// Narrow test-only contract: nonempty explicitly supplied CA roots, at most
// one intermediate, verification at host current time, no network.
// Required revocation is never silently downgraded. DNS name (if supplied)
// invokes the library's own endpoint identity verifier and serverAuth checks.
Verification verify(const Bytes& leaf, const Bytes& intermediate,
                    const Bytes& root, const char* dns,
                    Revocation revocation) {
    if (revocation != Revocation::NoCheckExplicitlyRequested)
        return {Result::Unsupported, UINT32_MAX};
    Certificates chain, trust;
    if (!parse(chain, leaf) || (!intermediate.empty() && !parse(chain, intermediate)) ||
        !parse(trust, root) || !mbedtls_x509_crt_get_ca_istrue(&trust.value))
        return {Result::Rejected, MBEDTLS_X509_BADCERT_OTHER};
    if (dns && !*dns) return {Result::Rejected, MBEDTLS_X509_BADCERT_CN_MISMATCH};
    uint32_t flags = UINT32_MAX;
    const int rc = mbedtls_x509_crt_verify(&chain.value, &trust.value, nullptr,
                                          dns, &flags, nullptr, nullptr);
    if (rc != 0 || flags != 0) return {Result::Rejected, flags};
    if (dns) {
        // This probe verifies a certificate intended for modern signed
        // server authentication, not an arbitrary TLS cipher suite.
        if (mbedtls_x509_crt_get_ca_istrue(&chain.value) ||
            mbedtls_x509_crt_check_key_usage(&chain.value, MBEDTLS_X509_KU_DIGITAL_SIGNATURE) != 0)
            return {Result::Rejected, MBEDTLS_X509_BADCERT_KEY_USAGE};
        if (mbedtls_x509_crt_check_extended_key_usage(&chain.value, MBEDTLS_OID_SERVER_AUTH,
                    MBEDTLS_OID_SIZE(MBEDTLS_OID_SERVER_AUTH)) != 0)
            return {Result::Rejected, MBEDTLS_X509_BADCERT_EXT_KEY_USAGE};
    }
    return {Result::Accepted, 0};
}

Bytes read(const std::string& file) {
    if (file.empty()) return {};
    std::ifstream input(file, std::ios::binary | std::ios::ate);
    const auto size = input.tellg();
    if (!input || size <= 0 || size > 1024 * 1024)
        throw std::runtime_error("fixture size/read failure");
    Bytes bytes(static_cast<size_t>(size));
    input.seekg(0);
    if (!input.read(reinterpret_cast<char*>(bytes.data()), bytes.size()))
        throw std::runtime_error("fixture read failure");
    return bytes;
}
} // namespace

int main(int argc, char** argv) {
    if (argc != 2) return 2;
    const std::string d = std::string(argv[1]) + "/";
    try {
        const Bytes root = read(d+"root.der"), other = read(d+"other.der"),
                    inter = read(d+"inter.der"), leaf = read(d+"leaf.der"),
                    wrongUsage = read(d+"wrong-usage.der"), expired = read(d+"expired.der"),
                    nonCa = read(d+"non-ca.der"), nonCaLeaf = read(d+"non-ca-leaf.der");
        Bytes badSignature = leaf;
        badSignature.back() ^= 1;
        const Bytes malformed{0x30,0x02,0,0};
        const Bytes empty;
        const char* name = "portable.example.test";
        int count = 0;
        auto check = [&](const char* label, const Bytes& l, const Bytes& i,
                         const Bytes& r, const char* host, Result expected,
                         Revocation revocation = Revocation::NoCheckExplicitlyRequested) {
            const Verification result = verify(l, i, r, host, revocation);
            if (result.result != expected ||
                (result.result == Result::Accepted && result.flags != 0) ||
                (result.result != Result::Accepted && result.flags == 0))
                throw std::runtime_error(std::string("FAIL ") + label);
            std::printf("PASS %s\n", label); ++count;
        };
        check("valid three-certificate chain",leaf,inter,root,nullptr,Result::Accepted);
        check("valid DNS server identity",leaf,inter,root,name,Result::Accepted);
        check("wrong trust root",leaf,inter,other,nullptr,Result::Rejected);
        check("missing intermediate",leaf,empty,root,nullptr,Result::Rejected);
        check("empty trust store",leaf,inter,empty,nullptr,Result::Rejected);
        check("leaf not CA trust anchor",leaf,inter,leaf,nullptr,Result::Rejected);
        check("non-CA intermediate",nonCaLeaf,nonCa,root,nullptr,Result::Rejected);
        check("expired certificate",expired,empty,root,nullptr,Result::Rejected);
        check("modified signature",badSignature,inter,root,nullptr,Result::Rejected);
        check("malformed DER",malformed,inter,root,nullptr,Result::Rejected);
        check("wrong DNS hostname",leaf,inter,root,"wrong.example.test",Result::Rejected);
        check("wrong server EKU",wrongUsage,inter,root,name,Result::Rejected);
        check("required revocation unsupported",leaf,inter,root,name,Result::Unsupported,Revocation::Required);
        std::printf("%d\n",count);
        return 0;
    } catch(const std::exception& ex) {
        std::fprintf(stderr,"%s\n",ex.what()); return 1;
    }
}
