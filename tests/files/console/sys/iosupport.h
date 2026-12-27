#pragma once
#include <sys/stat.h>
#include <sys/types.h>
struct _reent { int _errno; void *deviceData; };
typedef struct {
    const char *name; size_t structSize;
    int (*open_r)(struct _reent *, void *, const char *, int, int);
    int (*close_r)(struct _reent *, void *);
    ssize_t (*write_r)(struct _reent *, void *, const char *, size_t);
    ssize_t (*read_r)(struct _reent *, void *, char *, size_t);
    off_t (*seek_r)(struct _reent *, void *, off_t, int);
    int (*fstat_r)(struct _reent *, void *, struct stat *);
    int (*stat_r)(struct _reent *, const char *, struct stat *), (*lstat_r)(struct _reent *, const char *, struct stat *);
    int (*link_r)(struct _reent *, const char *, const char *), (*unlink_r)(struct _reent *, const char *);
    int (*chdir_r)(struct _reent *, const char *), (*rename_r)(struct _reent *, const char *, const char *);
    int (*mkdir_r)(struct _reent *, const char *, int), (*rmdir_r)(struct _reent *, const char *);
    int (*ftruncate_r)(struct _reent *, void *, off_t), (*fsync_r)(struct _reent *, void *);
    int (*chmod_r)(struct _reent *, const char *, mode_t), (*fchmod_r)(struct _reent *, void *, mode_t);
    void *deviceData;
} devoptab_t;
typedef struct { unsigned device; void *fileStruct; } __handle;
extern const devoptab_t *devoptab_list[4];
__handle *__get_handle(int fd);
int FindDevice(const char *name);
struct _reent *__getreent(void);
