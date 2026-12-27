#pragma once
#include "net.h"
#include <stdbool.h>
#include <stddef.h>

typedef struct {
    char tag[64];
    char title[128];
    char asset_name[128];
    char asset_url[256];
    char notes[512];
    bool has_asset;
} ReleaseInfo;

void UpdaterGetInstalledVersion(char *out, size_t size);
void UpdaterGetRepo(char *out, size_t size);
bool UpdaterSetRepo(const char *repo);
bool UpdaterHasBackup(void);

// Queries GitHub Releases API for latest release.
bool UpdaterCheckLatest(ReleaseInfo *out, char *err, size_t err_size);

// Downloads release zip, backs up current files, extracts engine files, preserves NRO icon/NACP.
bool UpdaterApplyRelease(const ReleaseInfo *rel, NetProgress *prog, char *err, size_t err_size);

// Restores backup/ files into CELESTE_DIR.
bool UpdaterRollback(char *err, size_t err_size);
