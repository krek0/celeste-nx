#pragma once
#include <pthread.h>
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
#include <time.h>
#include <limits.h>
typedef uint8_t u8; typedef uint32_t u32; typedef uint64_t u64; typedef int64_t s64; typedef u32 Result;
#define R_SUCCEEDED(r) ((r) == 0)
#define R_FAILED(r) ((r) != 0)
typedef struct { int number; } FsFile;
typedef struct { u64 time[4]; } FsTimeStampRaw;
typedef struct { int unused; } FsFileSystem;
FsFileSystem *fsdevGetDeviceFileSystem(const char *name);
Result fsFsCreateFile(FsFileSystem *fs, const char *path, s64 size, u32 option);
typedef pthread_mutex_t Mutex; typedef pthread_cond_t CondVar;
static inline void mutexInit(Mutex *m) { pthread_mutex_init(m, NULL); }
static inline void mutexLock(Mutex *m) { pthread_mutex_lock(m); }
static inline bool mutexTryLock(Mutex *m) { return !pthread_mutex_trylock(m); }
static inline void mutexUnlock(Mutex *m) { pthread_mutex_unlock(m); }
static inline void condvarInit(CondVar *c) { pthread_cond_init(c, NULL); }
static inline void condvarWait(CondVar *c, Mutex *m) { pthread_cond_wait(c, m); }
static inline void condvarWaitTimeout(CondVar *c, Mutex *m, u64 ns) { struct timespec t; clock_gettime(CLOCK_REALTIME, &t); ns += t.tv_nsec; t.tv_sec += ns / 1000000000; t.tv_nsec = ns % 1000000000; pthread_cond_timedwait(c, m, &t); }
static inline void condvarWakeAll(CondVar *c) { pthread_cond_broadcast(c); }
static inline void condvarWakeOne(CondVar *c) { pthread_cond_signal(c); }
typedef struct { pthread_t id; void (*entry)(void *); void *arg; u32 handle; } Thread;
static inline void *thread_run(void *t) { Thread *thread = t; thread->entry(thread->arg); return NULL; }
static inline Result threadCreate(Thread *t, void (*entry)(void *), void *arg, void *stack, size_t size, int priority, int core) { (void)stack; (void)size; (void)priority; (void)core; t->entry = entry; t->arg = arg; return 0; }
static inline Result threadStart(Thread *t) { return pthread_create(&t->id, NULL, thread_run, t); }
static inline Result threadWaitForExit(Thread *t) { return pthread_join(t->id, NULL); }
static inline Result threadClose(Thread *t) { (void)t; return 0; }
enum { InfoType_CoreMask, CUR_PROCESS_HANDLE };
static inline Result svcGetInfo(u64 *out, int type, int handle, u64 sub) { (void)type; (void)handle; (void)sub; *out = 0; return 0; }
static inline Result svcSetThreadCoreMask(u32 handle, int core, u64 mask) { (void)handle; (void)core; (void)mask; return 0; }
static inline void svcSleepThread(s64 ns) { struct timespec t = { ns / 1000000000, ns % 1000000000 }; nanosleep(&t, NULL); }
static inline u64 armGetSystemTick(void) { struct timespec t; clock_gettime(CLOCK_MONOTONIC, &t); return t.tv_sec * 1000000000ull + t.tv_nsec; }
static inline u64 armTicksToNs(u64 ticks) { return ticks; }
