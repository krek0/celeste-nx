// Loading screen: picture, stage, progress bar. Drawn by a thread of the host until the
// game creates its GL context, then by the game from the same pixels (CelesteLoadingDraw).
// The bar follows how long each step took the last time (loading-times.txt).
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <switch.h>
#include "packs.h"
#include "paths.h"

enum { W = 1280, H = 720, TOP = 540, BOTTOM = 672, LEFT = 76, RIGHT = W - 76, BAR = 606, THICK = 18, STEPS = 512, FONTS = 3 };
typedef struct { u16 w, h; s16 x, y; u16 advance, unused; u32 offset; } Glyph;
typedef struct { char key[64]; u32 ms; } Step;
typedef struct { Glyph glyph[96]; } Font;

static u8 *file_data;          // "CLOAD1\0\0", fonts, u32 alpha size, alpha, picture
static Font *fonts;
static const u8 *alpha, *picture;
static Mutex lock;
static bool lock_ready;
static void ensure_lock(void) { if (!lock_ready) { mutexInit(&lock); lock_ready = true; } }
static Step known[STEPS], seen[STEPS];
static unsigned known_count, seen_count, known_at;
static u64 origin, step_start;
static float shown, manual_pct = -1.f; // 0..1, never goes back
static bool finished;
static char stage[64] = "Starting Celeste", detail[96] = "";
static char times_path[384] = "";
void LoadingSetTimesPath(const char *path) {
    if (path && *path) snprintf(times_path, sizeof(times_path), "%s", path);
}
static const char *get_times_path(void) {
    if (!times_path[0]) HostPath(times_path, sizeof(times_path), "system/loading-times.txt");
    return times_path;
}

extern void LoadingMusicStart(void), LoadingMusicEnd(void);
static Framebuffer fb;
static bool fb_active, stop;
static Thread thread;
static bool loading_pad_ready;
static PadState loading_pad;
static volatile bool can_switch_pack;
static volatile int switch_pack_req;

static void loading_init_input(void) {
    if (loading_pad_ready) return;
    padConfigureInput(8, HidNpadStyleSet_NpadStandard);
    padInitializeDefault(&loading_pad);
    hidInitializeTouchScreen();
    loading_pad_ready = true;
}

static void loading_poll_input(void) {
    if (finished) return;
    if (!__atomic_load_n(&can_switch_pack, __ATOMIC_ACQUIRE)) return;
    if (__atomic_load_n(&switch_pack_req, __ATOMIC_ACQUIRE) != 0) return;
    if (PacksCount() <= 0 || !loading_pad_ready) return;
    padUpdate(&loading_pad);
    u64 held = padGetButtons(&loading_pad);
    u64 down = padGetButtonsDown(&loading_pad);
    bool want = ((held | down) & (HidNpadButton_L | HidNpadButton_ZL)) != 0;
    if (!want) {
        HidTouchScreenState touch = {0};
        hidGetTouchScreenStates(&touch, 1);
        if (touch.count > 0 && (int)touch.touches[0].y >= TOP) want = true;
    }
    if (want) {
        __atomic_store_n(&switch_pack_req, 1, __ATOMIC_RELEASE);
        mutexLock(&lock);
        snprintf(stage, sizeof(stage), "Opening Pack Picker...");
        detail[0] = 0;
        mutexUnlock(&lock);
    }
}

extern void BootCacheStop(void), BootCacheDiscard(void);
void CelesteLoadingStop(void);

static u32 now_ms(void) { return (u32)(armTicksToNs(armGetSystemTick() - origin) / 1000000); }

static void put(u8 *p, unsigned r, unsigned g, unsigned b, unsigned a) {
    p[0] += ((int)r - p[0]) * (int)a / 255; p[1] += ((int)g - p[1]) * (int)a / 255; p[2] += ((int)b - p[2]) * (int)a / 255; p[3] = 255;
}
static int width(const Font *f, const char *s) {
    int w = 0;
    for (; *s; s++) if (*s >= 32 && *s < 127) w += f->glyph[*s - 32].advance;
    return w;
}
static void text(u8 *out, u32 stride, const Font *f, const char *s, int x, int y, int limit, u32 color) {
    for (; *s; s++) {
        if (*s < 32 || *s >= 127) continue;
        const Glyph *g = &f->glyph[*s - 32];
        if (x + g->advance > limit) return;
        for (int j = 0; j < g->h; j++) for (int i = 0; i < g->w; i++) {
            int px = x + g->x + i, py = y + g->y + j;
            unsigned a = alpha[g->offset + j * g->w + i];
            if (a && px >= 0 && px < W && py >= 0 && py < H) put(out + py * stride + px * 4, color >> 16, color >> 8 & 255, color & 255, a);
        }
        x += g->advance;
    }
}
// Coverage of a pixel of the rounded bar, 0..255.
static unsigned rounded(int x, int y, int left, int right) {
    const float r = THICK / 2.f;
    float px = x + .5f, py = y + .5f - r, cx = px < left + r ? left + r : px > right - r ? right - r : px;
    float d = __builtin_sqrtf((px - cx) * (px - cx) + py * py), c = r - d + .5f;
    return c <= 0 ? 0 : c >= 1 ? 255 : (unsigned)(c * 255);
}
static void advance(void) {
    float target;
    if (finished) { shown = 1; return; }
    if (manual_pct >= 0.f) {
        target = manual_pct;
    } else if (known_count > 1) {
        u32 total = known[known_count - 1].ms, from = known[known_at].ms;
        u32 to = known_at + 1 < known_count ? known[known_at + 1].ms : total;
        // Between two steps move at the usual pace, and wait just short of the next one.
        u32 passed = now_ms() - (u32)step_start, most = (to - from) * 19 / 20;
        target = (from + (passed < most ? passed : most)) / (float)(total ? total : 1);
    } else target = now_ms() / (now_ms() + 25000.f);   // first start: no history yet
    if (target > .99f) target = .99f;
    if (target > shown) shown += (target - shown) * .4f;
}
static void strip(u8 *out, u32 stride) {
    char a[64], b[96], percent[8];
    mutexLock(&lock);
    advance();
    float part = shown;
    memcpy(a, stage, sizeof(a)); memcpy(b, detail, sizeof(b));
    mutexUnlock(&lock);
    for (unsigned y = TOP; y < BOTTOM; y++) memcpy(out + y * stride, picture + y * W * 4, W * 4);
    snprintf(percent, sizeof(percent), "%d%%", (int)(part * 100));
    text(out, stride, &fonts[0], a, LEFT, 552, RIGHT - 160, 0xffffff);
    text(out, stride, &fonts[1], percent, RIGHT - width(&fonts[1], percent), 548, RIGHT + 8, 0xffd678);
    int detail_limit = RIGHT;
    if (!finished && PacksCount() > 0 && __atomic_load_n(&can_switch_pack, __ATOMIC_ACQUIRE)) {
        const char *hint = "[L] Switch Profile";
        int hw = width(&fonts[0], hint);
        text(out, stride, &fonts[0], hint, RIGHT - hw, 634, RIGHT + 8, 0xffd678);
        detail_limit = RIGHT - hw - 28;
    }
    text(out, stride, &fonts[2], b, LEFT, 638, detail_limit, 0xe2d8f0);
    int end = LEFT + THICK + (int)((RIGHT - LEFT - THICK) * part);
    for (int y = 0; y < THICK; y++) for (int x = LEFT; x < RIGHT; x++) {
        unsigned back = rounded(x, y, LEFT, RIGHT), front = x < end ? rounded(x, y, LEFT, end) : 0;
        u8 *p = out + (BAR + y) * stride + x * 4;
        if (back) put(p, 74, 56, 104, back);
        if (front) put(p, 255, 190, 92, front);
    }
}

static void draw_thread(void *unused) {
    (void)unused;
    while (!__atomic_load_n(&stop, __ATOMIC_ACQUIRE)) {
        loading_poll_input();
        u32 stride;
        u8 *pixels = framebufferBegin(&fb, &stride);
        if (pixels) { strip(pixels, stride); framebufferEnd(&fb); }
        svcSleepThread(60000000);
    }
}

static void fill_rect(u8 *out, u32 stride, int x0, int y0, int x1, int y1, unsigned r, unsigned g, unsigned b, unsigned a) {
    if (x0 < 0) x0 = 0;
    if (y0 < 0) y0 = 0;
    if (x1 > W) x1 = W;
    if (y1 > H) y1 = H;
    for (int y = y0; y < y1; y++)
        for (int x = x0; x < x1; x++)
            put(out + y * stride + x * 4, r, g, b, a);
}

static bool load_assets(void) {
    if (file_data) return true;
    char p[320];
    HostPath(p, sizeof(p), "system/loading.bin");
    FILE *f = fopen(p, "rb");
    if (!f) return false;
    fseek(f, 0, SEEK_END); long size = ftell(f); rewind(f);
    const size_t head = 8 + sizeof(Font) * FONTS + 4;
    bool ok = size > (long)(head + W * H * 4) && (file_data = malloc(size)) && fread(file_data, 1, size, f) == (size_t)size;
    fclose(f);
    if (ok) {
        u32 glyphs; memcpy(&glyphs, file_data + head - 4, 4);
        ok = !memcmp(file_data, "CLOAD1\0", 8) && (size_t)size == head + glyphs + W * H * 4;
        fonts = (Font *)(file_data + 8); alpha = file_data + head; picture = alpha + glyphs;
        for (unsigned i = 0; ok && i < FONTS; i++) for (unsigned j = 0; j < 96; j++) {
            const Glyph *g = &fonts[i].glyph[j];
            if ((size_t)g->offset + g->w * g->h > glyphs) ok = false;
        }
    }
    if (!ok) { free(file_data); file_data = NULL; return false; }
    return true;
}

static void load_times(void) {
    known_count = 0;
    known_at = 0;
    FILE *f = fopen(get_times_path(), "r");
    if (f) {
        char line[96];
        while (known_count < STEPS && fgets(line, sizeof(line), f)) {
            char *key; unsigned long ms = strtoul(line, &key, 10);
            if (*key++ != ' ') continue;
            key[strcspn(key, "\r\n")] = 0;
            if (known_count && ms < known[known_count - 1].ms) continue;
            known[known_count].ms = ms;
            snprintf(known[known_count++].key, sizeof(known[0].key), "%s", key);
        }
        fclose(f);
    }
}

static bool ensure_fb(void) {
    if (fb_active) return true;
    Result r = framebufferCreate(&fb, nwindowGetDefault(), W, H, PIXEL_FORMAT_RGBA_8888, 2);
    if (R_FAILED(r)) return false;
    if (R_FAILED(framebufferMakeLinear(&fb))) { framebufferClose(&fb); return false; }
    fb_active = true;
    appletNotifyRunning(NULL);   // replaces the console's logo screen
    return true;
}

static void draw_picker(int cursor, int scroll, int current) {
    enum { PX0 = 220, PY0 = 72, PX1 = W - 220, PY1 = 648, LIST_Y = 156, ROW_H = 52, VISIBLE = 8 };
    u32 stride;
    u8 *pixels = framebufferBegin(&fb, &stride);
    if (!pixels) return;
    for (unsigned y = 0; y < H; y++) memcpy(pixels + y * stride, picture + y * W * 4, W * 4);
    fill_rect(pixels, stride, PX0, PY0, PX1, PY1, 18, 14, 30, 224);
    fill_rect(pixels, stride, PX0, PY0, PX1, PY0 + 4, 255, 214, 120, 220);
    text(pixels, stride, &fonts[0], "Select Mod Profile", PX0 + 36, PY0 + 26, PX1 - 36, 0xffd678);
    int count = PacksCount();
    int end = scroll + VISIBLE < count ? scroll + VISIBLE : count;
    for (int i = scroll; i < end; i++) {
        int ry = LIST_Y + (i - scroll) * ROW_H;
        if (i == cursor) fill_rect(pixels, stride, PX0 + 24, ry, PX1 - 24, ry + ROW_H - 6, 86, 66, 126, 235);
        else fill_rect(pixels, stride, PX0 + 24, ry, PX1 - 24, ry + ROW_H - 6, 40, 32, 60, 140);
        text(pixels, stride, &fonts[0], PacksLabel(i), PX0 + 44, ry + 10, PX1 - 160, i == cursor ? 0xffd678 : 0xffffff);
        if (i == current) {
            const char *tag = "(last)";
            text(pixels, stride, &fonts[2], tag, PX1 - 44 - width(&fonts[2], tag), ry + 14, PX1 - 36, 0xc8bddc);
        }
    }
    if (scroll > 0) text(pixels, stride, &fonts[2], "^", PX1 - 48, LIST_Y - 26, PX1 - 24, 0xffd678);
    if (end < count) text(pixels, stride, &fonts[2], "v", PX1 - 48, LIST_Y + VISIBLE * ROW_H - 4, PX1 - 24, 0xffd678);
    text(pixels, stride, &fonts[2], "A: Launch   B: Cancel   D-Pad / Touch: Select", PX0 + 36, PY1 - 46, PX1 - 36, 0xe2d8f0);
    framebufferEnd(&fb);
}

static int run_picker_loop(int current) {
    int count = PacksCount();
    int chosen = current;
    enum { PX0 = 220, PX1 = W - 220, LIST_Y = 156, ROW_H = 52, VISIBLE = 8 };
    int cursor = current, scroll = 0;
    if (cursor >= VISIBLE) scroll = cursor - VISIBLE + 1;
    bool was_touch = true;
    int repeat_dir = 0, repeat_ticks = 0;
    draw_picker(cursor, scroll, current);
    while (appletMainLoop()) {
        padUpdate(&loading_pad);
        u64 down = padGetButtonsDown(&loading_pad), held = padGetButtons(&loading_pad);
        int dir = 0;
        if (down & (HidNpadButton_Up | HidNpadButton_StickLUp)) dir = -1;
        else if (down & (HidNpadButton_Down | HidNpadButton_StickLDown)) dir = 1;
        else if (held & (HidNpadButton_Up | HidNpadButton_StickLUp)) { if (repeat_dir == -1 && ++repeat_ticks > 18 && repeat_ticks % 4 == 0) dir = -1; else if (repeat_dir != -1) { repeat_dir = -1; repeat_ticks = 0; } }
        else if (held & (HidNpadButton_Down | HidNpadButton_StickLDown)) { if (repeat_dir == 1 && ++repeat_ticks > 18 && repeat_ticks % 4 == 0) dir = 1; else if (repeat_dir != 1) { repeat_dir = 1; repeat_ticks = 0; } }
        else { repeat_dir = 0; repeat_ticks = 0; }

        bool dirty = false;
        if (dir) {
            cursor = (cursor + dir + count) % count;
            if (cursor < scroll) scroll = cursor;
            else if (cursor >= scroll + VISIBLE) scroll = cursor - VISIBLE + 1;
            dirty = true;
        }

        HidTouchScreenState touch = {0};
        hidGetTouchScreenStates(&touch, 1);
        if (touch.count > 0 && !was_touch) {
            int tx = (int)touch.touches[0].x, ty = (int)touch.touches[0].y;
            if (tx >= PX0 + 24 && tx <= PX1 - 24 && ty >= LIST_Y && ty < LIST_Y + VISIBLE * ROW_H) {
                int idx = scroll + (ty - LIST_Y) / ROW_H;
                if (idx >= 0 && idx < count) {
                    if (idx == cursor) { chosen = cursor; break; }
                    cursor = idx;
                    dirty = true;
                }
            }
        }
        was_touch = touch.count > 0;

        if (down & (HidNpadButton_A | HidNpadButton_Plus)) { chosen = cursor; break; }
        if (down & HidNpadButton_B) { chosen = current; break; }
        if (dirty) draw_picker(cursor, scroll, current);
        svcSleepThread(16000000);
    }
    return chosen;
}

static void start_draw_thread(void) {
    __atomic_store_n(&stop, false, __ATOMIC_RELEASE);
    Result r = threadCreate(&thread, draw_thread, NULL, NULL, 0x8000, 0x2b, -2);
    if (R_FAILED(r)) r = threadCreate(&thread, draw_thread, NULL, NULL, 0x8000, 0x2c, -2);
    if (R_SUCCEEDED(r) && R_FAILED(r = threadStart(&thread))) threadClose(&thread);
    if (R_FAILED(r)) thread.handle = 0;
}

static void stop_draw_thread(void) {
    if (thread.handle) {
        __atomic_store_n(&stop, true, __ATOMIC_RELEASE);
        threadWaitForExit(&thread);
        threadClose(&thread);
        thread.handle = 0;
    }
}

static void handle_live_pack_switch(void) {
    loading_poll_input();
    __atomic_store_n(&can_switch_pack, false, __ATOMIC_RELEASE);
    int req = __atomic_exchange_n(&switch_pack_req, 0, __ATOMIC_ACQ_REL);
    if (!req || !fb_active || PacksCount() <= 0) return;

    stop_draw_thread();
    int current = PacksSelected();
    int chosen = run_picker_loop(current);
    if (chosen != current) {
        BootCacheDiscard();
        PacksSelect(chosen);
        load_times();
        mutexLock(&lock);
        shown = 0.05f;
        step_start = now_ms();
        mutexUnlock(&lock);
    }
    mutexLock(&lock);
    snprintf(stage, sizeof(stage), "Starting %s", PacksLabel(chosen));
    detail[0] = 0;
    mutexUnlock(&lock);
    u32 stride;
    u8 *pixels = framebufferBegin(&fb, &stride);
    if (pixels) {
        for (unsigned y = 0; y < H; y++) memcpy(pixels + y * stride, picture + y * W * 4, W * 4);
        strip(pixels, stride);
        framebufferEnd(&fb);
    }
    start_draw_thread();
}

void LoadingChoosePack(u64 application_start) {
    loading_init_input();
    int count = PacksCount();
    if (count <= 0) return;
    int current = PacksSelected();
    if (!PacksNeedsChoice() || !load_assets() || !ensure_fb()) {
        PacksSelect(current);
        snprintf(stage, sizeof(stage), "Starting %s", PacksLabel(current));
        return;
    }

    origin = application_start;
    ensure_lock();

    int chosen = run_picker_loop(current);
    PacksSelect(chosen);
    snprintf(stage, sizeof(stage), "Starting %s", PacksLabel(chosen));
    detail[0] = 0;
}

bool LoadingStart(u64 application_start) {
    ensure_lock();
    origin = application_start;
    __atomic_store_n(&can_switch_pack, PacksCount() > 0, __ATOMIC_RELEASE);
    __atomic_store_n(&switch_pack_req, 0, __ATOMIC_RELEASE);
    if (!load_assets()) { printf("HOST loading screen absent\n"); return false; }
    load_times();
    if (!ensure_fb()) return false;
    u32 stride; u8 *pixels = framebufferBegin(&fb, &stride);
    if (!pixels) { framebufferClose(&fb); fb_active = false; return false; }
    for (unsigned y = 0; y < H; y++) memcpy(pixels + y * stride, picture + y * W * 4, W * 4);
    strip(pixels, stride);
    framebufferEnd(&fb);
    // Above the runtime's own threads, or a busy core would freeze the bar; it works a few ms per second.
    start_draw_thread();
    LoadingMusicStart();
    printf("HOST loading screen steps=%u thread=%d\n", known_count, thread.handle ? 0 : -1);
    return true;
}
bool CelesteLoadingActive(void) { return fb_active; }
void CelesteLoadingStop(void) {
    __atomic_store_n(&can_switch_pack, false, __ATOMIC_RELEASE);
    if (!fb_active) return;
    fb_active = false;
    printf("HOST loading screen released elapsed_ms=%u\n", now_ms());
    stop_draw_thread();
    framebufferClose(&fb);
}

// Called by Everest. Any text may be NULL to keep it; the key names the step in loading-times.txt.
void CelesteLoadingStep(const char *key, const char *new_stage, const char *new_detail) {
    if (!file_data) return;
    if (key && !strcmp(key, "mods_profile")) {
        handle_live_pack_switch();
        return;
    }
    mutexLock(&lock);
    u32 now = now_ms();
    if (new_stage) snprintf(stage, sizeof(stage), "%s", new_stage);
    if (new_detail) snprintf(detail, sizeof(detail), "%s", new_detail);
    if (key && !strncmp(key, "pct:", 4)) {
        float p = strtof(key + 4, NULL);
        if (p < 0.f) p = 0.f;
        if (p > 0.99f) p = 0.99f;
        manual_pct = p;
    } else if (key && !finished) {
        if (seen_count < STEPS) { seen[seen_count].ms = now; snprintf(seen[seen_count++].key, sizeof(seen[0].key), "%s", key); }
        for (unsigned i = known_at + 1; i < known_count; i++)
            if (!strcmp(known[i].key, key)) { known_at = i; step_start = now; break; }
    }
    mutexUnlock(&lock);
}
// Everything is loaded: full bar, and remember the times for the next start.
extern void BootCacheStop(void), BootCacheDiscard(void);
void CelesteLoadingWaitConfirm(void) {
    loading_init_input();
    padUpdate(&loading_pad);
    HidTouchScreenState touch = {0};
    hidGetTouchScreenStates(&touch, 1);
    bool was_touch = touch.count > 0;
    while (appletMainLoop()) {
        padUpdate(&loading_pad);
        if (padGetButtonsDown(&loading_pad) != 0) break;
        hidGetTouchScreenStates(&touch, 1);
        if (touch.count > 0 && !was_touch) break;
        was_touch = touch.count > 0;
        svcSleepThread(16000000);
    }
}
void CelesteLoadingDone(void) {
    __atomic_store_n(&can_switch_pack, false, __ATOMIC_RELEASE);
    BootCacheStop();
    if (!file_data || finished) return;
    LoadingMusicEnd();
    CelesteLoadingStep("done", NULL, "");
    mutexLock(&lock); finished = true; mutexUnlock(&lock);
    if (seen_count == 0) return;
    FILE *f = fopen(get_times_path(), "w");
    if (!f) return;
    fprintf(f, "0 start\n");
    for (unsigned i = 0; i < seen_count; i++) fprintf(f, "%u %s\n", seen[i].ms, seen[i].key);
    fclose(f);
}
// 1280x720 RGBA. The first call wants the whole picture, later ones only the rows from TOP to BOTTOM.
int CelesteLoadingDraw(unsigned char *pixels, int whole) {
    if (!file_data) return 0;
    if (whole) { memcpy(pixels, picture, W * H * 4); printf("HOST loading screen in game elapsed_ms=%u\n", now_ms()); }
    strip(pixels, W * 4);
    return TOP << 16 | BOTTOM;
}
