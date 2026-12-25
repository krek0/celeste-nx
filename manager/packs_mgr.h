#pragma once
#include "net.h"
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#define CELESTE_DIR "sdmc:/switch/celeste-nx"
#define CELESTE_SYS_DIR CELESTE_DIR "/system"
#define CELESTE_NRO CELESTE_DIR "/celeste-nx.nro"
#define MANAGER_DIR "sdmc:/switch/celeste-nx-manager"

enum { MGR_MAX_PACKS = 64, MGR_MAX_MODS = 512, MGR_MAX_DEPS = 64 };

typedef struct {
    char name[96];
    char label[112];
    char dir[320];
    int mod_count;
    uint64_t total_bytes;
    bool is_default;
    bool is_vanilla;
    bool active;
} MgrPack;

typedef struct {
    char filename[160];
    char path[384];
    char yaml_name[96];
    char version[32];
    uint64_t size_bytes;
    bool disabled;
    char deps[16][64];
    int dep_count;
} MgrMod;

int MgrScanPacks(MgrPack *out, int max_packs, char *active_name, size_t active_size);
bool MgrSetActivePack(const char *name);
bool MgrCreatePack(const char *name, char *err, size_t err_size);
bool MgrDeletePack(const char *name, char *err, size_t err_size);
bool MgrDuplicatePack(const MgrPack *src, const char *new_name, NetProgress *prog, char *err, size_t err_size);
int MgrClearDefaultPack(char *err, size_t err_size);

int MgrScanMods(const MgrPack *pack, MgrMod *out, int max_mods);
bool MgrToggleMod(MgrMod *mod);
bool MgrDeleteMod(const MgrMod *mod);

// Reads everest.yaml inside a .zip to extract Name, Version, and Dependencies.
bool MgrReadZipYaml(const char *zip_path, char *mod_name, size_t name_sz,
                    char *version, size_t ver_sz,
                    char deps[][64], int max_deps, int *dep_count);

void MgrFormatBytes(uint64_t bytes, char *out, size_t size);
