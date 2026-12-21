// Files read in place inside the archives of the mods, see packed.c.
#pragma once
#include <stdbool.h>
#include <stddef.h>
#include <sys/types.h>
typedef struct Packed Packed;
// Reads the archive itself. Several threads may ask at the same time, each with its own "archive".
typedef ssize_t (*PackedSource)(void *archive, void *out, size_t size, off_t from);
Packed *PackedOpen(const char *path, const char *name, PackedSource source, void *archive, off_t length);
void PackedClose(Packed *file);
off_t PackedSize(const Packed *file);
ssize_t PackedRead(Packed *file, void *out, size_t size, off_t from);
