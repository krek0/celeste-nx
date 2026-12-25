#include "packs_mgr.h"
#include <ctype.h>
#include <dirent.h>
#include <minizip/unzip.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <strings.h>
#include <sys/stat.h>
#include <unistd.h>

static bool is_dir(const char *p) {
    struct stat st;
    return stat(p, &st) == 0 && S_ISDIR(st.st_mode);
}

static bool ends_with_ci(const char *s, const char *suf) {
    size_t sl = strlen(s), fl = strlen(suf);
    return sl >= fl && strcasecmp(s + sl - fl, suf) == 0;
}

static void count_dir_mods(const char *dir, int *count, uint64_t *bytes) {
    *count = 0;
    *bytes = 0;
    DIR *d = opendir(dir);
    if (!d) return;
    struct dirent *e;
    while ((e = readdir(d)) != NULL) {
        const char *n = e->d_name;
        if (n[0] == '.' || !strcmp(n, "Cache") || !strcmp(n, "000-CelesteNX.zip") || !strcmp(n, "SwitchPilot.zip")) continue;
        if (!ends_with_ci(n, ".zip") && !ends_with_ci(n, ".zip.disabled")) continue;
        char full[512];
        snprintf(full, sizeof(full), "%s/%s", dir, n);
        struct stat st;
        if (stat(full, &st) == 0 && S_ISREG(st.st_mode)) {
            (*count)++;
            *bytes += (uint64_t)st.st_size;
        }
    }
    closedir(d);
}

static int cmp_packs(const void *a, const void *b) {
    return strcasecmp(((const MgrPack *)a)->name, ((const MgrPack *)b)->name);
}

int MgrScanPacks(MgrPack *out, int max_packs, char *active_name, size_t active_size) {
    char saved[96] = "";
    FILE *f = fopen(CELESTE_SYS_DIR "/profile.txt", "r");
    if (!f) f = fopen(CELESTE_DIR "/profile.txt", "r");
    if (f) {
        if (fgets(saved, sizeof(saved), f)) saved[strcspn(saved, "\r\n")] = 0;
        fclose(f);
    }
    if (active_name) snprintf(active_name, active_size, "%s", saved[0] ? saved : "Default");

    int n = 0;
    // Default (Mods/)
    if (n < max_packs) {
        MgrPack *p = &out[n++];
        memset(p, 0, sizeof(*p));
        snprintf(p->name, sizeof(p->name), "Default");
        snprintf(p->label, sizeof(p->label), "Default (Mods)");
        snprintf(p->dir, sizeof(p->dir), "%s/Mods", CELESTE_DIR);
        p->is_default = true;
        count_dir_mods(p->dir, &p->mod_count, &p->total_bytes);
        p->active = (!saved[0] || !strcmp(saved, "Default"));
    }

    // Profiles/*
    MgrPack folders[MGR_MAX_PACKS];
    int nf = 0;
    DIR *d = opendir(CELESTE_DIR "/Profiles");
    if (d) {
        struct dirent *e;
        while ((e = readdir(d)) != NULL && nf < MGR_MAX_PACKS) {
            if (e->d_name[0] == '.') continue;
            char full[384];
            snprintf(full, sizeof(full), "%s/Profiles/%s", CELESTE_DIR, e->d_name);
            if (!is_dir(full)) continue;
            MgrPack *p = &folders[nf++];
            memset(p, 0, sizeof(*p));
            snprintf(p->name, sizeof(p->name), "%s", e->d_name);
            snprintf(p->label, sizeof(p->label), "%s", e->d_name);
            snprintf(p->dir, sizeof(p->dir), "%s", full);
            count_dir_mods(p->dir, &p->mod_count, &p->total_bytes);
            p->active = (strcmp(saved, p->name) == 0);
        }
        closedir(d);
    }
    qsort(folders, (size_t)nf, sizeof(folders[0]), cmp_packs);
    for (int i = 0; i < nf && n < max_packs - 1; i++) out[n++] = folders[i];

    // Vanilla
    if (n < max_packs) {
        MgrPack *p = &out[n++];
        memset(p, 0, sizeof(*p));
        snprintf(p->name, sizeof(p->name), "Vanilla");
        snprintf(p->label, sizeof(p->label), "Vanilla (No Mods)");
        p->is_vanilla = true;
        p->active = (strcmp(saved, "Vanilla") == 0);
    }

    // Move the active pack to index 0 so it always appears first.
    for (int i = 1; i < n; i++) {
        if (out[i].active) {
            MgrPack act = out[i];
            memmove(&out[1], &out[0], (size_t)i * sizeof(MgrPack));
            out[0] = act;
            break;
        }
    }
    return n;
}

bool MgrSetActivePack(const char *name) {
    mkdir(CELESTE_SYS_DIR, 0777);
    FILE *f = fopen(CELESTE_SYS_DIR "/profile.txt", "w");
    if (!f) return false;
    fprintf(f, "%s\n", name);
    fclose(f);
    return true;
}

bool MgrCreatePack(const char *name, char *err, size_t err_size) {
    if (!name || !name[0] || name[0] == '.' || strchr(name, '/') || strchr(name, '\\')) {
        if (err) snprintf(err, err_size, "Invalid profile name");
        return false;
    }
    mkdir(CELESTE_DIR "/Profiles", 0777);
    char path[384];
    snprintf(path, sizeof(path), "%s/Profiles/%s", CELESTE_DIR, name);
    if (mkdir(path, 0777) != 0 && !is_dir(path)) {
        if (err) snprintf(err, err_size, "Failed to create profile folder");
        return false;
    }
    return true;
}

static void rm_rf(const char *path) {
    DIR *d = opendir(path);
    if (!d) { remove(path); return; }
    struct dirent *e;
    while ((e = readdir(d)) != NULL) {
        if (!strcmp(e->d_name, ".") || !strcmp(e->d_name, "..")) continue;
        char sub[512];
        snprintf(sub, sizeof(sub), "%s/%s", path, e->d_name);
        if (is_dir(sub)) rm_rf(sub);
        else remove(sub);
    }
    closedir(d);
    rmdir(path);
}

bool MgrDeletePack(const char *name, char *err, size_t err_size) {
    if (!name || !name[0] || !strcmp(name, "Default") || !strcmp(name, "Vanilla")) {
        if (err) snprintf(err, err_size, "Cannot delete built-in profile");
        return false;
    }
    char path[384];
    snprintf(path, sizeof(path), "%s/Profiles/%s", CELESTE_DIR, name);
    if (!is_dir(path)) {
        if (err) snprintf(err, err_size, "Profile not found");
        return false;
    }
    rm_rf(path);
    return true;
}

static bool is_system_mod_entry(const char *fn) {
    return fn[0] == '.' || !strcmp(fn, "Cache") ||
           !strcmp(fn, "000-CelesteNX.zip") ||
           !strcmp(fn, "SwitchPilot.zip") ||
           !strcmp(fn, "002-SwitchPilot.zip");
}

bool MgrDuplicatePack(const MgrPack *src, const char *new_name, NetProgress *prog, char *err, size_t err_size) {
    if (!src || src->is_vanilla || !src->dir[0]) {
        if (err) snprintf(err, err_size, "Cannot duplicate this profile");
        return false;
    }
    if (!MgrCreatePack(new_name, err, err_size)) return false;
    char dst_dir[384];
    snprintf(dst_dir, sizeof(dst_dir), "%s/Profiles/%s", CELESTE_DIR, new_name);

    MgrMod *mods = (MgrMod *)calloc(MGR_MAX_MODS, sizeof(MgrMod));
    if (!mods) {
        if (err) snprintf(err, err_size, "Out of memory");
        return false;
    }
    int n = MgrScanMods(src, mods, MGR_MAX_MODS);
    uint64_t total = 0, copied = 0;
    for (int i = 0; i < n; i++) total += mods[i].size_bytes;
    if (prog) { prog->total = (double)total; prog->downloaded = 0; }

    char *buf = (char *)malloc(65536);
    if (!buf) {
        free(mods);
        rm_rf(dst_dir);
        if (err) snprintf(err, err_size, "Out of memory");
        return false;
    }
    for (int i = 0; i < n; i++) {
        if (prog && prog->cancel) {
            free(buf);
            free(mods);
            rm_rf(dst_dir);
            if (err) snprintf(err, err_size, "Cancelled");
            return false;
        }
        if (prog) snprintf(prog->status, sizeof(prog->status), "Copying %d/%d: %s", i + 1, n, mods[i].filename);
        char dst[512];
        snprintf(dst, sizeof(dst), "%s/%s", dst_dir, mods[i].filename);
        FILE *in = fopen(mods[i].path, "rb");
        FILE *out = in ? fopen(dst, "wb") : NULL;
        if (!in || !out) {
            if (in) fclose(in);
            if (out) fclose(out);
            if (err) snprintf(err, err_size, "Failed to copy %s", mods[i].filename);
            free(buf);
            free(mods);
            rm_rf(dst_dir);
            return false;
        }
        size_t r;
        while ((r = fread(buf, 1, 65536, in)) > 0) {
            if (fwrite(buf, 1, r, out) != r) {
                fclose(in); fclose(out);
                if (err) snprintf(err, err_size, "Write failed for %s", mods[i].filename);
                free(buf);
                free(mods);
                rm_rf(dst_dir);
                return false;
            }
            copied += r;
            if (prog) prog->downloaded = (double)copied;
            if (prog && prog->cancel) {
                fclose(in); fclose(out);
                free(buf);
                free(mods);
                rm_rf(dst_dir);
                if (err) snprintf(err, err_size, "Cancelled");
                return false;
            }
        }
        fclose(in);
        fclose(out);
    }
    free(buf);
    free(mods);
    return true;
}

int MgrClearDefaultPack(char *err, size_t err_size) {
    char dir[384];
    snprintf(dir, sizeof(dir), "%s/Mods", CELESTE_DIR);
    DIR *d = opendir(dir);
    if (!d) {
        if (err) snprintf(err, err_size, "Cannot open Mods folder");
        return -1;
    }
    int removed = 0;
    struct dirent *e;
    while ((e = readdir(d)) != NULL) {
        const char *fn = e->d_name;
        if (is_system_mod_entry(fn)) continue;
        if (!ends_with_ci(fn, ".zip") && !ends_with_ci(fn, ".zip.disabled")) continue;
        char full[512];
        snprintf(full, sizeof(full), "%s/%s", dir, fn);
        if (remove(full) == 0) removed++;
    }
    closedir(d);
    return removed;
}

static void trim_val(char *s) {
    while (*s == ' ' || *s == '\t' || *s == '"' || *s == '\'') memmove(s, s + 1, strlen(s));
    size_t len = strlen(s);
    while (len > 0 && (s[len - 1] == ' ' || s[len - 1] == '\t' || s[len - 1] == '\r' || s[len - 1] == '\n' || s[len - 1] == '"' || s[len - 1] == '\'')) {
        s[--len] = 0;
    }
}

bool MgrReadZipYaml(const char *zip_path, char *mod_name, size_t name_sz,
                    char *version, size_t ver_sz,
                    char deps[][64], int max_deps, int *dep_count) {
    if (mod_name) mod_name[0] = 0;
    if (version) version[0] = 0;
    if (dep_count) *dep_count = 0;

    unzFile uf = unzOpen(zip_path);
    if (!uf) return false;

    bool found = (unzLocateFile(uf, "everest.yaml", 2) == UNZ_OK) ||
                 (unzLocateFile(uf, "everest.yml", 2) == UNZ_OK);
    if (!found || unzOpenCurrentFile(uf) != UNZ_OK) {
        unzClose(uf);
        return false;
    }
    char buf[16384];
    int r = unzReadCurrentFile(uf, buf, sizeof(buf) - 1);
    unzCloseCurrentFile(uf);
    unzClose(uf);
    if (r <= 0) return false;
    buf[r] = 0;

    bool in_deps = false;
    bool got_top_name = false;
    char *save = NULL;
    for (char *line = strtok_r(buf, "\n", &save); line; line = strtok_r(NULL, "\n", &save)) {
        // Strip UTF-8 BOM
        if ((unsigned char)line[0] == 0xEF && (unsigned char)line[1] == 0xBB && (unsigned char)line[2] == 0xBF) line += 3;
        char *hash = strchr(line, '#');
        if (hash) *hash = 0;
        int indent = 0;
        while (line[indent] == ' ' || line[indent] == '\t') indent++;
        char *p = line + indent;
        if (!*p || *p == '\r') continue;

        if (strncmp(p, "Dependencies:", 13) == 0) {
            in_deps = true;
            continue;
        }
        if (strncmp(p, "OptionalDependencies:", 21) == 0) {
            in_deps = false;
            continue;
        }
        if (p[0] == '-' && (p[1] == ' ' || p[1] == '\t')) {
            char *q = p + 2;
            while (*q == ' ' || *q == '\t') q++;
            if (strncmp(q, "Name:", 5) == 0) {
                char val[128];
                snprintf(val, sizeof(val), "%s", q + 5);
                trim_val(val);
                if (!in_deps && !got_top_name) {
                    if (mod_name) snprintf(mod_name, name_sz, "%s", val);
                    got_top_name = true;
                } else if (in_deps && deps && dep_count && *dep_count < max_deps) {
                    if (strcmp(val, "Everest") && strcmp(val, "EverestCore") && strcmp(val, "Celeste")) {
                        snprintf(deps[(*dep_count)++], 64, "%s", val);
                    }
                }
            }
            continue;
        }
        if (indent <= 2 && strncmp(p, "Name:", 5) == 0 && !got_top_name) {
            char val[128];
            snprintf(val, sizeof(val), "%s", p + 5);
            trim_val(val);
            if (mod_name) snprintf(mod_name, name_sz, "%s", val);
            got_top_name = true;
        } else if (indent <= 2 && strncmp(p, "Version:", 8) == 0 && version && !version[0]) {
            char val[64];
            snprintf(val, sizeof(val), "%s", p + 8);
            trim_val(val);
            snprintf(version, ver_sz, "%s", val);
        } else if (in_deps && indent >= 2 && strncmp(p, "Name:", 5) == 0 && deps && dep_count && *dep_count < max_deps) {
            char val[128];
            snprintf(val, sizeof(val), "%s", p + 5);
            trim_val(val);
            if (strcmp(val, "Everest") && strcmp(val, "EverestCore") && strcmp(val, "Celeste")) {
                snprintf(deps[(*dep_count)++], 64, "%s", val);
            }
        }
    }
    return got_top_name;
}

static int cmp_mods(const void *a, const void *b) {
    return strcasecmp(((const MgrMod *)a)->filename, ((const MgrMod *)b)->filename);
}

int MgrScanMods(const MgrPack *pack, MgrMod *out, int max_mods) {
    if (!pack || pack->is_vanilla || !pack->dir[0]) return 0;
    DIR *d = opendir(pack->dir);
    if (!d) return 0;
    int n = 0;
    struct dirent *e;
    while ((e = readdir(d)) != NULL && n < max_mods) {
        const char *fn = e->d_name;
        if (fn[0] == '.' || !strcmp(fn, "Cache") || !strcmp(fn, "000-CelesteNX.zip") || !strcmp(fn, "SwitchPilot.zip")) continue;
        bool disabled = ends_with_ci(fn, ".zip.disabled");
        if (!disabled && !ends_with_ci(fn, ".zip")) continue;
        MgrMod *m = &out[n++];
        memset(m, 0, sizeof(*m));
        snprintf(m->filename, sizeof(m->filename), "%s", fn);
        snprintf(m->path, sizeof(m->path), "%s/%s", pack->dir, fn);
        m->disabled = disabled;
        struct stat st;
        if (stat(m->path, &st) == 0) m->size_bytes = (uint64_t)st.st_size;
    }
    closedir(d);
    qsort(out, (size_t)n, sizeof(out[0]), cmp_mods);
    return n;
}

bool MgrToggleMod(MgrMod *mod) {
    char next[400];
    if (mod->disabled) {
        size_t len = strlen(mod->path);
        if (len <= 9) return false;
        snprintf(next, sizeof(next), "%.*s", (int)(len - 9), mod->path);
    } else {
        snprintf(next, sizeof(next), "%s.disabled", mod->path);
    }
    if (rename(mod->path, next) != 0) return false;
    snprintf(mod->path, sizeof(mod->path), "%s", next);
    const char *slash = strrchr(next, '/');
    snprintf(mod->filename, sizeof(mod->filename), "%s", slash ? slash + 1 : next);
    mod->disabled = !mod->disabled;
    return true;
}

bool MgrDeleteMod(const MgrMod *mod) {
    return remove(mod->path) == 0;
}

void MgrFormatBytes(uint64_t bytes, char *out, size_t size) {
    if (bytes >= (1ULL << 30)) snprintf(out, size, "%.2f GB", (double)bytes / (double)(1ULL << 30));
    else if (bytes >= (1ULL << 20)) snprintf(out, size, "%.1f MB", (double)bytes / (double)(1ULL << 20));
    else if (bytes >= (1ULL << 10)) snprintf(out, size, "%.0f KB", (double)bytes / (double)(1ULL << 10));
    else snprintf(out, size, "%llu B", (unsigned long long)bytes);
}
