// host/memory.c on the PC: random reservations by several threads at once, in 256 MB, next to a small allocator that takes its memory with sbrk as the one of the console.
#define _GNU_SOURCE
#include <sys/mman.h>
#include <assert.h>
#undef assert
#define assert(x) do { if (!(x)) { printf("wrong: %s, line %d\n", #x, __LINE__); fflush(stdout); _exit(1); } } while (0)
static void *TestSbrk(long);
#define sbrk TestSbrk
#include "../../host/memory.c"

enum { room = 256 << 20 };
char *fake_heap_start, *fake_heap_end;
static char *end;
static pthread_mutex_t small_lock = PTHREAD_RECURSIVE_MUTEX_INITIALIZER_NP;
void __malloc_lock(void *r) { pthread_mutex_lock(&small_lock); }
void __malloc_unlock(void *r) { pthread_mutex_unlock(&small_lock); }
static void *TestSbrk(long more) { char *was = end; if (end + more > fake_heap_end) return (void *)-1; end = was + more; return was; }

// The small one: first place that fits, sizes in front.
typedef struct { size_t size, used; } Head;
void *__real_memalign(size_t align, size_t size) {
    if (align < 16) align = 16;
    size = ((size + 15) & ~15ull) + sizeof(Head);
    __malloc_lock(0);
    void *result = NULL;
    for (char *p = fake_heap_start; ; ) {
        Head *h = (Head *)p;
        const bool last = p == end;
        if (last || !h->used) {
            const uintptr_t at = ((uintptr_t)p + sizeof(Head) + align - 1) & ~(align - 1);
            size_t before = at - sizeof(Head) - (uintptr_t)p;
            if (before && before < sizeof(Head)) before = (((uintptr_t)p + 2 * sizeof(Head) + align - 1) & ~(align - 1)) - sizeof(Head) - (uintptr_t)p;
            if (last) { if (sbrk(before + size) == (void *)-1) break; h->size = before + size; }
            if (before + size <= h->size && (h->size - before - size == 0 || h->size - before - size >= sizeof(Head))) {
                const size_t all = h->size;
                if (before) { *h = (Head){ before, 0 }; h = (Head *)(p + before); }
                *h = (Head){ size, 1 };
                if (all > before + size) *(Head *)((char *)h + size) = (Head){ all - before - size, 0 };
                result = h + 1;
                break;
            }
        }
        p += h->size;
    }
    __malloc_unlock(0);
    return result;
}
void *__real_malloc(size_t size) { return __real_memalign(16, size); }
void *__real_calloc(size_t a, size_t b) { void *p = __real_malloc(a * b); return p ? memset(p, 0, a * b) : p; }
size_t __real_malloc_usable_size(void *p) { return p ? ((Head *)p)[-1].size - sizeof(Head) : 0; }
void __real_free(void *q) {
    if (!q) return;
    __malloc_lock(0);
    assert((char *)q > fake_heap_start && (char *)q < end && ((Head *)q)[-1].used == 1);
    ((Head *)q)[-1].used = 0;
    for (char *p = fake_heap_start; p < end; ) {
        Head *h = (Head *)p;
        while (!h->used && p + h->size < end && !((Head *)(p + h->size))->used) h->size += ((Head *)(p + h->size))->size;
        if (!h->used && p + h->size == end) sbrk(-(long)h->size); else p += h->size;
    }
    __malloc_unlock(0);
}
void *__real_realloc(void *p, size_t size) {
    void *q = __real_malloc(size);
    if (!q) return q;
    const size_t had = __real_malloc_usable_size(p);
    memcpy(q, p, had < size ? had : size); __real_free(p); return q;
}

static void Look(void) { // The zone holds together.
    mutexLock(&lock); __malloc_lock(0);
    uintptr_t at = low;
    assert((uintptr_t)fake_heap_end == low && (uintptr_t)end <= low && (!count || pieces[0].used));
    for (int i = 0; i < count; i++) { assert(pieces[i].at == at && pieces[i].size && !(pieces[i].size % page)); assert(i == 0 || pieces[i].used || pieces[i - 1].used); at += pieces[i].size; }
    assert(at == top);
    __malloc_unlock(0); mutexUnlock(&lock);
}

typedef struct { uint8_t *p; size_t size; uint8_t mark; } Slot;
static void Mark(Slot *s) { for (size_t i = 0; i < s->size; i += i < 64 || i + 80 > s->size ? 1 : 61) s->p[i] = s->mark + (uint8_t)(i * 7); }
static void Same(const Slot *s, size_t size) { for (size_t i = 0; i < size; i += i < 64 || i + 80 > s->size ? 1 : 61) assert(s->p[i] == (uint8_t)(s->mark + (uint8_t)(i * 7))); }
static long refused[2], made[2], largest_wrong;
static void *Work(void *arg) {
    unsigned seed = (unsigned)(size_t)arg; Slot slots[60] = {0};
#define R(n) (rand_r(&seed) % (n))
    for (int step = 0; step < 6000; step++) {
        Slot *s = &slots[R(60)];
        const size_t size = R(3) ? 1 + R(R(4) ? 900 : 200000) : R(4) ? (size_t)(1 + R(3000)) << 10 : (size_t)(1 << 20) + R(20 << 20);
        const int what = R(8);
        const bool big = size >= large;
        if (s->p) Same(s, s->size);
        if (s->p && what == 7) { // Another size, larger or smaller
            uint8_t *q = __wrap_realloc(s->p, size);
            if (q) { s->p = q; Same(s, s->size < size ? s->size : size); s->size = size; s->mark = R(256); Mark(s); made[big]++; } else { Same(s, s->size); refused[big]++; }
        } else if (s->p) { __wrap_free(s->p); s->p = NULL; }
        else {
            const size_t align = what < 3 ? 16 : 16ull << R(what == 3 ? 18 : 9);
            uint8_t *p = what == 0 ? __wrap_calloc(size, 1) : what < 3 ? __wrap_malloc(size) : what < 5 ? __wrap_memalign(align, size) : __wrap_aligned_alloc(align, size);
            if (!p) { refused[big]++; continue; }
            made[big]++;
            assert(!((uintptr_t)p & (align - 1)) && __wrap_malloc_usable_size(p) >= size);
            if (what == 0) for (size_t i = 0; i < size; i++) assert(!p[i]);
            *s = (Slot){ p, size, R(256) }; Mark(s);
        }
        if (step % 50 == 0) Look();
    }
    for (int i = 0; i < 60; i++) if (slots[i].p) { Same(&slots[i], slots[i].size); __wrap_free(slots[i].p); }
    return NULL;
}

int main(void) {
    fake_heap_start = end = mmap(NULL, room, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_NORESERVE, -1, 0); fake_heap_end = end + room - 123;
    unsigned seed = 1;
    const uint64_t all = CelesteNativeFree();
    for (int round = 0; round < 4; round++) {
        pthread_t t[4]; for (size_t i = 0; i < 4; i++) pthread_create(&t[i], NULL, Work, (void *)(round * 4 + i + 1)); for (int i = 0; i < 4; i++) pthread_join(t[i], NULL);
        Look(); assert(count == 0 && end == fake_heap_start && CelesteNativeFree() == all);
        // What is said to be there is there, and not more.
        void *some[40]; for (int i = 0; i < 40; i++) some[i] = __wrap_malloc(large + rand_r(&seed) % (5 << 20));
        for (int i = 0; i < 40; i += 1 + rand_r(&seed) % 2) { __wrap_free(some[i]); some[i] = NULL; }
        const uint64_t most_here = CelesteNativeLargest(); assert(!__wrap_malloc(most_here + 1) || most_here < stack); void *p = __wrap_malloc(most_here); assert(p || !most_here); Look(); __wrap_free(p);
        for (int i = 0; i < 40; i++) __wrap_free(some[i]); Look(); assert(CelesteNativeFree() == all);
        // Full of images, there is still room for small pieces, then for a few more in the holes.
        int n = 0; static void *images[2000], *points[20000]; while ((images[n] = __wrap_malloc(3 << 20))) n++; int k = 0; while (k < 20000 && (points[k] = __wrap_malloc(16000))) k++;
        assert(n > 70 && k >= (30 << 20) / 16016 && !__wrap_malloc(3 << 20));
        __wrap_free(images[n / 2]); images[n / 2] = NULL; void *more = __wrap_malloc(16000); assert(Mine(more)); Look(); __wrap_free(more);
        while (n--) __wrap_free(images[n]); while (k--) __wrap_free(points[k]);
        Look(); assert(CelesteNativeFree() == all);
    }
    assert(!__wrap_malloc(SIZE_MAX - 5000) && !__wrap_calloc(SIZE_MAX / 2, 4) && refused[1] > 100);
    printf("%ld small and %ld large pieces, %ld and %ld refused, all of it free at the end\n", made[0], made[1], refused[0], refused[1]);
}
