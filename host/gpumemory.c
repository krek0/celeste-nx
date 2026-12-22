// Memory for the graphics chip. Loading a map takes thousands of textures, and the driver asked the system four times for each:
// create, map, unmap, free. That was most of the work of its thread. Here small textures are placed one after the other
// in blocks. A place is never used twice, so a texture always starts empty and no cache of the chip can hold old contents:
// a block goes back to the system when all its textures are gone.
#include <malloc.h>
#include <stddef.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <switch.h>
#include <nouveau.h>

// As in the library, which frees it. host/build.py checks that the library is the one this was written for.
struct Memory {
    struct nouveau_bo base;
    uint32_t references;
    void *address;
    uint32_t name, access;
    NvMap map;
    NvFence fence;
};
_Static_assert(offsetof(struct Memory, references) == 0x50 && offsetof(struct Memory, address) == 0x58 && offsetof(struct Memory, access) == 0x64
    && offsetof(struct Memory, map) == 0x68 && offsetof(struct Memory, fence) == 0x88 && sizeof(struct Memory) == 0x90, "Different libdrm_nouveau");
#define ADDRESS_SPACE(device) ((NvAddressSpace *)((char *)(device) + 0x58))

// A texture inside a block. The rest of the library only looks at the handle to tell buffers apart.
struct Part {
    struct Memory memory;
    struct Block *block;
};
struct Block {
    struct nouveau_bo *memory;
    struct nouveau_device *device;
    uint32_t flags, next, parts;
};
enum { block_size = 4 << 20, part_most = 512 << 10, first_part = 0x40000000, kind_part = 0xfe };
extern char *fake_heap_end;
static Mutex lock;
static struct Block *current;
static uint32_t last_part = first_part;
static struct { uint32_t textures, parts, blocks; uint64_t part_bytes, ticks; } made;
static struct { uint32_t parts, blocks; uint64_t part_bytes; } held;

int __real_nouveau_bo_new(struct nouveau_device *, uint32_t, uint32_t, uint64_t, union nouveau_bo_config *, struct nouveau_bo **);

void __real_nouveau_bo_ref(struct nouveau_bo *, struct nouveau_bo **);

// The driver does not check that it got its buffers: one that is refused stops the game. They may take what host/memory.c keeps from
// the images. A texture that is refused is only not seen.
void *__real_memalign(size_t, size_t);
static void *Room(size_t size, bool texture) {
    void *room = memalign(0x1000, size);
    if (!room && !texture) room = __real_memalign(0x1000, size);
    static unsigned told;
    if ((!room || (!texture && size > block_size / 2 && (uintptr_t)room < (uintptr_t)fake_heap_end)) && told++ < 40)
        printf("GPU_MEMORY %u KB for a %s: %s\n", (unsigned)(size >> 10), texture ? "texture" : "buffer", room ? "from the reserve" : "refused");
    return room;
}

static int Create(struct nouveau_device *device, uint32_t flags, uint32_t align, uint64_t size, union nouveau_bo_config *config, struct nouveau_bo **result) {
    struct Memory *memory = calloc(1, sizeof(*memory));
    if (!memory) return -12;
    size = (size + 0xfff) & ~0xfffull;
    memory->address = Room(size, config && config->nvc0.memtype);
    if (!memory->address) { free(memory); return -12; }
    memset(memory->address, 0, size);
    NvKind kind = config ? (NvKind)config->nvc0.memtype : NvKind_Pitch;
    Result rc = nvMapCreate(&memory->map, memory->address, size, align < 0x1000 ? 0x1000 : align, kind, false);
    if (R_SUCCEEDED(rc)) {
        rc = nvAddressSpaceMap(ADDRESS_SPACE(device), memory->map.handle, !(flags & NOUVEAU_BO_COHERENT), kind, &memory->base.offset);
        if (R_FAILED(rc)) nvMapClose(&memory->map);
    }
    if (R_FAILED(rc)) { free(memory->address); free(memory); return -(int)rc; }
    memory->base.device = device;
    memory->base.handle = memory->map.handle;
    memory->base.size = size;
    memory->base.flags = flags;
    if (config) memory->base.config = *config;
    memory->references = 1;
    memory->fence.id = UINT32_MAX;
    *result = &memory->base;
    return 0;
}

static void BlockFree(struct Block *block) {
    __real_nouveau_bo_ref(NULL, &block->memory); // Waits for the last use of its parts.
    held.blocks--;
    free(block);
}

static int PartNew(struct nouveau_device *device, uint32_t flags, uint32_t size, const union nouveau_bo_config *config, struct nouveau_bo **result) {
    // The rows of a texture are grouped by 8 << y, 64 bytes wide.
    const uint32_t mode = config->nvc0.tile_mode, group = 512u << (mode >> 4 & 15) << (mode >> 8 & 15), align = group < 0x1000 ? 0x1000 : group;
    struct Part *part = calloc(1, sizeof(*part));
    if (!part) return -12;
    uint32_t at = current ? (current->next + align - 1) & ~(align - 1) : 0;
    if (!current || current->device != device || current->flags != flags || at + size > block_size) {
        struct Block *block = calloc(1, sizeof(*block));
        union nouveau_bo_config kind = {0};
        kind.nvc0.memtype = kind_part;
        const int error = block ? Create(device, flags, 0x20000, block_size, &kind, &block->memory) : -12;
        if (error) { free(block); free(part); return error; }
        if (current && !current->parts) BlockFree(current);
        block->device = device;
        block->flags = flags;
        current = block;
        at = 0;
        made.blocks++;
        held.blocks++;
    }
    current->next = at + size;
    current->parts++;
    part->block = current;
    part->memory.base.device = device;
    part->memory.base.handle = ++last_part;
    part->memory.base.size = size;
    part->memory.base.flags = flags;
    part->memory.base.offset = current->memory->offset + at;
    part->memory.base.config = *config;
    part->memory.address = (char *)((struct Memory *)current->memory)->address + at;
    part->memory.references = 1;
    part->memory.fence.id = UINT32_MAX;
    *result = &part->memory.base;
    made.parts++;
    made.part_bytes += size;
    held.parts++;
    held.part_bytes += size;
    return 0;
}

static void PartFree(struct Part *part) {
    struct Block *block = part->block;
    struct Memory *whole = (struct Memory *)block->memory;
    // The block keeps the last use of all its parts. There is one channel, hence one counter.
    if ((int32_t)part->memory.fence.id >= 0) {
        if ((int32_t)whole->fence.id >= 0 && whole->fence.id != part->memory.fence.id) nvFenceWait(&part->memory.fence, -1);
        else if ((int32_t)whole->fence.id < 0 || (int32_t)(part->memory.fence.value - whole->fence.value) > 0) whole->fence = part->memory.fence;
    }
    held.parts--;
    held.part_bytes -= part->memory.base.size;
    if (!--block->parts && block != current) BlockFree(block);
    free(part);
}

// CELESTE64_MESA_STATS=1: what was made since the last line, at most every 2 seconds.
static void Report(void) {
    static int wanted = -1;
    static u64 last;
    if (wanted < 0) wanted = getenv("CELESTE64_MESA_STATS") != NULL;
    const u64 now = armGetSystemTick();
    if (!wanted || armTicksToNs(now - last) < 2000000000ull) return;
    last = now;
    printf("GPU_MEMORY made %u alone, %u textures of %u KB in %u blocks, %.1f ms; held %u textures, %u MB in %u blocks of 4 MB\n", made.textures, made.parts,
        (unsigned)(made.part_bytes >> 10), made.blocks, armTicksToNs(made.ticks) / 1e6, held.parts, (unsigned)(held.part_bytes >> 20), held.blocks);
    memset(&made, 0, sizeof(made));
}

int __wrap_nouveau_bo_new(struct nouveau_device *device, uint32_t flags, uint32_t align, uint64_t size, union nouveau_bo_config *config, struct nouveau_bo **result) {
    const uint64_t rounded = (size + 0xfff) & ~0xfffull;
    int error = -1;
    mutexLock(&lock);
    const u64 start = armGetSystemTick();
    // Only plain textures: the processor never touches them, and nothing else asks the system about them.
    if (config && config->nvc0.memtype == kind_part && rounded <= part_most && !(flags & (NOUVEAU_BO_MAP | NOUVEAU_BO_CONTIG | NOUVEAU_BO_COHERENT)))
        error = PartNew(device, flags, rounded, config, result);
    if (error) {
        error = Create(device, flags, align, size, config, result);
        made.textures++;
    }
    made.ticks += armGetSystemTick() - start;
    Report();
    mutexUnlock(&lock);
    return error;
}

void __wrap_nouveau_bo_ref(struct nouveau_bo *bo, struct nouveau_bo **place) {
    struct nouveau_bo *old = *place;
    if (!old || old->handle <= first_part) { __real_nouveau_bo_ref(bo, place); return; }
    if (bo) __atomic_add_fetch(&((struct Memory *)bo)->references, 1, __ATOMIC_ACQ_REL);
    if (!__atomic_sub_fetch(&((struct Memory *)old)->references, 1, __ATOMIC_ACQ_REL)) {
        mutexLock(&lock);
        PartFree((struct Part *)old);
        mutexUnlock(&lock);
    }
    *place = bo;
}
