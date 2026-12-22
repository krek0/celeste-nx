// What the graphics driver made of the effects of the game and of the mods, kept from one start to the next.
//
// It turns each of them into the program of the chip when it is first drawn: 0.1 to 0.6 s for the fog of a mod, in the
// first picture of a map, and the same again at every start. Mesa knows how to keep its half (util/disk_cache.h), the
// other half is kept by nvc0_program_translate. Both ask here.
//
// Two files, only added to: the data one after the other, and an index with a line for each. What is new waits until
// nothing came for a second, the picture does not wait for the card. A line without its data, or data that changed, is
// as if it was never there: a console that is switched off in the middle loses the last ones.
#include <errno.h>
#include <fcntl.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <switch.h>
#include <unistd.h>
#include <zlib.h>
#include "shaders.h"

#ifndef CELESTE_DRIVER
#error the version of the driver is missing
#endif
#define INDEX "sdmc:/switch/celeste-nx/shaders.idx"
#define DATA "sdmc:/switch/celeste-nx/shaders.bin"
static char index_path[320] = INDEX, data_path[320] = DATA;
void ShadersSetPaths(const char *idx, const char *dat) {
    if (idx && *idx) snprintf(index_path, sizeof(index_path), "%s", idx);
    if (dat && *dat) snprintf(data_path, sizeof(data_path), "%s", dat);
}
enum { SLOTS = 4096, WINDOW = 256 << 10, STEP = 128 << 10, MOST = 96 << 20, WAITING_MOST = 16 << 20 };

typedef struct { u8 key[SHADER_KEY]; u32 size, at, check; } Line; // As in the index. Its first line is the version of the driver
typedef struct Kept { Line line; void *waiting; struct Kept *next, *after; } Kept; // "waiting": not on the card yet
_Static_assert(sizeof(Line) == 32, "The index has another form");

static Mutex lock, card; // "card" for the two files and the window, taken first when both are
static CondVar more;
static Kept *slots[SLOTS], *first_waiting, **last_waiting = &first_waiting;
static int index_file = -1, data_file = -1;
static u32 index_end, data_end, waiting_size;
static bool opened, stopping;
static u64 last_put;
static Thread thread;
static struct { u8 *data; u32 at, size; } window;
static struct { u32 known, read, missed, made, damaged; u64 time; } count;

static u32 slot(const u8 *key) { return (key[0] | key[1] << 8) % SLOTS; }
static Kept *find(const u8 *key) {
    Kept *k = slots[slot(key)];
    while (k && memcmp(k->line.key, key, SHADER_KEY)) k = k->next;
    return k;
}
static Kept *add(const Line *line) {
    Kept *k = find(line->key);
    if (!k) {
        if (!(k = calloc(1, sizeof(*k)))) return NULL;
        k->next = slots[slot(line->key)]; slots[slot(line->key)] = k;
    }
    k->line = *line;
    return k;
}

static bool all(int file, void *data, size_t size, off_t at, bool out) {
    if (lseek(file, at, SEEK_SET) != at) return false;
    for (char *p = data; size;) {
        ssize_t n = out ? write(file, p, size) : read(file, p, size);
        if (n <= 0) { if (n < 0 && errno == EINTR) continue; return false; }
        p += n; size -= n;
    }
    return true;
}

// With "card" held: what is new goes to the card, its lines last.
static void write_waiting(void) {
    mutexLock(&lock);
    Kept *batch = first_waiting; u32 size = waiting_size, lines = 0;
    first_waiting = NULL; last_waiting = &first_waiting;
    mutexUnlock(&lock);
    if (!batch) return;
    for (Kept *k = batch; k; k = k->after) lines++;
    u8 *data = malloc(size + 1); Line *index = malloc(lines * sizeof(Line));
    bool ok = data && index && data_end + (u64)size <= MOST;
    u32 at = 0, n = 0;
    for (Kept *k = batch; ok && k; k = k->after) {
        memcpy(data + at, k->waiting, k->line.size); k->line.at = data_end + at; index[n++] = k->line; at += k->line.size;
    }
    // In parts: a picture that needs one that is already there waits for one of them at most.
    for (u32 part = 0; ok && part < at; part += STEP) {
        if (part) { mutexUnlock(&card); svcSleepThread(1000000); mutexLock(&card); }
        ok = all(data_file, data + part, at - part < STEP ? at - part : STEP, data_end + part, true);
    }
    ok = ok && !fsync(data_file) && all(index_file, index, lines * sizeof(Line), index_end, true) && !fsync(index_file);
    if (ok) { data_end += at; index_end += lines * sizeof(Line); }
    free(data); free(index);
    mutexLock(&lock);
    waiting_size -= size;
    // Refused by the card, or no room: they stay in memory for this time.
    for (Kept *k = batch, *after; ok && k; k = after) { after = k->after; free(k->waiting); k->waiting = NULL; k->after = NULL; }
    mutexUnlock(&lock);
    if (!ok) { printf("HOST shaders: %u could not be written, errno %d\n", lines, errno); opened = false; }
}

static void writer(void *unused) {
    (void)unused;
    mutexLock(&lock);
    while (!stopping) {
        if (!first_waiting) { condvarWait(&more, &lock); continue; }
        u64 quiet = armTicksToNs(armGetSystemTick() - last_put);
        if (quiet < 1000000000) { condvarWaitTimeout(&more, &lock, 1000000000 - quiet); continue; }
        mutexUnlock(&lock);
        mutexLock(&card); write_waiting(); mutexUnlock(&card);
        mutexLock(&lock);
    }
    mutexUnlock(&lock);
}

static void say(void) {
    printf("HOST shaders: %u known, %u read in %llu ms, %u new, %u asked for and not there, %u damaged, %u KB\n", count.known, count.read,
           (unsigned long long)armTicksToNs(count.time) / 1000000, count.made, count.missed, count.damaged, data_end >> 10);
}

static void stop(void) {
    mutexLock(&lock); stopping = true; condvarWakeAll(&more); mutexUnlock(&lock);
    threadWaitForExit(&thread); threadClose(&thread);
    mutexLock(&card);
    if (opened) write_waiting();
    opened = false;
    close(index_file); close(data_file); index_file = data_file = -1;
    mutexUnlock(&card);
    say();
}

bool CelesteShadersOpen(void) {
    static bool asked;
    if (asked) return opened;
    asked = true;
    u64 start = armGetSystemTick();
    mutexInit(&lock); mutexInit(&card); condvarInit(&more);
    index_file = open(index_path, O_RDWR | O_CREAT, 0666); data_file = open(data_path, O_RDWR | O_CREAT, 0666);
    struct stat index, data;
    if (index_file < 0 || data_file < 0 || fstat(index_file, &index) || fstat(data_file, &data)) {
        printf("HOST shaders: cannot be kept, errno %d\n", errno);
        if (index_file >= 0) close(index_file);
        if (data_file >= 0) close(data_file);
        return false;
    }
    u32 lines = index.st_size < 1 << 26 ? index.st_size / sizeof(Line) : 0;
    Line version = { .size = sizeof(Line) }, *line = malloc(lines * sizeof(Line) + 1);
    _Static_assert(sizeof(CELESTE_DRIVER) > SHADER_KEY, "too short");
    memcpy(version.key, CELESTE_DRIVER, SHADER_KEY);
    bool same = lines && line && data.st_size < MOST / 4 * 3 && all(index_file, line, lines * sizeof(Line), 0, false) && !memcmp(line, &version, sizeof(Line));
    if (same) {
        // A line that was only half written is written over.
        index_end = lines * sizeof(Line); data_end = data.st_size;
        for (u32 i = 1; i < lines; i++) if ((u64)line[i].at + line[i].size <= data_end && add(&line[i])) count.known++;
        opened = true;
    } else {
        index_end = sizeof(Line); data_end = 0;
        opened = !ftruncate(index_file, 0) && !ftruncate(data_file, 0) && all(index_file, &version, sizeof(Line), 0, true) && !fsync(index_file);
    }
    free(line);
    if (opened && (R_FAILED(threadCreate(&thread, writer, NULL, NULL, 0x4000, 0x2c, -2)) || R_FAILED(threadStart(&thread)))) opened = false;
    printf("HOST shaders: %u known, %llu ms\n", count.known, (unsigned long long)armTicksToNs(armGetSystemTick() - start) / 1000000);
    if (opened) atexit(stop);
    else { close(index_file); close(data_file); index_file = data_file = -1; }
    return opened;
}

bool CelesteShaderKnown(const uint8_t *key) {
    mutexLock(&lock);
    bool known = find(key);
    mutexUnlock(&lock);
    return known;
}

void *CelesteShaderGet(const uint8_t *key, size_t *size) {
    u64 start = armGetSystemTick();
    void *data = NULL;
    mutexLock(&lock);
    Kept *k = find(key);
    if (!k || !k->line.size) { count.missed++; mutexUnlock(&lock); return NULL; }
    Line line = k->line;
    if ((data = malloc(line.size)) && k->waiting) { memcpy(data, k->waiting, line.size); mutexUnlock(&lock); *size = line.size; return data; }
    mutexUnlock(&lock);
    if (!data) return NULL;

    mutexLock(&card);
    mutexLock(&lock); line = k->line; mutexUnlock(&lock); // Its place, if it was being written
    bool ok = false;
    if (data_file >= 0) {
        // Those of one map were written one after the other: the next ones come with this one.
        if (line.size > WINDOW || (!window.data && !(window.data = malloc(WINDOW)))) ok = all(data_file, data, line.size, line.at, false);
        else {
            if (line.at < window.at || line.at + line.size > window.at + window.size) {
                u32 much = data_end - line.at < WINDOW ? data_end - line.at : WINDOW;
                window.at = line.at; window.size = all(data_file, window.data, much, line.at, false) ? much : 0;
            }
            if ((ok = line.size <= window.size)) memcpy(data, window.data + (line.at - window.at), line.size);
        }
    }
    mutexUnlock(&card);
    ok = ok && crc32(0, data, line.size) == line.check;
    mutexLock(&lock);
    if (ok) { count.read++; count.time += armGetSystemTick() - start; }
    else { count.damaged++; k->line.size = 0; } // It will be made again, and its new line comes after the old one
    mutexUnlock(&lock);
    if (!ok) { free(data); return NULL; }
    *size = line.size;
    return data;
}

void CelesteShaderPut(const uint8_t *key, const void *data, size_t size) {
    if (size > STEP * 32) return;
    void *copy = malloc(size + 1);
    if (!copy) return;
    if (size) memcpy(copy, data, size);
    Line line = { .size = size, .check = crc32(0, copy, size) };
    memcpy(line.key, key, SHADER_KEY);
    mutexLock(&lock);
    Kept *k = find(key);
    if (!opened || stopping || waiting_size + size > WAITING_MOST || (k && (k->waiting || k->line.size == size)) || !(k = add(&line))) { mutexUnlock(&lock); free(copy); return; }
    k->waiting = copy; k->after = NULL; *last_waiting = k; last_waiting = &k->after;
    waiting_size += size; count.made++; last_put = armGetSystemTick();
    condvarWakeAll(&more);
    mutexUnlock(&lock);
}

void CelesteShaderForget(const uint8_t *key) {
    mutexLock(&lock);
    Kept *k = find(key);
    if (k && !k->waiting) k->line.size = 0;
    mutexUnlock(&lock);
}
