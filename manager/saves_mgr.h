#pragma once
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
#include <switch.h>

#define CELESTE_SWITCH_TID 0x01002B30028F6000ULL
#define SAVES_MAX_BACKUPS  64
#define SAVES_MAX_USERS    8

typedef struct {
    int slot;              // 0, 1, 2
    bool exists;
    char player_name[64];
    int strawberries;
    int deaths;
    uint64_t time_ticks;   // 100ns ticks
    int mod_save_count;
} SaveSlotInfo;

typedef struct {
    AccountUid uid;
    char user_name[40];
    bool has_celeste_save;
    SaveSlotInfo slots[3];
} SwitchUserInfo;

typedef struct {
    char name[96];         // folder name under SavesBackup/
    int orig_slot;         // 0, 1, 2 (or -1)
    char summary[128];
} SaveBackup;

void SavesFormatTime(uint64_t ticks, char *out, size_t size);
void SavesScanNX(SaveSlotInfo slots[3]);
bool SavesBackupSlot(int slot, char *out_name, size_t out_size, char *err, size_t err_size);
int  SavesListBackups(SaveBackup *out, int max_count);
bool SavesRestoreBackup(const char *backup_name, int dst_slot, char *err, size_t err_size);
bool SavesCopySlot(int src_slot, int dst_slot, char *err, size_t err_size);
bool SavesMoveSlot(int src_slot, int dst_slot, char *err, size_t err_size);
bool SavesDeleteSlot(int slot, char *err, size_t err_size);

// Official Nintendo Switch Celeste save data (auto-backups before any write, always commits via fsdevCommitDevice).
int  SavesScanSwitchUsers(SwitchUserInfo *out, int max_users);
bool SavesBackupSwitchSlot(AccountUid uid, int slot, char *out_name, size_t out_size, char *err, size_t err_size);
bool SavesImportFromSwitchSlot(AccountUid uid, int sw_slot, int nx_slot, bool move_src, char *err, size_t err_size);
bool SavesExportToSwitchSlot(int nx_slot, AccountUid uid, int sw_slot, bool move_src, char *err, size_t err_size);
bool SavesCopyOrMoveSwitchSlot(AccountUid uid, int src_slot, int dst_slot, bool move_src, char *err, size_t err_size);
bool SavesDeleteSwitchSlot(AccountUid uid, int slot, char *err, size_t err_size);
bool SavesRestoreBackupToSwitch(const char *backup_name, AccountUid uid, int dst_slot, char *err, size_t err_size);
