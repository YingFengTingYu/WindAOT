#pragma once
#include "../security_pal.h"
#include <mbedtls/x509_crt.h>
#include <cstddef>
#include <ctime>

namespace wa_security {
const int32_t max_der = 1024 * 1024;
const int32_t max_certs = 64;
const int32_t max_depth = 16;

class VerificationTime {
    const bool previous_active;
    const time_t previous_value;
public:
    bool valid;
    explicit VerificationTime(int64_t seconds);
    ~VerificationTime();
    VerificationTime(const VerificationTime&) = delete;
    VerificationTime& operator=(const VerificationTime&) = delete;
};

struct Certificates {
    mbedtls_x509_crt head;
    int count;
    Certificates() : count(0) { mbedtls_x509_crt_init(&head); }
    ~Certificates() { mbedtls_x509_crt_free(&head); }
    Certificates(const Certificates&) = delete;
    Certificates& operator=(const Certificates&) = delete;
    int32_t add(const uint8_t* der, int32_t length);
    mbedtls_x509_crt* find(const mbedtls_x509_crt& cert);
};

bool supported_extensions(const mbedtls_x509_crt& cert);
bool before_expiry(const mbedtls_x509_crt& cert);
bool self_issued(const mbedtls_x509_crt& cert);
bool root_authority(const mbedtls_x509_crt& cert);
bool valid_signature(const mbedtls_x509_crt& cert, mbedtls_x509_crt& issuer);
bool valid_anchor(mbedtls_x509_crt& cert);
int32_t copy_der(const mbedtls_x509_crt* cert, uint8_t* output, int32_t capacity);
}
