// SpriteBatch writes down what to draw, and the graphics thread works out the four corners of each image.
// The same sums as SpriteBatch.PushImage and GenerateVertexInfo in FNA, to the last bit: built without fused operations.
#include <math.h>
#include <stddef.h>
#include <stdint.h>

#pragma GCC optimize("fp-contract=off")

typedef struct { float x, y, w, h, originX, originY, rotation, depth; uint32_t color; uint16_t texture[2]; int32_t at[4]; uint32_t how, none; } Image;
typedef struct { float source[4], to[4], originX, originY, sin, cos, depth; uint32_t color, how, none; } Sprite;
_Static_assert(sizeof(Image) == 64 && sizeof(Sprite) == 64, "SpriteBatch.SpriteRecord");
_Static_assert(offsetof(Image, how) == 56 && offsetof(Sprite, how) == 56, "how tells which of the two it is");
typedef struct { float x, y, z; uint32_t color; float u, v; } Vertex;

static inline void Part(int at, int size, int texture, float origin, float *start, float *length, float *middle) {
    if (size == texture) {
        *start = at == 0 ? 0.0f : at / (float) texture;
        *length = 1.0f;
        *middle = origin == 0.0f ? 0.0f : origin / (float) size;
    } else if (size != 0 && texture > 0 && !(texture & (texture - 1))) {
        float unit = 1.0f / (float) texture;
        *start = at * unit;
        *length = size * unit;
        *middle = origin == 0.0f ? 0.0f : origin / (float) size;
    } else {
        *start = at / (float) texture;
        *length = size / (float) texture;
        *middle = origin / *length / (float) texture;
    }
}

// how: bit 0 flips left and right, bit 1 up and down, bit 8 an image whose numbers are already relative.
void CelesteSprites(void *vertices, const void *records, int count) {
    Vertex *v = vertices;
    for (int i = 0; i < count; i++, v += 4) {
        const uint8_t *record = (const uint8_t *) records + i * 64;
        float x, y, w, h, u, uw, t, th, ox, oy, s = 0.0f, c = 1.0f, depth;
        uint32_t color, how;
        __builtin_prefetch(record + 256);
        if (((const Sprite *) record)->how & 256) {
            const Sprite *a = (const Sprite *) record;
            u = a->source[0]; t = a->source[1]; uw = a->source[2]; th = a->source[3];
            x = a->to[0]; y = a->to[1]; w = a->to[2]; h = a->to[3];
            ox = a->originX; oy = a->originY; s = a->sin; c = a->cos; depth = a->depth; color = a->color; how = a->how;
        } else {
            const Image *a = (const Image *) record;
            Part(a->at[0], a->at[2], a->texture[0], a->originX, &u, &uw, &ox);
            Part(a->at[1], a->at[3], a->texture[1], a->originY, &t, &th, &oy);
            if (a->rotation != 0.0f) { s = (float) sin(a->rotation); c = (float) cos(a->rotation); }
            x = a->x; y = a->y; w = a->w; h = a->h; depth = a->depth; color = a->color; how = a->how;
        }
        float left = -ox * w, right = (1.0f - ox) * w, top = -oy * h, bottom = (1.0f - oy) * h;
        float topX = -s * top, bottomX = -s * bottom, leftX = c * left, rightX = c * right;
        float topY = c * top, bottomY = c * bottom, leftY = s * left, rightY = s * right;
        float near = 0.0f * uw + u, far = uw + u, l = how & 1 ? far : near, r = how & 1 ? near : far;
        near = 0.0f * th + t; far = th + t;
        float up = how & 2 ? far : near, down = how & 2 ? near : far;
        v[0] = (Vertex) { topX + leftX + x, topY + leftY + y, depth, color, l, up };
        v[1] = (Vertex) { topX + rightX + x, topY + rightY + y, depth, color, r, up };
        v[2] = (Vertex) { bottomX + leftX + x, bottomY + leftY + y, depth, color, l, down };
        v[3] = (Vertex) { bottomX + rightX + x, bottomY + rightY + y, depth, color, r, down };
    }
}
