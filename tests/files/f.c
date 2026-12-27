// The real host/bootcache.c on a card made of a folder of this PC. Like the console, it refuses to create a file when 494 are
// open, says afterwards that the file does not exist, and refuses to remove, rename or write a file that is open.
#define _GNU_SOURCE
#include <errno.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/iosupport.h>
#include <unistd.h>
#define WINDOW ((size_t)2 << 20)   // little room, so that it has to be given back during the start
#define BIGGEST ((size_t)300 << 10)   // some files are read in places
#include "host/bootcache.c"

enum { REFUSED = 494, FILES = 900, THREADS = 4, FDS = 1024 };
static struct { int fd; char path[256]; } opened[4096];
static pthread_mutex_t card = PTHREAD_MUTEX_INITIALIZER;
static int card_open, card_most;
static _Atomic int wrong;
#define CHECK(ok, ...) do { if (!(ok) && wrong++ < 12) { printf("WRONG line %d: ", __LINE__); printf(__VA_ARGS__); puts(""); } } while (0)

static __thread struct _reent mine;
struct _reent *__getreent(void) { return &mine; }
static int answer(struct _reent *r, int result) { if (result < 0) r->_errno = errno; return result; }
static const char *place(const char *path, char out[1100]) {
    const char *colon = strchr(path, ':');
    snprintf(out, 1100, "sdmc:%s%.900s", colon || *path == '/' ? "" : "/switch/celeste-nx/", colon ? colon + 1 : path);
    return out;
}
static bool is_open(const char *path) { for (int i = 0; i < 4096; i++) if (opened[i].fd && !strcmp(opened[i].path, path)) return true; return false; }
static Result create(const char *path) {
    if (card_open >= REFUSED) return 0x274002;
    int fd = open(path, O_CREAT | O_EXCL | O_WRONLY, 0644);
    if (fd < 0) return 0x402;
    close(fd);
    return 0;
}
FsFileSystem *fsdevGetDeviceFileSystem(const char *name) { static FsFileSystem fs; (void)name; return &fs; }
Result fsFsCreateFile(FsFileSystem *fs, const char *path, s64 size, u32 option) {
    (void)fs; (void)size; (void)option;
    char real[1100]; pthread_mutex_lock(&card); Result r = create(place(path, real)); pthread_mutex_unlock(&card);
    return r;
}
static int c_open(struct _reent *r, void *to, const char *path, int flags, int mode) {
    (void)mode;
    char real[1100]; DriverFile *file = to; int result = -1;
    place(path, real);
    pthread_mutex_lock(&card);
    if (flags & O_CREAT) { Result made = create(real); if (made && (flags & O_EXCL)) { errno = EEXIST; goto out; } }
    if ((flags & O_ACCMODE) != O_RDONLY && is_open(real)) { errno = EIO; goto out; }
    int fd = open(real, flags & (O_ACCMODE | O_TRUNC));
    if (fd < 0) goto out;
    int i = 1; while (opened[i].fd) i++;
    opened[i].fd = fd; strcpy(opened[i].path, real);
    if (++card_open > card_most) card_most = card_open;
    *file = (DriverFile){ .fd = { i }, .flags = flags };
    result = 0;
out:
    r->_errno = errno;
    pthread_mutex_unlock(&card);
    return result;
}
static int c_close(struct _reent *r, void *from) {
    (void)r;
    DriverFile *file = from;
    pthread_mutex_lock(&card);
    CHECK(file->fd.number > 0 && opened[file->fd.number].fd, "closed twice");
    close(opened[file->fd.number].fd); opened[file->fd.number].fd = 0; card_open--;
    pthread_mutex_unlock(&card);
    file->fd.number = -1;
    return 0;
}
static int number(DriverFile *file) { int fd = file->fd.number > 0 ? opened[file->fd.number].fd : 0; CHECK(fd, "used while closed"); return fd ? fd : -1; }
static ssize_t c_read(struct _reent *r, void *f, char *out, size_t size) { DriverFile *file = f; ssize_t n = pread(number(file), out, size, file->offset); if (n < 0) r->_errno = errno; else file->offset += n; return n; }
static ssize_t c_write(struct _reent *r, void *f, const char *in, size_t size) { DriverFile *file = f; ssize_t n = pwrite(number(file), in, size, file->offset); if (n < 0) r->_errno = errno; else file->offset += n; return n; }
static int c_fstat(struct _reent *r, void *f, struct stat *st) { return answer(r, fstat(number(f), st)); }
static off_t c_seek(struct _reent *r, void *f, off_t to, int from) {
    DriverFile *file = f; struct stat st = {0};
    if (from == SEEK_END && fstat(number(file), &st)) return -1;
    s64 at = to + (from == SEEK_SET ? 0 : from == SEEK_CUR ? file->offset : st.st_size);
    if (at < 0) { r->_errno = EINVAL; return -1; }
    return file->offset = at;
}
static int c_stat(struct _reent *r, const char *path, struct stat *st) { char real[1100]; return answer(r, stat(place(path, real), st)); }
static int c_unlink(struct _reent *r, const char *path) {
    char real[1100]; place(path, real);
    pthread_mutex_lock(&card); int result = -1; if (is_open(real)) errno = EIO; else result = unlink(real); r->_errno = errno; pthread_mutex_unlock(&card);
    return result;
}
static int c_rename(struct _reent *r, const char *from, const char *to) {
    char a[1100], b[1100]; struct stat st; place(from, a); place(to, b);
    pthread_mutex_lock(&card); int result = -1; if (is_open(a) || is_open(b)) errno = EIO; else if (!stat(b, &st)) errno = EEXIST; else result = rename(a, b); r->_errno = errno; pthread_mutex_unlock(&card);
    return result;
}
static int c_link(struct _reent *r, const char *a, const char *b) { (void)a; (void)b; r->_errno = ENOSYS; return -1; }
static int c_chdir(struct _reent *r, const char *path) { (void)r; (void)path; return 0; }
static int c_mkdir(struct _reent *r, const char *path, int mode) { char real[1100]; return answer(r, mkdir(place(path, real), mode)); }
static int c_rmdir(struct _reent *r, const char *path) { char real[1100]; return answer(r, rmdir(place(path, real))); }
static int c_ftruncate(struct _reent *r, void *f, off_t size) { return answer(r, ftruncate(number(f), size)); }
static int c_fsync(struct _reent *r, void *f) { (void)r; number(f); return 0; }
static int c_chmod(struct _reent *r, const char *path, mode_t mode) { (void)path; (void)mode; r->_errno = ENOSYS; return -1; }
static int c_fchmod(struct _reent *r, void *f, mode_t mode) { (void)f; (void)mode; r->_errno = ENOSYS; return -1; }
static const devoptab_t plain = { "sdmc", sizeof(DriverFile), c_open, c_close, c_write, c_read, c_seek, c_fstat, c_stat, c_stat, c_link, c_unlink, c_chdir, c_rename,
    c_mkdir, c_rmdir, c_ftruncate, c_fsync, c_chmod, c_fchmod, NULL };
const devoptab_t *devoptab_list[4] = { NULL, &plain };
int FindDevice(const char *name) { (void)name; return 1; }

static __handle handles[FDS]; static _Atomic bool taken[FDS];
__handle *__get_handle(int fd) { return fd > 2 && fd < FDS && taken[fd] ? &handles[fd] : NULL; }
ssize_t __real_fsdevPread(int fd, void *out, size_t size, off_t offset) { (void)fd; (void)out; (void)size; (void)offset; CHECK(false, "read behind the layer"); return -1; }
static struct _reent *here(void) { struct _reent *r = &mine; r->deviceData = devoptab_list[1]->deviceData; return r; }
static int f_open(const char *path, int flags) {
    static pthread_mutex_t table = PTHREAD_MUTEX_INITIALIZER;
    void *file = malloc(devoptab_list[1]->structSize); memset(file, 0xA5, devoptab_list[1]->structSize);
    if (devoptab_list[1]->open_r(here(), file, path, flags, 0644) < 0) { if ((flags & O_ACCMODE) == O_RDONLY) { printf("WRONG: %s could not be opened, errno %d\n", path, mine._errno); exit(2); } free(file); return -1; }
    pthread_mutex_lock(&table); int fd = 3; while (taken[fd]) fd++; handles[fd] = (__handle){ 1, file }; taken[fd] = true; pthread_mutex_unlock(&table);
    return fd;
}
#define FILE_OF(fd) handles[fd].fileStruct
static void f_close(int fd) { void *file = FILE_OF(fd); devoptab_list[1]->close_r(here(), file); taken[fd] = false; free(file); }

static char names[FILES][80]; static u8 *contents[FILES]; static size_t sizes[FILES];
static _Atomic bool ending;
static unsigned dice(unsigned *s) { *s ^= *s << 13; *s ^= *s >> 17; return *s ^= *s << 5; }

// A large archive, read in a few places only, some of them across two pieces.
enum { WIDE = 9 << 20, PLACES = 60 };
static const char wide[] = "/switch/celeste-nx/Mods/wide.zip"; static u8 *wide_holds;
static void read_wide(unsigned *s, int fd, u8 *room) {
    int place = dice(s) % PLACES; s64 from = place % 6 ? (s64)place * 150001 : (s64)(place / 6 % 8 + 1) * (1 << 20) - 3000; size_t size = 1 + dice(s) % 9000, left = WIDE - from; ssize_t n;
    if (dice(s) & 1) n = HostReadAt(fd, room, size, from);
    else {
        CHECK(devoptab_list[1]->seek_r(here(), handles[fd].fileStruct, from - WIDE, SEEK_END) == from, "wide seek");
        n = devoptab_list[1]->read_r(here(), handles[fd].fileStruct, (char *)room, size);
        CHECK(devoptab_list[1]->seek_r(here(), handles[fd].fileStruct, 0, SEEK_CUR) == from + n, "wide moved elsewhere");
    }
    CHECK(n == (ssize_t)(size < left ? size : left) && !memcmp(room, wide_holds + from, n), "wide at %ld: %ld", (long)from, (long)n);
}

enum { SHARED = 40 };
static int shared[SHARED];   // open once, read by every thread at the same time
// Each thread keeps its share of the files open, as the game does, and reads them in every way.
static void *player(void *arg) {
    int me = (int)(intptr_t)arg; unsigned s = 77 + me * 1000; static u8 rooms[THREADS][200000]; u8 *room = rooms[me];
    int fds[FILES]; s64 at[FILES]; long actions = 0;
    for (int i = me; i < FILES; i += THREADS) { fds[i] = f_open(names[i], O_RDONLY); at[i] = 0; CHECK(fds[i] > 0, "%s not opened", names[i]); }
    int wide_open = f_open(wide, O_RDONLY);
    while (!ending || actions < 60000) {
        if (dice(&s) % 40 == 0) read_wide(&s, wide_open, room);
        if (dice(&s) % 4000 == 0) { f_close(wide_open); wide_open = f_open(wide, O_RDONLY); }
        int i = me + dice(&s) % (FILES / THREADS) * THREADS; void *file = FILE_OF(fds[i]); struct stat st;
        // Some files are read much more than others.
        if (dice(&s) % 3) i = me + dice(&s) % 30 * THREADS, file = FILE_OF(fds[i]);
        size_t size = dice(&s) % 8 ? dice(&s) % 3000 : dice(&s) % 200000, left;
        if (dice(&s) % 5 == 0) {
            int one = dice(&s) % SHARED, f = one * 3; s64 from = dice(&s) % sizes[f]; left = sizes[f] - from;
            ssize_t n = HostReadAt(shared[one], room, size, from);
            CHECK(n == (ssize_t)(size < left ? size : left) && !memcmp(room, contents[f] + from, n), "%s with others at %ld: %ld", names[f], (long)from, (long)n);
            actions++; continue;
        }
        switch (dice(&s) % 12) {
            case 0: case 1: case 2: case 3: case 4: {
                ssize_t n = devoptab_list[1]->read_r(here(), file, (char *)room, size);
                left = at[i] < (s64)sizes[i] ? sizes[i] - at[i] : 0;
                CHECK(n >= 0 && (size_t)n <= left && (n || !left || !size) && !memcmp(room, contents[i] + at[i], n), "%s read at %ld: %ld", names[i], (long)at[i], (long)n);
                if (n > 0) at[i] += n;
                break; }
            case 5: case 6: case 7: case 8: {
                s64 from = dice(&s) % (sizes[i] + 100); left = from < (s64)sizes[i] ? sizes[i] - from : 0;
                ssize_t n = (dice(&s) & 1 ? HostReadAt : __wrap_fsdevPread)(fds[i], room, size, from);
                if (n < 0 && from > (s64)sizes[i]) n = 0;   // the runtime asks again the long way
                CHECK(n == (ssize_t)(size < left ? size : left) && !memcmp(room, contents[i] + from, n), "%s pread at %ld: %ld", names[i], (long)from, (long)n);
                break; }
            case 9: {
                int from = dice(&s) % 3; s64 want = dice(&s) % (sizes[i] + 1), base = from == SEEK_SET ? 0 : from == SEEK_CUR ? at[i] : (s64)sizes[i];
                CHECK(devoptab_list[1]->seek_r(here(), file, want - base, from) == want, "%s seek", names[i]); at[i] = want;
                break; }
            case 10: CHECK(!devoptab_list[1]->fstat_r(here(), file, &st) && (size_t)st.st_size == sizes[i], "%s fstat", names[i]); break;
            default: f_close(fds[i]); fds[i] = f_open(names[i], O_RDONLY); at[i] = 0; CHECK(fds[i] > 0, "%s not opened again", names[i]);
        }
        actions++;
    }
    for (int i = me; i < FILES; i += THREADS) f_close(fds[i]);
    f_close(wide_open);
    return (void *)actions;
}
enum { LATER = 30, TURNS = 400 };
static int parked_seen;
static void saving(int turn) {
    char name[100], to[100]; struct stat st; static const char text[] = "a save";
    snprintf(name, sizeof name, "/switch/celeste-nx/Saves/%d.new", turn); snprintf(to, sizeof to, "/switch/celeste-nx/Saves/%d.celeste", turn % 5);
    int fd = f_open(name, O_WRONLY | O_CREAT | O_TRUNC);
    CHECK(fd > 0, "%s refused, errno %d, %d open", name, mine._errno, card_open);
    if (fd < 0) return;
    CHECK(devoptab_list[1]->write_r(here(), FILE_OF(fd), text, sizeof text) == sizeof text, "write"); f_close(fd);
    CHECK(!devoptab_list[1]->rename_r(here(), name, to), "rename, errno %d", mine._errno);
    CHECK(!devoptab_list[1]->stat_r(here(), to, &st) && st.st_size == sizeof text, "stat after a save");
    // A file that somebody has open stays, whether it is parked or not: opened here long before, as the players close theirs.
    static int mine_open[LATER]; int *fd_then = &mine_open[turn % LATER], then = (turn - LATER) * 7 % FILES, now = turn * 7 % FILES;
    if (*fd_then) {
        parked_seen += ((File *)FILE_OF(*fd_then))->parked;
        CHECK(devoptab_list[1]->unlink_r(here(), names[then]), "%s removed while it was open", names[then]);
        f_close(*fd_then); *fd_then = 0;
    }
    if (turn < TURNS - LATER) *fd_then = f_open(names[now], O_RDONLY);
}
// Banks inside archives: one line of banks.txt is the path the game uses, and the same bank unpacked by Python.
static struct { char path[300]; u8 *data; size_t size; } banks[400]; static int bank_count, bank_seconds = 6;
static _Atomic long bank_reads, bank_bytes;
static void *listener(void *arg) {
    int me = (int)(intptr_t)arg; unsigned s = 991 + me * 7919; u64 end = armGetSystemTick() + bank_seconds * 1000000000ull; u8 *room = malloc(1 << 20);
    for (int turn = 0; armGetSystemTick() < end; turn++) {
        int i = turn < bank_count ? (turn + me * bank_count / THREADS) % bank_count : dice(&s) % bank_count; struct stat st; size_t size = banks[i].size;
        CHECK(!devoptab_list[1]->stat_r(here(), banks[i].path, &st) && (size_t)st.st_size == size, "%s stat", banks[i].path);
        int fd = f_open(banks[i].path, O_RDONLY); void *file = FILE_OF(fd); s64 at = 0;
        CHECK(!devoptab_list[1]->fstat_r(here(), file, &st) && (size_t)st.st_size == size && devoptab_list[1]->seek_r(here(), file, 0, SEEK_END) == (off_t)size && !devoptab_list[1]->seek_r(here(), file, 0, SEEK_SET), "%s size", banks[i].path);
        for (int k = 0; k < 60; k++) {
            // Like FMOD: mostly forward, a step back now and then, sometimes far.
            int kind = dice(&s) % 12; if (kind == 0) at = dice(&s) % (size + 1); else if (kind == 1) at = at > 5000 ? at - 5000 : 0;
            if (kind < 2) CHECK(devoptab_list[1]->seek_r(here(), file, at, SEEK_SET) == at, "%s seek", banks[i].path);
            size_t want = dice(&s) % 20 ? dice(&s) % 40000 : dice(&s) % (1 << 20), left = size - at; ssize_t n = devoptab_list[1]->read_r(here(), file, (char *)room, want);
            CHECK(n == (ssize_t)(want < left ? want : left) && !memcmp(room, banks[i].data + at, n), "%s at %ld: %ld of %zu", banks[i].path, (long)at, (long)n, want);
            if (n > 0) at += n, bank_bytes += n;
            bank_reads++;
        }
        f_close(fd);
    }
    return NULL;
}
static int play_banks(void) {
    char line[900], from[500]; FILE *list = fopen("banks.txt", "r");
    while (list && fgets(line, sizeof line, list) && bank_count < 400) {
        sscanf(line, "%299[^\t]\t%499[^\n]", banks[bank_count].path, from);
        FILE *f = fopen(from, "rb"); CHECK(f, "%s", from); if (!f) continue;
        fseek(f, 0, SEEK_END); size_t size = ftell(f); rewind(f); banks[bank_count].data = malloc(size + 1); banks[bank_count].size = fread(banks[bank_count].data, 1, size, f); fclose(f);
        CHECK(CelestePackedBank(banks[bank_count].path) == (size >= 4 && !memcmp(banks[bank_count].data, "RIFF", 4)), "%s understood or not", banks[bank_count].path);
        bank_count++;
    }
    CHECK(!CelestePackedBank("/switch/celeste-nx/Mods/none.zip/Audio/a.bank") && bank_count, "a missing archive");
    pthread_t threads[THREADS]; for (intptr_t i = 0; i < THREADS; i++) pthread_create(&threads[i], NULL, listener, (void *)i);
    for (int i = 0; i < THREADS; i++) pthread_join(threads[i], NULL);
    printf("banks: %d, %ld readings, %ld MB, %d files open, %d wrong\n", bank_count, (long)bank_reads, (long)bank_bytes >> 20, (int)open_now, (int)wrong);
    return wrong != 0;
}
int main(int given, char **words) {
    setvbuf(stdout, NULL, _IOLBF, 0);
    if (given > 1) { if (given > 2) bank_seconds = atoi(words[2]); BootCacheStart(); return play_banks(); }
    bool again = !access("sdmc:/switch/celeste-nx/boot-list.txt", R_OK);
    if (!again) for (const char *d = "sdmc:\0sdmc:/switch\0sdmc:/switch/celeste-nx\0sdmc:/switch/celeste-nx/Mods\0sdmc:/switch/celeste-nx/Saves\0"; *d; d += strlen(d) + 1) mkdir(d, 0755);
    unsigned s = 12345;
    for (int i = 0; i < FILES; i++) {
        // Between the two starts some of the large files became others, shorter or longer: only what the card holds now counts.
        bool other = again && i % 30 == 10;
        snprintf(names[i], sizeof names[i], "/switch/celeste-nx/Mods/%d.%s", i, i % 3 ? "dll" : "zip");
        sizes[i] = 1 + dice(&s) % (i % 10 ? 30000 : 400000); contents[i] = malloc(sizes[i]);
        for (size_t k = 0; k < sizes[i]; k++) contents[i][k] = dice(&s);
        if (other) {
            size_t size = i % 60 == 10 ? sizes[i] / 2 + 1 : sizes[i] + 100000;
            contents[i] = realloc(contents[i], size); sizes[i] = size;
            for (size_t k = 0; k < size; k++) contents[i][k] = k * 31 + i;
        }
        char real[1100]; FILE *f = again && !other ? NULL : fopen(place(names[i], real), "wb");
        if (f) { fwrite(contents[i], 1, sizes[i], f); fclose(f); }
    }
    wide_holds = malloc(WIDE);
    for (size_t k = 0; k < WIDE; k += 4) *(unsigned *)(wide_holds + k) = dice(&s) + again;
    char real[1100]; FILE *f = fopen(place(wide, real), "wb"); fwrite(wide_holds, 1, WIDE, f); fclose(f);
    BootCacheStart();
    for (int i = 0; i < SHARED; i++) shared[i] = f_open(names[i * 3], O_RDONLY);
    pthread_t players[THREADS]; long actions = 0;
    for (intptr_t i = 0; i < THREADS; i++) pthread_create(&players[i], NULL, player, (void *)i);
    svcSleepThread(1500000000);
    for (int i = 0; i < 20; i++) saving(i);
    BootCacheStop();
    while (!finished) svcSleepThread(1000000);
    for (int i = 20; i < TURNS; i++) { saving(i); svcSleepThread(3000000); }
    ending = true;
    for (int i = 0; i < THREADS; i++) { void *n; pthread_join(players[i], &n); actions += (long)n; }
    for (int i = 0; i < SHARED; i++) f_close(shared[i]);
    CHECK(card_most <= REFUSED && open_most <= KEEP_OPEN + 2 * THREADS, "%d open at most, the layer says %d", card_most, (int)open_most);
    CHECK(!card_open && !open_now && !parked_now && !files, "left: %d open, %d counted, %d parked", card_open, (int)open_now, (int)parked_now);
    CHECK(!again || early_back, "nothing was given back during the start");
    CHECK(!again || (count.pieces > 40 && count.lazy > 100), "%u pieces, %u opened later", count.pieces, count.lazy);
    CHECK(reopened > 100 && parked_seen > 50, "%d opened again, %d parked when they had to stay", (int)reopened, parked_seen);
    printf("%s start: %ld operations, %d files kept open, %d on the card at most, %d opened again, %d wrong\n", again ? "second" : "first", actions, FILES, card_most, (int)reopened, (int)wrong);
    svcSleepThread(200000000);   // the thread that writes the list
    return wrong != 0;
}
