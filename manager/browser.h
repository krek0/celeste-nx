#pragma once
#include "net.h"
#include "packs_mgr.h"
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

enum { BROWSER_PAGE_MAX = 200, BROWSER_FILES_MAX = 8, BROWSER_SS_MAX = 6 };

typedef enum {
    BROWSE_MAPS = 0,
    BROWSE_ALL = 1,
    BROWSE_SKINS = 2,
    BROWSE_MECHANICS = 3,
    BROWSE_HELPERS = 4,
    BROWSE_UI = 5,
    BROWSE_ASSETS = 6,
    BROWSE_DIALOG = 7,
    BROWSE_EFFECTS = 8,
    BROWSE_MISC = 9,
    BROWSE_WIPS = 10,
    BROWSE_SEARCH = 11
} BrowseKind;

typedef enum {
    SORT_DOWNLOADS = 0,
    SORT_LIKES = 1,
    SORT_VIEWS = 2,
    SORT_LATEST = 3,
    SORT_COUNT = 4
} BrowseSort;

typedef struct {
    char name[128];
    char url[256];
    char mirror_url[256];
    char desc[96];
    uint64_t size;
    bool has_yaml;
    bool latest;
} BrowseFile;

typedef struct {
    char name[128];
    char author[96];
    char category[64];
    char desc[256];
    char full_desc[2048];
    int downloads;
    int views;
    int likes;
    uint64_t total_size;
    char screenshots[BROWSER_SS_MAX][256];
    int screenshot_count;
    BrowseFile files[BROWSER_FILES_MAX];
    int file_count;
} BrowseMod;

typedef struct {
    char yaml_name[96];
    char local_path[384];
    char local_ver[32];
    char remote_ver[32];
    char url[256];
    uint64_t size;
} ModUpdate;

// Loads a page of mods from maddie480.ovh (returns count, or -1 on error).
int BrowserFetch(BrowseKind kind, BrowseSort sort, int page, const char *query, BrowseMod *out, int max_out, char *err, size_t err_size);

// Downloads the mod's main .zip files into dest_dir and recursively installs missing dependencies.
bool BrowserInstallMod(const BrowseMod *mod, const char *dest_dir, NetProgress *prog, int *deps_installed, char *err, size_t err_size);

// Installs a mod into multiple pack directories (downloads once into the first, copies into the rest).
bool BrowserInstallModMulti(const BrowseMod *mod, const char **dest_dirs, int dir_count, NetProgress *prog, int *deps_installed, char *err, size_t err_size);

// Checks a pack for available mod updates using everest_update.yaml.
int BrowserCheckPackUpdates(const MgrPack *pack, ModUpdate *out, int max_out, NetProgress *prog, char *err, size_t err_size);

// Downloads and replaces all updates in the list.
bool BrowserApplyUpdates(const ModUpdate *list, int count, NetProgress *prog, char *err, size_t err_size);
