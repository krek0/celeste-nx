// The runtime's own layer above, pal_io_libnx.h: one reader never waits for another file, and a read at a place never moves
// the reader of the same file. Built twice: with the host's function that reads at a place, and without.
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <pthread.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <time.h>
#include <unistd.h>
#include "pal/System.Native/pal_io_libnx.h"

enum { FILES = 200, SIZE = 300000 };
static __handle handles[FILES]; static int handle_of[4096]; static int slow = -1;
int FindDevice(const char *name) { (void)name; return 1; }
__handle *__get_handle(int fd) { return fd >= 0 && fd < 4096 && handle_of[fd] ? &handles[handle_of[fd] - 1] : NULL; }
extern ssize_t __real_read(int fd, void *buffer, size_t size);
ssize_t __wrap_read(int fd, void *buffer, size_t size) { if (fd == slow) sleep(1); return __real_read(fd, buffer, size); }
#ifdef HOST
#undef pread
ssize_t HostReadAt(int fd, void *buffer, size_t size, off_t offset) { return pread(fd, buffer, size, offset); }
#define pread(fd, buffer, size, offset) LibnxPositionedIO(fd, buffer, size, offset, false)
#endif
static int fds[FILES], wrong; static unsigned char content[SIZE]; static volatile int ending;
#define CHECK(ok, ...) do { if (!(ok)) { printf("WRONG: " __VA_ARGS__); puts(""); wrong++; } } while (0)
static double now(void) { struct timespec t; clock_gettime(CLOCK_MONOTONIC, &t); return t.tv_sec + t.tv_nsec / 1e9; }
static void *long_read(void *arg) { char c[10]; (void)arg; CHECK(read(slow, c, 10) == 10, "the long read"); return NULL; }
static void *elsewhere(void *arg) {
    int fd = dup(fds[1]); unsigned s = 5 + (int)(long)arg; unsigned char room[4000]; handle_of[fd] = handle_of[fds[1]];
    while (!ending) { off_t from = rand_r(&s) % SIZE; ssize_t n = pread(fd, room, 4000, from), left = SIZE - from; CHECK(n == (left < 4000 ? left : 4000) && !memcmp(room, content + from, n), "at %ld: %ld", (long)from, (long)n); }
    return NULL;
}
int main(void) {
    for (int i = 0; i < SIZE; i++) content[i] = i * 2654435761u >> 13;
    for (int i = 0; i < FILES; i++) {
        char name[30]; sprintf(name, "p%d.bin", i); int fd = open(name, O_RDWR | O_CREAT | O_TRUNC, 0644);
        fds[i] = fd; handles[i].device = 1; handle_of[fd] = i + 1; CHECK(write(fd, content, i < 2 ? SIZE : 100) > 0, "write"); lseek(fd, 0, SEEK_SET);
    }
    pthread_t t[4]; slow = fds[0]; pthread_create(&t[0], NULL, long_read, NULL); usleep(100000);
    int same = 0; double begin = now();
    for (int i = 1; i < FILES; i++) if (LibnxLockOf(fds[i]) == LibnxLockOf(slow)) same++; else lseek(fds[i], 1, SEEK_SET);
    CHECK(now() - begin < 0.5 && same < 3, "a file waited for the long read of another, %d share its lock", same); pthread_join(t[0], NULL);
    double at = now(); pthread_create(&t[0], NULL, long_read, NULL); usleep(100000); lseek(slow, 0, SEEK_CUR); CHECK(now() - at > 0.9, "the position moved during a read"); pthread_join(t[0], NULL);
    for (long i = 0; i < 4; i++) pthread_create(&t[i], NULL, elsewhere, (void *)i);
    unsigned char room[5000]; long total = 0;
    for (double end = now() + 1.5; now() < end;) {
        lseek(fds[1], 0, SEEK_SET);
        for (ssize_t n, from = 0; (n = read(fds[1], room, 5000)) > 0; from += n, total += n) CHECK(!memcmp(room, content + from, n), "in order, at %ld", (long)from);
    }
    ending = 1; for (int i = 0; i < 4; i++) pthread_join(t[i], NULL);
    printf("the runtime's layer: %ld MB in order next to four readers, %d wrong\n", total >> 20, wrong);
    return wrong != 0;
}
