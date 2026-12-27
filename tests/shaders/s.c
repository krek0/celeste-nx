// The store of host/shaders.c on a made-up card: each step is another start of the console.
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/resource.h>
#include <sys/stat.h>
#include <sys/wait.h>
#include <unistd.h>
#include "switch.h"
#include "shaders.h"
#define INDEX "sdmc:/switch/celeste-nx/shaders.idx"
#define DATA "sdmc:/switch/celeste-nx/shaders.bin"
enum { MANY = 900 };
static int bad;
static void wrong(const char *what, int n) { if (bad++ < 10) fprintf(stderr, "WRONG: %s, %d\n", what, n); }

// The same number always gives the same key and data. Every tenth is only a key, a few are larger than the window.
static void key_of(int n, u8 *key) { for (int i = 0; i < SHADER_KEY; i++) key[i] = (n * 2654435761u >> (i % 4 * 8)) + i * n; }
static size_t size_of(int n) { return n % 10 == 9 ? 0 : n % 97 == 0 ? 300000 + n : 1 + n * 7919 % 24000; }
static u8 *data_of(int n) { size_t s = size_of(n); u8 *d = malloc(s + 1); u32 x = n + 1; for (size_t i = 0; i < s; i++) { x = x * 1103515245 + 12345; d[i] = x >> 16; } return d; }
static bool there(int n) {
    u8 key[SHADER_KEY]; size_t size = 0; key_of(n, key);
    if (!size_of(n)) return CelesteShaderKnown(key);
    u8 *got = CelesteShaderGet(key, &size), *want = data_of(n);
    if (got && (size != size_of(n) || memcmp(got, want, size))) wrong("other data", n);
    bool found = got; free(got); free(want);
    return found;
}
static void put(int n) { u8 key[SHADER_KEY], *d = data_of(n); key_of(n, key); CelesteShaderPut(key, d, size_of(n)); free(d); }

static void *busy(void *arg) { // Half of them ask for what the others put, while it is written
    int me = (int)(size_t)arg; unsigned x = me;
    for (int i = 0; i < MANY; i++) { if (me % 2) { x = x * 1103515245 + 12345; there(x / 65536 % MANY); } else if (i % 2 == me / 2) { put(i); if (!there(i)) wrong("just put, not there", i); if (i % 60 < 2) usleep(130000); } }
    return NULL;
}
static int from, to;
static void fill(void) { if (!CelesteShadersOpen()) wrong("not opened", 0); pthread_t t[4]; for (size_t i = 0; i < 4; i++) pthread_create(&t[i], NULL, busy, (void *)i); for (int i = 0; i < 4; i++) pthread_join(t[i], NULL); }
static void look(void) { if (!CelesteShadersOpen()) wrong("not opened", 0); int n = 0; for (int i = 0; i < MANY; i++) n += there(i); if (n < from || n > to) wrong("how many are there", n); }
static void again(void) { look(); for (int i = 0; i < MANY; i++) if (!there(i)) put(i); for (int i = 0; i < MANY; i++) if (!there(i)) wrong("put again, not there", i); }
static void full(void) { signal(SIGXFSZ, SIG_IGN); struct rlimit small = { 700000, 700000 }; setrlimit(RLIMIT_FSIZE, &small); from = to = 0; again(); usleep(1500000); for (int i = 0; i < MANY; i++) if (!there(i)) wrong("not in memory", i); }
static int after;
static void cut(void) { CelesteShadersOpen(); for (int i = 0; i < MANY; i++) { put(i); if (i % 100 == 0) usleep(20000); } usleep(1000000 + after); kill(getpid(), SIGKILL); }

static void start(const char *what, void (*step)(void), int least, int most) {
    from = least; to = most;
    fflush(stdout); pid_t child = fork(); int status;
    if (!child) { bad = 0; step(); fflush(stdout); exit(bad != 0); }
    waitpid(child, &status, 0);
    bool good = step == cut ? WIFSIGNALED(status) : WIFEXITED(status) && !WEXITSTATUS(status);
    if (!good) bad++;
    printf("%-34s %s\n", what, good ? "good" : "WRONG");
}
static off_t length(const char *path) { struct stat s; return stat(path, &s) ? 0 : s.st_size; }
static void flip(const char *path, off_t at) { FILE *f = fopen(path, "r+b"); fseek(f, at, SEEK_SET); int c = fgetc(f); fseek(f, at, SEEK_SET); fputc(c ^ 0x40, f); fclose(f); }

int main(void) {
    start("four threads, empty card", fill, 0, 0);
    start("next start", look, MANY, MANY);
    for (int i = 1; i < 6; i++) flip(DATA, length(DATA) / 6 * i);
    start("five wrong bytes in the data", again, MANY - 5, MANY - 1);
    start("after that", look, MANY, MANY);
    truncate(INDEX, length(INDEX) - 32 * 100 - 7);
    start("index cut in the middle of a line", again, MANY - 101, MANY - 1); // A hundred lines and a part of one
    start("after that", look, MANY, MANY);
    truncate(DATA, length(DATA) / 2);
    start("half of the data", again, 1, MANY - 1);
    start("after that", look, MANY, MANY);
    flip(INDEX, 3);
    start("another version of the driver", look, 0, 0);
    for (after = 2000; after < 200000; after = after * 5 / 2) {
        unlink(INDEX); unlink(DATA);
        start("switched off while it writes", cut, 0, 0);
        printf("  %lld KB of data, %lld lines\n", (long long)length(DATA) >> 10, (long long)length(INDEX) / 32);
        start("after that", again, 0, MANY);
        start("after that", look, MANY, MANY);
    }
    unlink(INDEX); unlink(DATA);
    start("no room on the card", full, 0, 0);
    start("after that", again, 0, MANY);
    start("after that", look, MANY, MANY);
    return bad != 0;
}
