#include "ui.h"
#include "packs_mgr.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <switch.h>

SDL_Window *win;
SDL_Renderer *ren;
TTF_Font *f_big, *f_med, *f_sml;
SDL_AudioDeviceID audio_dev;
bool light_theme = false;
bool music_enabled = true;

static const Theme THEME_DARK = {
    .bg           = { 15,  13,  24, 255 },
    .side         = { 23,  19,  38, 255 },
    .side_line    = { 68,  56, 102, 220 },
    .card         = { 30,  25,  48, 240 },
    .card_sel     = { 78,  60, 122, 248 },
    .card_act     = { 34,  58,  62, 245 },
    .card_act_sel = { 66,  92, 114, 248 },
    .border_sel   = { 255, 214, 120, 255 },
    .border_act   = { 130, 232, 160, 255 },
    .play_bg      = { 40, 104,  68, 255 },
    .play_sel     = { 58, 152,  94, 255 },
    .play_border  = { 160, 255, 190, 255 },
    .text         = { 245, 245, 252, 255 },
    .muted        = { 176, 168, 200, 255 },
    .accent       = { 255, 214, 120, 255 },
    .green        = { 130, 232, 160, 255 },
    .red          = { 255, 118, 128, 255 },
    .bar_bg       = { 46,  38,  74, 230 },
    .bar_fill     = { 255, 198,  96, 255 },
    .modal_bg     = { 28,  22,  48, 255 },
    .footer_bg    = { 20,  16,  34, 255 },
};

static const Theme THEME_LIGHT = {
    .bg           = { 244, 242, 250, 255 },
    .side         = { 232, 227, 245, 255 },
    .side_line    = { 196, 186, 222, 255 },
    .card         = { 255, 255, 255, 255 },
    .card_sel     = { 218, 206, 246, 255 },
    .card_act     = { 226, 246, 235, 255 },
    .card_act_sel = { 196, 232, 216, 255 },
    .border_sel   = { 92,  60, 168, 255 },
    .border_act   = { 30, 138,  80, 255 },
    .play_bg      = { 36, 134,  78, 255 },
    .play_sel     = { 46, 162,  96, 255 },
    .play_border  = { 20,  96,  52, 255 },
    .text         = { 28,  24,  44, 255 },
    .muted        = { 104,  96, 132, 255 },
    .accent       = { 92,  60, 168, 255 },
    .green        = { 26, 128,  72, 255 },
    .red          = { 198,  46,  62, 255 },
    .bar_bg       = { 214, 208, 232, 255 },
    .bar_fill     = { 92,  60, 168, 255 },
    .modal_bg     = { 252, 250, 255, 255 },
    .footer_bg    = { 228, 222, 242, 255 },
};

const Theme *T(void) { return light_theme ? &THEME_LIGHT : &THEME_DARK; }

static int16_t *music_pcm;
static size_t music_samples;
static size_t music_pos;

static void music_cb(void *userdata, Uint8 *stream, int len) {
    (void)userdata;
    if (!music_pcm || music_samples == 0 || !music_enabled) {
        memset(stream, 0, (size_t)len);
        return;
    }
    int16_t *out = (int16_t *)stream;
    size_t count = (size_t)len / sizeof(int16_t);
    for (size_t i = 0; i < count; i++) {
        out[i] = (int16_t)((int32_t)music_pcm[music_pos++] * 35 / 100);
        if (music_pos >= music_samples) music_pos = 0;
    }
}

void music_init(void) {
    FILE *f = fopen(CELESTE_SYS_DIR "/loading-music.raw", "rb");
    if (!f) f = fopen(CELESTE_DIR "/loading-music.raw", "rb");
    if (!f) return;
    fseek(f, 0, SEEK_END);
    long sz = ftell(f);
    rewind(f);
    if (sz <= 0 || sz > 32 * 1024 * 1024) { fclose(f); return; }
    music_pcm = (int16_t *)malloc((size_t)sz);
    if (!music_pcm) { fclose(f); return; }
    size_t rd = fread(music_pcm, 1, (size_t)sz, f);
    fclose(f);
    music_samples = rd / sizeof(int16_t);
    if (music_samples < 48000) { free(music_pcm); music_pcm = NULL; music_samples = 0; return; }

    SDL_AudioSpec want = {0};
    want.freq = 48000;
    want.format = AUDIO_S16LSB;
    want.channels = 2;
    want.samples = 2048;
    want.callback = music_cb;
    audio_dev = SDL_OpenAudioDevice(NULL, 0, &want, NULL, 0);
    if (audio_dev != 0) SDL_PauseAudioDevice(audio_dev, music_enabled ? 0 : 1);
}

void music_shutdown(void) {
    if (audio_dev != 0) { SDL_CloseAudioDevice(audio_dev); audio_dev = 0; }
    free(music_pcm);
    music_pcm = NULL;
    music_samples = 0;
}

void cfg_load(void) {
    FILE *f = fopen(CELESTE_DIR "/manager.cfg", "r");
    if (!f) return;
    char line[128];
    while (fgets(line, sizeof(line), f)) {
        line[strcspn(line, "\r\n")] = 0;
        if (!strcmp(line, "theme=light")) light_theme = true;
        else if (!strcmp(line, "theme=dark")) light_theme = false;
        else if (!strcmp(line, "music=off")) music_enabled = false;
        else if (!strcmp(line, "music=on")) music_enabled = true;
    }
    fclose(f);
}

void cfg_save(void) {
    FILE *f = fopen(CELESTE_DIR "/manager.cfg", "w");
    if (!f) return;
    fprintf(f, "theme=%s\nmusic=%s\n", light_theme ? "light" : "dark", music_enabled ? "on" : "off");
    fclose(f);
}

void draw_rect_c(int x, int y, int w, int h, SDL_Color c) {
    SDL_SetRenderDrawBlendMode(ren, SDL_BLENDMODE_BLEND);
    SDL_SetRenderDrawColor(ren, c.r, c.g, c.b, c.a);
    SDL_Rect rc = { x, y, w, h };
    SDL_RenderFillRect(ren, &rc);
}

void draw_border_c(int x, int y, int w, int h, SDL_Color c) {
    SDL_SetRenderDrawBlendMode(ren, SDL_BLENDMODE_BLEND);
    SDL_SetRenderDrawColor(ren, c.r, c.g, c.b, c.a);
    SDL_Rect rc = { x, y, w, h };
    SDL_RenderDrawRect(ren, &rc);
    SDL_Rect rc2 = { x + 1, y + 1, w - 2, h - 2 };
    SDL_RenderDrawRect(ren, &rc2);
}

void draw_text(TTF_Font *f, const char *s, int x, int y, SDL_Color col, int max_w) {
    if (!f || !s || !*s) return;
    SDL_Surface *surf = TTF_RenderUTF8_Blended(f, s, col);
    if (!surf) return;
    SDL_Texture *tex = SDL_CreateTextureFromSurface(ren, surf);
    if (tex) {
        SDL_Rect src = { 0, 0, surf->w, surf->h };
        SDL_Rect dst = { x, y, surf->w, surf->h };
        if (max_w > 0 && dst.w > max_w) { src.w = max_w; dst.w = max_w; }
        SDL_RenderCopy(ren, tex, &src, &dst);
        SDL_DestroyTexture(tex);
    }
    SDL_FreeSurface(surf);
}

void draw_text_right(TTF_Font *f, const char *s, int right_x, int y, SDL_Color col) {
    if (!f || !s || !*s) return;
    int tw = 0, th = 0;
    TTF_SizeUTF8(f, s, &tw, &th);
    draw_text(f, s, right_x - tw, y, col, 0);
}

void draw_text_wrapped(TTF_Font *f, const char *s, int x, int y, int max_w, int max_h, int scroll_px, SDL_Color col, int *out_total_h) {
    if (out_total_h) *out_total_h = 0;
    if (!f || !s || !*s || max_w <= 0 || max_h <= 0) return;
    SDL_Surface *surf = TTF_RenderUTF8_Blended_Wrapped(f, s, col, (Uint32)max_w);
    if (!surf) return;
    if (out_total_h) *out_total_h = surf->h;
    int sy = scroll_px < 0 ? 0 : scroll_px;
    if (sy < surf->h) {
        int ch = surf->h - sy;
        if (ch > max_h) ch = max_h;
        SDL_Texture *tex = SDL_CreateTextureFromSurface(ren, surf);
        if (tex) {
            SDL_Rect src = { 0, sy, surf->w, ch };
            SDL_Rect dst = { x, y, surf->w, ch };
            SDL_RenderCopy(ren, tex, &src, &dst);
            SDL_DestroyTexture(tex);
        }
    }
    SDL_FreeSurface(surf);
}

void draw_scrollbar(int x, int y, int h, int scroll, int visible, int total) {
    if (total <= visible) return;
    const Theme *th = T();
    draw_rect_c(x, y, 8, h, th->bar_bg);
    int thumb_h = (h * visible) / total;
    if (thumb_h < 28) thumb_h = 28;
    int max_scroll = total - visible;
    int thumb_y = y + ((h - thumb_h) * scroll) / (max_scroll > 0 ? max_scroll : 1);
    draw_rect_c(x, thumb_y, 8, thumb_h, th->bar_fill);
}

bool hit(int tx, int ty, int x, int y, int w, int h) {
    return tx >= x && tx < x + w && ty >= y && ty < y + h;
}

bool ask_keyboard(const char *header, const char *initial, char *out, size_t out_size) {
    SwkbdConfig kbd;
    if (R_FAILED(swkbdCreate(&kbd, 0))) return false;
    swkbdConfigMakePresetDefault(&kbd);
    swkbdConfigSetHeaderText(&kbd, header);
    if (initial && *initial) swkbdConfigSetInitialText(&kbd, initial);
    swkbdConfigSetStringLenMax(&kbd, (u32)(out_size - 1));
    Result r = swkbdShow(&kbd, out, out_size);
    swkbdClose(&kbd);
    return R_SUCCEEDED(r) && out[0] != 0;
}

void sanitize_pack_name(const char *src, char *dst, size_t sz) {
    size_t o = 0;
    for (const char *p = src; *p && o + 1 < sz; p++) {
        unsigned char c = (unsigned char)*p;
        if (c == '/' || c == '\\' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|' || c < 32) continue;
        dst[o++] = (char)c;
    }
    while (o > 0 && (dst[o - 1] == ' ' || dst[o - 1] == '.')) o--;
    dst[o] = 0;
    if (!dst[0]) snprintf(dst, sz, "NewProfile");
}
