// Write-coalescing RAM buffer on sdmc: active only during SwitchUpdater mode.
// Horizon's FAT32 SD driver stalls 5-20 ms on each small file-extending write;
// MiniInstaller, MonoMod, HookGen and crossgen2 issue thousands of 4 KB writes
// while generating patched and AOT assemblies. Buffering O_TRUNC files in RAM
// and flushing once in 4 MB chunks with a single pre-allocation eliminates the
// SD stalls while keeping full POSIX semantics.
#include <errno.h>
#include <fcntl.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/iosupport.h>
#include <sys/stat.h>
#include <switch.h>

typedef struct { FsFile fd; int flags; s64 offset; FsTimeStampRaw timestamps; } UpdaterDriverFile;

typedef struct {
    UpdaterDriverFile real;
    u8 *buf;
    size_t len;
    size_t cap;
    size_t pos;
    bool buffered;
    bool dirty;
} UpdaterFile;

static const devoptab_t *u_driver;
static devoptab_t u_front;
static bool u_installed;
static void *u_early[64];
static unsigned u_early_count;
static _Atomic u64 u_flushed_files, u_flushed_bytes, u_buffered_writes;

static bool u_is_early(const void *fd) {
    for (unsigned i = 0; i < u_early_count; i++)
        if (u_early[i] == fd) return true;
    return false;
}

const devoptab_t *UpdaterIoDevoptab(void) {
    return u_installed ? &u_front : NULL;
}

static bool u_grow(UpdaterFile *f, size_t need) {
    if (need <= f->cap) return true;
    size_t next = f->cap ? f->cap : (64u << 10);
    while (next < need) {
        if (next > (SIZE_MAX >> 1)) { next = need; break; }
        next <<= 1;
    }
    u8 *nb = (u8 *)realloc(f->buf, next);
    if (!nb) return false;
    f->buf = nb;
    f->cap = next;
    return true;
}

static int u_flush(struct _reent *r, UpdaterFile *f) {
    if (!f->buffered || !f->dirty) return 0;
    if (u_driver->ftruncate_r && f->len > 0)
        u_driver->ftruncate_r(r, &f->real, (off_t)f->len);
    if (u_driver->seek_r)
        u_driver->seek_r(r, &f->real, 0, SEEK_SET);
    size_t done = 0;
    const size_t chunk = 4u << 20;
    while (done < f->len) {
        size_t want = f->len - done;
        if (want > chunk) want = chunk;
        ssize_t n = u_driver->write_r(r, &f->real, (const char *)(f->buf + done), want);
        if (n <= 0) return -1;
        done += (size_t)n;
    }
    f->dirty = false;
    __atomic_fetch_add(&u_flushed_files, 1, __ATOMIC_RELAXED);
    __atomic_fetch_add(&u_flushed_bytes, f->len, __ATOMIC_RELAXED);
    return 0;
}

static int u_open(struct _reent *r, void *fd, const char *path, int flags, int mode) {
    UpdaterFile *f = (UpdaterFile *)fd;
    memset(f, 0, sizeof(*f));
    int rc = u_driver->open_r(r, &f->real, path, flags, mode);
    if (rc < 0) return rc;
    int acc = flags & O_ACCMODE;
    if ((acc == O_WRONLY || acc == O_RDWR) && !(flags & O_APPEND)) {
        struct stat st;
        if ((flags & O_TRUNC) || (u_driver->fstat_r && u_driver->fstat_r(r, &f->real, &st) == 0 && st.st_size == 0)) {
            f->buffered = true;
            f->dirty = (flags & O_TRUNC) != 0;
        }
    }
    return rc;
}

static int u_close(struct _reent *r, void *fd) {
    if (u_is_early(fd)) return u_driver->close_r(r, fd);
    UpdaterFile *f = (UpdaterFile *)fd;
    int frc = u_flush(r, f);
    free(f->buf);
    f->buf = NULL;
    f->buffered = false;
    int crc = u_driver->close_r(r, &f->real);
    return frc < 0 ? frc : crc;
}

static ssize_t u_write(struct _reent *r, void *fd, const char *ptr, size_t len) {
    if (u_is_early(fd)) return u_driver->write_r(r, fd, ptr, len);
    UpdaterFile *f = (UpdaterFile *)fd;
    if (!f->buffered) return u_driver->write_r(r, &f->real, ptr, len);
    if (len == 0) return 0;
    size_t end = f->pos + len;
    if (end < f->pos) { r->_errno = EFBIG; return -1; }
    if (!u_grow(f, end)) { r->_errno = ENOMEM; return -1; }
    if (f->pos > f->len) memset(f->buf + f->len, 0, f->pos - f->len);
    memcpy(f->buf + f->pos, ptr, len);
    f->pos = end;
    if (end > f->len) f->len = end;
    f->dirty = true;
    __atomic_fetch_add(&u_buffered_writes, 1, __ATOMIC_RELAXED);
    return (ssize_t)len;
}

static ssize_t u_read(struct _reent *r, void *fd, char *ptr, size_t len) {
    if (u_is_early(fd)) return u_driver->read_r(r, fd, ptr, len);
    UpdaterFile *f = (UpdaterFile *)fd;
    if (!f->buffered) return u_driver->read_r(r, &f->real, ptr, len);
    if (f->pos >= f->len || len == 0) return 0;
    size_t avail = f->len - f->pos;
    if (len > avail) len = avail;
    memcpy(ptr, f->buf + f->pos, len);
    f->pos += len;
    return (ssize_t)len;
}

static off_t u_seek(struct _reent *r, void *fd, off_t pos, int dir) {
    if (u_is_early(fd)) return u_driver->seek_r(r, fd, pos, dir);
    UpdaterFile *f = (UpdaterFile *)fd;
    if (!f->buffered) return u_driver->seek_r(r, &f->real, pos, dir);
    s64 base = dir == SEEK_SET ? 0 : (dir == SEEK_CUR ? (s64)f->pos : (dir == SEEK_END ? (s64)f->len : -1));
    if (base < 0) { r->_errno = EINVAL; return -1; }
    s64 next = base + (s64)pos;
    if (next < 0) { r->_errno = EINVAL; return -1; }
    f->pos = (size_t)next;
    return (off_t)next;
}

static int u_fstat(struct _reent *r, void *fd, struct stat *st) {
    if (u_is_early(fd)) return u_driver->fstat_r(r, fd, st);
    UpdaterFile *f = (UpdaterFile *)fd;
    int rc = u_driver->fstat_r(r, &f->real, st);
    if (rc == 0 && f->buffered) st->st_size = (off_t)f->len;
    return rc;
}

static int u_ftruncate(struct _reent *r, void *fd, off_t len) {
    if (u_is_early(fd)) return u_driver->ftruncate_r(r, fd, len);
    UpdaterFile *f = (UpdaterFile *)fd;
    if (!f->buffered) {
        int rc = u_driver->ftruncate_r ? u_driver->ftruncate_r(r, &f->real, len) : -1;
        if (rc == 0 && len == 0 && !(f->real.flags & O_APPEND)) {
            f->buffered = true;
            f->len = 0;
            f->pos = 0;
            f->dirty = true;
        }
        return rc;
    }
    if (len < 0) { r->_errno = EINVAL; return -1; }
    size_t nlen = (size_t)len;
    if (nlen > f->len) {
        if (!u_grow(f, nlen)) { r->_errno = ENOMEM; return -1; }
        memset(f->buf + f->len, 0, nlen - f->len);
    }
    f->len = nlen;
    f->dirty = true;
    return 0;
}

static int u_fsync(struct _reent *r, void *fd) {
    if (u_is_early(fd)) return u_driver->fsync_r(r, fd);
    UpdaterFile *f = (UpdaterFile *)fd;
    if (f->buffered && u_flush(r, f) < 0) return -1;
    return u_driver->fsync_r(r, &f->real);
}

static int u_fchmod(struct _reent *r, void *fd, mode_t mode) {
    if (u_is_early(fd)) return u_driver->fchmod_r(r, fd, mode);
    UpdaterFile *f = (UpdaterFile *)fd;
    return u_driver->fchmod_r(r, &f->real, mode);
}

ssize_t UpdaterIoPread(struct _reent *r, void *fd, void *out, size_t size, off_t offset) {
    if (offset < 0) { r->_errno = EINVAL; return -1; }
    if (!u_is_early(fd)) {
        UpdaterFile *f = (UpdaterFile *)fd;
        if (f->buffered) {
            if ((size_t)offset >= f->len || size == 0) return 0;
            size_t avail = f->len - (size_t)offset;
            if (size > avail) size = avail;
            memcpy(out, f->buf + offset, size);
            return (ssize_t)size;
        }
    }
    UpdaterDriverFile cursor = *(UpdaterDriverFile *)fd;
    cursor.offset = offset;
    return u_driver->read_r(r, &cursor, (char *)out, size);
}

void UpdaterIoStart(void) {
    if (u_installed) return;
    int device = FindDevice("sdmc:");
    u_driver = device >= 0 ? devoptab_list[device] : NULL;
    if (!u_driver || u_driver->structSize != sizeof(UpdaterDriverFile)) return;
    u_front = *u_driver;
    u_front.structSize = sizeof(UpdaterFile);
    u_front.open_r = u_open;
    u_front.close_r = u_close;
    u_front.write_r = u_write;
    u_front.read_r = u_read;
    u_front.seek_r = u_seek;
    u_front.fstat_r = u_fstat;
    u_front.ftruncate_r = u_ftruncate;
    u_front.fsync_r = u_fsync;
    u_front.fchmod_r = u_fchmod;
    for (int fd = 0; fd < 1024; fd++) {
        __handle *h = __get_handle(fd);
        if (!h || h->device != (unsigned)device || !h->fileStruct || u_is_early(h->fileStruct)) continue;
        if (u_early_count < sizeof(u_early) / sizeof(*u_early))
            u_early[u_early_count++] = h->fileStruct;
    }
    u_installed = true;
    devoptab_list[device] = &u_front;
    printf("HOST updater RAM write-buffer enabled\n");
}

void UpdaterIoStats(void) {
    if (!u_installed) return;
    printf("HOST updater IO: %llu buffered writes coalesced into %llu files (%llu MiB)\n",
        (unsigned long long)__atomic_load_n(&u_buffered_writes, __ATOMIC_RELAXED),
        (unsigned long long)__atomic_load_n(&u_flushed_files, __ATOMIC_RELAXED),
        (unsigned long long)(__atomic_load_n(&u_flushed_bytes, __ATOMIC_RELAXED) >> 20));
}
