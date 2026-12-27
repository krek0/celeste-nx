// Videos made ahead (host/video.c) against Theorafile alone: the same calls, in a random order, have to give the same answers.
#include <pthread.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#include <theorafile.h>
int p_fopen(const char *, OggTheora_File *), p_eos(OggTheora_File *), p_readvideo(OggTheora_File *, char *, int), p_readaudio(OggTheora_File *, float *, int);
void p_close(OggTheora_File *), p_reset(OggTheora_File *);
int tf_readvideo2(OggTheora_File *, char *, int, ogg_int64_t *);
void tf_granpos_dec(OggTheora_File *, ogg_int64_t, double *, ogg_int64_t *);
size_t tf_gettheorasize(void);

static char **names; static int count, seconds, wrong; static long pictures, resets, ends;
static double now(void) { struct timespec t; clock_gettime(CLOCK_MONOTONIC, &t); return t.tv_sec + t.tv_nsec * 1e-9; }
#define BAD(...) do { if (__atomic_add_fetch(&wrong, 1, __ATOMIC_RELAXED) < 12) { printf("WRONG %s: ", name); printf(__VA_ARGS__); putchar('\n'); } } while (0)

static void *play(void *number) {
    unsigned dice = 7 + 31 * (unsigned)(size_t)number;
    double end = now() + seconds;
    for (int turn = (int)(size_t)number; now() < end; turn++) {
        const char *name = names[turn % count];
        OggTheora_File *a = malloc(tf_gettheorasize()), *b = malloc(tf_gettheorasize());
        if (tf_fopen(name, a) || p_fopen(name, b)) { BAD("not opened"); free(a); free(b); return NULL; }
        int w, h; double fps; th_pixel_fmt kind;
        tf_videoinfo(a, &w, &h, &fps, &kind);
        size_t size = (size_t)w * h, half = kind == TH_PF_444 ? size : (size_t)(w / 2) * (kind == TH_PF_420 ? h / 2 : h); size += 2 * half;
        char *x = malloc(size), *y = malloc(size); float s[8192], q[8192];
        double last = -1, until = now() + (turn % 2 ? 1 : 3);
        // The game reads until the first picture, whatever the packets before it are.
        while (now() < until && now() < end) {
            int what = rand_r(&dice) % 40;
            if (what == 0) { tf_reset(a); p_reset(b); last = -1; __atomic_add_fetch(&resets, 1, __ATOMIC_RELAXED); }
            else if (what < 12 && tf_hasaudio(a)) {
                int n = 1 + rand_r(&dice) % 8192, i = tf_readaudio(a, s, n), j = p_readaudio(b, q, n);
                if (i != j || memcmp(s, q, i * sizeof *s)) BAD("sound, %d instead of %d", i, j);
            } else {
                int n = what < 32 ? 1 : 1 + rand_r(&dice) % (turn % 2 ? 4 : 60), i, j = p_readvideo(b, y, n);
                ogg_int64_t place = -1;
                i = what & 1 ? tf_readvideo(a, x, n) : tf_readvideo2(a, x, n, &place);
                if (i != j || i && memcmp(x, y, size)) BAD("%d pictures: %d instead of %d%s", n, i, j, i == j ? ", another picture" : "");
                if (i && place >= 0) {
                    double at; tf_granpos_dec(a, place, &at, NULL);
                    if (at < last || at > 100000) BAD("time goes from %f to %f", last, at);
                    last = at;
                }
                __atomic_add_fetch(&pictures, i, __ATOMIC_RELAXED);
            }
            if (tf_eos(a) != p_eos(b)) BAD("the end: %d instead of %d", tf_eos(a), p_eos(b));
            if (p_eos(b)) { __atomic_add_fetch(&ends, 1, __ATOMIC_RELAXED); if (rand_r(&dice) % 3 == 0) { tf_reset(a); p_reset(b); last = -1; } }
        }
        tf_close(a); p_close(b); free(a); free(b); free(x); free(y);
    }
    return NULL;
}

int main(int argc, char **argv) {
    seconds = atoi(argv[1]); names = argv + 2; count = argc - 2;
    pthread_t threads[3];
    for (size_t i = 0; i < 3; i++) pthread_create(&threads[i], NULL, play, (void *)i);
    for (int i = 0; i < 3; i++) pthread_join(threads[i], NULL);
    printf("%d videos, %ld pictures, started again %ld times, %ld times at the end, %d wrong\n", count, pictures, resets, ends, wrong);
    return wrong != 0 || pictures < 20;
}
