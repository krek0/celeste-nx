#pragma once
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

typedef struct {
    volatile bool cancel;
    double downloaded;
    double total;
    char status[160];
} NetProgress;

bool NetInit(void);
void NetExit(void);

// Fetches URL into a newly allocated NUL-terminated buffer (caller frees).
bool NetGet(const char *url, char **out_buf, size_t *out_len, char *err, size_t err_size);

// Streams URL to dest_path via dest_path.tmp + atomic rename.
bool NetDownload(const char *url, const char *dest_path, NetProgress *prog, char *err, size_t err_size);

// URL-encodes src into dst.
void NetUrlEncode(const char *src, char *dst, size_t dst_size);
