// Start-up file cache, in the spirit of the prefetchers of desktop systems.
//
// The SD driver answers slowly, and one core waits for it for seconds while the
// two others are idle. The files and "does it exist" questions of the previous
// start are kept as a list; two threads go through it ahead of the game, which
// then finds the answers in memory. Nothing is kept between two starts except
// that list of names, and of the places read in the largest files: every content
// comes from the card during this very start.
//
// The cache sits in front of the driver's own table, so every caller sees it.
// Whatever writes, renames or removes a path first drops what is known of it.
// It ends with the loading screen; later calls go straight to the driver.
#include <errno.h>
#include <fcntl.h>
#include <malloc.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <strings.h>
#include <sys/iosupport.h>
#include <sys/stat.h>
#include <switch.h>
#include "packed.h"

#define FOLDER "/switch/celeste-nx"
#define LIST "sdmc:" FOLDER "/boot-list.txt"
static char list_path[384] = LIST;
void BootCacheSetListPath(const char *path) {
    if (path && *path) snprintf(list_path, sizeof(list_path), "%s", path);
}
enum { BUCKETS = 8192, MOST_ENTRIES = 24000, LONGEST = 700, CHUNK = 1 << 20 };
#ifndef BIGGEST
#define BIGGEST ((size_t)24 << 20)   // larger files are read in places, not as a whole
#endif
#ifndef WINDOW
#define WINDOW ((size_t)96 << 20)    // large files read ahead and not used yet
#endif
#define SMALL ((size_t)128 << 10)    // these never wait behind large ones

enum { PENDING, LOADING, READY, GONE };   // GONE: ask the driver
// Of a file that is not worth reading whole, a large archive most of the time: the places the game read the last time.
// The same states: whoever comes first reads the place, once for all its uses.
typedef struct { s64 start; size_t size, got; u8 *data; unsigned order; u8 state; } Piece;
typedef struct Entry {
    struct Entry *chain;
    struct stat st;
    u8 *data;
    size_t size, touched;      // of data; bytes the game read this time
    size_t length;             // of the file, when it was opened
    int error;                 // errno of a failed stat, or 0
    int refs;                  // open descriptors on data
    unsigned opens, wanted;    // this time; last time (left to serve)
    unsigned order;            // first use this time, 0 when not used
    bool whole, stats, held;   // whole: has or wants data. held: counted in the window
    bool written, listed;      // written: changed by the game, never kept again. listed: from the last start
    bool sized;                // st and length are those of the file on the card now
    bool busy, dropped;        // the pieces: a reader has the file open; they are not kept any more
    unsigned piece_count, place_count, place_room;
    size_t piece_bytes;
    Piece *pieces, *places;    // from the last start; read on the card during this one
    u8 state;
    char path[];
} Entry;

// Same layout as the driver's private struct at the pinned libnx revision; its size is checked.
typedef struct { FsFile fd; int flags; s64 offset; FsTimeStampRaw timestamps; } DriverFile;
typedef struct File {
    DriverFile real; Entry *cached, *noted, *pieced; s64 offset; bool archive;
    bool parked;               // closed on the card, opened again when it is used
    _Atomic int users;         // operations under way
    u64 used;
    char *path;                // only when it can be parked: opened for reading, with an ordinary name
    struct File *next, **link;
    Packed *packed;            // a file inside an archive, read through "archive_file"
    struct File *archive_file;
} File;

static const devoptab_t *driver;
static devoptab_t front;
static Mutex lock;
static CondVar changed;
static Entry *buckets[BUCKETS], **plan;
static unsigned entry_count, plan_count, next_order;
static size_t held_bytes;
static _Atomic bool active, stopping, finished;   // finished: the readers are gone, nothing is left to forget
static bool installed;
static char cwd[LONGEST] = FOLDER "/";
static char *old_list;
static Thread readers[2];
static bool started[2];
static struct { unsigned files, stats, missed, waited, lazy, pieces, late; u64 bytes, wait_ticks, piece_bytes; } count;
static struct { u64 ended, stalled, bytes; unsigned done; } work[2];
static u64 began;

// One spelling per file: absolute, without "." or "..". Paths outside ASCII are left to the driver.
// UNUSUAL ones may get another answer from the driver than their short form: only used to forget.
enum { FOREIGN, UNUSUAL, CLEAN };
static int normal(const char *path, char out[LONGEST]) {
    const char *colon = strchr(path, ':');
    if (colon) path = colon + 1;
    size_t n = 0;
    int kind = CLEAN;
    if (*path != '/') { n = strlen(cwd); memcpy(out, cwd, n); while (n && out[n - 1] == '/') n--; }
    while (*path) {
        if (*path == '/') path++;
        size_t length = strcspn(path, "/");
        if (!length) { if (*path || n) kind = UNUSUAL; continue; }
        if (length == 1 && path[0] == '.') { path++; kind = UNUSUAL; continue; }
        if (length == 2 && path[0] == '.' && path[1] == '.') {
            kind = UNUSUAL;
            while (n && out[--n] != '/') {}
            path += 2; continue;
        }
        if (n + length + 2 > LONGEST) return FOREIGN;
        out[n++] = '/';
        for (size_t i = 0; i < length; i++) {
            unsigned char c = path[i];
            if (c < 32 || c > 126) return FOREIGN;
            out[n++] = c;
        }
        path += length;
    }
    if (!n) out[n++] = '/';
    out[n] = 0;
    return kind;
}
// The card ignores case, and so does the table.
static unsigned slot(const char *path) {
    unsigned h = 2166136261u;
    for (; *path; path++) h = (h ^ (unsigned char)(*path >= 'A' && *path <= 'Z' ? *path + 32 : *path)) * 16777619u;
    return h % BUCKETS;
}
// The functions below named *_locked expect the lock.
static Entry *find_locked(const char *path, bool create) {
    unsigned b = slot(path);
    for (Entry *e = buckets[b]; e; e = e->chain) if (!strcasecmp(e->path, path)) return e;
    if (!create || entry_count >= MOST_ENTRIES) return NULL;
    Entry *e = calloc(1, sizeof(Entry) + strlen(path) + 1);
    if (!e) return NULL;
    strcpy(e->path, path);
    e->state = GONE; e->chain = buckets[b]; buckets[b] = e; entry_count++;
    return e;
}
static void release_locked(Entry *e) {
    if (e->refs) return;
    for (unsigned i = 0; i < e->piece_count; i++) {
        Piece *p = &e->pieces[i];
        if (p->state == LOADING) continue;   // whoever reads it gives it back
        free(p->data); p->data = NULL; p->state = GONE;
    }
    e->dropped = true;
    if (!e->data) return;
    free(e->data); e->data = NULL;
    if (e->held) { e->held = false; held_bytes -= e->size; condvarWakeAll(&changed); }
}
static void wait_locked(Entry *e) {
    if (e->state != LOADING) return;
    u64 start = armGetSystemTick();
    count.waited++;
    while (e->state == LOADING) condvarWait(&changed, &lock);
    count.wait_ticks += armGetSystemTick() - start;
}
static void drop_locked(Entry *e) {
    e->written = true;
    wait_locked(e);   // the card refuses to write a file that is still open for reading
    while (e->busy) condvarWait(&changed, &lock);
    e->state = GONE; e->whole = e->stats = false;
    if (!e->refs) e->sized = false;
    release_locked(e);
}
static void note_locked(Entry *e) { if (!e->order) e->order = ++next_order; }

static void changing(const char *path, bool below) {
    char key[LONGEST];
    if (finished || normal(path, key) == FOREIGN) return;
    mutexLock(&lock);
    if (below) {
        size_t n = strlen(key);
        for (unsigned b = 0; b < BUCKETS; b++) for (Entry *e = buckets[b]; e; e = e->chain)
            if (!strncasecmp(e->path, key, n) && (!e->path[n] || e->path[n] == '/')) drop_locked(e);
    } else {
        // Created even when unknown, so that a later answer about it is not kept either.
        Entry *e = find_locked(key, true);
        if (e) drop_locked(e);
    }
    mutexUnlock(&lock);
}

static struct _reent *own(void) { struct _reent *r = __getreent(); r->deviceData = driver->deviceData; return r; }

// Reads the whole file with the driver. The caller made the entry LOADING, so nobody else touches it.
static bool read_whole(struct _reent *r, Entry *e) {
    DriverFile file = {0};
    u8 *data = NULL; size_t size = 0, done = 0; struct stat st;
    if (driver->open_r(r, &file, e->path, O_RDONLY, 0) < 0) return false;
    bool ok = driver->fstat_r(r, &file, &st) == 0 && st.st_size > 0 && (size_t)st.st_size <= BIGGEST;
    if (ok) { size = st.st_size; data = malloc(size); ok = data != NULL; }
    while (ok && done < size) {
        ssize_t n = driver->read_r(r, &file, (char *)data + done, size - done < CHUNK ? size - done : CHUNK);
        if (n <= 0) ok = false; else done += n;
    }
    driver->close_r(r, &file);
    if (!ok) { free(data); return false; }
    e->data = data; e->size = e->length = size; e->st = st; e->error = 0; e->sized = true;
    return true;
}
static void loaded_locked(Entry *e, bool ok) {
    if (ok) {
        e->state = READY; e->stats = true; count.bytes += e->size;
        if (e->size > SMALL) { e->held = true; held_bytes += e->size; }
    }
    else { e->state = GONE; e->whole = false; }
    condvarWakeAll(&changed);
}

// ---- Files read in places ----

enum { GAP = 64 << 10, MOST_PIECES = 512, MOST_PLACES = 4096 };
#define PIECES_FILE ((size_t)16 << 20)   // kept of one file, and of all
#define PIECES_ALL ((size_t)64 << 20)
static Mutex places_lock;      // the last one to take
static unsigned place_order;

// What was read on the card itself.
static void place_note(Entry *e, s64 start, size_t size) {
    if (!active) return;
    mutexLock(&places_lock);
    Piece *last = e->place_count ? &e->places[e->place_count - 1] : NULL;
    if (last && start >= last->start && start <= last->start + (s64)last->size) {
        if (start + (s64)size > last->start + (s64)last->size) last->size = start + size - last->start;
    } else if (active && e->place_count < MOST_PLACES) {
        if (e->place_count == e->place_room) {
            unsigned room = e->place_room ? e->place_room * 2 : 16;
            Piece *more = realloc(e->places, room * sizeof(Piece));
            if (more) { e->places = more; e->place_room = room; }
        }
        if (e->place_count < e->place_room) e->places[e->place_count++] = (Piece){ .start = start, .size = size, .order = ++place_order };
    }
    mutexUnlock(&places_lock);
}
static ssize_t card_read(struct _reent *r, File *file, DriverFile *from, char *out, size_t size) {
    s64 at = from->offset;
    ssize_t n = driver->read_r(r, from, out, size);
    if (n > 0 && file->noted) place_note(file->noted, at, n);
    return n;
}
static void piece_read(struct _reent *r, DriverFile *file, Piece *p, u8 **data, size_t *size) {
    *size = 0;
    if (!(*data = malloc(p->size))) return;
    file->offset = p->start;
    while (*size < p->size) {
        ssize_t n = driver->read_r(r, file, (char *)*data + *size, p->size - *size);
        if (n <= 0) break;   // an error, or the file is shorter than it was
        *size += n;
    }
}
static void piece_done_locked(Entry *e, Piece *p, u8 *data, size_t size) {
    if (size && !e->dropped) { p->data = data; p->got = size; p->state = READY; count.pieces++; count.piece_bytes += size; }
    else { free(data); p->state = GONE; }
    condvarWakeAll(&changed);
}
static bool hold(struct _reent *r, File *file);
static void let_go(File *file);
static bool piece_ready(struct _reent *r, File *file, Entry *e, Piece *p) {
    mutexLock(&lock);
    if (p->state == PENDING) {
        // The readers are late.
        p->state = LOADING; mutexUnlock(&lock);
        u8 *data = NULL; size_t size = 0;
        if (hold(r, file)) {
            DriverFile cursor = file->real;
            piece_read(r, &cursor, p, &data, &size);
            let_go(file);
        }
        mutexLock(&lock); piece_done_locked(e, p, data, size); count.late++;
    }
    if (p->state == LOADING) {
        u64 start = armGetSystemTick();
        count.waited++;
        while (p->state == LOADING) condvarWait(&changed, &lock);
        count.wait_ticks += armGetSystemTick() - start;
    }
    bool ready = p->state == READY;
    mutexUnlock(&lock);
    return ready;
}
static bool entry_known(Entry *e, struct stat *st) {
    mutexLock(&lock);
    bool known = e->sized;
    if (known && st) *st = e->st;
    mutexUnlock(&lock);
    return known;
}

// Files opened before the cache was there (the logs of the host) only have the driver's smaller struct.
static void *early[16];
static unsigned early_count;
static bool is_early(const void *fd) {
    for (unsigned i = 0; i < early_count; i++) if (early[i] == fd) return true;
    return false;
}

// Archives stay open and are read through small buffers, a few kilobytes for each question to the card, which answers
// about as fast for a hundred. Read further than asked when a read goes on where another one ended.
// The windows are shared by all archives: several files of the same one are often read in turns.
enum { WINDOWS = 12, FIRST = 32 << 10, MOST = 128 << 10 };
typedef struct { const void *owner; s64 start; size_t size, step; u64 used; u8 *data; bool busy; } Window;
static Window windows[WINDOWS];
static Mutex windows_lock;
static u64 windows_clock;

static bool is_archive(const char *path) { size_t n = strlen(path); return n > 4 && !strcasecmp(path + n - 4, ".zip"); }
static Window *window_take(const File *file, s64 at, bool *known) {
    Window *best = NULL;
    mutexLock(&windows_lock);
    for (int i = 0; i < WINDOWS; i++) {
        Window *w = &windows[i];
        if (w->busy) continue;
        if (w->owner == file && at >= w->start && at <= w->start + (s64)w->size) { best = w; *known = true; break; }
        if (!best || w->used < best->used) best = w;
    }
    if (best) { best->busy = true; best->used = ++windows_clock; }
    mutexUnlock(&windows_lock);
    return best;
}
static void window_give(Window *w, bool done, const File *owner) {
    mutexLock(&windows_lock);
    w->owner = owner; w->busy = !done;
    mutexUnlock(&windows_lock);
}
static void windows_forget(const File *file) {
    mutexLock(&windows_lock);
    for (int i = 0; i < WINDOWS; i++) if (windows[i].owner == file) windows[i].owner = NULL;
    mutexUnlock(&windows_lock);
}
// "from" is the file with the place to read, which moves: its own, or a copy when several threads read at once.
static ssize_t archive_read(struct _reent *r, File *file, DriverFile *from, char *out, size_t size) {
    s64 begin = from->offset, at = begin;
    bool known = false;   // it holds what comes at this place, or just before
    Window *w = size && size < MOST ? window_take(file, at, &known) : NULL;
    if (w && !w->data && !(w->data = malloc(MOST))) { window_give(w, true, NULL); w = NULL; }
    if (!w) return card_read(r, file, from, out, size);
    size_t done = 0;
    if (known) {
        size_t skip = at - w->start;
        done = w->size - skip < size ? w->size - skip : size;
        memcpy(out, w->data + skip, done);
        at += done;
    }
    ssize_t result = done;
    if (done < size) {
        size_t step = known ? w->step * 2 : FIRST, rest = size - done;
        if (step > MOST) step = MOST;
        if (step < rest) step = rest;
        window_give(w, false, NULL);   // what it held is being replaced
        known = false;
        from->offset = at;
        ssize_t n = card_read(r, file, from, (char *)w->data, step);
        if (n >= 0) {
            w->start = at; w->size = n; w->step = step; known = true;
            size_t part = (size_t)n < rest ? (size_t)n : rest;
            memcpy(out + done, w->data, part);
            result = done + part;
        } else if (!done) result = n;   // otherwise the next read gets the error
    }
    from->offset = begin + (result > 0 ? result : 0);
    window_give(w, true, known ? file : NULL);
    return result;
}

// The runtime keeps every program file open, Everest every archive and every program of a mod, FMOD every bank. The console
// refuses to create a file when about 500 are open: a game with 136 mods could not save anything. Past KEEP_OPEN, the files
// that were used least recently are closed on the card, and opened again at the same place when somebody reads them.
enum { KEEP_OPEN = 320 };
static Mutex park_lock;        // taken after "lock" when both are
static File *files;
static u64 park_clock;
static _Atomic int open_now, open_most, parked_now, reopened;
static size_t early_back;

static void park_locked(struct _reent *r) {
    int error = r->_errno;
    while (open_now >= KEEP_OPEN) {
        File *oldest = NULL;
        for (File *f = files; f; f = f->next)
            if (!f->parked && !f->cached && !f->users && (!oldest || f->used < oldest->used)) oldest = f;
        if (!oldest) break;
        driver->close_r(r, &oldest->real);
        oldest->parked = true; open_now--; parked_now++;
    }
    r->_errno = error;
}
static bool reopen_locked(struct _reent *r, File *file) {
    DriverFile again = {0};
    r->deviceData = driver->deviceData;
    if (driver->open_r(r, &again, file->path, O_RDONLY, 0) < 0) return false;
    again.offset = file->real.offset; again.flags = file->real.flags;
    file->real = again; file->parked = false;
    parked_now--; reopened++;
    int now = ++open_now;
    if (now > open_most) open_most = now;
    return true;
}
// Around everything that uses an open file. False: it could not be opened again, and errno says why.
static bool hold(struct _reent *r, File *file) {
    if (!file->path) return true;
    mutexLock(&park_lock);
    file->used = ++park_clock; file->users++;
    bool ok = !file->parked;
    if (!ok) {
        park_locked(r);
        ok = reopen_locked(r, file);
        if (!ok) file->users--;
    }
    mutexUnlock(&park_lock);
    return ok;
}
static void let_go(File *file) { if (file->path) file->users--; }
static void can_park(File *file, const char *key) {
    if (!(file->path = strdup(key))) return;
    mutexLock(&park_lock);
    file->used = ++park_clock;
    file->next = files; file->link = &files;
    if (files) files->link = &file->next;
    files = file;
    mutexUnlock(&park_lock);
}
static void make_room(struct _reent *r) {
    if (open_now < KEEP_OPEN) return;
    mutexLock(&park_lock); park_locked(r); mutexUnlock(&park_lock);
}
// The card refuses to write, rename or remove a file that is open. A parked one answers the same: it is opened again, and
// the lock stays until the card has answered, or another thread could park it in between.
static void wake_locked(struct _reent *r, const char *path) {
    char key[LONGEST];
    if (!parked_now || normal(path, key) == FOREIGN) return;
    int error = r->_errno;
    size_t n = strlen(key);
    for (File *f = files; f; f = f->next)
        if (f->parked && !strncasecmp(f->path, key, n) && (!f->path[n] || f->path[n] == '/')) reopen_locked(r, f);
    r->_errno = error;
}
// What files still open hold in memory is given back, the card has it: all of them when the start is over, before that
// only those that were read to the end. The runtime copies a program and never closes it: 341 MB with 136 mods, and the
// readers waited for that room during the whole start. With "lock" held.
static size_t hand_back_locked(bool all) {
    size_t bytes = 0;
    mutexLock(&park_lock);
    for (File *f = files; f; f = f->next) {
        Entry *e = f->cached;
        if (all && f->pieced && !f->users) {
            Entry *in = f->pieced;
            f->pieced = NULL;
            if (!--in->refs) release_locked(in);
        }
        if (!e || f->users || e->written) continue;
        if (!all && (e->refs > 1 || __atomic_load_n(&e->touched, __ATOMIC_RELAXED) < e->size)) continue;
        f->real = (DriverFile){ .flags = O_RDONLY, .offset = f->offset };
        f->cached = NULL; f->parked = true; parked_now++;
        if (--e->refs) continue;
        // Kept for those who will open it as often as last time, like after a close.
        if (e->wanted) e->wanted--;
        if (!all && e->wanted) continue;
        bytes += e->size; e->whole = false;
        release_locked(e);
    }
    mutexUnlock(&park_lock);
    return bytes;
}

// What the pieces hold of a read, from its beginning. "place" is NULL for the place of the file, which then moves.
// Over: there is nothing more to read, all of it was there or the file ends.
static size_t pieces_read(struct _reent *r, File *file, char *out, size_t size, const s64 *place, bool *over) {
    *over = false;
    if (!__atomic_load_n(&file->pieced, __ATOMIC_RELAXED)) return 0;
    mutexLock(&park_lock);
    Entry *e = file->pieced;
    s64 from = place ? *place : file->real.offset;
    if (e) file->users++;   // the pieces stay until this is over
    mutexUnlock(&park_lock);
    if (!e) return 0;
    size_t done = 0;
    if (from >= (s64)e->length) *over = true;
    else {
        if (size > e->length - (size_t)from) size = e->length - (size_t)from;
        while (done < size) {
            s64 at = from + done; Piece *p = NULL;
            for (unsigned i = 0; i < e->piece_count && !p; i++)
                if (at >= e->pieces[i].start && at < e->pieces[i].start + (s64)e->pieces[i].size) p = &e->pieces[i];
            if (!p || !piece_ready(r, file, e, p)) break;
            size_t skip = at - p->start;
            if (skip >= p->got) break;   // it turned out shorter
            size_t part = p->got - skip < size - done ? p->got - skip : size - done;
            memcpy(out + done, p->data + skip, part);
            if (!__atomic_load_n(&p->order, __ATOMIC_RELAXED)) {
                mutexLock(&places_lock);
                if (!p->order) __atomic_store_n(&p->order, ++place_order, __ATOMIC_RELAXED);
                mutexUnlock(&places_lock);
            }
            done += part;
        }
        *over = done == size;
    }
    if (done) {
        __atomic_fetch_add(&e->touched, done, __ATOMIC_RELAXED);
        if (!place) { mutexLock(&park_lock); file->real.offset = from + done; mutexUnlock(&park_lock); }
    }
    file->users--;
    return done;
}

// The driver forgets why a file could not be created, and then says that it does not exist. The reason is asked again
// and written down with the number of files open at that moment.
static int driver_open(struct _reent *r, File *file, const char *path, int flags, int mode) {
    int result = driver->open_r(r, &file->real, path, flags, mode);
    if (result < 0) {
        int error = r->_errno;
        char key[LONGEST];
        if ((flags & O_CREAT) && normal(path, key) != FOREIGN) {
            FsFileSystem *card = fsdevGetDeviceFileSystem("sdmc");
            Result made = card ? fsFsCreateFile(card, key, 0, 0) : 0;
            printf("HOST file refused: %s, errno %d, reason 0x%x, %d files open\n", key, error, made, (int)open_now);
            if (card && R_SUCCEEDED(made)) result = driver->open_r(r, &file->real, path, flags & ~O_EXCL, mode);
        }
        if (result < 0) { r->_errno = error; return result; }
    }
    int now = ++open_now;
    if (now > open_most) open_most = now;
    return result;
}

// "mod.zip/Audio/music.bank": a file inside an archive, as if the archive were a folder.
static const char *packed_name(const char *key) {
    const char *at = key;
    while ((at = strcasestr(at, ".zip/"))) { at += 5; if (*at) return at; }
    return NULL;
}
static ssize_t read_at(struct _reent *r, File *file, void *out, size_t size, s64 from);
static ssize_t packed_source(void *archive, void *out, size_t size, off_t from) {
    size_t done = 0;
    while (done < size) {
        ssize_t n = read_at(own(), archive, (char *)out + done, size - done, from + done);
        if (n <= 0) return done ? (ssize_t)done : n;
        done += n;
    }
    return done;
}
static int front_open(struct _reent *r, void *fd, const char *path, int flags, int mode);
static int front_close(struct _reent *r, void *fd);
static int front_fstat(struct _reent *r, void *fd, struct stat *st);
static int packed_open(struct _reent *r, File *file, const char *key) {
    const char *name = packed_name(key); char path[LONGEST]; struct stat st;
    memcpy(path, key, name - key - 1); path[name - key - 1] = 0;
    File *archive = malloc(sizeof(File));
    if (!archive) { r->_errno = ENOMEM; return -1; }
    if (front_open(r, archive, path, O_RDONLY, 0) < 0) { free(archive); return -1; }
    if (!front_fstat(r, archive, &st)) file->packed = PackedOpen(path, name, packed_source, archive, st.st_size);
    if (!file->packed) { front_close(r, archive); free(archive); r->_errno = ENOENT; return -1; }
    file->archive_file = archive;
    return 0;
}
// For the game: can this bank be read where it is? Otherwise it is copied to the card, as on a PC.
__attribute__((used, visibility("default"))) int CelestePackedBank(const char *path) {
    char key[LONGEST], head[4] = ""; File file;
    if (!installed || normal(path, key) != CLEAN || !packed_name(key)) return 0;
    struct _reent *r = own();
    if (front_open(r, &file, key, O_RDONLY, 0) < 0) return 0;
    bool good = PackedRead(file.packed, head, 4, 0) == 4 && !memcmp(head, "RIFF", 4);
    front_close(r, &file);
    return good;
}

static void pieces_take_locked(File *file, Entry *e) {
    if (!active || !e->sized || !e->piece_count || e->dropped) return;
    e->refs++;
    __atomic_store_n(&file->pieced, e, __ATOMIC_RELAXED);
}
static int front_open(struct _reent *r, void *fd, const char *path, int flags, int mode) {
    File *file = fd;
    file->cached = file->noted = file->pieced = NULL; file->offset = 0;
    file->parked = false; file->users = 0; file->path = NULL; file->packed = NULL; file->archive_file = NULL;
    file->archive = (flags & O_ACCMODE) == O_RDONLY && is_archive(path);
    char key[LONGEST];
    if ((flags & O_ACCMODE) != O_RDONLY || (flags & (O_CREAT | O_TRUNC | O_APPEND))) {
        changing(path, false); make_room(r);
        mutexLock(&park_lock);
        wake_locked(r, path);
        int result = driver_open(r, file, path, flags, mode);
        mutexUnlock(&park_lock);
        return result;
    }
    int kind = normal(path, key);
    if (kind == CLEAN && packed_name(key)) return packed_open(r, file, key);
    if (!active || kind != CLEAN) {
        make_room(r);
        int result = driver_open(r, file, path, flags, mode);
        if (result >= 0 && kind == CLEAN) can_park(file, key);
        return result;
    }
    mutexLock(&lock);
    Entry *e = active ? find_locked(key, true) : NULL;
    if (e) {
        note_locked(e); e->opens++;
        if (e->whole && e->state == PENDING) {
            // The readers are late: read it here, once for all its uses.
            e->state = LOADING; mutexUnlock(&lock);
            bool ok = read_whole(r, e);
            mutexLock(&lock); loaded_locked(e, ok); count.missed++;
        } else wait_locked(e);
        if (e->state == READY && e->data) {
            e->refs++; count.files++;
            file->cached = file->noted = e;
            mutexUnlock(&lock);
            can_park(file, key);
            return 0;
        }
        if (e->state == READY && e->stats && e->error == ENOENT) {
            count.stats++;
            mutexUnlock(&lock);
            r->_errno = ENOENT;
            return -1;
        }
        if (e->state == READY && e->stats && !e->error && !e->written && S_ISREG(e->st.st_mode)) {
            // The card already said that it is there: opened when it is read, if it is.
            e->length = e->st.st_size; e->sized = true;
            file->real = (DriverFile){ .flags = O_RDONLY };
            file->parked = true; parked_now++;
            can_park(file, key);
            if (file->path) {
                file->noted = e; count.lazy++;
                pieces_take_locked(file, e);
                mutexUnlock(&lock);
                return 0;
            }
            file->parked = false; parked_now--;
        }
    }
    mutexUnlock(&lock);
    make_room(r);
    int result = driver_open(r, file, path, flags, mode);
    if (result < 0) return result;
    if (e) {
        struct stat st; bool known = !driver->fstat_r(r, &file->real, &st);
        mutexLock(&lock);
        file->noted = e;
        if (known) { e->st = st; e->length = st.st_size; e->sized = true; }
        mutexUnlock(&lock);
    }
    can_park(file, key);
    if (e && file->path) { mutexLock(&lock); pieces_take_locked(file, e); mutexUnlock(&lock); }
    return result;
}
// Standard output is a file on the card too, written line by line without a buffer: next to the
// readers one line took up to 0.1 s of the thread that wrote it. The same while playing: each new thread is a line, 0.3 s
// of the main thread when the card was busy. The lines are kept here and written four times a second, in order, until
// the game ends or stops by itself. Standard error stays immediate.
#define LOG_ROOM ((size_t)128 << 10)
static struct { void *file; char *text, *spare; size_t used; bool on; Mutex room, writing; Thread thread; bool ready, started; unsigned lines; } logged;   // "ready" never changes once the threads run

static bool is_logged(const void *fd) { return fd && fd == __atomic_load_n(&logged.file, __ATOMIC_ACQUIRE); }
static ssize_t log_write_all(struct _reent *r, const char *in, size_t size) {
    size_t done = 0;
    while (done < size) {
        ssize_t n = driver->write_r(r, logged.file, in + done, size - done);
        if (n <= 0) return done ? (ssize_t)done : n;
        done += n;
    }
    return done;
}
// With "writing" held: everything kept so far goes to the card.
static void log_drain(struct _reent *r) {
    mutexLock(&logged.room);
    char *text = logged.text; size_t size = logged.used;
    logged.text = logged.spare; logged.spare = text; logged.used = 0;
    mutexUnlock(&logged.room);
    if (size) { int error = r->_errno; log_write_all(r, text, size); r->_errno = error; }
}
static void log_settle(struct _reent *r, void *fd) {
    if (!is_logged(fd)) return;
    mutexLock(&logged.writing);
    if (is_logged(fd)) log_drain(r);   // not closed in between
    mutexUnlock(&logged.writing);
}
static ssize_t log_write(struct _reent *r, const char *in, size_t size) {
    mutexLock(&logged.room);
    if (logged.on && size <= LOG_ROOM - logged.used) {
        memcpy(logged.text + logged.used, in, size); logged.used += size; logged.lines++;
        mutexUnlock(&logged.room);
        return size;
    }
    mutexUnlock(&logged.room);
    mutexLock(&logged.writing);
    log_drain(r);
    ssize_t n = log_write_all(r, in, size);
    mutexUnlock(&logged.writing);
    return n;
}
// The launcher keeps the lines about the runtime too, see main.cpp.
void HostKeepDiagnostics(int keep) __attribute__((weak));
void HostWriteDiagnostics(void) __attribute__((weak));
static void log_stop(void);
static void log_thread(void *unused) {
    (void)unused;
    struct _reent *r = own();
    // A card that has just received a lot takes up to half a second for each small write, and what the game reads waits behind it:
    // the slower it is, the longer the next lines wait, 5 s at most. See also LogWriter in Everest.
    u64 rest = 0;
    while (__atomic_load_n(&logged.on, __ATOMIC_ACQUIRE)) {
        svcSleepThread(250000000);
        if (rest > 250000000) { rest -= 250000000; continue; }
        const u64 start = armGetSystemTick();
        log_settle(r, __atomic_load_n(&logged.file, __ATOMIC_ACQUIRE));
        if (HostWriteDiagnostics) HostWriteDiagnostics();
        rest = armTicksToNs(armGetSystemTick() - start) * 20;
        if (rest > 5000000000ull) rest = 5000000000ull;
    }
}
static void log_start(void) {
    __handle *handle = __get_handle(fileno(stdout));
    if (!handle || !handle->fileStruct || !is_early(handle->fileStruct)) return;
    logged.text = malloc(LOG_ROOM); logged.spare = malloc(LOG_ROOM);
    if (!logged.text || !logged.spare) { free(logged.text); free(logged.spare); return; }
    mutexInit(&logged.room); mutexInit(&logged.writing);
    logged.on = logged.ready = true;
    __atomic_store_n(&logged.file, handle->fileStruct, __ATOMIC_RELEASE);
    if (R_SUCCEEDED(threadCreate(&logged.thread, log_thread, NULL, NULL, 0x4000, 0x2b, -2)))
        logged.started = R_SUCCEEDED(threadStart(&logged.thread));
    if (!logged.started) logged.on = false;
    else { if (HostKeepDiagnostics) HostKeepDiagnostics(1); atexit(log_stop); }
}
// Called when the runtime gives up: the last lines say why. The thread that writes them may hold the lock forever by then.
void BootCacheAborting(void) {
    if (!logged.ready || !logged.used || !mutexTryLock(&logged.writing)) return;
    log_drain(own());
    mutexUnlock(&logged.writing);
}
// The game ends. From now on each line goes to the card at once again, after those kept here.
static void log_stop(void) {
    if (HostKeepDiagnostics) HostKeepDiagnostics(0);
    if (!logged.ready || !logged.on) return;
    mutexLock(&logged.room); __atomic_store_n(&logged.on, false, __ATOMIC_RELEASE); mutexUnlock(&logged.room);
    if (logged.started) { threadWaitForExit(&logged.thread); threadClose(&logged.thread); logged.started = false; }
    log_settle(own(), __atomic_load_n(&logged.file, __ATOMIC_ACQUIRE));
}

static int front_close(struct _reent *r, void *fd) {
    if (is_early(fd)) {
        if (is_logged(fd)) {
            mutexLock(&logged.writing);
            log_drain(r);
            __atomic_store_n(&logged.file, NULL, __ATOMIC_RELEASE);
            mutexUnlock(&logged.writing);
        }
        for (unsigned i = 0; i < early_count; i++) if (early[i] == fd) early[i] = NULL;   // the address may be used again
        return driver->close_r(r, fd);
    }
    File *file = fd;
    if (file->packed) {
        PackedClose(file->packed); file->packed = NULL;
        front_close(r, file->archive_file); free(file->archive_file);
        return 0;
    }
    if (file->path) {
        mutexLock(&park_lock);
        if ((*file->link = file->next)) file->next->link = file->link;
        if (file->parked) parked_now--;
        mutexUnlock(&park_lock);
        free(file->path); file->path = NULL;
    }
    Entry *e = file->cached;
    if (file->pieced) {
        mutexLock(&lock);
        Entry *in = file->pieced;   // unless the start ended meanwhile
        if (in) {
            file->pieced = NULL; in->refs--;
            if (in->wanted) in->wanted--;
            if (!in->wanted || !active || in->written) release_locked(in);
        }
        mutexUnlock(&lock);
    }
    if (!e) {
        if (file->archive) windows_forget(file);
        if (file->parked) return 0;
        --open_now;
        return driver->close_r(r, &file->real);
    }
    file->cached = NULL;
    mutexLock(&lock);
    e->refs--;
    if (e->wanted) e->wanted--;
    if (!e->wanted || !active || e->state == GONE) {
        // Served as often as last time. What is known of the file stays valid, without its content.
        if (!e->refs) e->whole = false;
        release_locked(e);
    }
    mutexUnlock(&lock);
    return 0;
}
static ssize_t copy(File *file, void *out, size_t size, s64 from) {
    Entry *e = file->cached;
    if (from < 0 || (u64)from >= e->size) return 0;
    if (size > e->size - (size_t)from) size = e->size - (size_t)from;
    memcpy(out, e->data + from, size);
    __atomic_fetch_add(&e->touched, size, __ATOMIC_RELAXED);
    return size;
}
static ssize_t from_card(struct _reent *r, File *file, DriverFile *from, char *out, size_t size) {
    ssize_t n = file->archive ? archive_read(r, file, from, out, size) : card_read(r, file, from, out, size);
    if (n > 0 && file->noted) __atomic_fetch_add(&file->noted->touched, n, __ATOMIC_RELAXED);
    return n;
}
static ssize_t front_read(struct _reent *r, void *fd, char *out, size_t size) {
    if (is_early(fd)) { log_settle(r, fd); return driver->read_r(r, fd, out, size); }
    File *file = fd;
    if (file->packed) {
        ssize_t n = PackedRead(file->packed, out, size, file->offset);
        if (n < 0) r->_errno = EIO; else file->offset += n;
        return n;
    }
    bool over; size_t done = pieces_read(r, file, out, size, NULL, &over);
    if (over) return done;
    if (!hold(r, file)) return done ? (ssize_t)done : -1;
    ssize_t n;
    if (file->cached) { n = copy(file, out, size, file->offset); file->offset += n; }
    else n = from_card(r, file, &file->real, out + done, size - done);
    let_go(file);
    return done ? (ssize_t)done + (n > 0 ? n : 0) : n;   // the next read gets the error
}
static ssize_t front_write(struct _reent *r, void *fd, const char *in, size_t size) {
    if (is_early(fd)) return is_logged(fd) ? log_write(r, in, size) : driver->write_r(r, fd, in, size);
    File *file = fd;
    if (file->path || file->packed) { r->_errno = EBADF; return -1; }   // opened for reading
    return driver->write_r(r, &file->real, in, size);
}
static off_t front_seek(struct _reent *r, void *fd, off_t to, int from) {
    if (is_early(fd)) { log_settle(r, fd); return driver->seek_r(r, fd, to, from); }
    File *file = fd;
    if (!file->packed && file->path && file->noted && !file->cached && entry_known(file->noted, NULL)) {
        // Its size cannot change while it is open.
        off_t at = -1;
        mutexLock(&park_lock);
        s64 base = from == SEEK_SET ? 0 : from == SEEK_CUR ? file->real.offset : from == SEEK_END ? (s64)file->noted->length : -1;
        if (base < 0 || (to < 0 && base < -to)) r->_errno = EINVAL;
        else at = file->real.offset = base + to;
        mutexUnlock(&park_lock);
        return at;
    }
    if (!hold(r, file)) return -1;
    off_t at = -1;
    if (!file->cached && !file->packed) at = driver->seek_r(r, &file->real, to, from);
    else {
        s64 size = file->packed ? PackedSize(file->packed) : (s64)file->cached->size;
        s64 base = from == SEEK_SET ? 0 : from == SEEK_CUR ? file->offset : from == SEEK_END ? size : -1;
        if (base < 0 || (to < 0 && base < -to)) r->_errno = EINVAL;
        else at = file->offset = base + to;
    }
    let_go(file);
    return at;
}
static int front_fstat(struct _reent *r, void *fd, struct stat *st) {
    if (is_early(fd)) { log_settle(r, fd); return driver->fstat_r(r, fd, st); }
    File *file = fd;
    if (!file->packed && file->path && file->noted && entry_known(file->noted, st)) return 0;
    if (!hold(r, file)) return -1;
    int result = 0;
    if (file->packed) { result = front_fstat(r, file->archive_file, st); if (!result) st->st_size = PackedSize(file->packed); }
    else if (!file->cached) result = driver->fstat_r(r, &file->real, st);
    else *st = file->cached->st;
    let_go(file);
    return result;
}
static int front_ftruncate(struct _reent *r, void *fd, off_t size) {
    if (is_early(fd)) { log_settle(r, fd); return driver->ftruncate_r(r, fd, size); }
    File *file = fd;
    if (file->path || file->packed) { r->_errno = EBADF; return -1; }
    return driver->ftruncate_r(r, &file->real, size);
}
static int front_fsync(struct _reent *r, void *fd) {
    if (is_early(fd)) { log_settle(r, fd); return driver->fsync_r(r, fd); }
    File *file = fd;
    return file->path || file->packed ? 0 : driver->fsync_r(r, &file->real);
}
static int front_fchmod(struct _reent *r, void *fd, mode_t mode) {
    if (is_early(fd)) return driver->fchmod_r(r, fd, mode);
    File *file = fd;
    if (file->path || file->packed) { r->_errno = ENOSYS; return -1; }
    return driver->fchmod_r(r, &file->real, mode);
}

static int front_stat(struct _reent *r, const char *path, struct stat *st) {
    char key[LONGEST];
    int kind = normal(path, key);
    if (kind == CLEAN && packed_name(key)) {
        File file;
        if (front_open(r, &file, key, O_RDONLY, 0) < 0) return -1;
        int result = front_fstat(r, &file, st);
        front_close(r, &file);
        return result;
    }
    if (!active || kind != CLEAN) return driver->stat_r(r, path, st);
    mutexLock(&lock);
    Entry *e = active ? find_locked(key, true) : NULL;
    bool keep = false;
    if (e) {
        note_locked(e);
        if (e->whole && e->state == PENDING && e->length <= SMALL) {
            // A small file is opened just after, and costs as much as the question.
            e->state = LOADING; mutexUnlock(&lock);
            bool ok = read_whole(r, e);
            mutexLock(&lock); loaded_locked(e, ok); count.missed++;
        }
        if (!e->whole || e->state != PENDING) wait_locked(e);
        if (e->state == READY && e->stats) {
            int error = e->error;
            if (!error) *st = e->st;
            count.stats++;
            mutexUnlock(&lock);
            if (error) { r->_errno = error; return -1; }
            return 0;
        }
        // Only an answer nobody else is looking for, about a path nobody wrote.
        keep = !e->whole && !e->written && (e->state == PENDING || e->state == GONE);
        if (keep) e->state = LOADING;
    }
    mutexUnlock(&lock);
    int result = driver->stat_r(r, path, st), error = result ? r->_errno : 0;
    if (keep) {
        mutexLock(&lock);
        e->error = error; if (!error) e->st = *st;
        e->stats = true; e->state = READY; count.missed++;
        condvarWakeAll(&changed);
        mutexUnlock(&lock);
    }
    return result;
}

static int front_link(struct _reent *r, const char *from, const char *to) { changing(to, false); return driver->link_r(r, from, to); }
static int front_unlink(struct _reent *r, const char *path) {
    changing(path, false);
    mutexLock(&park_lock);
    wake_locked(r, path);
    int result = driver->unlink_r(r, path);
    mutexUnlock(&park_lock);
    return result;
}
// The card refuses a name that is taken, but renaming a file over another one is how programs replace it safely.
// The old file only disappears once the new one is in its place.
static int replace(struct _reent *r, const char *from, const char *to, int *error) {
    char aside[1024];
    struct stat a, b;
    if (driver->stat_r(r, from, &a) || driver->stat_r(r, to, &b) || !S_ISREG(a.st_mode) || !S_ISREG(b.st_mode) || !strcmp(from, to)) return -1;
    if (snprintf(aside, sizeof aside, "%s.replaced", to) >= (int)sizeof aside) return -1;
    driver->unlink_r(r, aside);
    if (driver->rename_r(r, to, aside)) { *error = r->_errno; return -1; }
    if (driver->rename_r(r, from, to)) { *error = r->_errno; driver->rename_r(r, aside, to); return -1; }
    driver->unlink_r(r, aside);
    *error = 0;
    return 0;
}
static int front_rename(struct _reent *r, const char *from, const char *to) {
    changing(from, true); changing(to, true); changing(from, false); changing(to, false);
    mutexLock(&park_lock);
    wake_locked(r, from); wake_locked(r, to);
    int result = driver->rename_r(r, from, to), error = r->_errno;
    if (result && (error == EEXIST || error == ENOTEMPTY)) result = replace(r, from, to, &error);
    mutexUnlock(&park_lock);
    changing(from, true); changing(to, true);   // answers given in between about what a folder contains
    r->_errno = error;
    return result;
}
static int front_mkdir(struct _reent *r, const char *path, int mode) { changing(path, false); return driver->mkdir_r(r, path, mode); }
static int front_rmdir(struct _reent *r, const char *path) { changing(path, true); changing(path, false); return driver->rmdir_r(r, path); }
static int front_chmod(struct _reent *r, const char *path, mode_t mode) { changing(path, false); return driver->chmod_r(r, path, mode); }
static int front_chdir(struct _reent *r, const char *path) {
    char key[LONGEST];
    int result = driver->chdir_r(r, path);
    if (result) return result;
    mutexLock(&lock);
    if (normal(path, key) != FOREIGN) strcpy(cwd, key); else active = false;
    mutexUnlock(&lock);
    return 0;
}

// The driver's positioned read only knows its own table (linked with --wrap).
extern ssize_t __real_fsdevPread(int fd, void *out, size_t size, off_t offset);
extern const devoptab_t *UpdaterIoDevoptab(void) __attribute__((weak));
extern ssize_t UpdaterIoPread(struct _reent *r, void *fd, void *out, size_t size, off_t offset) __attribute__((weak));
ssize_t __wrap_fsdevPread(int fd, void *out, size_t size, off_t offset) {
    __handle *handle = __get_handle(fd);
    if (!handle || !handle->fileStruct) return __real_fsdevPread(fd, out, size, offset);
    if (UpdaterIoDevoptab && UpdaterIoPread && UpdaterIoDevoptab() && devoptab_list[handle->device] == UpdaterIoDevoptab())
        return UpdaterIoPread(__getreent(), handle->fileStruct, out, size, offset);
    if (devoptab_list[handle->device] != &front) return __real_fsdevPread(fd, out, size, offset);
    if (offset < 0 || size > SSIZE_MAX || (u64)size > (u64)(INT64_MAX - offset)) { errno = EINVAL; return -1; }
    if (!out && size) { errno = EFAULT; return -1; }
    File *file = handle->fileStruct;
    bool plain = is_early(file);
    if (!plain) return read_at(__getreent(), file, out, size, offset);
    DriverFile cursor = *(DriverFile *)handle->fileStruct;
    cursor.offset = offset;
    return driver->read_r(__getreent(), &cursor, out, size);
}
static ssize_t read_at(struct _reent *r, File *file, void *out, size_t size, s64 from) {
    if (file->packed) { ssize_t n = PackedRead(file->packed, out, size, from); if (n < 0) r->_errno = EIO; return n; }
    bool over; size_t done = pieces_read(r, file, out, size, &from, &over);
    if (over) return done;
    if (!hold(r, file)) return done ? (ssize_t)done : -1;
    ssize_t n;
    if (file->cached) n = copy(file, out, size, from);
    else {
        DriverFile cursor = file->real;
        cursor.offset = from + done;
        n = from_card(r, file, &cursor, (char *)out + done, size - done);
    }
    let_go(file);
    return done ? (ssize_t)done + (n > 0 ? n : 0) : n;
}

// What the runtime asks first, see pal_io_libnx.h: any number of threads at once, even in the same file. -1: not one of ours.
ssize_t HostReadAt(int fd, void *out, size_t size, off_t offset) {
    __handle *handle = __get_handle(fd);
    if (!handle || !handle->fileStruct || devoptab_list[handle->device] != &front || is_early(handle->fileStruct)) return -1;
    if (offset < 0 || size > SSIZE_MAX || (u64)size > (u64)(INT64_MAX - offset)) return -1;
    return read_at(__getreent(), handle->fileStruct, out, size, offset);
}

static void read_pieces(struct _reent *r, Entry *e, int me) {
    mutexLock(&lock);
    bool mine = !stopping && !e->written && !e->dropped && !e->busy, first = mine && e->state == PENDING;
    unsigned left = 0;
    for (unsigned i = 0; mine && i < e->piece_count; i++) left += e->pieces[i].state == PENDING;
    if (!left) mine = first = false;
    if (mine) e->busy = true;
    if (first) e->state = LOADING;
    mutexUnlock(&lock);
    if (!mine) return;
    DriverFile file = {0}; struct stat st;
    bool open = driver->open_r(r, &file, e->path, O_RDONLY, 0) >= 0; int error = open ? 0 : r->_errno;
    bool good = open && !driver->fstat_r(r, &file, &st);
    mutexLock(&lock);
    if (good) { e->st = st; e->length = st.st_size; e->sized = true; }
    if (first) {
        e->error = error; e->stats = good || error == ENOENT; e->state = e->stats ? READY : GONE;
        condvarWakeAll(&changed);
    }
    work[me].done++;
    for (unsigned i = 0; good && i < e->piece_count && !stopping && !e->written && !e->dropped; i++) {
        Piece *p = &e->pieces[i];
        if (p->state != PENDING) continue;
        p->state = LOADING; mutexUnlock(&lock);
        u8 *data; size_t size;
        piece_read(r, &file, p, &data, &size);
        mutexLock(&lock); piece_done_locked(e, p, data, size); work[me].bytes += size;
    }
    mutexUnlock(&lock);
    if (open) driver->close_r(r, &file);
    mutexLock(&lock); e->busy = false; condvarWakeAll(&changed); mutexUnlock(&lock);
}

// Reader 0 brings the large files, reader 1 the small ones and the answers of stat, then the pieces that are still missing:
// reader 0 can wait a long time for the game to open what it brought.
static void reader(void *arg) {
    bool large = arg == NULL;
    int me = !large;
    struct _reent *r = own();
    for (unsigned i = 0; i < plan_count && !stopping; i++) {
        Entry *e = plan[i];
        if (e->piece_count) { if ((e->piece_bytes > SMALL) == large) read_pieces(r, e, me); continue; }
        mutexLock(&lock);
        bool mine = e->state == PENDING && (e->whole && e->length > SMALL) == large;
        if (mine && large && held_bytes > WINDOW) early_back += hand_back_locked(false);
        while (mine && large && !stopping && held_bytes > WINDOW) {
            u64 start = armGetSystemTick();
            condvarWaitTimeout(&changed, &lock, 50000000);
            early_back += hand_back_locked(false);
            work[me].stalled += armGetSystemTick() - start;
        }
        mine = mine && !stopping && e->state == PENDING;
        bool whole = e->whole;
        if (mine) e->state = LOADING;
        mutexUnlock(&lock);
        if (!mine) continue;
        work[me].done++;
        if (whole) {
            bool ok = read_whole(r, e);
            mutexLock(&lock); loaded_locked(e, ok); if (ok) work[me].bytes += e->size; mutexUnlock(&lock);
        } else {
            struct stat st;
            int error = driver->stat_r(r, e->path, &st) ? r->_errno : 0;
            mutexLock(&lock);
            e->error = error; if (!error) e->st = st;
            e->stats = true; e->state = READY;
            condvarWakeAll(&changed); mutexUnlock(&lock);
        }
    }
    for (unsigned i = 0; !large && i < plan_count && !stopping; i++) if (plan[i]->piece_count) read_pieces(r, plan[i], me);
    work[me].ended = armGetSystemTick();
}

// "+start size start size": the places of the file named before. It is not read as a whole then.
static void read_places(Entry *e, char *at) {
    static size_t all;
    if (e->pieces || !(e->pieces = calloc(MOST_PIECES, sizeof(Piece)))) return;
    e->whole = false;
    while (e->piece_count < MOST_PIECES) {
        char *end; long long start = strtoll(at, &end, 10);
        if (end == at || *end != ' ') break;
        at = end; unsigned long long size = strtoull(at, &end, 10);
        if (end == at || start < 0 || !size || size > CHUNK || all + size > PIECES_ALL) break;
        e->pieces[e->piece_count++] = (Piece){ .start = start, .size = size, .state = PENDING };
        e->piece_bytes += size; all += size;
        if (*end != ' ') break;
        at = end;
    }
}
static bool read_list(void) {
    FILE *f = fopen(list_path, "rb");
    if (!f) return false;
    fseek(f, 0, SEEK_END); long size = ftell(f); rewind(f);
    bool ok = size > 8 && size < (4 << 20) && (old_list = malloc(size + 1)) && fread(old_list, 1, size, f) == (size_t)size;
    fclose(f);
    if (!ok) { free(old_list); old_list = NULL; return false; }
    old_list[size] = 0;
    char *line = strchr(old_list, '\n');
    if (strncmp(old_list, "BOOT3\n", 6) || !(plan = malloc(MOST_ENTRIES * sizeof(*plan)))) return false;
    while (line && *++line && plan_count < MOST_ENTRIES) {
        char *end = strchr(line, '\n'), key[LONGEST];
        if (!end) break;   // cut short: its last line cannot be trusted
        if (*line == '+') { if (plan_count) read_places(plan[plan_count - 1], line + 1); line = end; continue; }
        char *at; unsigned long wanted = strtoul(line, &at, 10);
        unsigned long long length = *at == ' ' ? strtoull(at + 1, &at, 10) : 0;
        size_t n = end - at;
        if (*at == ' ' && at[1] == '/' && n > 1 && n < LONGEST) {
            memcpy(key, at + 1, n - 1); key[n - 1] = 0;
            Entry *e = find_locked(key, true);
            if (e && e->state == GONE) { e->state = PENDING; e->listed = true; e->whole = wanted > 0; e->wanted = wanted; e->length = length; plan[plan_count++] = e; }
        }
        line = end;
    }
    return plan_count > 0;
}

void BootCacheStart(void) {
    struct stat off;
    if (installed || !stat("sdmc:" FOLDER "/boot-cache-off", &off)) return;
    int device = FindDevice("sdmc:");
    driver = device >= 0 ? devoptab_list[device] : NULL;
    if (!driver || driver->structSize != sizeof(DriverFile)) { printf("HOST boot cache unavailable\n"); return; }
    mutexInit(&lock); mutexInit(&park_lock); mutexInit(&places_lock); condvarInit(&changed);
    bool known = read_list();
    front = *driver;
    front.structSize = sizeof(File);
    front.open_r = front_open; front.close_r = front_close; front.write_r = front_write; front.read_r = front_read;
    front.seek_r = front_seek; front.fstat_r = front_fstat; front.stat_r = front.lstat_r = front_stat;
    front.link_r = front_link; front.unlink_r = front_unlink; front.chdir_r = front_chdir; front.rename_r = front_rename;
    front.mkdir_r = front_mkdir; front.ftruncate_r = front_ftruncate; front.fsync_r = front_fsync;
    front.chmod_r = front_chmod; front.fchmod_r = front_fchmod; front.rmdir_r = front_rmdir;
    began = armGetSystemTick();
    active = installed = true;
    for (int fd = 0; fd < 1024; fd++) {
        __handle *handle = __get_handle(fd);
        if (!handle || handle->device != (unsigned)device || !handle->fileStruct || is_early(handle->fileStruct)) continue;
        if (early_count == sizeof(early) / sizeof(*early)) { active = installed = false; printf("HOST boot cache: too many open files\n"); return; }
        early[early_count++] = handle->fileStruct;
    }
    devoptab_list[device] = &front;
    log_start();
    u64 cores = 0;
    svcGetInfo(&cores, InfoType_CoreMask, CUR_PROCESS_HANDLE, 0);
    for (int i = 0; known && i < 2; i++) {
        if (R_FAILED(threadCreate(&readers[i], reader, i ? (void *)1 : NULL, NULL, 0x8000, 0x2b, -2))) continue;
        if (cores) svcSetThreadCoreMask(readers[i].handle, -1, cores);
        started[i] = R_SUCCEEDED(threadStart(&readers[i]));
    }
    printf("HOST boot cache list=%u\n", plan_count);
}

static int by_order(const void *a, const void *b) {
    const Entry *x = *(Entry *const *)a, *y = *(Entry *const *)b;
    return x->order < y->order ? -1 : x->order > y->order;
}
static int by_start(const void *a, const void *b) { const Piece *x = a, *y = b; return x->start < y->start ? -1 : x->start > y->start; }
static int by_first(const void *a, const void *b) {
    const Piece *x = a, *y = b;
    return x->order != y->order ? x->order < y->order ? -1 : 1 : by_start(a, b);
}
// The places read this time, close ones together, in the order the game wanted them.
static unsigned places_of(Entry *e, Piece out[MOST_PIECES], size_t *all) {
    Piece *each = malloc((e->piece_count + e->place_count + 1) * sizeof(Piece));
    unsigned n = 0, runs = 0, kept = 0;
    if (!each) return 0;
    for (unsigned i = 0; i < e->piece_count; i++) if (e->pieces[i].order) each[n++] = e->pieces[i];
    for (unsigned i = 0; i < e->place_count; i++) each[n++] = e->places[i];
    qsort(each, n, sizeof(Piece), by_start);
    for (unsigned i = 0; i < n; i++) {
        Piece *last = runs ? &each[runs - 1] : NULL; s64 end = last ? last->start + (s64)last->size : 0, stop = each[i].start + (s64)each[i].size;
        if (last && each[i].start <= end + GAP) {
            if (stop > end) last->size = stop - last->start;
            if (each[i].order < last->order) last->order = each[i].order;
        } else each[runs++] = each[i];
    }
    qsort(each, runs, sizeof(Piece), by_first);
    size_t size = 0;
    for (unsigned i = 0; i < runs; i++) for (size_t at = 0; at < each[i].size && kept < MOST_PIECES; at += CHUNK) {
        size_t part = each[i].size - at < CHUNK ? each[i].size - at : CHUNK;
        if (size + part > PIECES_FILE || *all + part > PIECES_ALL) { i = runs; break; }
        out[kept++] = (Piece){ .start = each[i].start + at, .size = part }; size += part; *all += part;
    }
    free(each);
    return kept;
}
static void finish(void *unused) {
    (void)unused;
    for (int i = 0; i < 2; i++) if (started[i]) { threadWaitForExit(&readers[i]); threadClose(&readers[i]); }
    mutexLock(&lock);
    Entry **used = malloc((entry_count + 1) * sizeof(*used));
    unsigned n = 0, different = 0; size_t room = 16;
    for (unsigned b = 0; b < BUCKETS; b++) for (Entry *e = buckets[b]; e; e = e->chain) {
        if (used && e->order) { used[n++] = e; room += strlen(e->path) + 32; }
        if (e->listed != (e->order != 0)) different++;
        if (e->state != LOADING) e->state = GONE;   // an answer another thread is still asking for
        release_locked(e);
    }
    size_t back = hand_back_locked(true);
    finished = true;
    size_t at = 0, all = 0; unsigned missing = 0;
    static Piece places[MOST_PIECES];
    mutexLock(&places_lock);
    for (unsigned i = 0; used && i < n; i++) {
        missing += used[i]->place_count;
        unsigned most = used[i]->place_count + used[i]->piece_count;
        for (unsigned k = 0; k < used[i]->place_count; k++) most += used[i]->places[k].size / CHUNK;
        room += 40 * (size_t)(most < MOST_PIECES ? most : MOST_PIECES) + 2;
    }
    char *text = used ? malloc(room) : NULL;
    if (text) {
        qsort(used, n, sizeof(*used), by_order);
        at = sprintf(text, "BOOT3\n");
        for (unsigned i = 0; i < n; i++) {
            Entry *e = used[i];
            // Worth reading as a whole only when the game read at least half of it.
            size_t touched = __atomic_load_n(&e->touched, __ATOMIC_RELAXED);   // files still open may be read meanwhile
            bool whole = e->opens && touched && e->length && e->length <= BIGGEST && touched * 2 >= e->length;
            unsigned kept = whole ? 0 : places_of(e, places, &all);
            at += sprintf(text + at, "%u %llu %s\n", whole || kept ? e->opens : 0, (unsigned long long)e->length, e->path);
            for (unsigned k = 0; k < kept; k++) at += sprintf(text + at, "%c%lld %llu", k ? ' ' : '+', (long long)places[k].start, (unsigned long long)places[k].size);
            if (kept) text[at++] = '\n';
        }
    }
    for (unsigned b = 0; b < BUCKETS; b++) for (Entry *e = buckets[b]; e; e = e->chain) { free(e->places); e->places = NULL; e->place_count = e->place_room = 0; }
    mutexUnlock(&places_lock);
    printf("HOST boot pieces=%u read=%lluMB late=%u places on the card=%u kept=%lluMB opened later=%u\n", count.pieces, (unsigned long long)(count.piece_bytes >> 20),
        count.late, missing, (unsigned long long)(all >> 20), count.lazy);
    printf("HOST boot cache files=%u stats=%u late=%u waits=%u wait_ms=%llu read=%lluMB list=%u changed=%u\n", count.files, count.stats, count.missed,
        count.waited, (unsigned long long)(armTicksToNs(count.wait_ticks) / 1000000), (unsigned long long)(count.bytes >> 20), n, different);
    int descriptors = 0;
    for (int fd = 0; fd < 1024; fd++) descriptors += __get_handle(fd) != NULL;
    printf("HOST files open=%d most=%d parked=%d opened again=%d descriptors=%d given back=%lluMB, during the start %lluMB\n", (int)open_now, (int)open_most,
        (int)parked_now, (int)reopened, descriptors, (unsigned long long)(back >> 20), (unsigned long long)(early_back >> 20));
    for (int i = 0; i < 2; i++) printf("HOST boot reader %d done=%u read=%lluMB end_ms=%llu stalled_ms=%llu\n", i, work[i].done,
        (unsigned long long)(work[i].bytes >> 20), (unsigned long long)(work[i].ended ? armTicksToNs(work[i].ended - began) / 1000000 : 0),
        (unsigned long long)(armTicksToNs(work[i].stalled) / 1000000));
    mutexUnlock(&lock);
    // A few names always differ (logs, dates); the order of two threads too.
    if (text && (different > plan_count / 50 || missing > 40)) {
        char tmp_path[400];
        snprintf(tmp_path, sizeof(tmp_path), "%s.new", list_path);
        FILE *f = fopen(tmp_path, "wb");
        bool ok = f && fwrite(text, 1, at, f) == at;
        if (f && fclose(f)) ok = false;
        if (ok) { remove(list_path); rename(tmp_path, list_path); }
    }
    free(text); free(used); free(old_list); old_list = NULL; free(plan); plan = NULL;
}
// Profile switched before loading finished: stop readers and release prefetched data without overwriting boot-list.txt.
void BootCacheDiscard(void) {
    if (!installed || !active) return;
    mutexLock(&lock); active = false; stopping = true; condvarWakeAll(&changed); mutexUnlock(&lock);
    for (int i = 0; i < 2; i++) if (started[i]) { threadWaitForExit(&readers[i]); threadClose(&readers[i]); started[i] = false; }
    mutexLock(&lock);
    for (unsigned b = 0; b < BUCKETS; b++) for (Entry *e = buckets[b]; e; e = e->chain) {
        if (e->state != LOADING) e->state = GONE;
        release_locked(e);
    }
    hand_back_locked(true);
    finished = true;
    mutexUnlock(&lock);
    free(old_list); old_list = NULL; free(plan); plan = NULL;
}
// The loading screen is over: from now on everything goes to the driver. The rest is done aside.
void BootCacheStop(void) {
    if (!installed || !active) return;
    mutexLock(&lock); active = false; stopping = true; condvarWakeAll(&changed); mutexUnlock(&lock);
    static Thread last;
    if (R_SUCCEEDED(threadCreate(&last, finish, NULL, NULL, 0x8000, 0x2c, -2))) threadStart(&last);
}
