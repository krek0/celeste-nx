// What host/memory.c needs of the console, for the PC.
#pragma once
#include <pthread.h>
typedef pthread_mutex_t Mutex;
static inline void mutexLock(Mutex *m) { pthread_mutex_lock(m); }
static inline void mutexUnlock(Mutex *m) { pthread_mutex_unlock(m); }
