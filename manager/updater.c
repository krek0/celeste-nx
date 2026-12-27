#include "updater.h"
#include "packs_mgr.h"
#include <jansson.h>
#include <minizip/unzip.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>

#define DEFAULT_REPO "krek0/celeste-nx"
#define BACKUP_DIR CELESTE_SYS_DIR "/backup"
#define MANAGER_NRO "sdmc:/switch/celeste-nx-manager/celeste-nx-manager.nro"

static void mkdir_p(const char *dir) {
    char tmp[512];
    snprintf(tmp, sizeof(tmp), "%s", dir);
    for (char *p = tmp + 1; *p; p++) {
        if (*p == '/') {
            *p = 0;
            mkdir(tmp, 0777);
            *p = '/';
        }
    }
    mkdir(tmp, 0777);
}

static bool copy_file(const char *src, const char *dst) {
    FILE *in = fopen(src, "rb");
    if (!in) return false;
    FILE *out = fopen(dst, "wb");
    if (!out) { fclose(in); return false; }
    char *buf = (char *)malloc(65536);
    if (!buf) { fclose(in); fclose(out); return false; }
    size_t n;
    while ((n = fread(buf, 1, 65536, in)) > 0) {
        if (fwrite(buf, 1, n, out) != n) { free(buf); fclose(in); fclose(out); return false; }
    }
    free(buf);
    fclose(in);
    fclose(out);
    return true;
}

// Preserves the ASET trailer (icon + NACP) from old_nro onto new_nro.
static bool preserve_nro_assets(const char *old_nro, const char *new_nro) {
    FILE *fo = fopen(old_nro, "rb");
    if (!fo) return true;
    unsigned char hdr[0x20];
    if (fread(hdr, 1, sizeof(hdr), fo) != sizeof(hdr) || memcmp(hdr + 0x10, "NRO0", 4) != 0) {
        fclose(fo);
        return true;
    }
    uint32_t old_size = (uint32_t)hdr[0x18] | ((uint32_t)hdr[0x19] << 8) | ((uint32_t)hdr[0x1a] << 16) | ((uint32_t)hdr[0x1b] << 24);
    fseek(fo, 0, SEEK_END);
    long total = ftell(fo);
    if (total <= (long)old_size + 4) { fclose(fo); return true; }
    fseek(fo, (long)old_size, SEEK_SET);
    char magic[4];
    if (fread(magic, 1, 4, fo) != 4 || memcmp(magic, "ASET", 4) != 0) { fclose(fo); return true; }
    size_t aset_len = (size_t)(total - (long)old_size);
    unsigned char *aset = (unsigned char *)malloc(aset_len);
    if (!aset) { fclose(fo); return false; }
    fseek(fo, (long)old_size, SEEK_SET);
    if (fread(aset, 1, aset_len, fo) != aset_len) { free(aset); fclose(fo); return false; }
    fclose(fo);

    FILE *fn = fopen(new_nro, "r+b");
    if (!fn) { free(aset); return false; }
    if (fread(hdr, 1, sizeof(hdr), fn) != sizeof(hdr) || memcmp(hdr + 0x10, "NRO0", 4) != 0) {
        free(aset); fclose(fn); return false;
    }
    uint32_t new_size = (uint32_t)hdr[0x18] | ((uint32_t)hdr[0x19] << 8) | ((uint32_t)hdr[0x1a] << 16) | ((uint32_t)hdr[0x1b] << 24);
    fseek(fn, (long)new_size, SEEK_SET);
    bool ok = fwrite(aset, 1, aset_len, fn) == aset_len;
    fclose(fn);
    free(aset);
    return ok;
}

void UpdaterGetInstalledVersion(char *out, size_t size) {
    FILE *f = fopen(CELESTE_SYS_DIR "/version.txt", "r");
    if (!f) f = fopen(CELESTE_DIR "/version.txt", "r");
    if (f) {
        if (fgets(out, (int)size, f)) {
            out[strcspn(out, "\r\n")] = 0;
            fclose(f);
            if (out[0]) return;
        } else {
            fclose(f);
        }
    }
    snprintf(out, size, "local");
}

void UpdaterGetRepo(char *out, size_t size) {
    FILE *f = fopen(CELESTE_SYS_DIR "/update-repo.txt", "r");
    if (!f) f = fopen(CELESTE_DIR "/update-repo.txt", "r");
    if (f) {
        if (fgets(out, (int)size, f)) {
            out[strcspn(out, "\r\n")] = 0;
            fclose(f);
            if (out[0]) return;
        } else {
            fclose(f);
        }
    }
    snprintf(out, size, "%s", DEFAULT_REPO);
}

bool UpdaterSetRepo(const char *repo) {
    if (!repo || !repo[0]) return false;
    mkdir(CELESTE_SYS_DIR, 0777);
    FILE *f = fopen(CELESTE_SYS_DIR "/update-repo.txt", "w");
    if (!f) return false;
    fprintf(f, "%s\n", repo);
    fclose(f);
    return true;
}

bool UpdaterHasBackup(void) {
    struct stat st;
    return stat(BACKUP_DIR "/celeste-nx.nro", &st) == 0;
}

bool UpdaterCheckLatest(ReleaseInfo *out, char *err, size_t err_size) {
    memset(out, 0, sizeof(*out));
    char repo[128], url[256];
    UpdaterGetRepo(repo, sizeof(repo));
    snprintf(url, sizeof(url), "https://api.github.com/repos/%s/releases/latest", repo);

    char *buf = NULL;
    size_t len = 0;
    if (!NetGet(url, &buf, &len, err, err_size)) return false;

    json_error_t jerr;
    json_t *root = json_loads(buf, 0, &jerr);
    free(buf);
    if (!root || !json_is_object(root)) {
        if (root) json_decref(root);
        if (err) snprintf(err, err_size, "Invalid GitHub release JSON");
        return false;
    }

    json_t *v;
    if ((v = json_object_get(root, "tag_name")) && json_is_string(v)) snprintf(out->tag, sizeof(out->tag), "%s", json_string_value(v));
    if ((v = json_object_get(root, "name")) && json_is_string(v)) snprintf(out->title, sizeof(out->title), "%s", json_string_value(v));
    if ((v = json_object_get(root, "body")) && json_is_string(v)) snprintf(out->notes, sizeof(out->notes), "%s", json_string_value(v));

    json_t *assets = json_object_get(root, "assets");
    if (json_is_array(assets)) {
        size_t n = json_array_size(assets);
        for (size_t i = 0; i < n; i++) {
            json_t *a = json_array_get(assets, i);
            const char *aname = json_string_value(json_object_get(a, "name"));
            const char *aurl = json_string_value(json_object_get(a, "browser_download_url"));
            if (!aname || !aurl) continue;
            if (strstr(aname, "switch") && strstr(aname, ".zip")) {
                snprintf(out->asset_name, sizeof(out->asset_name), "%s", aname);
                snprintf(out->asset_url, sizeof(out->asset_url), "%s", aurl);
                out->has_asset = true;
                break;
            }
        }
    }
    json_decref(root);
    return out->tag[0] != 0;
}

bool UpdaterApplyRelease(const ReleaseInfo *rel, NetProgress *prog, char *err, size_t err_size) {
    if (!rel || !rel->has_asset) {
        if (err) snprintf(err, err_size, "Release has no Switch update archive");
        return false;
    }
    mkdir(CELESTE_SYS_DIR, 0777);
    mkdir(CELESTE_SYS_DIR "/tmp", 0777);
    mkdir(BACKUP_DIR, 0777);

    const char *zip_path = CELESTE_SYS_DIR "/tmp/update.zip";
    if (prog) snprintf(prog->status, sizeof(prog->status), "Downloading %s...", rel->asset_name);
    if (!NetDownload(rel->asset_url, zip_path, prog, err, err_size)) return false;

    // Backup critical files before touching anything
    if (prog) snprintf(prog->status, sizeof(prog->status), "Backing up current version...");
    copy_file(CELESTE_NRO, BACKUP_DIR "/celeste-nx.nro");
    copy_file(MANAGER_NRO, BACKUP_DIR "/celeste-nx-manager.nro");
    if (!copy_file(CELESTE_SYS_DIR "/000-CelesteNX.zip", BACKUP_DIR "/000-CelesteNX.zip"))
        copy_file(CELESTE_DIR "/Mods/000-CelesteNX.zip", BACKUP_DIR "/000-CelesteNX.zip");
    copy_file(CELESTE_DIR "/Celeste.dll", BACKUP_DIR "/Celeste.dll");
    if (!copy_file(CELESTE_SYS_DIR "/MMHOOK_Celeste.dll", BACKUP_DIR "/MMHOOK_Celeste.dll"))
        copy_file(CELESTE_DIR "/MMHOOK_Celeste.dll", BACKUP_DIR "/MMHOOK_Celeste.dll");
    if (!copy_file(CELESTE_SYS_DIR "/FNA.dll", BACKUP_DIR "/FNA.dll"))
        copy_file(CELESTE_DIR "/FNA.dll", BACKUP_DIR "/FNA.dll");

    char prev_everest[64] = "";
    {
        FILE *ef = fopen(CELESTE_SYS_DIR "/everest-version.txt", "r");
        if (!ef) ef = fopen(CELESTE_DIR "/everest-version.txt", "r");
        if (ef) {
            if (fgets(prev_everest, sizeof(prev_everest), ef)) prev_everest[strcspn(prev_everest, "\r\n")] = 0;
            fclose(ef);
        }
    }
    bool has_installer = false;

    unzFile uf = unzOpen(zip_path);
    if (!uf) {
        if (err) snprintf(err, err_size, "Corrupted update zip");
        return false;
    }
    if (unzGoToFirstFile(uf) == UNZ_OK) {
        do {
            char name[256];
            unz_file_info info;
            if (unzGetCurrentFileInfo(uf, &info, name, sizeof(name), NULL, 0, NULL, 0) != UNZ_OK) break;
            if (name[0] == '/' || strstr(name, "..")) continue;
            size_t nl = strlen(name);
            if (nl == 0 || name[nl - 1] == '/') continue;

            // Never touch Saves, Profiles, orig, lib/ (FMOD), Content/
            if (strncmp(name, "Saves/", 6) == 0 || strncmp(name, "Profiles/", 9) == 0 ||
                strncmp(name, "Packs/", 6) == 0 || strncmp(name, "orig/", 5) == 0 ||
                strncmp(name, "system/orig/", 12) == 0 || strncmp(name, "lib/", 4) == 0 ||
                strncmp(name, "system/lib/", 11) == 0 || strncmp(name, "Content/", 8) == 0) continue;

            if (strncmp(name, "system/update-installer/", 24) == 0 || strncmp(name, "update-installer/", 17) == 0) has_installer = true;

            char dst[512];
            bool is_nro = (strcmp(name, "celeste-nx.nro") == 0 || strcmp(name, "celeste-pc.nro") == 0);
            bool is_mgr_nro = (strcmp(name, "celeste-nx-manager.nro") == 0);
            if (is_nro) snprintf(dst, sizeof(dst), "%s/tmp/celeste-nx.new.nro", CELESTE_SYS_DIR);
            else if (is_mgr_nro) snprintf(dst, sizeof(dst), "%s/tmp/celeste-nx-manager.new.nro", CELESTE_SYS_DIR);
            else snprintf(dst, sizeof(dst), "%s/%s", CELESTE_DIR, name);

            // Ensure nested parent directories exist
            char *slash = strrchr(dst, '/');
            if (slash) { *slash = 0; mkdir_p(dst); *slash = '/'; }

            if (prog) snprintf(prog->status, sizeof(prog->status), "Extracting %s...", name);
            if (unzOpenCurrentFile(uf) == UNZ_OK) {
                FILE *out = fopen(dst, "wb");
                char *buf = out ? (char *)malloc(65536) : NULL;
                if (out && buf) {
                    int r;
                    while ((r = unzReadCurrentFile(uf, buf, 65536)) > 0) fwrite(buf, 1, (size_t)r, out);
                }
                free(buf);
                if (out) fclose(out);
                unzCloseCurrentFile(uf);
            }
            if (is_nro) {
                preserve_nro_assets(BACKUP_DIR "/celeste-nx.nro", dst);
                remove(CELESTE_NRO);
                rename(dst, CELESTE_NRO);
            } else if (is_mgr_nro) {
                preserve_nro_assets(BACKUP_DIR "/celeste-nx-manager.nro", dst);
                remove(MANAGER_NRO);
                rename(dst, MANAGER_NRO);
            }
        } while (unzGoToNextFile(uf) == UNZ_OK);
    }
    unzClose(uf);
    remove(zip_path);
    // Clean up legacy Mods/000-CelesteNX.zip when system/000-CelesteNX.zip is installed
    {
        struct stat st;
        if (stat(CELESTE_SYS_DIR "/000-CelesteNX.zip", &st) == 0)
            remove(CELESTE_DIR "/Mods/000-CelesteNX.zip");
    }

    char new_everest[64] = "";
    {
        FILE *ef = fopen(CELESTE_SYS_DIR "/everest-version.txt", "r");
        if (!ef) ef = fopen(CELESTE_DIR "/everest-version.txt", "r");
        if (ef) {
            if (fgets(new_everest, sizeof(new_everest), ef)) new_everest[strcspn(new_everest, "\r\n")] = 0;
            fclose(ef);
        }
    }
    struct stat ost;
    bool has_orig = (stat(CELESTE_SYS_DIR "/orig/Celeste.exe", &ost) == 0 || stat(CELESTE_DIR "/orig/Celeste.exe", &ost) == 0);
    if (has_installer && has_orig &&
        (!prev_everest[0] || !new_everest[0] || strcmp(prev_everest, new_everest) != 0)) {
        FILE *ff = fopen(CELESTE_SYS_DIR "/update-everest.flag", "w");
        if (ff) { fprintf(ff, "1\n"); fclose(ff); }
    }

    FILE *vf = fopen(CELESTE_SYS_DIR "/version.txt", "w");
    if (vf) { fprintf(vf, "%s\n", rel->tag); fclose(vf); }
    remove(CELESTE_DIR "/version.txt");
    return true;
}

bool UpdaterRollback(char *err, size_t err_size) {
    if (!UpdaterHasBackup()) {
        if (err) snprintf(err, err_size, "No backup found");
        return false;
    }
    if (!copy_file(BACKUP_DIR "/celeste-nx.nro", CELESTE_NRO)) {
        if (err) snprintf(err, err_size, "Failed to restore celeste-nx.nro");
        return false;
    }
    copy_file(BACKUP_DIR "/celeste-nx-manager.nro", MANAGER_NRO);
    copy_file(BACKUP_DIR "/000-CelesteNX.zip", CELESTE_SYS_DIR "/000-CelesteNX.zip");
    copy_file(BACKUP_DIR "/Celeste.dll", CELESTE_DIR "/Celeste.dll");
    copy_file(BACKUP_DIR "/MMHOOK_Celeste.dll", CELESTE_SYS_DIR "/MMHOOK_Celeste.dll");
    copy_file(BACKUP_DIR "/FNA.dll", CELESTE_SYS_DIR "/FNA.dll");
    remove(CELESTE_SYS_DIR "/update-everest.flag");
    return true;
}
