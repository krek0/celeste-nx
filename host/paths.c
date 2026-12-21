#include "paths.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifndef HOST_DEFAULT_DIR
#define HOST_DEFAULT_DIR "/switch/celeste-nx"
#endif

static char base_dir[256] = HOST_DEFAULT_DIR;
static char sd_dir[272] = "sdmc:" HOST_DEFAULT_DIR;

static void apply_dir(const char *dir) {
    if (!dir || !*dir) return;
    if (!strncmp(dir, "sdmc:", 5)) dir += 5;
    if (dir[0] != '/') return;
    size_t len = strlen(dir);
    while (len > 1 && dir[len - 1] == '/') len--;
    if (len >= sizeof(base_dir)) return;
    memcpy(base_dir, dir, len);
    base_dir[len] = 0;
    snprintf(sd_dir, sizeof(sd_dir), "sdmc:%s", base_dir);
}

void HostBaseDirInit(const char *argv0) {
    const char *env = getenv("CELESTE_BASE_DIR");
    if (env && *env) {
        apply_dir(env);
        return;
    }
    if (argv0 && *argv0) {
        const char *p = !strncmp(argv0, "sdmc:", 5) ? argv0 + 5 : argv0;
        const char *slash = strrchr(p, '/');
        if (slash && slash > p) {
            char dir[256];
            size_t len = (size_t)(slash - p);
            if (len < sizeof(dir)) {
                memcpy(dir, p, len);
                dir[len] = 0;
                apply_dir(dir);
            }
        }
    }
}

const char *HostBaseDir(void) { return base_dir; }
const char *HostSdDir(void) { return sd_dir; }

void HostPath(char *out, size_t size, const char *rel) {
    if (!rel || !*rel) snprintf(out, size, "%s", sd_dir);
    else snprintf(out, size, "%s/%s", sd_dir, rel);
}
