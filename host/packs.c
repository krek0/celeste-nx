// Optional mod profiles in sdmc:/switch/celeste-nx/Profiles/<name>.
// If Profiles/ does not exist or has no subfolders, nothing runs and boot is unchanged.
#include "packs.h"
#include "paths.h"
#include <dirent.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <strings.h>
#include <sys/stat.h>

typedef enum { PACK_DEFAULT = 0, PACK_FOLDER = 1, PACK_VANILLA = 2 } PackKind;
typedef struct {
    PackKind kind;
    char name[PACK_NAME_MAX];
    char label[PACK_NAME_MAX + 20];
} Pack;

static Pack packs[PACKS_MAX];
static int pack_count;
static int selected;
static bool needs_choice;

extern void BootCacheSetListPath(const char *path);
extern void LoadingSetTimesPath(const char *path);

static bool is_dir(const char *path) {
    struct stat st;
    return stat(path, &st) == 0 && S_ISDIR(st.st_mode);
}

static bool has_user_mods_in_default(void) {
    char mods_dir[320];
    HostPath(mods_dir, sizeof(mods_dir), "Mods");
    DIR *d = opendir(mods_dir);
    if (!d) return false;
    bool found = false;
    struct dirent *e;
    while ((e = readdir(d)) != NULL) {
        const char *n = e->d_name;
        if (n[0] == '.') continue;
        if (!strcmp(n, "Cache") || !strcmp(n, "000-CelesteNX.zip") ||
            !strcmp(n, "blacklist.txt") || !strcmp(n, "modoptionsorder.txt") ||
            !strcmp(n, "updaterblacklist.txt") || !strcmp(n, "favorites.txt") ||
            !strcmp(n, "temporaryblacklist.txt")) continue;
        size_t len = strlen(n);
        if (len > 4 && !strcmp(n + len - 4, ".zip")) { found = true; break; }
        char full[384];
        snprintf(full, sizeof(full), "%s/%s", mods_dir, n);
        if (is_dir(full)) { found = true; break; }
    }
    closedir(d);
    return found;
}

static int cmp_names(const void *a, const void *b) {
    return strcasecmp(((const Pack *)a)->name, ((const Pack *)b)->name);
}

void PacksScan(void) {
    pack_count = 0;
    selected = 0;
    needs_choice = false;

    char profiles_dir[320], state_file[320];
    HostPath(profiles_dir, sizeof(profiles_dir), "Profiles");
    HostPath(state_file, sizeof(state_file), "system/profile.txt");
    DIR *d = opendir(profiles_dir);
    if (!d) return;

    Pack folders[PACKS_MAX];
    int nfolders = 0;
    struct dirent *e;
    while ((e = readdir(d)) != NULL && nfolders < PACKS_MAX - 2) {
        const char *n = e->d_name;
        if (n[0] == '.') continue;
        char full[384];
        snprintf(full, sizeof(full), "%s/%s", profiles_dir, n);
        if (!is_dir(full)) continue;
        folders[nfolders].kind = PACK_FOLDER;
        snprintf(folders[nfolders].name, sizeof(folders[nfolders].name), "%s", n);
        snprintf(folders[nfolders].label, sizeof(folders[nfolders].label), "%s", n);
        nfolders++;
    }
    closedir(d);

    if (nfolders == 0) return;
    qsort(folders, (size_t)nfolders, sizeof(folders[0]), cmp_names);

    if (has_user_mods_in_default()) {
        packs[pack_count].kind = PACK_DEFAULT;
        snprintf(packs[pack_count].name, sizeof(packs[pack_count].name), "Default");
        snprintf(packs[pack_count].label, sizeof(packs[pack_count].label), "Default (Mods)");
        pack_count++;
    }
    for (int i = 0; i < nfolders && pack_count < PACKS_MAX - 1; i++) {
        packs[pack_count++] = folders[i];
    }
    packs[pack_count].kind = PACK_VANILLA;
    snprintf(packs[pack_count].name, sizeof(packs[pack_count].name), "Vanilla");
    snprintf(packs[pack_count].label, sizeof(packs[pack_count].label), "Vanilla (No Mods)");
    pack_count++;

    char saved[PACK_NAME_MAX] = "";
    FILE *f = fopen(state_file, "r");
    if (f) {
        if (fgets(saved, sizeof(saved), f)) saved[strcspn(saved, "\r\n")] = 0;
        fclose(f);
    }
    if (saved[0]) {
        for (int i = 0; i < pack_count; i++) {
            if (!strcmp(packs[i].name, saved)) {
                selected = i;
                return;
            }
        }
    }
    needs_choice = true;
}

int PacksCount(void) { return pack_count; }
int PacksSelected(void) { return selected; }
bool PacksNeedsChoice(void) { return needs_choice; }
const char *PacksName(int index) { return (index >= 0 && index < pack_count) ? packs[index].name : ""; }
const char *PacksLabel(int index) { return (index >= 0 && index < pack_count) ? packs[index].label : ""; }

const char *CelesteActiveProfile(void) {
    if (pack_count <= 0 || selected < 0 || selected >= pack_count) return "";
    if (packs[selected].kind == PACK_FOLDER) return packs[selected].name;
    if (packs[selected].kind == PACK_VANILLA) return "__vanilla__";
    return "";
}

void PacksSelect(int index) {
    if (pack_count <= 0) return;
    if (index < 0 || index >= pack_count) index = 0;
    selected = index;

    char state_file[320], profiles_dir[320], path[420];
    HostPath(state_file, sizeof(state_file), "system/profile.txt");
    HostPath(profiles_dir, sizeof(profiles_dir), "Profiles");
    FILE *f = fopen(state_file, "w");
    if (f) {
        fprintf(f, "%s\n", packs[index].name);
        fclose(f);
    }

    if (packs[index].kind == PACK_FOLDER) {
        setenv("CELESTE_NX_PROFILE", packs[index].name, 1);
        snprintf(path, sizeof(path), "%s/%s/Cache", profiles_dir, packs[index].name);
        mkdir(path, 0777);
        snprintf(path, sizeof(path), "%s/%s/Cache/boot-list.txt", profiles_dir, packs[index].name);
        BootCacheSetListPath(path);
        snprintf(path, sizeof(path), "%s/%s/Cache/loading-times.txt", profiles_dir, packs[index].name);
        LoadingSetTimesPath(path);
        printf("HOST mod profile=%s\n", packs[index].name);
    } else if (packs[index].kind == PACK_VANILLA) {
        setenv("CELESTE_NX_PROFILE", "__vanilla__", 1);
        snprintf(path, sizeof(path), "%s/.vanilla-boot-list.txt", profiles_dir);
        BootCacheSetListPath(path);
        snprintf(path, sizeof(path), "%s/.vanilla-loading-times.txt", profiles_dir);
        LoadingSetTimesPath(path);
        printf("HOST mod profile=Vanilla\n");
    } else {
        unsetenv("CELESTE_NX_PROFILE");
        HostPath(path, sizeof(path), "system/boot-list.txt");
        BootCacheSetListPath(path);
        HostPath(path, sizeof(path), "system/loading-times.txt");
        LoadingSetTimesPath(path);
        printf("HOST mod profile=Default\n");
    }
}
