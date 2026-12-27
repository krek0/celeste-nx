// Theorafile as it is, under other names, to compare with.
#include <stddef.h>
#define tf_open_callbacks p_open_callbacks
#define tf_fopen p_fopen
#define tf_close p_close
#define tf_hasvideo p_hasvideo
#define tf_hasaudio p_hasaudio
#define tf_videoinfo p_videoinfo
#define tf_audioinfo p_audioinfo
#define tf_eos p_eos
#define tf_reset p_reset
#define tf_readvideo p_readvideo
#define tf_readaudio p_readaudio
#define tf_setaudiotrack p_setaudiotrack
#define tf_setvideotrack p_setvideotrack
#include <theorafile.c>
