// One process, one temporary identity and two sequential loopback connections.
// Only the root certificate crosses the managed boundary. Keys stay in Mbed TLS.
#include <mbedtls/ctr_drbg.h>
#include <mbedtls/entropy.h>
#include <mbedtls/oid.h>
#include <mbedtls/pk.h>
#include <mbedtls/ssl.h>
#include <mbedtls/x509_crt.h>
#include <psa/crypto.h>

#include <errno.h>
#include <fcntl.h>
#include <mach/mach_time.h>
#include <netinet/in.h>
#include <poll.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>
#include <sys/socket.h>
#include <time.h>
#include <unistd.h>

#if !defined(MBEDTLS_THREADING_C) || !defined(MBEDTLS_THREADING_PTHREAD)
#error "Compile the test server, curl and their shared Mbed TLS library with pthread support."
#endif

static int listener = -1;
static mbedtls_entropy_context entropy;
static mbedtls_ctr_drbg_context rng;
static mbedtls_pk_context key;
static mbedtls_x509_crt leaf;
static mbedtls_ssl_config config;
static double milliseconds_per_tick;

// Keep the failing library call and status visible on a device console.
#define TRY(call) do { rc = (call); if (rc != 0) { \
    fprintf(stderr, "Legacy HTTPS line %d: %s returned %d\n", __LINE__, #call, rc); \
    goto cleanup; } } while (0)

static int generate_key(mbedtls_pk_context* target)
{
    int rc = mbedtls_pk_setup(target, mbedtls_pk_info_from_type(MBEDTLS_PK_ECKEY));
    if (rc != 0) return rc;
    return mbedtls_ecp_gen_key(MBEDTLS_ECP_DP_SECP256R1, mbedtls_pk_ec(*target),
                               mbedtls_ctr_drbg_random, &rng);
}

static int stamp(time_t value, char* text)
{
    struct tm utc;
    return gmtime_r(&value, &utc) && strftime(text, 15, "%Y%m%d%H%M%S", &utc) == 14 ? 0 : -1;
}

static int issue(mbedtls_pk_context* issuer, int ca, unsigned char* pem, size_t capacity)
{
    const char* root = "CN=WindAOT temporary test CA";
    unsigned char serial = ca ? 1 : 2;
    char start[15], end[15];
    time_t now = time(NULL);
    if (now == (time_t)-1 || stamp(now - 300, start) || stamp(now + 3600, end)) return -1;

    int rc;
    mbedtls_x509write_cert crt;
    mbedtls_x509write_crt_init(&crt);
    mbedtls_x509write_crt_set_version(&crt, MBEDTLS_X509_CRT_VERSION_3);
    mbedtls_x509write_crt_set_md_alg(&crt, MBEDTLS_MD_SHA256);
    mbedtls_x509write_crt_set_issuer_key(&crt, issuer);
    mbedtls_x509write_crt_set_subject_key(&crt, ca ? issuer : &key);
    TRY(mbedtls_x509write_crt_set_issuer_name(&crt, root));
    TRY(mbedtls_x509write_crt_set_subject_name(&crt, ca ? root : "CN=localhost"));
    TRY(mbedtls_x509write_crt_set_serial_raw(&crt, &serial, 1));
    TRY(mbedtls_x509write_crt_set_validity(&crt, start, end));
    TRY(mbedtls_x509write_crt_set_basic_constraints(&crt, ca, ca ? 0 : -1));
    TRY(mbedtls_x509write_crt_set_key_usage(&crt, ca ? MBEDTLS_X509_KU_KEY_CERT_SIGN
                                                     : MBEDTLS_X509_KU_DIGITAL_SIGNATURE));
    if (!ca)
    {
        unsigned char name[] = "localhost";
        mbedtls_x509_san_list san = {0};
        san.node.type = MBEDTLS_X509_SAN_DNS_NAME;
        san.node.san.unstructured_name.p = name;
        san.node.san.unstructured_name.len = sizeof(name) - 1;
        TRY(mbedtls_x509write_crt_set_subject_alternative_name(&crt, &san));

        unsigned char purpose[] = MBEDTLS_OID_SERVER_AUTH;
        mbedtls_asn1_sequence usage = {0};
        usage.buf.tag = MBEDTLS_ASN1_OID;
        usage.buf.p = purpose;
        usage.buf.len = sizeof(purpose) - 1;
        TRY(mbedtls_x509write_crt_set_ext_key_usage(&crt, &usage));
    }
    TRY(mbedtls_x509write_crt_pem(&crt, pem, capacity, mbedtls_ctr_drbg_random, &rng));
cleanup:
    mbedtls_x509write_crt_free(&crt);
    return rc;
}

static int identity(unsigned char* pem, size_t capacity)
{
    int rc;
    unsigned char server[2048];
    mbedtls_pk_context issuer;
    mbedtls_pk_init(&issuer);
    TRY(generate_key(&issuer));
    TRY(generate_key(&key));
    TRY(issue(&issuer, 1, pem, capacity));
    TRY(issue(&issuer, 0, server, sizeof(server)));
    TRY(mbedtls_x509_crt_parse(&leaf, server, strlen((char*)server) + 1));
cleanup:
    mbedtls_pk_free(&issuer);
    return rc;
}

static int nonblocking(int fd)
{
    int flags = fcntl(fd, F_GETFL, 0);
    return flags < 0 ? -1 : fcntl(fd, F_SETFL, flags | O_NONBLOCK);
}

// The caller always invokes Stop, including after an initialization failure.
int32_t LegacyHttpsStart(unsigned char* pem, int32_t capacity, int32_t* length)
{
    int rc;
    mach_timebase_info_data_t scale;
    struct sockaddr_in address = {0};
    socklen_t size = sizeof(address);
    mbedtls_entropy_init(&entropy);
    mbedtls_ctr_drbg_init(&rng);
    mbedtls_pk_init(&key);
    mbedtls_x509_crt_init(&leaf);
    mbedtls_ssl_config_init(&config);
    if (!pem || capacity <= 0 || !length || mach_timebase_info(&scale) != KERN_SUCCESS ||
        scale.numer == 0 || scale.denom == 0) return -1;
    milliseconds_per_tick = (double)scale.numer / scale.denom / 1000000.0;

    TRY(psa_crypto_init());
    TRY(mbedtls_ctr_drbg_seed(&rng, mbedtls_entropy_func, &entropy, NULL, 0));
    TRY(identity(pem, (size_t)capacity));
    *length = (int32_t)strlen((char*)pem);
    TRY(mbedtls_ssl_config_defaults(&config, MBEDTLS_SSL_IS_SERVER, MBEDTLS_SSL_TRANSPORT_STREAM,
                                    MBEDTLS_SSL_PRESET_DEFAULT));
    mbedtls_ssl_conf_rng(&config, mbedtls_ctr_drbg_random, &rng);
    mbedtls_ssl_conf_min_tls_version(&config, MBEDTLS_SSL_VERSION_TLS1_2);
    mbedtls_ssl_conf_max_tls_version(&config, MBEDTLS_SSL_VERSION_TLS1_2);
    TRY(mbedtls_ssl_conf_own_cert(&config, &leaf, &key));

    address.sin_len = sizeof(address);
    address.sin_family = AF_INET;
    address.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    listener = socket(AF_INET, SOCK_STREAM, 0);
    if (listener < 0) return -1;
    TRY(nonblocking(listener));
    TRY(bind(listener, (struct sockaddr*)&address, size));
    TRY(listen(listener, 1));
    TRY(getsockname(listener, (struct sockaddr*)&address, &size));
    return ntohs(address.sin_port);
cleanup:
    return rc < 0 ? rc : -1;
}

typedef struct
{
    int fd;
    uint64_t start;
    unsigned char first_flight[4096];
    size_t queued;
    int flushed;
} Connection;

// One deadline covers accept, handshake, the whole request and response.
// mach_absolute_time is available on SDKs predating clock_gettime.
static int wait_for(Connection* connection, short event)
{
    struct pollfd fd = {connection->fd, event, 0};
    for (;;)
    {
        double elapsed = (mach_absolute_time() - connection->start) * milliseconds_per_tick;
        if (elapsed >= 15000) return MBEDTLS_ERR_SSL_TIMEOUT;
        int result = poll(&fd, 1, 15000 - (int)elapsed);
        if (result > 0) return (fd.revents & (event | POLLHUP)) ? 0 : MBEDTLS_ERR_SSL_INTERNAL_ERROR;
        if (!result) return MBEDTLS_ERR_SSL_TIMEOUT;
        if (errno != EINTR) return MBEDTLS_ERR_SSL_INTERNAL_ERROR;
    }
}

static int send_some(Connection* peer, const unsigned char* data, size_t count)
{
    for (;;)
    {
        int rc = wait_for(peer, POLLOUT);
        if (rc != 0) return rc;
        ssize_t n = send(peer->fd, data, count, 0);
        if (n > 0) return (int)n;
        if (!n || (errno != EINTR && errno != EAGAIN && errno != EWOULDBLOCK))
            return MBEDTLS_ERR_SSL_INTERNAL_ERROR;
    }
}

static int transmit(void* context, const unsigned char* data, size_t count)
{
    Connection* peer = context;
    if (peer->flushed) return send_some(peer, data, count);
    // The client can reject the certificate and close before the separate
    // ServerHelloDone write. Queue this small TLS 1.2 flight together so
    // that we can still read and require the peer's fatal alert.
    if (count > sizeof(peer->first_flight) - peer->queued)
        return MBEDTLS_ERR_SSL_BUFFER_TOO_SMALL;
    memcpy(peer->first_flight + peer->queued, data, count);
    peer->queued += count;
    return (int)count;
}

static int receive(void* context, unsigned char* data, size_t count)
{
    Connection* peer = context;
    if (peer->queued)
    {
        size_t sent = 0;
        while (sent < peer->queued)
        {
            int n = send_some(peer, peer->first_flight + sent, peer->queued - sent);
            if (n < 0) return n;
            sent += (size_t)n;
        }
        peer->queued = 0;
        peer->flushed = 1;
    }
    for (;;)
    {
        int rc = wait_for(peer, POLLIN);
        if (rc != 0) return rc;
        ssize_t n = recv(peer->fd, data, count, 0);
        if (n >= 0) return (int)n;
        if (errno != EINTR && errno != EAGAIN && errno != EWOULDBLOCK)
            return MBEDTLS_ERR_SSL_INTERNAL_ERROR;
    }
}

static int http(mbedtls_ssl_context* tls)
{
    const char request[] = "GET /legacy HTTP/1.1\r\n";
    const unsigned char response[] =
        "HTTP/1.1 200 OK\r\nContent-Length: 4\r\nConnection: close\r\n\r\nwind";
    unsigned char buffer[4096];
    size_t used = 0;
    do
    {
        if (used == sizeof(buffer) - 1) return -1;
        int n = mbedtls_ssl_read(tls, buffer + used, sizeof(buffer) - 1 - used);
        if (n <= 0) return n < 0 ? n : -1;
        used += (size_t)n;
        buffer[used] = 0;
    } while (!strstr((char*)buffer, "\r\n\r\n"));
    if (used < sizeof(request) - 1 || memcmp(buffer, request, sizeof(request) - 1)) return -1;
    size_t written = 0;
    while (written < sizeof(response) - 1)
    {
        int n = mbedtls_ssl_write(tls, response + written, sizeof(response) - 1 - written);
        if (n <= 0) return n < 0 ? n : -1;
        written += (size_t)n;
    }
    return mbedtls_ssl_close_notify(tls);
}

// Return the number of requests only for a verified outcome. In the negative
// case a TLS 1.2 fatal alert must end the handshake before any HTTP data.
int32_t LegacyHttpsServe(int32_t expect_rejection)
{
    int rc, enabled = 1;
    Connection peer = {.fd = listener, .start = mach_absolute_time()};
    if (listener < 0 || wait_for(&peer, POLLIN) != 0) return -1;
    peer.fd = accept(listener, NULL, NULL);
    if (peer.fd < 0) return -1;
    mbedtls_ssl_context tls;
    mbedtls_ssl_init(&tls);
    TRY(nonblocking(peer.fd));
    TRY(setsockopt(peer.fd, SOL_SOCKET, SO_NOSIGPIPE, &enabled, sizeof(enabled)));
    TRY(mbedtls_ssl_setup(&tls, &config));
    mbedtls_ssl_set_bio(&tls, &peer, transmit, receive, NULL);
    rc = mbedtls_ssl_handshake(&tls);
    if (expect_rejection)
    {
        if (rc == MBEDTLS_ERR_SSL_FATAL_ALERT_MESSAGE) rc = 0;
        else if (!rc) rc = -1;
    }
    else if (!rc)
    {
        if (mbedtls_ssl_get_version_number(&tls) != MBEDTLS_SSL_VERSION_TLS1_2) rc = -1;
        else
        {
            TRY(http(&tls));
            rc = 1;
        }
    }
cleanup:
    mbedtls_ssl_free(&tls);
    close(peer.fd);
    return rc;
}

void LegacyHttpsStop(void)
{
    if (listener >= 0) close(listener);
    listener = -1;
    mbedtls_ssl_config_free(&config);
    mbedtls_x509_crt_free(&leaf);
    mbedtls_pk_free(&key);
    mbedtls_ctr_drbg_free(&rng);
    mbedtls_entropy_free(&entropy);
    // curl owns the process-wide PSA state until its transport exits.
}
