#pragma once
#include <SDL2/SDL.h>
#include <SDL2/SDL_ttf.h>
#include <stdbool.h>
#include <stddef.h>

enum { WIN_W = 1280, WIN_H = 720, SIDE_W = 272, CONTENT_X = SIDE_W + 24, CONTENT_W = WIN_W - CONTENT_X - 24 };

typedef struct {
    SDL_Color bg, side, side_line, card, card_sel, card_act, card_act_sel, border_sel, border_act;
    SDL_Color play_bg, play_sel, play_border;
    SDL_Color text, muted, accent, green, red, bar_bg, bar_fill, modal_bg, footer_bg;
} Theme;

extern SDL_Window *win;
extern SDL_Renderer *ren;
extern TTF_Font *f_big, *f_med, *f_sml;
extern SDL_AudioDeviceID audio_dev;
extern bool light_theme;
extern bool music_enabled;

const Theme *T(void);
void music_init(void);
void music_shutdown(void);
void cfg_load(void);
void cfg_save(void);

void draw_rect_c(int x, int y, int w, int h, SDL_Color c);
void draw_border_c(int x, int y, int w, int h, SDL_Color c);
void draw_text(TTF_Font *f, const char *s, int x, int y, SDL_Color col, int max_w);
void draw_text_right(TTF_Font *f, const char *s, int right_x, int y, SDL_Color col);
void draw_text_wrapped(TTF_Font *f, const char *s, int x, int y, int max_w, int max_h, int scroll_px, SDL_Color col, int *out_total_h);
void draw_scrollbar(int x, int y, int h, int scroll, int visible, int total);
bool hit(int tx, int ty, int x, int y, int w, int h);
bool ask_keyboard(const char *header, const char *initial, char *out, size_t out_size);
void sanitize_pack_name(const char *src, char *dst, size_t sz);
