// Writes down the grouped draws, as FNA3D_DrawSpriteRunsEXT gets them.
#include <stdint.h>
typedef struct { void *texture; int32_t first, count; } Run;
static Run seen[1 << 16]; static int number, refuse; static int calls;
uint8_t FNA3D_DrawSpriteRunsEXT(void *device, Run *runs, int32_t count, void *sampler, void *indices, int size) {
    if (!device || refuse) return 0;
    calls++; for (int i = 0; i < count; i++) seen[number++] = runs[i];
    return 1;
}
int Take(Run *to) { int n = number; for (int i = 0; i < n; i++) to[i] = seen[i]; number = 0; return n; }
int Calls(int refusing) { refuse = refusing; return calls; }
