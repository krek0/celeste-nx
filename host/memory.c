// Large pieces of memory apart from the small ones. The allocator of the system puts both side by side: after a few maps of a collab,
// 490 MB were free in 180,000 pieces and none could hold an image of 16 MB. Here everything of 1 MB and more is taken from the end
// of the memory and goes down, the rest starts at the beginning and goes up. What is between belongs to whoever gets there first.
#include <errno.h>
#include <malloc.h>
#include <reent.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>
#include <switch.h>

extern char *fake_heap_start, *fake_heap_end; // The small pieces stop at fake_heap_end.
void *__real_malloc(size_t); void *__real_calloc(size_t, size_t); void *__real_realloc(void *, size_t); void __real_free(void *);
void *__real_memalign(size_t, size_t); size_t __real_malloc_usable_size(void *);

enum { page = 0x1000, large = 1 << 20, most = 1 << 13 };
// Large pieces are refused before small ones have less than this to grow: the game can do without an image, not without a small piece.
enum { kept_for_small = 32 << 20 };
typedef struct { uintptr_t at; size_t size; bool used; } Piece;
static Piece pieces[most]; // All of the zone, sorted, without holes. The first is used, and two free ones never follow each other.
static int count;
static uintptr_t low, top;
static Mutex lock;

static size_t Room(void) { // Between the two, for the large ones.
    __malloc_lock(_REENT); // Even to read: sbrk(0) writes back what it read.
    const uintptr_t end = (uintptr_t)sbrk(0) + kept_for_small;
    __malloc_unlock(_REENT);
    return end < low ? (low - end) & ~(size_t)(page - 1) : 0;
}

static void Start(void) {
    if (top) return;
    __malloc_lock(_REENT);
    low = (uintptr_t)fake_heap_end & ~(uintptr_t)(page - 1);
    fake_heap_end = (char *)low;
    __malloc_unlock(_REENT);
    __atomic_store_n(&top, low, __ATOMIC_RELEASE);
}

static void Insert(int i, uintptr_t at, size_t size, bool used) {
    memmove(pieces + i + 1, pieces + i, (count - i) * sizeof(Piece));
    pieces[i] = (Piece){ at, size, used };
    count++;
}
static void Remove(int i) { count--; memmove(pieces + i, pieces + i + 1, (count - i) * sizeof(Piece)); }

// A free piece becomes used at `at`, and what is left on both sides stays free.
static void *Use(int i, uintptr_t at, size_t size) {
    const Piece whole = pieces[i];
    pieces[i] = (Piece){ at, size, true };
    if (at + size < whole.at + whole.size) Insert(i + 1, at + size, whole.at + whole.size - at - size, false);
    if (at > whole.at) Insert(i, whole.at, at - whole.at, false);
    return (void *)at;
}

static void *Take(size_t align, size_t size) {
    if (align < page) align = page;
    if (size > SIZE_MAX / 4 || align > SIZE_MAX / 4 || (align & (align - 1))) return NULL;
    size = (size + page - 1) & ~(size_t)(page - 1);
    void *result = NULL;
    mutexLock(&lock);
    Start();
    if (count > most - 4) goto end;
    // The highest place: the end of the zone empties first, and goes back to the small ones.
    for (int i = count - 1; i >= 0; i--) {
        if (pieces[i].used || pieces[i].size < size) continue;
        const uintptr_t at = (pieces[i].at + pieces[i].size - size) & ~(align - 1);
        if (at >= pieces[i].at) { result = Use(i, at, size); goto end; }
    }
    if (low - (uintptr_t)fake_heap_start < size) goto end;
    const uintptr_t at = (low - size) & ~(align - 1);
    __malloc_lock(_REENT);
    const bool fits = low - at <= Room();
    if (fits) fake_heap_end = (char *)at;
    __malloc_unlock(_REENT);
    if (!fits) goto end;
    Insert(0, at, low - at, false);
    __atomic_store_n(&low, at, __ATOMIC_RELEASE);
    result = Use(0, at, size);
end:
    mutexUnlock(&lock);
    return result;
}

static bool Mine(const void *p) {
    return p && (uintptr_t)p < __atomic_load_n(&top, __ATOMIC_ACQUIRE) && (uintptr_t)p >= __atomic_load_n(&low, __ATOMIC_ACQUIRE);
}
static int Find(const void *p) {
    int from = 0, to = count - 1;
    while (from < to) { const int middle = (from + to + 1) / 2; if (pieces[middle].at <= (uintptr_t)p) from = middle; else to = middle - 1; }
    if (count && pieces[from].at == (uintptr_t)p && pieces[from].used) return from;
    printf("MEMORY %p is not a piece\n", p); // Freed twice, or never given: as the system does, the end.
    abort();
}
static void Give(void *p) {
    mutexLock(&lock);
    int i = Find(p);
    pieces[i].used = false;
    if (i + 1 < count && !pieces[i + 1].used) { pieces[i].size += pieces[i + 1].size; Remove(i + 1); }
    if (i > 0 && !pieces[i - 1].used) { pieces[i - 1].size += pieces[i].size; Remove(i); i--; }
    if (i == 0) {
        const uintptr_t up = pieces[0].at + pieces[0].size;
        Remove(0);
        __atomic_store_n(&low, up, __ATOMIC_RELEASE);
        __malloc_lock(_REENT);
        fake_heap_end = (char *)up;
        __malloc_unlock(_REENT);
    }
    mutexUnlock(&lock);
}
static size_t SizeOf(const void *p) {
    mutexLock(&lock);
    const size_t size = pieces[Find(p)].size;
    mutexUnlock(&lock);
    return size;
}

// When one side is full, the other: a small piece then takes whole pages, and the stack of a thread may go with the small ones.
// Not an image: it would take what is kept for them.
enum { stack = 2 << 20 };
static void *Refused(void) { errno = ENOMEM; return NULL; }
void *__wrap_memalign(size_t align, size_t size) {
    void *p = NULL;
    if (size >= large && (p = Take(align, size))) return p;
    if (size > stack) return Refused();
    if (!(p = align ? __real_memalign(align, size) : __real_malloc(size)) && size && size < large) p = Take(align, size);
    return p;
}
void *__wrap_aligned_alloc(size_t align, size_t size) { return __wrap_memalign(align, size); }
void *__wrap_malloc(size_t size) { return __wrap_memalign(0, size); }
void *__wrap_calloc(size_t a, size_t b) {
    size_t size;
    if (__builtin_mul_overflow(a, b, &size)) return Refused();
    void *p = size < large ? __real_calloc(a, b) : NULL;
    return p || !(p = __wrap_malloc(size)) ? p : memset(p, 0, size);
}
void __wrap_free(void *p) { if (Mine(p)) Give(p); else __real_free(p); }
size_t __wrap_malloc_usable_size(void *p) { return Mine(p) ? SizeOf(p) : __real_malloc_usable_size(p); }
void *__wrap_realloc(void *p, size_t size) {
    if (!p) return __wrap_malloc(size);
    const bool mine = Mine(p);
    if (!mine && size < large) {
        void *q = __real_realloc(p, size);
        if (q || !size) return q;
    }
    if (!size) { __wrap_free(p); return NULL; }
    const size_t had = mine ? SizeOf(p) : __real_malloc_usable_size(p);
    if (mine && size <= had && size >= had / 2) return p;
    void *q = __wrap_malloc(size);
    if (!q) return size <= had ? p : NULL;
    memcpy(q, p, had < size ? had : size);
    __wrap_free(p);
    return q;
}

// What is left for images: the free pieces that could hold one, and what neither side took. The holes between the small pieces do not count.
uint64_t CelesteNativeFree(void) {
    mutexLock(&lock);
    Start();
    uint64_t left = Room();
    for (int i = 0; i < count; i++) if (!pieces[i].used && pieces[i].size >= large) left += pieces[i].size;
    mutexUnlock(&lock);
    return left;
}
uint64_t CelesteNativeLargest(void) {
    mutexLock(&lock);
    Start();
    uint64_t best = Room();
    for (int i = 0; i < count; i++) if (!pieces[i].used && pieces[i].size > best) best = pieces[i].size;
    mutexUnlock(&lock);
    return best;
}
// For the measurements: bytes in use, and what both sides hold. This one goes through all the small pieces, up to 25 ms.
void CelesteNativeMemory(uint64_t *used, uint64_t *taken) {
    const struct mallinfo info = mallinfo();
    mutexLock(&lock);
    *used = (uint64_t)info.uordblks; *taken = (uint64_t)info.arena + (top - low);
    for (int i = 0; i < count; i++) if (pieces[i].used) *used += pieces[i].size;
    mutexUnlock(&lock);
}
