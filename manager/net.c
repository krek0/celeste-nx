#include "net.h"
#include <curl/curl.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

#include <sys/stat.h>

extern const unsigned char manager_certificates[];
extern const size_t manager_certificates_size;

#define CA_PATH "sdmc:/switch/celeste-nx/system/tmp/cacert.pem"

static bool net_ready;
static bool ca_ready;

bool NetInit(void) {
    if (net_ready) return true;
    if (curl_global_init(CURL_GLOBAL_DEFAULT) != CURLE_OK) return false;
    mkdir("sdmc:/switch/celeste-nx", 0777);
    mkdir("sdmc:/switch/celeste-nx/system", 0777);
    mkdir("sdmc:/switch/celeste-nx/system/tmp", 0777);
    if (manager_certificates_size > 0) {
        FILE *f = fopen(CA_PATH, "wb");
        if (f) {
            fwrite(manager_certificates, 1, manager_certificates_size, f);
            fclose(f);
            ca_ready = true;
        }
    }
    net_ready = true;
    return true;
}

void NetExit(void) {
    if (!net_ready) return;
    curl_global_cleanup();
    net_ready = false;
}

static void apply_common(CURL *curl, const char *url) {
    curl_easy_setopt(curl, CURLOPT_URL, url);
    curl_easy_setopt(curl, CURLOPT_FOLLOWLOCATION, 1L);
    curl_easy_setopt(curl, CURLOPT_MAXREDIRS, 8L);
    curl_easy_setopt(curl, CURLOPT_USERAGENT, "CelesteNX-Manager/1.0");
    curl_easy_setopt(curl, CURLOPT_CONNECTTIMEOUT, 15L);
    curl_easy_setopt(curl, CURLOPT_LOW_SPEED_LIMIT, 1024L);
    curl_easy_setopt(curl, CURLOPT_LOW_SPEED_TIME, 20L);
    curl_easy_setopt(curl, CURLOPT_NOSIGNAL, 1L);
    if (ca_ready) {
        curl_easy_setopt(curl, CURLOPT_CAINFO, CA_PATH);
    }
}

typedef struct {
    char *data;
    size_t len;
    size_t cap;
} MemBuf;

static size_t write_mem(void *ptr, size_t size, size_t nmemb, void *userdata) {
    size_t n = size * nmemb;
    MemBuf *b = (MemBuf *)userdata;
    if (b->len + n + 1 > b->cap) {
        size_t ncap = b->cap ? b->cap * 2 : 16384;
        while (ncap < b->len + n + 1) ncap *= 2;
        if (ncap > 32 * 1024 * 1024) return 0; // 32 MB safety cap
        char *p = (char *)realloc(b->data, ncap);
        if (!p) return 0;
        b->data = p;
        b->cap = ncap;
    }
    memcpy(b->data + b->len, ptr, n);
    b->len += n;
    b->data[b->len] = 0;
    return n;
}

bool NetGet(const char *url, char **out_buf, size_t *out_len, char *err, size_t err_size) {
    *out_buf = NULL;
    if (out_len) *out_len = 0;
    CURL *curl = curl_easy_init();
    if (!curl) {
        if (err) snprintf(err, err_size, "curl init failed");
        return false;
    }
    MemBuf b = {0};
    apply_common(curl, url);
    curl_easy_setopt(curl, CURLOPT_TIMEOUT, 30L);
    curl_easy_setopt(curl, CURLOPT_WRITEFUNCTION, write_mem);
    curl_easy_setopt(curl, CURLOPT_WRITEDATA, &b);
    CURLcode res = curl_easy_perform(curl);
    long code = 0;
    curl_easy_getinfo(curl, CURLINFO_RESPONSE_CODE, &code);
    curl_easy_cleanup(curl);
    if (res != CURLE_OK || code < 200 || code >= 300) {
        free(b.data);
        if (err) snprintf(err, err_size, res != CURLE_OK ? curl_easy_strerror(res) : "HTTP %ld", code);
        return false;
    }
    if (!b.data) {
        b.data = (char *)calloc(1, 1);
    }
    *out_buf = b.data;
    if (out_len) *out_len = b.len;
    return true;
}

static size_t write_file_cb(void *ptr, size_t size, size_t nmemb, void *userdata) {
    return fwrite(ptr, size, nmemb, (FILE *)userdata);
}

static int xfer_cb(void *clientp, curl_off_t dltotal, curl_off_t dlnow, curl_off_t ultotal, curl_off_t ulnow) {
    (void)ultotal; (void)ulnow;
    NetProgress *p = (NetProgress *)clientp;
    if (!p) return 0;
    p->downloaded = (double)dlnow;
    p->total = (double)dltotal;
    return p->cancel ? 1 : 0;
}

bool NetDownload(const char *url, const char *dest_path, NetProgress *prog, char *err, size_t err_size) {
    char tmp[512];
    snprintf(tmp, sizeof(tmp), "%s.tmp", dest_path);
    FILE *f = fopen(tmp, "wb");
    if (!f) {
        if (err) snprintf(err, err_size, "Cannot open %s", tmp);
        return false;
    }
    setvbuf(f, NULL, _IOFBF, 256 * 1024);

    CURL *curl = curl_easy_init();
    if (!curl) {
        fclose(f);
        remove(tmp);
        if (err) snprintf(err, err_size, "curl init failed");
        return false;
    }
    apply_common(curl, url);
    curl_easy_setopt(curl, CURLOPT_WRITEFUNCTION, write_file_cb);
    curl_easy_setopt(curl, CURLOPT_WRITEDATA, f);
    if (prog) {
        prog->downloaded = 0;
        prog->total = 0;
        curl_easy_setopt(curl, CURLOPT_NOPROGRESS, 0L);
        curl_easy_setopt(curl, CURLOPT_XFERINFOFUNCTION, xfer_cb);
        curl_easy_setopt(curl, CURLOPT_XFERINFODATA, prog);
    }
    CURLcode res = curl_easy_perform(curl);
    long code = 0;
    curl_easy_getinfo(curl, CURLINFO_RESPONSE_CODE, &code);
    curl_easy_cleanup(curl);
    fclose(f);

    if (res != CURLE_OK || code < 200 || code >= 300) {
        remove(tmp);
        if (err) {
            if (prog && prog->cancel) snprintf(err, err_size, "Cancelled");
            else if (res != CURLE_OK) snprintf(err, err_size, "%s", curl_easy_strerror(res));
            else snprintf(err, err_size, "HTTP %ld", code);
        }
        return false;
    }
    remove(dest_path);
    if (rename(tmp, dest_path) != 0) {
        remove(tmp);
        if (err) snprintf(err, err_size, "Rename failed");
        return false;
    }
    return true;
}

void NetUrlEncode(const char *src, char *dst, size_t dst_size) {
    static const char hex[] = "0123456789ABCDEF";
    size_t o = 0;
    for (const unsigned char *p = (const unsigned char *)src; *p && o + 4 < dst_size; p++) {
        unsigned char c = *p;
        if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.' || c == '~') {
            dst[o++] = (char)c;
        } else if (c == ' ') {
            dst[o++] = '+';
        } else {
            dst[o++] = '%';
            dst[o++] = hex[c >> 4];
            dst[o++] = hex[c & 15];
        }
    }
    dst[o] = 0;
}
