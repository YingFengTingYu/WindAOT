#include "app_keys.h"
#include <mbedtls/ctr_drbg.h>
#include <mbedtls/ecdsa.h>
#include <mbedtls/entropy.h>
#include <mbedtls/platform_util.h>
#include <mbedtls/rsa.h>
#include <cstring>
#include <memory>
#include <new>

extern "C" {
#include <mbedtls/constant_time.h>
}

#if defined(MBEDTLS_THREADING_ALT)
// Key-only programs can omit every TLS clock reference. Keep the object
// installing Mbed TLS's alternate mutex callbacks linked in these builds.
extern "C" bool wa_mbed_threading_ready();
#endif

namespace {
struct Integer {
    mbedtls_mpi value;
    Integer() { mbedtls_mpi_init(&value); }
    ~Integer() { mbedtls_mpi_free(&value); }
    Integer(const Integer&) = delete;
    Integer& operator=(const Integer&) = delete;
};

struct Key {
    const int public_size, private_size, signature_size;
    bool secret;
    mbedtls_entropy_context entropy;
    mbedtls_ctr_drbg_context rng;

    Key(int pub, int priv, int sig) : public_size(pub), private_size(priv), signature_size(sig), secret(false) {
        mbedtls_entropy_init(&entropy);
        mbedtls_ctr_drbg_init(&rng);
    }
    virtual ~Key() {
        mbedtls_ctr_drbg_free(&rng);
        mbedtls_entropy_free(&entropy);
    }
    Key(const Key&) = delete;
    Key& operator=(const Key&) = delete;
    virtual int load(const uint8_t* fields) = 0;
    virtual int write(uint8_t* fields, bool include_private) = 0;
    virtual int signature(bool sign, bool pss, mbedtls_md_type_t md, const uint8_t* hash,
                          int size, uint8_t* sig) = 0;
};

struct Rsa : Key {
    mbedtls_rsa_context rsa;
    const int n;
    explicit Rsa(int bytes) : Key(2 * bytes, 11 * bytes / 2, bytes), n(bytes) { mbedtls_rsa_init(&rsa); }
    ~Rsa() { mbedtls_rsa_free(&rsa); }

    int crt(uint8_t* out) {
        Integer dp, dq, inverse;
        if (mbedtls_rsa_export_crt(&rsa, &dp.value, &dq.value, &inverse.value) ||
            mbedtls_mpi_write_binary(&dp.value, out, n / 2) ||
            mbedtls_mpi_write_binary(&dq.value, out + n / 2, n / 2) ||
            mbedtls_mpi_write_binary(&inverse.value, out + n, n / 2)) return WA_ERROR;
        return WA_SUCCESS;
    }
    int load(const uint8_t* f) override {
        if (!f) return mbedtls_rsa_gen_key(&rsa, mbedtls_ctr_drbg_random, &rng, n * 8, 65537)
            ? WA_ERROR : WA_SUCCESS;
        if (mbedtls_rsa_import_raw(&rsa, f, n, secret ? f + 3 * n : nullptr, n / 2,
            secret ? f + 3 * n + n / 2 : nullptr, n / 2, secret ? f + 2 * n : nullptr, n,
            f + n, n) || mbedtls_rsa_complete(&rsa) ||
            mbedtls_rsa_get_bitlen(&rsa) != static_cast<size_t>(n * 8) ||
            mbedtls_rsa_check_pubkey(&rsa)) return WA_INVALID;
        if (!secret) return WA_SUCCESS;
        if (mbedtls_rsa_check_privkey(&rsa)) return WA_INVALID;
        // rsa_complete reconstructs the CRT values. Reject inconsistent
        // supplied fields instead of silently repairing the caller's key.
        uint8_t check[3 * 4096 / 16];
        int status = crt(check);
        if (!status && mbedtls_ct_memcmp(check, f + 4 * n, 3 * n / 2)) status = WA_INVALID;
        mbedtls_platform_zeroize(check, sizeof(check));
        return status;
    }
    int write(uint8_t* f, bool priv) override {
        if (mbedtls_rsa_export_raw(&rsa, f, n, priv ? f + 3 * n : nullptr, n / 2,
            priv ? f + 3 * n + n / 2 : nullptr, n / 2, priv ? f + 2 * n : nullptr, n,
            f + n, n)) return WA_ERROR;
        return priv ? crt(f + 4 * n) : WA_SUCCESS;
    }
    int signature(bool sign, bool pss, mbedtls_md_type_t md, const uint8_t* hash,
                  int size, uint8_t* sig) override {
        if (mbedtls_rsa_set_padding(&rsa, pss ? MBEDTLS_RSA_PKCS_V21 : MBEDTLS_RSA_PKCS_V15,
                                    pss ? md : MBEDTLS_MD_NONE)) return WA_ERROR;
        if (sign) {
            int rc = pss ? mbedtls_rsa_rsassa_pss_sign_ext(&rsa, mbedtls_ctr_drbg_random, &rng,
                                md, size, hash, size, sig)
                         : mbedtls_rsa_rsassa_pkcs1_v15_sign(&rsa, mbedtls_ctr_drbg_random, &rng,
                                md, size, hash, sig);
            return rc ? WA_ERROR : WA_SUCCESS;
        }
        int rc = pss ? mbedtls_rsa_rsassa_pss_verify_ext(&rsa, md, size, hash, md, size, sig)
                     : mbedtls_rsa_rsassa_pkcs1_v15_verify(&rsa, md, size, hash, sig);
        return rc ? WA_REJECTED : WA_SUCCESS;
    }
};

struct P256 : Key {
    mbedtls_ecp_group group;
    mbedtls_ecp_point point;
    Integer d;
    P256() : Key(65, 97, 64) {
        mbedtls_ecp_group_init(&group);
        mbedtls_ecp_point_init(&point);
    }
    ~P256() {
        mbedtls_ecp_point_free(&point);
        mbedtls_ecp_group_free(&group);
    }
    int load(const uint8_t* f) override {
        if (mbedtls_ecp_group_load(&group, MBEDTLS_ECP_DP_SECP256R1)) return WA_ERROR;
        if (!f) return mbedtls_ecp_gen_keypair(&group, &d.value, &point, mbedtls_ctr_drbg_random, &rng)
            ? WA_ERROR : WA_SUCCESS;
        if (!secret) return mbedtls_ecp_point_read_binary(&group, &point, f, 65) ||
            mbedtls_ecp_check_pubkey(&group, &point) ? WA_INVALID : WA_SUCCESS;
        mbedtls_ecp_keypair key;
        mbedtls_ecp_keypair_init(&key);
        int rc = mbedtls_ecp_read_key(MBEDTLS_ECP_DP_SECP256R1, &key, f + 65, 32);
        if (!rc) rc = mbedtls_ecp_keypair_calc_public(&key, mbedtls_ctr_drbg_random, &rng);
        if (!rc) rc = mbedtls_ecp_export(&key, nullptr, &d.value, &point);
        mbedtls_ecp_keypair_free(&key);
        uint8_t expected[65];
        if (rc || write(expected, false) || std::memcmp(expected, f, 65)) return WA_INVALID;
        return WA_SUCCESS;
    }
    int write(uint8_t* f, bool priv) override {
        size_t n;
        if (mbedtls_ecp_point_write_binary(&group, &point, MBEDTLS_ECP_PF_UNCOMPRESSED, &n, f, 65) ||
            n != 65 || (priv && mbedtls_mpi_write_binary(&d.value, f + 65, 32))) return WA_ERROR;
        return WA_SUCCESS;
    }
    int signature(bool sign, bool pss, mbedtls_md_type_t, const uint8_t* hash,
                  int size, uint8_t* sig) override {
        if (pss) return WA_UNSUPPORTED;
        // ECDsa.SignHash uses the IEEE P1363 fixed-width format.
        Integer r, s;
        if (sign) {
            if (mbedtls_ecdsa_sign(&group, &r.value, &s.value, &d.value, hash, size,
                                  mbedtls_ctr_drbg_random, &rng) ||
                mbedtls_mpi_write_binary(&r.value, sig, 32) ||
                mbedtls_mpi_write_binary(&s.value, sig + 32, 32)) return WA_ERROR;
            return WA_SUCCESS;
        }
        if (mbedtls_mpi_read_binary(&r.value, sig, 32) ||
            mbedtls_mpi_read_binary(&s.value, sig + 32, 32)) return WA_ERROR;
        return mbedtls_ecdsa_verify(&group, hash, size, &point, &r.value, &s.value)
            ? WA_REJECTED : WA_SUCCESS;
    }
};
}

extern "C" {
int32_t wa_key_create(int32_t bits, const uint8_t* fields, int32_t count, void** result) {
    if (!result) return WA_INVALID;
    *result = nullptr;
    if (count < 0 || (fields == nullptr) != (count == 0)) return WA_INVALID;
#if defined(MBEDTLS_THREADING_ALT)
    if (!wa_mbed_threading_ready()) return WA_ERROR;
#endif
    std::unique_ptr<Key> key;
    if (bits == 256) key.reset(new (std::nothrow) P256());
    else if (bits == 2048 || bits == 3072 || bits == 4096) key.reset(new (std::nothrow) Rsa(bits / 8));
    else return WA_UNSUPPORTED;
    if (!key) return WA_ERROR;
    if (count && count != key->public_size && count != key->private_size) return WA_INVALID;
    key->secret = count != key->public_size;
    if (key->secret && mbedtls_ctr_drbg_seed(&key->rng, mbedtls_entropy_func, &key->entropy,
                                             nullptr, 0)) return WA_ERROR;
    int rc = key->load(fields);
    if (!rc) *result = key.release();
    return rc;
}

void wa_key_destroy(void* key) { delete static_cast<Key*>(key); }

int32_t wa_key_export(void* handle, uint8_t* fields, int32_t count) {
    Key* key = static_cast<Key*>(handle);
    if (!key || !fields || (count != key->public_size && count != key->private_size)) return WA_INVALID;
    bool secret = count == key->private_size;
    if (secret && !key->secret) return WA_INVALID;
    int rc = key->write(fields, secret);
    if (rc) mbedtls_platform_zeroize(fields, count);
    return rc;
}

int32_t wa_key_signature(void* handle, int32_t sign, int32_t pss, const uint8_t* hash, int32_t size,
                         uint8_t* signature, int32_t length) {
    Key* key = static_cast<Key*>(handle);
    if (!key || !hash || !signature || (sign != 0 && sign != 1) || (pss != 0 && pss != 1) ||
        length != key->signature_size || (sign && !key->secret)) return WA_INVALID;
    mbedtls_md_type_t md;
    switch (size) {
    case 32: md = MBEDTLS_MD_SHA256; break;
    case 48: md = MBEDTLS_MD_SHA384; break;
    case 64: md = MBEDTLS_MD_SHA512; break;
    default: return WA_UNSUPPORTED;
    }
    return key->signature(sign != 0, pss != 0, md, hash, size, signature);
}
}
