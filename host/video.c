// Videos (Ogg Theora) for FNA, and what the copy of the same library that VidPlayer brings has more than FNA's.
//
// The game asks for a picture when it is time to show it, and had to wait while it was made: 20 to 45 ms for 1280x720. The next two
// pictures of each video are now made ahead by two threads, on the cores that have time. What the game reads is the same: the same
// pictures in the same order, and the end of the video when it gets there, not when these threads do.
#include <pthread.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#ifdef __SWITCH__
#include <switch.h>
#endif

#define tf_close plain_close
#define tf_reset plain_reset
#define tf_eos plain_eos
#define tf_readvideo plain_readvideo
#define tf_readaudio plain_readaudio
#define tf_setvideotrack plain_setvideotrack
#include <theorafile.c>
#undef tf_close
#undef tf_reset
#undef tf_eos
#undef tf_readvideo
#undef tf_readaudio
#undef tf_setvideotrack

// The C# side of FNA sets this much aside for one open video.
_Static_assert(sizeof(OggTheora_File) <= 1472, "Theorafile.cs gives less room than an open video takes");

enum { DEPTH = 2, THREADS = 2 };
typedef enum { NEW, SAME, BAD, END } Kind;
typedef struct { Kind kind; ogg_int64_t position; char *data; } Picture;
typedef struct Ahead {
    struct Ahead *next;
    OggTheora_File *file;
    pthread_mutex_t reading;        // of the file: the sound is read from it too
    Picture ring[DEPTH];
    unsigned depth, first, count;   // depth 0: no memory, each picture is made when it is asked for
    bool busy, ended;               // busy: a thread is making a picture, and alone has the decoder
    unsigned char *packet; long room;
    int over;                       // what the game knows of the end: these threads get there first
} Ahead;

static pthread_mutex_t lock = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t work = PTHREAD_COND_INITIALIZER, done = PTHREAD_COND_INITIALIZER;
static Ahead *videos;
static bool started;

static void sizes(const OggTheora_File *file, int width[3], int height[3]) {
    const th_info *info = &file->tinfo[file->ttrack];
    width[0] = info->pic_width; height[0] = info->pic_height;
    width[1] = width[2] = info->pixel_fmt == TH_PF_444 ? width[0] : width[0] / 2;
    height[1] = height[2] = info->pixel_fmt == TH_PF_420 ? height[0] / 2 : height[0];
}
static size_t picture_size(const OggTheora_File *file) {
    int w[3], h[3];
    sizes(file, w, h);
    return (size_t)w[0] * h[0] + 2 * (size_t)w[1] * h[1];
}

// As tf_readvideo of Theorafile lays it out.
static bool copy_out(OggTheora_File *file, char *to) {
    th_ycbcr_buffer planes;
    if (th_decode_ycbcr_out(file->tdec[file->ttrack], planes) != 0) return false;
    const th_info *info = &file->tinfo[file->ttrack];
    int w[3], h[3];
    sizes(file, w, h);
    for (int i = 0; i < 3; i++) {
        bool half_x = i && info->pixel_fmt != TH_PF_444, half_y = i && info->pixel_fmt == TH_PF_420;
        long x = half_x ? info->pic_x / 2 : info->pic_x & ~1, y = half_y ? info->pic_y / 2 : info->pic_y & ~1;
        const unsigned char *from = planes[i].data + x + (long)planes[i].stride * y;
        for (int row = 0; row < h[i]; row++, to += w[i], from += planes[i].stride) memcpy(to, from, w[i]);
    }
    return true;
}

// One packet of the video, by the thread that set busy.
static void make(Ahead *a, Picture *p) {
    OggTheora_File *file = a->file;
    ogg_packet packet;
    pthread_mutex_lock(&a->reading);
    bool there = INTERNAL_getNextPacket(file, &file->tstream[file->ttrack], &packet);
    if (there && packet.bytes > a->room) {
        unsigned char *more = realloc(a->packet, packet.bytes);
        if (more) { a->packet = more; a->room = packet.bytes; } else there = false;
    }
    // The next pages, read for the sound, may move what the packet points to.
    if (there && packet.bytes > 0) { memcpy(a->packet, packet.packet, packet.bytes); packet.packet = a->packet; }
    pthread_mutex_unlock(&a->reading);
    if (!there) { p->kind = END; return; }
    th_dec_ctx *decoder = file->tdec[file->ttrack];
    if (packet.granulepos > 0) th_decode_ctl(decoder, TH_DECCTL_SET_GRANPOS, &packet.granulepos, sizeof packet.granulepos);
    int answer = th_decode_packetin(decoder, &packet, &p->position);
    p->kind = answer == 0 ? NEW : answer == TH_DUPFRAME ? SAME : BAD;
    if (answer == 0 && p->data && !copy_out(file, p->data)) p->kind = BAD;
}

// With the lock: gives it back while the picture is made.
static void make_next(Ahead *a) {
    Picture *p = &a->ring[(a->first + a->count) % DEPTH];
    a->busy = true;
    pthread_mutex_unlock(&lock);
    make(a, p);
    pthread_mutex_lock(&lock);
    a->busy = false; a->count++; a->ended = p->kind == END;
    pthread_cond_broadcast(&done);
}

static void *run(void *unused) {
    (void)unused;
#ifdef __SWITCH__
    u64 cores = 0;
    svcGetInfo(&cores, InfoType_CoreMask, CUR_PROCESS_HANDLE, 0);
    if (cores) svcSetThreadCoreMask(CUR_THREAD_HANDLE, -1, cores);
    svcSetThreadPriority(CUR_THREAD_HANDLE, 0x2d);   // after the game and the graphics driver
#endif
    pthread_mutex_lock(&lock);
    for (;;) {
        Ahead *best = NULL;
        for (Ahead *a = videos; a; a = a->next)
            if (!a->busy && !a->ended && a->count < a->depth && (!best || a->count < best->count)) best = a;
        if (best) make_next(best); else pthread_cond_wait(&work, &lock);
    }
    return NULL;
}

static Ahead *find(OggTheora_File *file) {
    Ahead *a = videos;
    while (a && a->file != file) a = a->next;
    return a;
}

// With the lock. The first picture that is asked for starts it all.
static Ahead *open_ahead(OggTheora_File *file) {
    Ahead *a = find(file);
    if (a || !(a = calloc(1, sizeof *a))) return a;
    a->file = file;
    a->over = file->eos;
    pthread_mutex_init(&a->reading, NULL);
    size_t size = picture_size(file);
    for (a->depth = 0; a->depth < DEPTH && (a->ring[a->depth].data = malloc(size)); a->depth++);
    if (a->depth < DEPTH) { free(a->ring[0].data); a->ring[0].data = NULL; a->depth = 0; }
    if (!started && a->depth) {
        started = true;
        pthread_attr_t attributes;
        pthread_attr_init(&attributes);
        pthread_attr_setstacksize(&attributes, 256 << 10);
        for (int i = 0; i < THREADS; i++) { pthread_t thread; if (!pthread_create(&thread, &attributes, run, NULL)) pthread_detach(thread); }
        pthread_attr_destroy(&attributes);
    }
    a->next = videos; videos = a;
    return a;
}

// With the lock: what was made ahead is forgotten, and nobody uses the file any more.
static void forget(Ahead *a) {
    unsigned depth = a->depth;
    a->depth = 0;
    while (a->busy) pthread_cond_wait(&done, &lock);
    a->first = a->count = 0; a->ended = false; a->depth = depth;
}

static void discard(Ahead *a) {
    forget(a);
    for (Ahead **at = &videos; *at; at = &(*at)->next) if (*at == a) { *at = a->next; break; }
    for (int i = 0; i < DEPTH; i++) free(a->ring[i].data);
    pthread_mutex_destroy(&a->reading); free(a->packet); free(a);
}

static int read_video(OggTheora_File *file, char *buffer, int frames, ogg_int64_t *position) {
    pthread_mutex_lock(&lock);
    Ahead *a = open_ahead(file);
    if (!a) { pthread_mutex_unlock(&lock); return 0; }
    ogg_int64_t reached = 0;
    bool fresh = false, stop = false;
    bool inside = false;                 // the picture is still in the decoder only
    for (int i = 0; i < frames && !stop; i++) {
        while (!a->count) { if (a->busy) pthread_cond_wait(&done, &lock); else make_next(a); }
        Picture *p = &a->ring[a->first];
        if (p->kind == END) { __atomic_store_n(&a->over, 1, __ATOMIC_RELAXED); if (!fresh) goto nothing; break; }
        if (p->kind == BAD) { a->first = (a->first + 1) % DEPTH; a->count--; goto nothing; }
        reached = p->position;
        if (p->kind == NEW) {
            fresh = true;
            if (a->depth) {
                // This picture is not written again before it is given back below.
                pthread_mutex_unlock(&lock);
                memcpy(buffer, p->data, picture_size(file));
                pthread_mutex_lock(&lock);
            } else inside = true;
        }
        a->first = (a->first + 1) % DEPTH; a->count--;
        pthread_cond_signal(&work);
    }
    pthread_mutex_unlock(&lock);
    if (inside && !copy_out(file, buffer)) return 0;
    if (position) *position = reached;
    return fresh;
nothing:
    pthread_cond_signal(&work);
    pthread_mutex_unlock(&lock);
    return 0;
}

int tf_readvideo(OggTheora_File *file, char *buffer, int frames) { return read_video(file, buffer, frames, NULL); }
int tf_readvideo2(OggTheora_File *file, char *buffer, int frames, ogg_int64_t *position) { return read_video(file, buffer, frames, position); }

int tf_readaudio(OggTheora_File *file, float *buffer, int samples) {
    pthread_mutex_lock(&lock);
    Ahead *a = find(file);
    pthread_mutex_unlock(&lock);
    if (!a) return plain_readaudio(file, buffer, samples);
    pthread_mutex_lock(&a->reading);
    file->eos = 0;
    int answer = plain_readaudio(file, buffer, samples);
    if (file->eos) __atomic_store_n(&a->over, 1, __ATOMIC_RELAXED);
    pthread_mutex_unlock(&a->reading);
    return answer;
}
int tf_eos(OggTheora_File *file) {
    pthread_mutex_lock(&lock);
    Ahead *a = find(file);
    int over = a ? __atomic_load_n(&a->over, __ATOMIC_RELAXED) : file->eos;
    pthread_mutex_unlock(&lock);
    return over;
}
int tf_readaudio2(OggTheora_File *file, float *buffer, int samples, ogg_int64_t *position) {
    int answer = tf_readaudio(file, buffer, samples);
    if (position && answer > 0) *position = file->vdsp.granulepos;
    return answer;
}

void tf_reset(OggTheora_File *file) {
    pthread_mutex_lock(&lock);
    Ahead *a = find(file);
    if (a) forget(a);
    plain_reset(file);
    if (a) a->over = 0;
    // Only the end of a page says what time it is: until then the time would go on from where the video was.
    ogg_int64_t start = 0;
    if (file->tpackets) th_decode_ctl(file->tdec[file->ttrack], TH_DECCTL_SET_GRANPOS, &start, sizeof start);
    pthread_mutex_unlock(&lock);
}

int tf_setvideotrack(OggTheora_File *file, int track) {
    pthread_mutex_lock(&lock);
    Ahead *a = find(file);
    if (a && track != file->ttrack && track >= 0 && track < file->ttracks) {
        file->eos = a->over;
        discard(a);   // the pictures may have another size
    }
    int answer = plain_setvideotrack(file, track);
    pthread_mutex_unlock(&lock);
    return answer;
}

void tf_close(OggTheora_File *file) {
    pthread_mutex_lock(&lock);
    Ahead *a = find(file);
    if (a) discard(a);
    pthread_mutex_unlock(&lock);
    plain_close(file);
}

size_t tf_gettheorasize(void) { return sizeof(OggTheora_File); }

void tf_granpos_dec(OggTheora_File *file, ogg_int64_t position, double *seconds, ogg_int64_t *frame) {
    th_dec_ctx *decoder = file->tdec[file->ttrack];
    if (seconds) *seconds = th_granule_time(decoder, position);
    if (frame) *frame = th_granule_frame(decoder, position);
}
