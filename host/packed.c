// The sound banks of the mods, read where they are: inside their archives.
//
// Everest first copies each of them to the card: 1.5 GB and two and a half minutes for a pack of 136 mods, and the same
// room a second time. Music is packed like everything else in an archive, and unpacking only goes forward: to start in
// the middle of a bank, points to start again from are kept every few megabytes as it is read. A point is the place in
// both files and the 32 KB that come before (the method of "zran", an example that comes with zlib).
//
// Only banks are looked for. An archive this file does not understand is refused, and its banks are copied as before.
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <strings.h>
#include <switch.h>
#include <zlib.h>
#include "packed.h"

enum { SPAN = 4 << 20, WINDOW_BYTES = 32768, PAGE = 64 << 10, INPUT = 64 << 10, DECODERS = 16 };
typedef struct { off_t out, in; int bits; u8 *window; unsigned length; } Point;
typedef struct Bank {
    struct Bank *next;
    char *name;
    off_t header, data, packed, size;   // data: 0 until the first use
    int method;
    Mutex lock;                         // of the points
    Point *points; unsigned count, room;
} Bank;
typedef struct Archive { struct Archive *next; char *path; off_t length; Bank *banks; bool read; Mutex lock; } Archive;
struct Packed { Bank *bank; PackedSource source; void *archive; u64 id; };

static Archive *archives;
static Mutex archives_lock, decoders_lock;   // zero: free
static _Atomic u64 next_id;

static unsigned two(const u8 *p) { return p[0] | p[1] << 8; }
static u32 four(const u8 *p) { return two(p) | (u32)two(p + 2) << 16; }

// The list of the banks of an archive. Everything else in it is forgotten at once.
static bool list_banks(Archive *a, PackedSource source, void *from) {
    size_t tail = a->length < 65557 ? a->length : 65557;
    u8 *end = tail >= 22 ? malloc(tail) : NULL, *list = NULL; bool ok = false;
    if (!end || source(from, end, tail, a->length - tail) != (ssize_t)tail) goto out;
    size_t at = tail - 22;
    while (four(end + at) != 0x06054b50) if (!at--) goto out;
    unsigned entries = two(end + at + 10); size_t size = four(end + at + 12); off_t start = four(end + at + 16);
    // More than 65535 files or 4 GB have another list.
    if (entries == 0xFFFF || start == 0xFFFFFFFFll || start + (off_t)size > a->length || !(list = malloc(size + 1))) goto out;
    if (source(from, list, size, start) != (ssize_t)size) goto out;
    for (size_t p = 0; entries; entries--) {
        if (p + 46 > size || four(list + p) != 0x02014b50) goto out;
        const u8 *e = list + p; unsigned name = two(e + 28); size_t step = 46 + name + two(e + 30) + two(e + 32);
        if (p + step > size) goto out;
        p += step;
        if (name < 6 || strncasecmp((const char *)e + 46 + name - 5, ".bank", 5)) continue;
        // Protected, or packed in a way this file does not know: copied as before.
        if ((two(e + 8) & 1) || (two(e + 10) != 0 && two(e + 10) != Z_DEFLATED) || four(e + 20) == 0xFFFFFFFF || four(e + 24) == 0xFFFFFFFF || four(e + 42) == 0xFFFFFFFF) continue;
        Bank *b = calloc(1, sizeof *b); char *text = malloc(name + 1);
        if (!b || !text) { free(b); free(text); goto out; }
        memcpy(text, e + 46, name); text[name] = 0;
        *b = (Bank){ .next = a->banks, .name = text, .header = four(e + 42), .packed = four(e + 20), .size = four(e + 24), .method = two(e + 10) };
        mutexInit(&b->lock);
        a->banks = b;
    }
    ok = true;
out:
    free(end); free(list);
    return ok;
}

Packed *PackedOpen(const char *path, const char *name, PackedSource source, void *from, off_t length) {
    mutexLock(&archives_lock);
    Archive *a = archives;
    while (a && (a->length != length || strcasecmp(a->path, path))) a = a->next;
    if (!a && (a = calloc(1, sizeof *a))) {
        if (!(a->path = strdup(path))) { free(a); a = NULL; }
        else { a->length = length; mutexInit(&a->lock); a->next = archives; archives = a; }
    }
    mutexUnlock(&archives_lock);
    if (!a) return NULL;
    Bank *b = NULL;
    mutexLock(&a->lock);
    if (!a->read) { a->read = true; list_banks(a, source, from); }
    for (b = a->banks; b && strcmp(b->name, name); b = b->next) {}
    if (b && !b->data) {
        u8 head[30];
        if (source(from, head, 30, b->header) == 30 && four(head) == 0x04034b50) b->data = b->header + 30 + two(head + 26) + two(head + 28);
    }
    bool ready = b && b->data && b->data + b->packed <= length && (b->method || b->packed == b->size);
    mutexUnlock(&a->lock);
    Packed *file = ready ? malloc(sizeof *file) : NULL;
    if (file) *file = (Packed){ b, source, from, ++next_id };
    return file;
}
off_t PackedSize(const Packed *file) { return file->bank->size; }

// What unpacks. Few files are read at the same time, many are open: a decoder goes to who needs it, and its last owner
// starts again from a point. Pages keep what was just read, small steps back are frequent.
typedef struct {
    u64 owner, used; bool busy, ready, over;
    z_stream z;
    off_t out, in;             // next byte that comes out; next byte of the packed data to read
    off_t start[2]; size_t length[2]; int last;
    u8 *pages, *input;
} Decoder;
static Decoder decoders[DECODERS];
static u64 decoders_clock;

static Decoder *take(u64 id) {
    for (;;) {
        Decoder *best = NULL;
        mutexLock(&decoders_lock);
        for (int i = 0; i < DECODERS; i++) {
            Decoder *d = &decoders[i];
            if (d->busy) continue;
            if (d->owner == id) { best = d; break; }
            if (!best || d->used < best->used) best = d;
        }
        if (best) {
            best->busy = true; best->used = ++decoders_clock;
            if (best->owner != id) { best->owner = id; best->ready = false; best->length[0] = best->length[1] = 0; }
        }
        mutexUnlock(&decoders_lock);
        if (best) return best;
        svcSleepThread(200000);   // sixteen files being unpacked at this very moment
    }
}
static void give(Decoder *d) { mutexLock(&decoders_lock); d->busy = false; mutexUnlock(&decoders_lock); }
void PackedClose(Packed *file) {
    mutexLock(&decoders_lock);
    for (int i = 0; i < DECODERS; i++) if (decoders[i].owner == file->id) { decoders[i].owner = 0; decoders[i].used = 0; }
    mutexUnlock(&decoders_lock);
    free(file);
}

static void keep_point(Bank *b, Decoder *d) {
    mutexLock(&b->lock);
    off_t last = b->count ? b->points[b->count - 1].out : 0;
    if (d->out >= last + SPAN && d->out < b->size) {
        u8 window[WINDOW_BYTES]; unsigned length = 0;
        if (b->count == b->room) {
            Point *more = realloc(b->points, (b->room + 8) * sizeof *more);
            if (more) { b->points = more; b->room += 8; }
        }
        if (b->count < b->room && inflateGetDictionary(&d->z, window, &length) == Z_OK && length == WINDOW_BYTES) {
            Point p = { .out = d->out, .in = d->in - d->z.avail_in, .bits = d->z.data_type & 7, .window = malloc(length), .length = length };
            if (p.window) { memcpy(p.window, window, length); b->points[b->count++] = p; }
        }
    }
    mutexUnlock(&b->lock);
}
// Goes to the last point before "to", unless the decoder is already between the two.
static bool start_at(Packed *file, Decoder *d, off_t to) {
    Bank *b = file->bank; Point p = {0};
    mutexLock(&b->lock);
    for (unsigned i = b->count; i--;) if (b->points[i].out <= to) { p = b->points[i]; break; }   // points are never moved out of the bank
    mutexUnlock(&b->lock);
    if (d->ready && d->out <= to && d->out >= p.out) return true;
    if (!d->pages && !(d->pages = malloc(2 * PAGE))) return false;
    if (!d->input && !(d->input = malloc(INPUT))) return false;
    if (!d->z.state) { if (inflateInit2(&d->z, -15) != Z_OK) return false; }
    else if (inflateReset2(&d->z, -15) != Z_OK) return false;
    d->ready = d->over = false; d->z.avail_in = 0; d->out = p.out; d->in = p.in;
    if (p.bits) {
        u8 byte;
        if (file->source(file->archive, &byte, 1, b->data + p.in - 1) != 1 || inflatePrime(&d->z, p.bits, byte >> (8 - p.bits)) != Z_OK) return false;
    }
    if (p.window && inflateSetDictionary(&d->z, p.window, p.length) != Z_OK) return false;
    return d->ready = true;
}
// The next page. False: the archive is damaged or cannot be read.
static bool next_page(Packed *file, Decoder *d) {
    Bank *b = file->bank;
    int page = !d->last;
    d->length[page] = 0; d->start[page] = d->out;
    d->z.next_out = d->pages + page * PAGE; d->z.avail_out = PAGE;
    while (d->z.avail_out && !d->over) {
        if (!d->z.avail_in) {
            off_t left = b->packed - d->in; size_t size = left < INPUT ? left : INPUT;
            if (!size || file->source(file->archive, d->input, size, b->data + d->in) != (ssize_t)size) return d->ready = false;
            d->in += size; d->z.next_in = d->input; d->z.avail_in = size;
        }
        unsigned room = d->z.avail_out;
        int answer = inflate(&d->z, Z_BLOCK);
        d->out += room - d->z.avail_out;
        // All of it is out: the end of the packed data does not have to be asked for.
        if (answer == Z_STREAM_END || d->out >= b->size) d->over = true;
        else if (answer != Z_OK && !(answer == Z_BUF_ERROR && !d->z.avail_in)) return d->ready = false;
        else if ((d->z.data_type & 128) && !(d->z.data_type & 64)) keep_point(b, d);
    }
    d->length[page] = PAGE - d->z.avail_out; d->last = page;
    return d->length[page] > 0;
}
ssize_t PackedRead(Packed *file, void *out, size_t size, off_t from) {
    Bank *b = file->bank;
    if (from < 0 || from >= b->size || !size) return 0;
    if ((off_t)size > b->size - from) size = b->size - from;
    if (!b->method) return file->source(file->archive, out, size, b->data + from);
    Decoder *d = take(file->id);
    size_t done = 0;
    while (done < size) {
        off_t at = from + done; int page = -1;
        for (int i = 0; i < 2; i++) if (d->length[i] && at >= d->start[i] && at < d->start[i] + (off_t)d->length[i]) page = i;
        if (page < 0) {
            if (!start_at(file, d, at) || !next_page(file, d)) { d->ready = false; break; }
            continue;
        }
        size_t skip = at - d->start[page], part = d->length[page] - skip;
        if (part > size - done) part = size - done;
        memcpy((u8 *)out + done, d->pages + page * PAGE + skip, part);
        done += part;
    }
    give(d);
    return done ? (ssize_t)done : -1;
}
