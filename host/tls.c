// Secure connections for .NET (SslStreamPal.Libnx.cs, in patches/coreclr.patch), with mbed TLS.
//
// Nothing here touches a socket: .NET gives what came from the other side, and takes what has to be sent.
// Clients only, TLS 1.2. The chain of certificates and the name of the server are always checked; .NET is told what is wrong
// and refuses the connection, unless the mod says otherwise with its own callback, as on a computer.
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdint.h>
#include <pthread.h>
#include <mbedtls/ssl.h>
#include <mbedtls/ssl_ciphersuites.h>
#include <mbedtls/x509_crt.h>
#include <mbedtls/error.h>
#ifdef __SWITCH__
#include <switch.h>
#else
#include <sys/random.h>
#endif
#define PROTOCOLS 8

typedef struct { unsigned char *data; size_t start, end, room; } Queue;
typedef struct {
    mbedtls_ssl_context ssl;
    mbedtls_ssl_config settings;
    Queue in, out;
    char *names;                        // Of the protocols, one after the other
    const char *protocols[PROTOCOLS + 1];
} Tls;

// Those that a computer trusts, put in the program by build.py. Read once and never changed after that.
extern const unsigned char celeste_certificates[];
extern const uint64_t celeste_certificates_size; // With the zero at the end, which the library wants
static mbedtls_x509_crt trusted;
static pthread_once_t once = PTHREAD_ONCE_INIT;
static void trust(void) {
    mbedtls_x509_crt_init(&trusted);
    int left = mbedtls_x509_crt_parse(&trusted, celeste_certificates, celeste_certificates_size);
    if (left) printf("TLS: %d certificates not read\n", left); // Without them every connection is refused
}

static int randomly(void *unused, unsigned char *out, size_t size) {
    (void)unused;
#ifdef __SWITCH__
    randomGet(out, size);
#else
    while (size) { ssize_t n = getrandom(out, size, 0); if (n <= 0) return MBEDTLS_ERR_SSL_INTERNAL_ERROR; out += n; size -= n; }
#endif
    return 0;
}

static int put(Queue *q, const void *data, size_t size) {
    if (q->start == q->end) q->start = q->end = 0;
    if (q->end + size > q->room && q->start) {
        memmove(q->data, q->data + q->start, q->end - q->start);
        q->end -= q->start; q->start = 0;
    }
    if (q->end + size > q->room) {
        size_t room = (q->end + size) * 2;
        unsigned char *bigger = realloc(q->data, room);
        if (!bigger) return 0;
        q->data = bigger; q->room = room;
    }
    if (size) memcpy(q->data + q->end, data, size);
    q->end += size;
    return 1;
}
static size_t take(Queue *q, void *out, size_t size) {
    if (size > q->end - q->start) size = q->end - q->start;
    if (size) memcpy(out, q->data + q->start, size);
    q->start += size;
    return size;
}
static int sends(void *t, const unsigned char *data, size_t size) { return put(&((Tls*)t)->out, data, size) ? (int)size : MBEDTLS_ERR_SSL_ALLOC_FAILED; }
static int receives(void *t, unsigned char *out, size_t size) { size_t n = take(&((Tls*)t)->in, out, size); return n ? (int)n : MBEDTLS_ERR_SSL_WANT_READ; }

void CelesteTlsClose(Tls *t) {
    if (!t) return;
    mbedtls_ssl_free(&t->ssl);
    mbedtls_ssl_config_free(&t->settings);
    free(t->in.data); free(t->out.data); free(t->names); free(t);
}

// protocols: "h2\nhttp/1.1", or NULL.
Tls *CelesteTlsOpen(const char *host, const char *protocols) {
    pthread_once(&once, trust);
    Tls *t = calloc(1, sizeof *t);
    if (!t) return NULL;
    mbedtls_ssl_init(&t->ssl);
    mbedtls_ssl_config_init(&t->settings);
    if (mbedtls_ssl_config_defaults(&t->settings, MBEDTLS_SSL_IS_CLIENT, MBEDTLS_SSL_TRANSPORT_STREAM, MBEDTLS_SSL_PRESET_DEFAULT)) goto bad;
    mbedtls_ssl_conf_min_version(&t->settings, MBEDTLS_SSL_MAJOR_VERSION_3, MBEDTLS_SSL_MINOR_VERSION_3); // 3.3 is TLS 1.2
    mbedtls_ssl_conf_rng(&t->settings, randomly, NULL);
    mbedtls_ssl_conf_ca_chain(&t->settings, &trusted, NULL);
    mbedtls_ssl_conf_authmode(&t->settings, MBEDTLS_SSL_VERIFY_OPTIONAL); // Checked all the same: CelesteTlsWrong says what was found
    if (protocols && *protocols) {
        int n = 0;
        if (!(t->names = strdup(protocols))) goto bad;
        for (char *next = NULL, *name = strtok_r(t->names, "\n", &next); name && n < PROTOCOLS; name = strtok_r(NULL, "\n", &next)) t->protocols[n++] = name;
        if (mbedtls_ssl_conf_alpn_protocols(&t->settings, t->protocols)) goto bad;
    }
    if (mbedtls_ssl_setup(&t->ssl, &t->settings) || mbedtls_ssl_set_hostname(&t->ssl, host && *host ? host : "no name")) goto bad;
    mbedtls_ssl_set_bio(&t->ssl, t, sends, receives, NULL);
    return t;
bad:
    CelesteTlsClose(t);
    return NULL;
}

// 1: done, 0: something has to come first, below 0: refused.
int CelesteTlsHandshake(Tls *t, const void *in, int size) {
    if (!put(&t->in, in, size)) return MBEDTLS_ERR_SSL_ALLOC_FAILED;
    int r = mbedtls_ssl_handshake(&t->ssl);
    return r == 0 ? 1 : r == MBEDTLS_ERR_SSL_WANT_READ || r == MBEDTLS_ERR_SSL_WANT_WRITE ? 0 : r;
}

// 1: the chain of certificates, 2: the name, 4: there is none.
int CelesteTlsWrong(Tls *t) {
    const uint32_t found = mbedtls_ssl_get_verify_result(&t->ssl), none = MBEDTLS_X509_BADCERT_MISSING | MBEDTLS_X509_BADCERT_SKIP_VERIFY;
    if (found) {
        char why[300] = "";
        mbedtls_x509_crt_verify_info(why, sizeof why, " ", found);
        printf("TLS %s:%s", t->ssl.hostname ? t->ssl.hostname : "", why);
    }
    if (found == UINT32_MAX || !mbedtls_ssl_get_peer_cert(&t->ssl) || (found & none)) return 4;
    return (found & MBEDTLS_X509_BADCERT_CN_MISMATCH ? 2 : 0) | (found & ~(uint32_t)MBEDTLS_X509_BADCERT_CN_MISMATCH ? 1 : 0);
}

// What has to be sent. Asked without room, only how much there is.
int CelesteTlsTake(Tls *t, void *out, int size) { return out ? (int)take(&t->out, out, size) : (int)(t->out.end - t->out.start); }

int CelesteTlsWrite(Tls *t, const unsigned char *data, int size) {
    for (int done = 0; done < size;) {
        int r = mbedtls_ssl_write(&t->ssl, data + done, size - done);
        if (r <= 0) return r ? r : MBEDTLS_ERR_SSL_INTERNAL_ERROR;
        done += r;
    }
    return size;
}

// in and out may be the same. ended: the other side said that nothing more comes.
int CelesteTlsRead(Tls *t, const void *in, int size, unsigned char *out, int room, int *ended) {
    int done = 0;
    *ended = 0;
    if (!put(&t->in, in, size)) return MBEDTLS_ERR_SSL_ALLOC_FAILED;
    while (done < room) {
        int r = mbedtls_ssl_read(&t->ssl, out + done, room - done);
        if (r == MBEDTLS_ERR_SSL_WANT_READ || r == MBEDTLS_ERR_SSL_WANT_WRITE) break;
        if (r == 0 || r == MBEDTLS_ERR_SSL_PEER_CLOSE_NOTIFY) { *ended = 1; break; }
        if (r < 0) return r;
        done += r;
    }
    return done;
}

void CelesteTlsEnd(Tls *t) { mbedtls_ssl_close_notify(&t->ssl); }

// The number of the cipher, and the protocol that both sides want.
int CelesteTlsAbout(Tls *t, char *protocol, int size) {
    const char *chosen = mbedtls_ssl_get_alpn_protocol(&t->ssl), *cipher = mbedtls_ssl_get_ciphersuite(&t->ssl);
    snprintf(protocol, size, "%s", chosen ? chosen : "");
    return cipher ? mbedtls_ssl_get_ciphersuite_id(cipher) : 0;
}

void CelesteTlsReason(int error, char *text, int size) { mbedtls_strerror(error, text, size); }
