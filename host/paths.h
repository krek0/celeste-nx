#pragma once
#include <stddef.h>

// Resolves the game's base directory on the SD card (without and with "sdmc:").
// Defaults to "/switch/celeste-pc"; can be overridden via CELESTE_BASE_DIR or HostBaseDirInit(argv[0]).
void HostBaseDirInit(const char *argv0);
const char *HostBaseDir(void);
const char *HostSdDir(void);
void HostPath(char *out, size_t size, const char *rel);
