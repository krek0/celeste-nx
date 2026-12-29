// Music during the loading screen, on the console's audio renderer: FMOD keeps the other
// output (audout) for the game. loading-music.raw is 48 kHz stereo 16-bit; no file, no music.
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <malloc.h>
#include <switch.h>
#include "paths.h"

enum { BUFFERS = 4, FRAMES = 24000, BYTES = FRAMES * 4, CHUNK = 1 << 20 };
static Thread thread;
static bool ending, active, started;
// For SDL_switchaudio.c: this output is taken until the last note is gone.
int CelesteLoadingMusicActive(void) { return __atomic_load_n(&active, __ATOMIC_ACQUIRE); }

static float volume(void) {
    // The player's own setting, 0 to 10.
    static char text[16384];
    char p[320];
    HostPath(p, sizeof(p), "Saves/settings.celeste");
    FILE *f = fopen(p, "rb");
    if (!f) return 1;
    text[fread(text, 1, sizeof(text) - 1, f)] = 0;
    fclose(f);
    const char *at = strstr(text, "<MusicVolume>");
    int value = at ? atoi(at + 13) : 10;
    return value <= 0 ? 0 : value >= 10 ? 1 : value / 10.f;
}
static void play_all(void) {
    static const AudioRendererConfig config = { .output_rate = AudioRendererOutputRate_48kHz, .num_voices = 4, .num_sinks = 1, .num_mix_objs = 1, .num_mix_buffers = 2 };
    static const u8 channels[] = { 0, 1 };
    float level = volume(), now = 0;
    size_t size = 0, loaded = 0, at = 0;
    char p[320];
    HostPath(p, sizeof(p), "system/loading-music.raw");
    FILE *f = level > 0 ? fopen(p, "rb") : NULL;
    if (!f) return;
    fseek(f, 0, SEEK_END); size = ftell(f) / BYTES * BYTES; rewind(f);
    // The whole piece goes to memory: when the card is slow or busy the sound must not break up.
    const size_t pool_size = (size + 0xfff) & ~(size_t)0xfff;
    u8 *pool = size ? memalign(0x1000, pool_size) : NULL;
    AudioDriver driver;
    AudioDriverWaveBuf waves[BUFFERS] = {0};
    Result r = pool ? audrenInitialize(&config) : -1;
    if (R_FAILED(r)) { printf("HOST loading music result=%08x\n", r); free(pool); fclose(f); return; }
    r = audrvCreate(&driver, &config, 2);
    if (R_SUCCEEDED(r)) {
        audrvMemPoolAttach(&driver, audrvMemPoolAdd(&driver, pool, pool_size));
        audrvDeviceSinkAdd(&driver, AUDREN_DEFAULT_DEVICE_NAME, 2, channels);
        r = audrvUpdate(&driver);
        if (R_SUCCEEDED(r)) r = audrenStartAudioRenderer();
        if (R_SUCCEEDED(r) && audrvVoiceInit(&driver, 0, 2, PcmFormat_Int16, 48000)) {
            audrvVoiceSetDestinationMix(&driver, 0, AUDREN_FINAL_MIX_ID);
            audrvVoiceSetMixFactor(&driver, 0, 1, 0, 0);
            audrvVoiceSetMixFactor(&driver, 0, 1, 1, 1);
            audrvVoiceSetVolume(&driver, 0, 0);
            audrvVoiceStart(&driver, 0);
            printf("HOST loading music volume=%d%%\n", (int)(level * 100));
            for (;;) {
                bool end = __atomic_load_n(&ending, __ATOMIC_ACQUIRE);
                if (loaded < size) {
                    size_t want = size - loaded < CHUNK ? size - loaded : CHUNK, got = fread(pool + loaded, 1, want, f);
                    armDCacheFlush(pool + loaded, got);
                    if (got < want) size = (loaded + got) / BYTES * BYTES;   // damaged file: play what is there
                    loaded += got;
                    if (loaded > size) loaded = size;
                    if (!size) break;
                    // Five seconds ahead before the first note.
                    if (loaded < size && loaded < 960000 && !at) { if (end) break; continue; }
                }
                now += end ? -level * .02f : level * .03f;   // out in 1.5 s, in within 1 s
                if (now > level) now = level;
                if (now <= 0) break;
                audrvVoiceSetVolume(&driver, 0, now);
                for (unsigned i = 0; i < BUFFERS; i++) {
                    if (waves[i].state != AudioDriverWaveBufState_Free && waves[i].state != AudioDriverWaveBufState_Done) continue;
                    if (at + BYTES > loaded) {
                        if (loaded < size) break;   // not read yet
                        at = 0;
                    }
                    u8 *data = pool + at;
                    at += BYTES;
                    waves[i] = (AudioDriverWaveBuf){ .data_raw = data, .size = BYTES, .end_sample_offset = FRAMES };
                    audrvVoiceAddWaveBuf(&driver, 0, &waves[i]);
                }
                if (R_FAILED(audrvUpdate(&driver))) break;
                svcSleepThread(30000000);
            }
            audrvVoiceStop(&driver, 0);
            audrvUpdate(&driver);
        } else printf("HOST loading music result=%08x\n", r);
        audrvClose(&driver);
    }
    audrenExit();
    free(pool);
    fclose(f);
}
static void play(void *unused) { (void)unused; play_all(); __atomic_store_n(&active, false, __ATOMIC_RELEASE); }
void LoadingMusicStart(void) {
    __atomic_store_n(&active, true, __ATOMIC_RELEASE);
    Result r = threadCreate(&thread, play, NULL, NULL, 0x8000, 0x2b, -2);
    if (R_FAILED(r)) r = threadCreate(&thread, play, NULL, NULL, 0x8000, 0x2c, -2);
    if (R_SUCCEEDED(r)) r = threadStart(&thread);
    if (R_SUCCEEDED(r)) started = true;
    else __atomic_store_n(&active, false, __ATOMIC_RELEASE);
}
void LoadingMusicEnd(void) { __atomic_store_n(&ending, true, __ATOMIC_RELEASE); }
void LoadingMusicWait(void) {
    __atomic_store_n(&ending, true, __ATOMIC_RELEASE);
    if (started) {
        threadWaitForExit(&thread);
        threadClose(&thread);
        started = false;
    }
}
