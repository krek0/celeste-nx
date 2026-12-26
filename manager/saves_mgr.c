#include "saves_mgr.h"
#include "packs_mgr.h"
#include <ctype.h>
#include <dirent.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <time.h>
#include <unistd.h>

#define SAVES_DIR        CELESTE_DIR "/Saves"
#define SAVES_BACKUP_DIR CELESTE_DIR "/SavesBackup"

static bool copy_file_raw(const char *src, const char *dst) {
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

static bool extract_xml_tag(const char *xml, const char *tag, char *out, size_t out_size) {
    char open_t[64], close_t[64];
    snprintf(open_t, sizeof(open_t), "<%s>", tag);
    snprintf(close_t, sizeof(close_t), "</%s>", tag);
    const char *p = strstr(xml, open_t);
    if (!p) return false;
    p += strlen(open_t);
    const char *q = strstr(p, close_t);
    if (!q || q < p) return false;
    size_t len = (size_t)(q - p);
    if (len >= out_size) len = out_size - 1;
    memcpy(out, p, len);
    out[len] = 0;
    return true;
}

static bool parse_save_xml(const char *path, char *name, size_t name_sz, int *berries, int *deaths, uint64_t *ticks) {
    FILE *f = fopen(path, "rb");
    if (!f) return false;
    char buf[4096];
    size_t n = fread(buf, 1, sizeof(buf) - 1, f);
    fclose(f);
    buf[n] = 0;

    if (!extract_xml_tag(buf, "Name", name, name_sz)) snprintf(name, name_sz, "Madeline");
    char tmp[64];
    *berries = extract_xml_tag(buf, "TotalStrawberries", tmp, sizeof(tmp)) ? atoi(tmp) : 0;
    *deaths = extract_xml_tag(buf, "TotalDeaths", tmp, sizeof(tmp)) ? atoi(tmp) : 0;
    *ticks = extract_xml_tag(buf, "Time", tmp, sizeof(tmp)) ? strtoull(tmp, NULL, 10) : 0;
    return true;
}

void SavesFormatTime(uint64_t ticks, char *out, size_t size) {
    uint64_t secs = ticks / 10000000ULL;
    uint64_t hrs = secs / 3600ULL;
    uint64_t mins = (secs % 3600ULL) / 60ULL;
    snprintf(out, size, "%lluh %02llum", (unsigned long long)hrs, (unsigned long long)mins);
}

static void make_backup_name(const char *prefix, int slot, char *out, size_t out_size) {
    time_t now = time(NULL);
    struct tm *tmv = localtime(&now);
    if (tmv) {
        snprintf(out, out_size, "%s%d_%04d%02d%02d_%02d%02d%02d",
                 prefix, slot + 1, tmv->tm_year + 1900, tmv->tm_mon + 1, tmv->tm_mday,
                 tmv->tm_hour, tmv->tm_min, tmv->tm_sec);
    } else {
        snprintf(out, out_size, "%s%d_%lld", prefix, slot + 1, (long long)now);
    }
}

static int count_mod_saves(int slot) {
    DIR *d = opendir(SAVES_DIR);
    if (!d) return 0;
    char pref[16];
    snprintf(pref, sizeof(pref), "%d-modsave-", slot);
    size_t plen = strlen(pref);
    int cnt = 0;
    struct dirent *e;
    while ((e = readdir(d)) != NULL) {
        if (strncmp(e->d_name, pref, plen) == 0) cnt++;
    }
    closedir(d);
    return cnt;
}

void SavesScanNX(SaveSlotInfo slots[3]) {
    for (int i = 0; i < 3; i++) {
        memset(&slots[i], 0, sizeof(slots[i]));
        slots[i].slot = i;
        char path[384];
        snprintf(path, sizeof(path), "%s/%d.celeste", SAVES_DIR, i);
        if (parse_save_xml(path, slots[i].player_name, sizeof(slots[i].player_name),
                           &slots[i].strawberries, &slots[i].deaths, &slots[i].time_ticks)) {
            slots[i].exists = true;
            slots[i].mod_save_count = count_mod_saves(i);
        }
    }
}

bool SavesBackupSlot(int slot, char *out_name, size_t out_size, char *err, size_t err_size) {
    if (slot < 0 || slot > 2) return false;
    char main_src[384];
    snprintf(main_src, sizeof(main_src), "%s/%d.celeste", SAVES_DIR, slot);
    struct stat st;
    if (stat(main_src, &st) != 0) {
        if (err) snprintf(err, err_size, "Slot %d is empty", slot + 1);
        return false;
    }
    mkdir(SAVES_BACKUP_DIR, 0777);
    char bname[96], bdir[384], main_dst[420];
    make_backup_name("nx_slot", slot, bname, sizeof(bname));
    snprintf(bdir, sizeof(bdir), "%s/%s", SAVES_BACKUP_DIR, bname);
    mkdir(bdir, 0777);
    snprintf(main_dst, sizeof(main_dst), "%s/%d.celeste", bdir, slot);
    if (!copy_file_raw(main_src, main_dst)) {
        if (err) snprintf(err, err_size, "Failed to copy save file");
        return false;
    }
    DIR *d = opendir(SAVES_DIR);
    if (d) {
        char pref[8];
        snprintf(pref, sizeof(pref), "%d-", slot);
        struct dirent *e;
        while ((e = readdir(d)) != NULL) {
            if (strncmp(e->d_name, pref, 2) != 0) continue;
            char s[420], dst[480];
            snprintf(s, sizeof(s), "%s/%s", SAVES_DIR, e->d_name);
            snprintf(dst, sizeof(dst), "%s/%s", bdir, e->d_name);
            copy_file_raw(s, dst);
        }
        closedir(d);
    }
    if (out_name) snprintf(out_name, out_size, "%s", bname);
    return true;
}

static int cmp_backups_desc(const void *a, const void *b) {
    return strcmp(((const SaveBackup *)b)->name, ((const SaveBackup *)a)->name);
}

int SavesListBackups(SaveBackup *out, int max_count) {
    DIR *d = opendir(SAVES_BACKUP_DIR);
    if (!d) return 0;
    int n = 0;
    struct dirent *e;
    while ((e = readdir(d)) != NULL && n < max_count) {
        if (e->d_name[0] == '.') continue;
        char bdir[384];
        snprintf(bdir, sizeof(bdir), "%s/%s", SAVES_BACKUP_DIR, e->d_name);
        struct stat st;
        if (stat(bdir, &st) != 0 || !S_ISDIR(st.st_mode)) continue;
        SaveBackup *b = &out[n];
        memset(b, 0, sizeof(*b));
        snprintf(b->name, sizeof(b->name), "%s", e->d_name);
        b->orig_slot = -1;
        for (int s = 0; s < 3; s++) {
            char sp[420], pname[64];
            int berries = 0, deaths = 0;
            uint64_t ticks = 0;
            snprintf(sp, sizeof(sp), "%s/%d.celeste", bdir, s);
            if (parse_save_xml(sp, pname, sizeof(pname), &berries, &deaths, &ticks)) {
                b->orig_slot = s;
                char tbuf[32];
                SavesFormatTime(ticks, tbuf, sizeof(tbuf));
                snprintf(b->summary, sizeof(b->summary), "%s | %d b | %d d | %s", pname, berries, deaths, tbuf);
                break;
            }
        }
        if (b->orig_slot >= 0) n++;
    }
    closedir(d);
    qsort(out, (size_t)n, sizeof(out[0]), cmp_backups_desc);
    return n;
}

bool SavesDeleteSlot(int slot, char *err, size_t err_size) {
    if (slot < 0 || slot > 2) {
        if (err) snprintf(err, err_size, "Invalid slot");
        return false;
    }
    char main_p[384];
    snprintf(main_p, sizeof(main_p), "%s/%d.celeste", SAVES_DIR, slot);
    remove(main_p);
    DIR *d = opendir(SAVES_DIR);
    if (d) {
        char pref[8];
        snprintf(pref, sizeof(pref), "%d-", slot);
        struct dirent *e;
        while ((e = readdir(d)) != NULL) {
            if (strncmp(e->d_name, pref, 2) != 0) continue;
            char p[420];
            snprintf(p, sizeof(p), "%s/%s", SAVES_DIR, e->d_name);
            remove(p);
        }
        closedir(d);
    }
    return true;
}

static int find_backup_slot(const char *bdir) {
    for (int s = 0; s < 3; s++) {
        char sp[420];
        struct stat st;
        snprintf(sp, sizeof(sp), "%s/%d.celeste", bdir, s);
        if (stat(sp, &st) == 0) return s;
    }
    return -1;
}

bool SavesRestoreBackup(const char *backup_name, int dst_slot, char *err, size_t err_size) {
    if (!backup_name || !backup_name[0] || dst_slot < 0 || dst_slot > 2) return false;
    char bdir[384];
    snprintf(bdir, sizeof(bdir), "%s/%s", SAVES_BACKUP_DIR, backup_name);
    int src_slot = find_backup_slot(bdir);
    if (src_slot < 0) {
        if (err) snprintf(err, err_size, "Backup contains no save file");
        return false;
    }
    mkdir(SAVES_DIR, 0777);
    SavesDeleteSlot(dst_slot, NULL, 0);
    char src[420], dst[420];
    snprintf(src, sizeof(src), "%s/%d.celeste", bdir, src_slot);
    snprintf(dst, sizeof(dst), "%s/%d.celeste", SAVES_DIR, dst_slot);
    if (!copy_file_raw(src, dst)) {
        if (err) snprintf(err, err_size, "Failed to restore save");
        return false;
    }
    DIR *d = opendir(bdir);
    if (d) {
        char pref[8];
        snprintf(pref, sizeof(pref), "%d-", src_slot);
        struct dirent *e;
        while ((e = readdir(d)) != NULL) {
            if (strncmp(e->d_name, pref, 2) != 0) continue;
            snprintf(src, sizeof(src), "%s/%s", bdir, e->d_name);
            snprintf(dst, sizeof(dst), "%s/%d-%s", SAVES_DIR, dst_slot, e->d_name + 2);
            copy_file_raw(src, dst);
        }
        closedir(d);
    }
    return true;
}

bool SavesCopySlot(int src_slot, int dst_slot, char *err, size_t err_size) {
    if (src_slot < 0 || src_slot > 2 || dst_slot < 0 || dst_slot > 2 || src_slot == dst_slot) {
        if (err) snprintf(err, err_size, "Invalid slot selection");
        return false;
    }
    char src[420], dst[420];
    snprintf(src, sizeof(src), "%s/%d.celeste", SAVES_DIR, src_slot);
    struct stat st;
    if (stat(src, &st) != 0) {
        if (err) snprintf(err, err_size, "Source slot is empty");
        return false;
    }
    mkdir(SAVES_DIR, 0777);
    SavesDeleteSlot(dst_slot, NULL, 0);
    snprintf(dst, sizeof(dst), "%s/%d.celeste", SAVES_DIR, dst_slot);
    if (!copy_file_raw(src, dst)) {
        if (err) snprintf(err, err_size, "Failed to copy save");
        return false;
    }
    DIR *d = opendir(SAVES_DIR);
    if (d) {
        char pref[8];
        snprintf(pref, sizeof(pref), "%d-", src_slot);
        struct dirent *e;
        while ((e = readdir(d)) != NULL) {
            if (strncmp(e->d_name, pref, 2) != 0) continue;
            snprintf(src, sizeof(src), "%s/%s", SAVES_DIR, e->d_name);
            snprintf(dst, sizeof(dst), "%s/%d-%s", SAVES_DIR, dst_slot, e->d_name + 2);
            copy_file_raw(src, dst);
        }
        closedir(d);
    }
    return true;
}

bool SavesMoveSlot(int src_slot, int dst_slot, char *err, size_t err_size) {
    if (!SavesCopySlot(src_slot, dst_slot, err, err_size)) return false;
    return SavesDeleteSlot(src_slot, err, err_size);
}

// Helper: backup an already-mounted swsave:/<slot>.celeste if it exists.
static bool backup_mounted_switch_slot(int slot, char *out_name, size_t out_size) {
    char src[64];
    snprintf(src, sizeof(src), "swsave:/%d.celeste", slot);
    struct stat st;
    if (stat(src, &st) != 0) return false;
    mkdir(SAVES_BACKUP_DIR, 0777);
    char bname[96], bdir[384], dst[420];
    make_backup_name("switch_slot", slot, bname, sizeof(bname));
    snprintf(bdir, sizeof(bdir), "%s/%s", SAVES_BACKUP_DIR, bname);
    mkdir(bdir, 0777);
    snprintf(dst, sizeof(dst), "%s/%d.celeste", bdir, slot);
    bool ok = copy_file_raw(src, dst);
    if (ok && out_name) snprintf(out_name, out_size, "%s", bname);
    return ok;
}

int SavesScanSwitchUsers(SwitchUserInfo *out, int max_users) {
    if (R_FAILED(accountInitialize(AccountServiceType_Application))) return 0;
    AccountUid uids[SAVES_MAX_USERS];
    s32 total = 0;
    int count = 0;
    if (R_SUCCEEDED(accountListAllUsers(uids, SAVES_MAX_USERS, &total)) && total > 0) {
        for (s32 u = 0; u < total && count < max_users; u++) {
            SwitchUserInfo *info = &out[count];
            memset(info, 0, sizeof(*info));
            info->uid = uids[u];
            snprintf(info->user_name, sizeof(info->user_name), "User %d", (int)u + 1);
            AccountProfile prof;
            if (R_SUCCEEDED(accountGetProfile(&prof, uids[u]))) {
                AccountProfileBase base;
                if (R_SUCCEEDED(accountProfileGet(&prof, NULL, &base)) && base.nickname[0]) {
                    snprintf(info->user_name, sizeof(info->user_name), "%.32s", base.nickname);
                }
                accountProfileClose(&prof);
            }
            for (int s = 0; s < 3; s++) info->slots[s].slot = s;
            if (R_SUCCEEDED(fsdevMountSaveDataReadOnly("swsave", CELESTE_SWITCH_TID, uids[u]))) {
                info->has_celeste_save = true;
                for (int s = 0; s < 3; s++) {
                    char path[64];
                    snprintf(path, sizeof(path), "swsave:/%d.celeste", s);
                    if (parse_save_xml(path, info->slots[s].player_name, sizeof(info->slots[s].player_name),
                                       &info->slots[s].strawberries, &info->slots[s].deaths, &info->slots[s].time_ticks)) {
                        info->slots[s].exists = true;
                    }
                }
                fsdevUnmountDevice("swsave");
            }
            count++;
        }
    }
    accountExit();
    return count;
}

bool SavesBackupSwitchSlot(AccountUid uid, int slot, char *out_name, size_t out_size, char *err, size_t err_size) {
    if (slot < 0 || slot > 2) return false;
    if (R_FAILED(fsdevMountSaveDataReadOnly("swsave", CELESTE_SWITCH_TID, uid))) {
        if (err) snprintf(err, err_size, "Could not mount Switch Celeste save");
        return false;
    }
    bool ok = backup_mounted_switch_slot(slot, out_name, out_size);
    fsdevUnmountDevice("swsave");
    if (!ok && err) snprintf(err, err_size, "Switch Slot %d is empty or unreadable", slot + 1);
    return ok;
}

bool SavesImportFromSwitchSlot(AccountUid uid, int sw_slot, int nx_slot, bool move_src, char *err, size_t err_size) {
    if (sw_slot < 0 || sw_slot > 2 || nx_slot < 0 || nx_slot > 2) return false;
    Result r = move_src
        ? fsdevMountSaveData("swsave", CELESTE_SWITCH_TID, uid)
        : fsdevMountSaveDataReadOnly("swsave", CELESTE_SWITCH_TID, uid);
    if (R_FAILED(r)) {
        if (err) snprintf(err, err_size, "Could not mount Switch Celeste save");
        return false;
    }
    mkdir(SAVES_DIR, 0777);
    char src[64], dst[384];
    snprintf(src, sizeof(src), "swsave:/%d.celeste", sw_slot);
    snprintf(dst, sizeof(dst), "%s/%d.celeste", SAVES_DIR, nx_slot);
    bool ok = copy_file_raw(src, dst);
    if (ok && move_src) {
        backup_mounted_switch_slot(sw_slot, NULL, 0);
        remove(src);
        if (R_FAILED(fsdevCommitDevice("swsave"))) {
            ok = false;
            if (err) snprintf(err, err_size, "Failed to commit Switch save");
        }
    }
    fsdevUnmountDevice("swsave");
    if (!ok && err && !err[0]) snprintf(err, err_size, "Failed to copy Switch save");
    return ok;
}

bool SavesExportToSwitchSlot(int nx_slot, AccountUid uid, int sw_slot, bool move_src, char *err, size_t err_size) {
    if (nx_slot < 0 || nx_slot > 2 || sw_slot < 0 || sw_slot > 2) return false;
    char src[384];
    snprintf(src, sizeof(src), "%s/%d.celeste", SAVES_DIR, nx_slot);
    struct stat st;
    if (stat(src, &st) != 0) {
        if (err) snprintf(err, err_size, "Celeste NX Slot %d is empty", nx_slot + 1);
        return false;
    }
    if (R_FAILED(fsdevMountSaveData("swsave", CELESTE_SWITCH_TID, uid))) {
        if (err) snprintf(err, err_size, "Could not mount Switch Celeste save (launch official Celeste once first)");
        return false;
    }
    // Auto-backup existing Switch slot before overwriting
    backup_mounted_switch_slot(sw_slot, NULL, 0);
    char dst[64];
    snprintf(dst, sizeof(dst), "swsave:/%d.celeste", sw_slot);
    bool ok = copy_file_raw(src, dst);
    if (ok && R_FAILED(fsdevCommitDevice("swsave"))) {
        ok = false;
        if (err) snprintf(err, err_size, "Failed to commit Switch save");
    }
    fsdevUnmountDevice("swsave");
    if (!ok) {
        if (err && !err[0]) snprintf(err, err_size, "Failed to write Switch save");
        return false;
    }
    if (move_src) SavesDeleteSlot(nx_slot, NULL, 0);
    return true;
}

bool SavesCopyOrMoveSwitchSlot(AccountUid uid, int src_slot, int dst_slot, bool move_src, char *err, size_t err_size) {
    if (src_slot < 0 || src_slot > 2 || dst_slot < 0 || dst_slot > 2 || src_slot == dst_slot) {
        if (err) snprintf(err, err_size, "Invalid slot selection");
        return false;
    }
    if (R_FAILED(fsdevMountSaveData("swsave", CELESTE_SWITCH_TID, uid))) {
        if (err) snprintf(err, err_size, "Could not mount Switch Celeste save");
        return false;
    }
    char src[64], dst[64];
    snprintf(src, sizeof(src), "swsave:/%d.celeste", src_slot);
    snprintf(dst, sizeof(dst), "swsave:/%d.celeste", dst_slot);
    struct stat st;
    if (stat(src, &st) != 0) {
        fsdevUnmountDevice("swsave");
        if (err) snprintf(err, err_size, "Source Switch slot is empty");
        return false;
    }
    backup_mounted_switch_slot(dst_slot, NULL, 0);
    bool ok = copy_file_raw(src, dst);
    if (ok && move_src) remove(src);
    if (ok && R_FAILED(fsdevCommitDevice("swsave"))) {
        ok = false;
        if (err) snprintf(err, err_size, "Failed to commit Switch save");
    }
    fsdevUnmountDevice("swsave");
    if (!ok && err && !err[0]) snprintf(err, err_size, "Failed to write Switch save");
    return ok;
}

bool SavesDeleteSwitchSlot(AccountUid uid, int slot, char *err, size_t err_size) {
    if (slot < 0 || slot > 2) return false;
    if (R_FAILED(fsdevMountSaveData("swsave", CELESTE_SWITCH_TID, uid))) {
        if (err) snprintf(err, err_size, "Could not mount Switch Celeste save");
        return false;
    }
    backup_mounted_switch_slot(slot, NULL, 0);
    char p[64];
    snprintf(p, sizeof(p), "swsave:/%d.celeste", slot);
    remove(p);
    bool ok = R_SUCCEEDED(fsdevCommitDevice("swsave"));
    fsdevUnmountDevice("swsave");
    if (!ok && err) snprintf(err, err_size, "Failed to commit Switch save deletion");
    return ok;
}

bool SavesRestoreBackupToSwitch(const char *backup_name, AccountUid uid, int dst_slot, char *err, size_t err_size) {
    if (!backup_name || !backup_name[0] || dst_slot < 0 || dst_slot > 2) return false;
    char bdir[384];
    snprintf(bdir, sizeof(bdir), "%s/%s", SAVES_BACKUP_DIR, backup_name);
    int src_slot = find_backup_slot(bdir);
    if (src_slot < 0) {
        if (err) snprintf(err, err_size, "Backup contains no save file");
        return false;
    }
    if (R_FAILED(fsdevMountSaveData("swsave", CELESTE_SWITCH_TID, uid))) {
        if (err) snprintf(err, err_size, "Could not mount Switch Celeste save");
        return false;
    }
    backup_mounted_switch_slot(dst_slot, NULL, 0);
    char src[420], dst[64];
    snprintf(src, sizeof(src), "%s/%d.celeste", bdir, src_slot);
    snprintf(dst, sizeof(dst), "swsave:/%d.celeste", dst_slot);
    bool ok = copy_file_raw(src, dst);
    if (ok && R_FAILED(fsdevCommitDevice("swsave"))) {
        ok = false;
        if (err) snprintf(err, err_size, "Failed to commit Switch save");
    }
    fsdevUnmountDevice("swsave");
    if (!ok && err && !err[0]) snprintf(err, err_size, "Failed to restore backup to Switch");
    return ok;
}
