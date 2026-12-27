#include "browser.h"
#include "net.h"
#include "packs_mgr.h"
#include "saves_mgr.h"
#include "ui.h"
#include "updater.h"

#include <SDL2/SDL.h>
#include <SDL2/SDL_image.h>
#include <SDL2/SDL_ttf.h>
#include <ctype.h>
#include <pthread.h>
#include <stdbool.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <switch.h>
#include <time.h>

// Async background job
typedef enum {
    JOB_NONE = 0,
    JOB_FETCH_BROWSER,
    JOB_FETCH_SS,
    JOB_INSTALL_MOD,
    JOB_INSTALL_MOD_MULTI,
    JOB_DUPLICATE_PACK,
    JOB_CHECK_MOD_UPDATES,
    JOB_APPLY_MOD_UPDATES,
    JOB_CHECK_RELEASE,
    JOB_APPLY_RELEASE
} JobKind;

typedef struct {
    JobKind kind;
    volatile bool running;
    volatile bool done;
    bool silent;
    bool ok;
    char err[256];
    char result_msg[256];
    NetProgress prog;

    BrowseKind b_kind;
    BrowseSort b_sort;
    int b_page;
    bool b_append;
    char b_query[128];
    BrowseMod *b_out;
    int b_max;
    int b_count;

    char ss_url[256];
    char ss_path[256];

    BrowseMod inst_mod;
    char inst_dir[384];
    char inst_dirs[MGR_MAX_PACKS][384];
    int inst_dir_count;
    char inst_pack_name[96];
    bool inst_is_new_pack;
    int inst_deps;

    MgrPack dup_src;
    char dup_name[96];

    MgrPack upd_pack;
    ModUpdate *upd_list;
    int upd_count;

    ReleaseInfo rel_info;
} AsyncJob;

static AsyncJob job;
static pthread_t job_thread;

static void *job_worker(void *unused) {
    (void)unused;
    job.ok = false;
    job.err[0] = 0;
    job.result_msg[0] = 0;

    if (job.kind == JOB_FETCH_BROWSER) {
        snprintf(job.prog.status, sizeof(job.prog.status), job.b_append ? "Loading more mods..." : "Loading mods from maddie480.ovh...");
        int n = BrowserFetch(job.b_kind, job.b_sort, job.b_page, job.b_query, job.b_out, job.b_max, job.err, sizeof(job.err));
        if (n >= 0) { job.b_count = n; job.ok = true; }
    } else if (job.kind == JOB_FETCH_SS) {
        if (NetDownload(job.ss_url, job.ss_path, &job.prog, job.err, sizeof(job.err))) job.ok = true;
    } else if (job.kind == JOB_INSTALL_MOD) {
        if (BrowserInstallMod(&job.inst_mod, job.inst_dir, &job.prog, &job.inst_deps, job.err, sizeof(job.err))) {
            job.ok = true;
            snprintf(job.result_msg, sizeof(job.result_msg), "Installed %s (+%d dependencies)", job.inst_mod.name, job.inst_deps);
        }
    } else if (job.kind == JOB_INSTALL_MOD_MULTI) {
        const char *ptrs[MGR_MAX_PACKS];
        for (int i = 0; i < job.inst_dir_count && i < MGR_MAX_PACKS; i++) ptrs[i] = job.inst_dirs[i];
        if (BrowserInstallModMulti(&job.inst_mod, ptrs, job.inst_dir_count, &job.prog, &job.inst_deps, job.err, sizeof(job.err))) {
            job.ok = true;
            snprintf(job.result_msg, sizeof(job.result_msg), "Installed %s into %d profile(s) (+%d deps)", job.inst_mod.name, job.inst_dir_count, job.inst_deps);
        }
    } else if (job.kind == JOB_DUPLICATE_PACK) {
        if (MgrDuplicatePack(&job.dup_src, job.dup_name, &job.prog, job.err, sizeof(job.err))) {
            job.ok = true;
            snprintf(job.result_msg, sizeof(job.result_msg), "Duplicated %s to %s", job.dup_src.name, job.dup_name);
        }
    } else if (job.kind == JOB_CHECK_MOD_UPDATES) {
        int n = BrowserCheckPackUpdates(&job.upd_pack, job.upd_list, 128, &job.prog, job.err, sizeof(job.err));
        if (n >= 0) {
            job.upd_count = n;
            job.ok = true;
            if (n == 0) snprintf(job.result_msg, sizeof(job.result_msg), "All mods in %s are up to date.", job.upd_pack.name);
            else snprintf(job.result_msg, sizeof(job.result_msg), "%d mod update(s) available in %s.", n, job.upd_pack.name);
        }
    } else if (job.kind == JOB_APPLY_MOD_UPDATES) {
        if (BrowserApplyUpdates(job.upd_list, job.upd_count, &job.prog, job.err, sizeof(job.err))) {
            job.ok = true;
            snprintf(job.result_msg, sizeof(job.result_msg), "Updated %d mod(s).", job.upd_count);
            job.upd_count = 0;
        }
    } else if (job.kind == JOB_CHECK_RELEASE) {
        snprintf(job.prog.status, sizeof(job.prog.status), "Checking GitHub Releases...");
        if (UpdaterCheckLatest(&job.rel_info, job.err, sizeof(job.err))) {
            job.ok = true;
            snprintf(job.result_msg, sizeof(job.result_msg), "Latest release: %s", job.rel_info.tag);
        }
    } else if (job.kind == JOB_APPLY_RELEASE) {
        if (UpdaterApplyRelease(&job.rel_info, &job.prog, job.err, sizeof(job.err))) {
            job.ok = true;
            snprintf(job.result_msg, sizeof(job.result_msg), "Updated Celeste NX to %s!", job.rel_info.tag);
        }
    }

    job.running = false;
    job.done = true;
    return NULL;
}

static void start_job_ex(JobKind kind, bool silent) {
    if (job.running) {
        job.prog.cancel = true;
        pthread_join(job_thread, NULL);
        job.running = false;
        job.done = false;
    }
    job.kind = kind;
    job.silent = silent;
    job.running = true;
    job.done = false;
    job.ok = false;
    job.prog.cancel = false;
    job.prog.downloaded = 0;
    job.prog.total = 0;
    pthread_attr_t attr;
    pthread_attr_init(&attr);
    pthread_attr_setstacksize(&attr, 512 * 1024);
    pthread_create(&job_thread, &attr, job_worker, NULL);
    pthread_attr_destroy(&attr);
}
static void start_job(JobKind kind) { start_job_ex(kind, false); }

// Generic selectable popup menu
typedef enum {
    POP_NONE = 0,
    POP_PACK_ACTIONS,
    POP_MOD_ACTIONS,
    POP_BROWSER_INSTALL,
    POP_DUPLICATE_PACK,
    POP_MULTI_PACK,
    POP_SORT,
    POP_MORE_CATS,
    POP_ASK_SWITCH,
    POP_CONFIRM_DELETE_PACK,
    POP_CONFIRM_CLEAR_DEFAULT,
    POP_CONFIRM_MOD_UPDATES,
    POP_CONFIRM_RELEASE,
    POP_SAVE_ACTIONS,
    POP_SAVE_OVERWRITE_CONFIRM,
    POP_SAVE_DELETE_CONFIRM,
    POP_SAVE_BACKUP_LIST,
    POP_UPDATED_RESTART,
    POP_MESSAGE
} PopKind;

static PopKind pop_kind = POP_NONE;
static char pop_title[128], pop_body[256], pop_target[96];
static const char *pop_opts[10];
static int pop_opt_count, pop_cursor;

static void open_popup(PopKind kind, const char *title, const char *body, const char **opts, int count) {
    pop_kind = kind;
    snprintf(pop_title, sizeof(pop_title), "%s", title ? title : "");
    snprintf(pop_body, sizeof(pop_body), "%s", body ? body : "");
    pop_opt_count = count > 10 ? 10 : count;
    for (int i = 0; i < pop_opt_count; i++) pop_opts[i] = opts[i];
    pop_cursor = 0;
}

static void show_message(const char *title, const char *body) {
    static const char *ok_opt[1] = { "OK" };
    open_popup(POP_MESSAGE, title, body, ok_opt, 1);
}

// Sidebar: 0=Play, 1=Your Mod Profiles, 2=Mod Browser, 3=Saves, 4=Updates, 5=Settings
typedef enum { SIDE_PLAY = 0, SIDE_PACKS = 1, SIDE_BROWSER = 2, SIDE_SAVES = 3, SIDE_UPDATES = 4, SIDE_SETTINGS = 5, SIDE_COUNT = 6 } SideItem;
static bool focus_side = false;
static int side_cursor = SIDE_PACKS;
static SideItem active_page = SIDE_PACKS;
static int settings_cursor = 0;

// Saves page state (2-column: col 0 = Celeste NX, col 1 = Official Switch; row 0..2 = Slot 1..3, row 3 = Restore Backup)
typedef enum { SAVE_PICK_NONE = 0, SAVE_PICK_COPY, SAVE_PICK_MOVE, SAVE_PICK_RESTORE } SavePickMode;
static SaveSlotInfo nx_slots[3];
static SaveBackup save_backups[SAVES_MAX_BACKUPS];
static int save_backup_count;
static SwitchUserInfo sw_users[SAVES_MAX_USERS];
static int sw_user_count;
static int sw_user_idx;
static int saves_col = 0;       // 0=NX, 1=Switch
static int saves_row = 0;       // 0..2=slots, 3=restore backup
static int save_action_col = 0; // source col (0=NX, 1=Switch)
static int save_action_slot = 0;
static int save_src_user = 0;   // source Switch user idx (when source is Switch)
static SavePickMode save_pick_mode = SAVE_PICK_NONE;
static int save_dst_col = 0;
static int save_dst_slot = 0;
static int save_selected_bak = 0;

static void refresh_saves(void) {
    SavesScanNX(nx_slots);
    save_backup_count = SavesListBackups(save_backups, SAVES_MAX_BACKUPS);
    sw_user_count = SavesScanSwitchUsers(sw_users, SAVES_MAX_USERS);
    if (sw_user_idx >= sw_user_count) sw_user_idx = 0;
    if (sw_user_count > 0 && !sw_users[sw_user_idx].has_celeste_save) {
        for (int i = 0; i < sw_user_count; i++) {
            if (sw_users[i].has_celeste_save) { sw_user_idx = i; break; }
        }
    }
}

static void execute_save_transfer(void) {
    char err[128] = "";
    bool ok = false;
    const char *verb = "Done";
    if (save_pick_mode == SAVE_PICK_RESTORE) {
        verb = "Restored";
        if (save_dst_col == 0) {
            ok = SavesRestoreBackup(save_backups[save_selected_bak].name, save_dst_slot, err, sizeof(err));
        } else if (sw_user_count > 0 && sw_users[sw_user_idx].has_celeste_save) {
            ok = SavesRestoreBackupToSwitch(save_backups[save_selected_bak].name, sw_users[sw_user_idx].uid, save_dst_slot, err, sizeof(err));
        } else {
            snprintf(err, sizeof(err), "Official Switch save not available.");
        }
    } else {
        bool do_move = (save_pick_mode == SAVE_PICK_MOVE);
        verb = do_move ? "Moved" : "Copied";
        if (save_action_col == 0 && save_dst_col == 0) {
            ok = do_move ? SavesMoveSlot(save_action_slot, save_dst_slot, err, sizeof(err))
                         : SavesCopySlot(save_action_slot, save_dst_slot, err, sizeof(err));
        } else if (save_action_col == 0 && save_dst_col == 1) {
            if (sw_user_count > 0 && sw_users[sw_user_idx].has_celeste_save)
                ok = SavesExportToSwitchSlot(save_action_slot, sw_users[sw_user_idx].uid, save_dst_slot, do_move, err, sizeof(err));
            else
                snprintf(err, sizeof(err), "Launch official Switch Celeste once first.");
        } else if (save_action_col == 1 && save_dst_col == 0) {
            ok = SavesImportFromSwitchSlot(sw_users[save_src_user].uid, save_action_slot, save_dst_slot, do_move, err, sizeof(err));
        } else {
            if (save_src_user == sw_user_idx) {
                ok = SavesCopyOrMoveSwitchSlot(sw_users[sw_user_idx].uid, save_action_slot, save_dst_slot, do_move, err, sizeof(err));
            } else {
                // Cross-user Switch transfer via temp backup
                char bname[96] = "";
                if (SavesBackupSwitchSlot(sw_users[save_src_user].uid, save_action_slot, bname, sizeof(bname), err, sizeof(err)) &&
                    SavesRestoreBackupToSwitch(bname, sw_users[sw_user_idx].uid, save_dst_slot, err, sizeof(err))) {
                    ok = true;
                    if (do_move) SavesDeleteSwitchSlot(sw_users[save_src_user].uid, save_action_slot, err, sizeof(err));
                }
            }
        }
    }
    save_pick_mode = SAVE_PICK_NONE;
    if (ok) {
        refresh_saves();
        char msg[160];
        snprintf(msg, sizeof(msg), "%s to %s Slot %d.", verb,
                 save_dst_col == 1 ? "Official Switch" : "Celeste NX", save_dst_slot + 1);
        show_message("Done", msg);
    } else {
        show_message("Operation Failed", err[0] ? err : "Failed.");
    }
}

static void pick_save_destination(int dst_col, int dst_slot) {
    if (save_pick_mode != SAVE_PICK_RESTORE && dst_col == save_action_col && dst_slot == save_action_slot &&
        (dst_col == 0 || sw_user_idx == save_src_user)) {
        save_pick_mode = SAVE_PICK_NONE;
        return;
    }
    if (dst_col == 1 && (sw_user_count <= 0 || !sw_users[sw_user_idx].has_celeste_save)) {
        show_message("Switch Save Unavailable", "Launch official Nintendo Switch Celeste once first.");
        return;
    }
    save_dst_col = dst_col;
    save_dst_slot = dst_slot;
    const SaveSlotInfo *existing = (dst_col == 0) ? &nx_slots[dst_slot] : &sw_users[sw_user_idx].slots[dst_slot];
    if (existing->exists) {
        static const char *ov_opts[2] = { "Overwrite", "Cancel" };
        char body[200];
        snprintf(body, sizeof(body), "Overwrite %s Slot %d (%s, %d berries)?%s",
                 dst_col == 1 ? "Official Switch" : "Celeste NX",
                 dst_slot + 1, existing->player_name, existing->strawberries,
                 dst_col == 1 ? " (Auto-backed up first)" : "");
        open_popup(POP_SAVE_OVERWRITE_CONFIRM, "Confirm Overwrite", body, ov_opts, 2);
    } else {
        execute_save_transfer();
    }
}

static MgrPack packs[MGR_MAX_PACKS];
static int pack_count;
static char active_pack[96] = "Default";
static int pack_cursor, pack_scroll;

static bool inside_pack;
static MgrPack opened_pack;
static MgrMod *pack_mods;
static int pack_mod_count, mod_cursor, mod_scroll;

static bool browser_filter_focus;
static int browser_filter_cursor;
static BrowseKind browse_kind = BROWSE_MAPS;
static BrowseSort browse_sort = SORT_DOWNLOADS;
static int browse_page = 1;
static bool browse_has_more = true;
static char browse_query[128] = "";
static BrowseMod browse_mods[BROWSER_PAGE_MAX];
static int browse_count, browse_cursor, browse_scroll;
static bool browse_loaded;

// Mod Details view state
static bool showing_detail;
static BrowseMod detail_mod;
static int detail_ss_idx;
static int detail_scroll, detail_total_h;
static int detail_btn;   // 0=Install, 1=Close
static int detail_focus; // 0=buttons (left col), 1=description (right col)
static SDL_Texture *detail_tex;
static int detail_tex_w, detail_tex_h;
static bool detail_ss_loading;

// Background startup release check (never blocks UI, silent when offline)
static pthread_t bg_upd_thread;
static bool bg_upd_started = false, bg_upd_joined = false;
static volatile bool bg_upd_done = false, bg_upd_found = false;
static ReleaseInfo bg_rel;
static bool update_available = false;

static const char *strip_v(const char *s) { return (s && (s[0] == 'v' || s[0] == 'V')) ? s + 1 : s; }

static void *bg_upd_worker(void *arg) {
    (void)arg;
    char err[128] = "", cur[64] = "";
    UpdaterGetInstalledVersion(cur, sizeof(cur));
    ReleaseInfo rel;
    if (UpdaterCheckLatest(&rel, err, sizeof(err)) && rel.has_asset && rel.tag[0] &&
        strcasecmp(strip_v(cur), strip_v(rel.tag)) != 0) {
        bg_rel = rel;
        bg_upd_found = true;
    }
    bg_upd_done = true;
    return NULL;
}

// Multi-pack selector modal state
static int multi_indices[MGR_MAX_PACKS];
static bool multi_sel[MGR_MAX_PACKS];
static int multi_count, multi_cursor, multi_scroll;

static ModUpdate *mod_updates;
static int mod_update_count;
static ReleaseInfo latest_release;
static int upd_cursor;
static bool launch_game_on_exit;
static bool restart_manager_on_exit;
static bool running = true;

static void refresh_packs(void) {
    pack_count = MgrScanPacks(packs, MGR_MAX_PACKS, active_pack, sizeof(active_pack));
    if (pack_cursor > pack_count) pack_cursor = pack_count;
}

static const MgrPack *get_active_pack_obj(void) {
    for (int i = 0; i < pack_count; i++) if (packs[i].active) return &packs[i];
    return pack_count > 0 ? &packs[0] : NULL;
}

static const MgrPack *find_pack_by_name(const char *name) {
    if (!name || !*name) return NULL;
    for (int i = 0; i < pack_count; i++) {
        if (strcasecmp(packs[i].name, name) == 0) return &packs[i];
    }
    return NULL;
}

static void detail_clear_tex(void) {
    if (detail_tex) { SDL_DestroyTexture(detail_tex); detail_tex = NULL; }
    detail_tex_w = detail_tex_h = 0;
}

static void detail_fetch_ss(void) {
    if (bg_upd_started && !bg_upd_joined) pthread_detach(bg_upd_thread);
    detail_clear_tex();
    if (!showing_detail || detail_mod.screenshot_count <= 0) {
        detail_ss_loading = false;
        return;
    }
    if (detail_ss_idx < 0 || detail_ss_idx >= detail_mod.screenshot_count) detail_ss_idx = 0;
    detail_ss_loading = true;
    snprintf(job.ss_url, sizeof(job.ss_url), "%s", detail_mod.screenshots[detail_ss_idx]);
    snprintf(job.ss_path, sizeof(job.ss_path), "%s/tmp/ss_preview.img", CELESTE_DIR);
    start_job_ex(JOB_FETCH_SS, true);
}

static void open_mod_detail(const BrowseMod *m) {
    if (!m) return;
    showing_detail = true;
    detail_mod = *m;
    detail_ss_idx = 0;
    detail_scroll = 0;
    detail_total_h = 0;
    detail_btn = 0;
    detail_focus = 0;
    detail_fetch_ss();
}

static void close_mod_detail(void) {
    showing_detail = false;
    detail_ss_loading = false;
    if (bg_upd_started && !bg_upd_joined) pthread_detach(bg_upd_thread);
    detail_clear_tex();
}

static void open_multi_pack_picker(void) {
    multi_count = 0;
    for (int i = 0; i < pack_count && multi_count < MGR_MAX_PACKS; i++) {
        if (packs[i].is_vanilla) continue;
        multi_indices[multi_count] = i;
        multi_sel[multi_count] = packs[i].active;
        multi_count++;
    }
    if (multi_count == 0) {
        show_message("No Profiles", "Create a profile first or choose \"Install as new profile\".");
        return;
    }
    multi_cursor = 0;
    multi_scroll = 0;
    pop_kind = POP_MULTI_PACK;
}

static int multi_selected_count(void) {
    int c = 0;
    for (int i = 0; i < multi_count; i++) if (multi_sel[i]) c++;
    return c;
}

static void trigger_browser_fetch(bool append) {
    if (append) {
        if (!browse_has_more || browse_kind == BROWSE_SEARCH || browse_count >= BROWSER_PAGE_MAX) return;
        browse_page++;
        job.b_append = true;
        job.b_out = browse_mods + browse_count;
        job.b_max = BROWSER_PAGE_MAX - browse_count;
    } else {
        browse_page = 1;
        browse_has_more = (browse_kind != BROWSE_SEARCH);
        job.b_append = false;
        job.b_out = browse_mods;
        job.b_max = BROWSER_PAGE_MAX;
    }
    job.b_kind = browse_kind;
    job.b_sort = browse_sort;
    job.b_page = browse_page;
    snprintf(job.b_query, sizeof(job.b_query), "%s", browse_query);
    job.b_count = 0;
    start_job(JOB_FETCH_BROWSER);
}

static void toggle_theme(void) {
    light_theme = !light_theme;
    cfg_save();
}

static void toggle_music(void) {
    music_enabled = !music_enabled;
    if (audio_dev != 0) SDL_PauseAudioDevice(audio_dev, music_enabled ? 0 : 1);
    cfg_save();
}

static void open_pack_actions(const MgrPack *p) {
    static const char *opts_user[6] = { "Play this profile", "Set as active profile", "Manage mods inside", "Check mod updates", "Duplicate profile", "Delete profile" };
    static const char *opts_def[6]  = { "Play this profile", "Set as active profile", "Manage mods inside", "Check mod updates", "Duplicate profile", "Clear default mods" };
    static const char *opts_van[2]  = { "Play Vanilla (No Mods)", "Set Vanilla as active" };
    snprintf(pop_target, sizeof(pop_target), "%s", p->name);
    char info[128];
    if (p->is_vanilla) {
        open_popup(POP_PACK_ACTIONS, p->label, "Launch Celeste without any mods.", opts_van, 2);
    } else {
        char sz[32];
        MgrFormatBytes(p->total_bytes, sz, sizeof(sz));
        snprintf(info, sizeof(info), "%d mods  |  %s", p->mod_count, sz);
        if (p->is_default) open_popup(POP_PACK_ACTIONS, p->label, info, opts_def, 6);
        else open_popup(POP_PACK_ACTIONS, p->label, info, opts_user, 6);
    }
}

static void open_mod_actions(const MgrMod *m) {
    static const char *opts_on[3]  = { "Disable mod", "Delete mod", "Cancel" };
    static const char *opts_off[3] = { "Enable mod",  "Delete mod", "Cancel" };
    char sz[32], info[128];
    MgrFormatBytes(m->size_bytes, sz, sizeof(sz));
    snprintf(info, sizeof(info), "Size: %s   |   Status: %s", sz, m->disabled ? "Disabled" : "Enabled");
    open_popup(POP_MOD_ACTIONS, m->filename, info, m->disabled ? opts_off : opts_on, 3);
}

static void open_browser_install(const BrowseMod *m) {
    static char opt0[128];
    snprintf(opt0, sizeof(opt0), "Install in active profile (%s)", active_pack);
    const char *opts[4] = { opt0, "Install in selected profiles...", "Install as new profile", "Cancel" };
    char info[220];
    snprintf(info, sizeof(info), "Choose where to install %s", m->name);
    open_popup(POP_BROWSER_INSTALL, "Install Mod", info, opts, 4);
}

static void ask_switch_to_pack(const char *pack_name, const char *title) {
    static const char *opts[2] = { "Yes, switch to this profile", "No, keep current profile" };
    snprintf(pop_target, sizeof(pop_target), "%s", pack_name);
    char body[160];
    snprintf(body, sizeof(body), "Make \"%s\" your active mod profile?", pack_name);
    open_popup(POP_ASK_SWITCH, title, body, opts, 2);
}

static int side_btn_y(int i) {
    return 102 + i * 58;
}

static void render_ui(void) {
    const Theme *th = T();
    draw_rect_c(0, 0, WIN_W, WIN_H, th->bg);

    // Left Sidebar
    draw_rect_c(0, 0, SIDE_W, WIN_H, th->side);
    draw_rect_c(SIDE_W, 0, 2, WIN_H, th->side_line);
    draw_text(f_big, "Celeste NX", 24, 22, th->accent, SIDE_W - 36);
    draw_text(f_sml, "Manager", 24, 56, th->muted, SIDE_W - 36);

    const char *side_labels[SIDE_COUNT] = { "Play Celeste NX", "Your Mod Profiles", "Mod Browser", "Saves", "Updates", "Settings" };

    for (int i = 0; i < SIDE_COUNT; i++) {
        int sy = side_btn_y(i);
        int bh = 48;
        bool is_sel = focus_side && side_cursor == i;
        bool is_act = !focus_side && i >= SIDE_PACKS && i <= SIDE_SETTINGS && (int)active_page == i;
        if (i == SIDE_PLAY) {
            draw_rect_c(16, sy, SIDE_W - 32, bh, is_sel ? th->play_sel : th->play_bg);
            if (is_sel) draw_border_c(16, sy, SIDE_W - 32, bh, th->play_border);
            SDL_Color white = { 255, 255, 255, 255 };
            draw_text(f_med, side_labels[i], 32, sy + 11, white, SIDE_W - 56);
        } else {
            draw_rect_c(16, sy, SIDE_W - 32, bh, is_sel ? th->card_sel : (is_act ? th->card_sel : th->card));
            if (is_sel) draw_border_c(16, sy, SIDE_W - 32, bh, th->border_sel);
            else if (is_act) draw_rect_c(16, sy, 5, bh, th->border_sel);
            draw_text(f_med, side_labels[i], 30, sy + 11, (is_sel || is_act) ? th->accent : th->text, SIDE_W - 52);
            if (i == SIDE_UPDATES && update_available) {
                Uint32 phase = (SDL_GetTicks() / 40) % 40;
                int pulse = phase < 20 ? (int)phase : (40 - (int)phase);
                Uint8 alpha = (Uint8)(145 + pulse * 5);
                SDL_Color dot = { th->green.r, th->green.g, th->green.b, alpha };
                int dx = SIDE_W - 42, dy = sy + bh / 2;
                draw_rect_c(dx - 6, dy - 6, 12, 12, dot);
                draw_rect_c(dx - 3, dy - 3, 6, 6, th->accent);
            }
        }
    }

    // Active pack badge at bottom of sidebar
    draw_rect_c(16, WIN_H - 134, SIDE_W - 32, 76, th->card);
    draw_text(f_sml, "Active Profile:", 28, WIN_H - 124, th->muted, SIDE_W - 56);
    draw_text(f_med, active_pack, 28, WIN_H - 96, th->green, SIDE_W - 56);

    // Top-right system status (time + battery)
    u32 batt = 0;
    bool has_batt = R_SUCCEEDED(psmGetBatteryChargePercentage(&batt));
    time_t now = time(NULL);
    struct tm *tmv = localtime(&now);
    char sys_info[64] = "";
    if (tmv && has_batt) snprintf(sys_info, sizeof(sys_info), "%02d:%02d  |  %u%%", tmv->tm_hour, tmv->tm_min, batt);
    else if (tmv) snprintf(sys_info, sizeof(sys_info), "%02d:%02d", tmv->tm_hour, tmv->tm_min);
    if (sys_info[0]) draw_text_right(f_sml, sys_info, WIN_W - 24, 26, th->muted);

    // Content area
    if (active_page == SIDE_PACKS) {
        if (!inside_pack) {
            draw_text(f_big, "Your Mod Profiles", CONTENT_X, 20, th->accent, 420);
            int total_rows = pack_count + 1;
            enum { VISIBLE = 10, ROW_H = 59, Y0 = 76 };
            int shown_end = pack_scroll + VISIBLE < total_rows ? pack_scroll + VISIBLE : total_rows;
            char cnt[64];
            snprintf(cnt, sizeof(cnt), "%d-%d / %d", pack_scroll + 1, shown_end, total_rows);
            draw_text(f_sml, cnt, CONTENT_X + 320, 30, th->muted, 160);

            int list_w = CONTENT_W - 20;
            for (int r = pack_scroll; r < total_rows && r < pack_scroll + VISIBLE; r++) {
                int ry = Y0 + (r - pack_scroll) * ROW_H;
                bool sel = !focus_side && pack_cursor == r;
                if (r < pack_count) {
                    const MgrPack *p = &packs[r];
                    if (p->active) {
                        draw_rect_c(CONTENT_X, ry, list_w, ROW_H - 7, sel ? th->card_act_sel : th->card_act);
                        draw_border_c(CONTENT_X, ry, list_w, ROW_H - 7, sel ? th->border_sel : th->border_act);
                    } else {
                        draw_rect_c(CONTENT_X, ry, list_w, ROW_H - 7, sel ? th->card_sel : th->card);
                        if (sel) draw_border_c(CONTENT_X, ry, list_w, ROW_H - 7, th->border_sel);
                    }
                    draw_text(f_med, p->label, CONTENT_X + 20, ry + 13, sel ? th->accent : th->text, 500);
                    if (p->active) draw_text(f_sml, "ACTIVE", CONTENT_X + 535, ry + 17, th->green, 90);
                    if (!p->is_vanilla) {
                        char sz[32], info[96];
                        MgrFormatBytes(p->total_bytes, sz, sizeof(sz));
                        snprintf(info, sizeof(info), "%d mods  |  %s", p->mod_count, sz);
                        draw_text_right(f_sml, info, CONTENT_X + list_w - 20, ry + 17, th->muted);
                    }
                } else {
                    draw_rect_c(CONTENT_X, ry, list_w, ROW_H - 7, sel ? th->card_sel : th->card);
                    draw_border_c(CONTENT_X, ry, list_w, ROW_H - 7, sel ? th->border_sel : th->side_line);
                    draw_text(f_med, "+ Create New Profile", CONTENT_X + 20, ry + 13, sel ? th->accent : th->text, 400);
                }
            }
            draw_scrollbar(CONTENT_X + CONTENT_W - 10, Y0, VISIBLE * ROW_H - 7, pack_scroll, VISIBLE, total_rows);
        } else {
            char hdr[160];
            snprintf(hdr, sizeof(hdr), "%s (%d mods)", opened_pack.label, pack_mod_count);
            draw_text(f_big, hdr, CONTENT_X, 20, th->accent, 640);

            enum { VISIBLE = 10, ROW_H = 59, Y0 = 76 };
            int list_w = CONTENT_W - 20;
            if (pack_mod_count == 0) {
                draw_text(f_med, "This profile is empty. Open Mod Browser to install mods!", CONTENT_X + 16, 130, th->muted, list_w - 32);
            }
            for (int i = mod_scroll; i < pack_mod_count && i < mod_scroll + VISIBLE; i++) {
                int ry = Y0 + (i - mod_scroll) * ROW_H;
                bool sel = !focus_side && mod_cursor == i;
                draw_rect_c(CONTENT_X, ry, list_w, ROW_H - 7, sel ? th->card_sel : th->card);
                if (sel) draw_border_c(CONTENT_X, ry, list_w, ROW_H - 7, th->border_sel);
                SDL_Color tc = pack_mods[i].disabled ? th->muted : (sel ? th->accent : th->text);
                draw_text(f_med, pack_mods[i].filename, CONTENT_X + 20, ry + 13, tc, list_w - 200);
                char sz[32], status[64];
                MgrFormatBytes(pack_mods[i].size_bytes, sz, sizeof(sz));
                snprintf(status, sizeof(status), "%s  %s", pack_mods[i].disabled ? "OFF" : "ON", sz);
                draw_text_right(f_sml, status, CONTENT_X + list_w - 20, ry + 17, pack_mods[i].disabled ? th->red : th->green);
            }
            draw_scrollbar(CONTENT_X + CONTENT_W - 10, Y0, VISIBLE * ROW_H - 7, mod_scroll, VISIBLE, pack_mod_count);
        }
    } else if (active_page == SIDE_BROWSER) {
        if (showing_detail) {
            draw_text(f_big, detail_mod.name, CONTENT_X, 18, th->accent, CONTENT_W - 160);
            char stats[220], sz[24];
            MgrFormatBytes(detail_mod.total_size, sz, sizeof(sz));
            snprintf(stats, sizeof(stats), "by %s  |  %s  |  %d dl  |  %d likes  |  %s",
                     detail_mod.author, detail_mod.category[0] ? detail_mod.category : "Mod",
                     detail_mod.downloads, detail_mod.likes, sz);
            draw_text(f_sml, stats, CONTENT_X, 58, th->muted, CONTENT_W - 20);

            // Left: screenshot box
            int sx = CONTENT_X, sy = 94, sw = 430, sh = 260;
            draw_rect_c(sx, sy, sw, sh, th->card);
            draw_border_c(sx, sy, sw, sh, th->side_line);
            if (detail_tex && detail_tex_w > 0 && detail_tex_h > 0) {
                float rw = (float)(sw - 8) / (float)detail_tex_w;
                float rh = (float)(sh - 8) / (float)detail_tex_h;
                float sc = rw < rh ? rw : rh;
                int dw = (int)(detail_tex_w * sc), dh = (int)(detail_tex_h * sc);
                SDL_Rect dst = { sx + (sw - dw) / 2, sy + (sh - dh) / 2, dw, dh };
                SDL_RenderCopy(ren, detail_tex, NULL, &dst);
            } else {
                const char *msg = detail_ss_loading ? "Loading screenshot..." : "No screenshot available";
                draw_text(f_sml, msg, sx + 110, sy + sh / 2 - 10, th->muted, sw - 40);
            }
            if (detail_mod.screenshot_count > 1) {
                char scnt[48];
                snprintf(scnt, sizeof(scnt), "(L/R) Screenshot %d / %d", detail_ss_idx + 1, detail_mod.screenshot_count);
                draw_text(f_sml, scnt, sx + 6, sy + sh + 8, th->muted, sw - 12);
            }

            // Bottom-left action buttons stacked vertically: Install Mod & Close
            int by = 414;
            bool b0 = (!focus_side && detail_focus == 0 && detail_btn == 0);
            draw_rect_c(sx, by, sw, 52, b0 ? th->play_sel : th->play_bg);
            if (b0) draw_border_c(sx, by, sw, 52, th->play_border);
            SDL_Color white = { 255, 255, 255, 255 };
            draw_text(f_med, "Install Mod", sx + 145, by + 13, white, 220);

            bool b1 = (!focus_side && detail_focus == 0 && detail_btn == 1);
            draw_rect_c(sx, by + 66, sw, 52, b1 ? th->card_sel : th->card);
            if (b1) draw_border_c(sx, by + 66, sw, 52, th->border_sel);
            draw_text(f_med, "Close", sx + 178, by + 79, b1 ? th->accent : th->text, 160);

            // Right: scrollable description box (gold border when focused)
            int dx = CONTENT_X + 450, dy = 94, dw = CONTENT_W - 450, dh = 566;
            bool desc_foc = (!focus_side && detail_focus == 1);
            draw_rect_c(dx, dy, dw, dh, th->card);
            draw_border_c(dx, dy, dw, dh, desc_foc ? th->border_sel : th->side_line);
            draw_text(f_sml, desc_foc ? "Description (Up/Down: Scroll, Left: Back)" : "Description (Right: Focus & Scroll)", dx + 16, dy + 10, th->accent, dw - 32);
            draw_text_wrapped(f_sml, detail_mod.full_desc, dx + 16, dy + 38, dw - 40, dh - 50, detail_scroll, th->text, &detail_total_h);
            int max_sc = detail_total_h - (dh - 50);
            if (max_sc > 0) draw_scrollbar(dx + dw - 12, dy + 38, dh - 50, detail_scroll, dh - 50, detail_total_h);
        } else {
            draw_text(f_big, "Mod Browser", CONTENT_X, 18, th->accent, 320);
            char pg[96];
            if (browse_kind == BROWSE_SEARCH) snprintf(pg, sizeof(pg), "\"%s\" (%d)", browse_query, browse_count);
            else snprintf(pg, sizeof(pg), "%d mods loaded", browse_count);
            draw_text(f_sml, pg, CONTENT_X + 260, 28, th->muted, 280);

            static const char *sort_labels[SORT_COUNT] = { "Sort: Downloads", "Sort: Likes", "Sort: Views", "Sort: Latest" };
            const char *more_lbl = (browse_kind >= BROWSE_HELPERS && browse_kind <= BROWSE_WIPS) ? "More*" : "More...";
            const char *flabels[7] = { "Maps", "All", "Skins", "Mechanics", more_lbl, "Search", sort_labels[browse_sort] };
            int fx = CONTENT_X;
            int fw[7] = { 82, 64, 82, 124, 96, 98, 208 };
            for (int i = 0; i < 7; i++) {
                bool is_cur = !focus_side && browser_filter_focus && browser_filter_cursor == i;
                bool is_on = (i < 4 && (int)browse_kind == i) ||
                             (i == 4 && browse_kind >= BROWSE_HELPERS && browse_kind <= BROWSE_WIPS) ||
                             (i == 5 && browse_kind == BROWSE_SEARCH);
                draw_rect_c(fx, 64, fw[i], 38, (is_cur || is_on) ? th->card_sel : th->card);
                if (is_cur) draw_border_c(fx, 64, fw[i], 38, th->border_sel);
                else if (is_on) draw_rect_c(fx, 99, fw[i], 3, th->border_sel);
                draw_text(f_sml, flabels[i], fx + 10, 73, (is_cur || is_on) ? th->accent : th->text, fw[i] - 14);
                fx += fw[i] + 8;
            }

            enum { VISIBLE = 8, ROW_H = 69, Y0 = 114 };
            int list_w = CONTENT_W - 20;
            if (browse_count == 0 && browse_loaded) {
                draw_text(f_med, "No mods found. Select Search above to try another query.", CONTENT_X + 16, 180, th->muted, list_w - 32);
            }
            for (int i = browse_scroll; i < browse_count && i < browse_scroll + VISIBLE; i++) {
                int ry = Y0 + (i - browse_scroll) * ROW_H;
                bool sel = !focus_side && !browser_filter_focus && browse_cursor == i;
                draw_rect_c(CONTENT_X, ry, list_w, ROW_H - 7, sel ? th->card_sel : th->card);
                if (sel) draw_border_c(CONTENT_X, ry, list_w, ROW_H - 7, th->border_sel);
                draw_text(f_med, browse_mods[i].name, CONTENT_X + 18, ry + 7, sel ? th->accent : th->text, list_w - 220);
                char sub[220];
                snprintf(sub, sizeof(sub), "by %s  |  %s  |  %s", browse_mods[i].author, browse_mods[i].category, browse_mods[i].desc);
                draw_text(f_sml, sub, CONTENT_X + 18, ry + 36, th->muted, list_w - 36);
                char meta[64], sz[24];
                if (browse_mods[i].total_size > 0) {
                    MgrFormatBytes(browse_mods[i].total_size, sz, sizeof(sz));
                    snprintf(meta, sizeof(meta), "%d dl | %s", browse_mods[i].downloads, sz);
                } else {
                    snprintf(meta, sizeof(meta), "%d dl", browse_mods[i].downloads);
                }
                draw_text_right(f_sml, meta, CONTENT_X + list_w - 16, ry + 11, th->green);
            }
            draw_scrollbar(CONTENT_X + CONTENT_W - 10, Y0, VISIBLE * ROW_H - 7, browse_scroll, VISIBLE, browse_count);
        }
    } else if (active_page == SIDE_SAVES) {
        draw_text(f_big, "Saves Manager", CONTENT_X, 20, th->accent, 420);
        if (save_pick_mode != SAVE_PICK_NONE) {
            char banner[180];
            if (save_pick_mode == SAVE_PICK_RESTORE) {
                snprintf(banner, sizeof(banner), "RESTORE %s: Select destination slot and press (A), or (B) to cancel",
                         save_backups[save_selected_bak].name);
            } else {
                snprintf(banner, sizeof(banner), "%s %s Slot %d: Select destination slot and press (A), or (B) to cancel",
                         save_pick_mode == SAVE_PICK_MOVE ? "MOVE" : "COPY",
                         save_action_col == 1 ? "Switch" : "Celeste NX", save_action_slot + 1);
            }
            draw_rect_c(CONTENT_X, 58, CONTENT_W, 30, th->card_act);
            draw_border_c(CONTENT_X, 58, CONTENT_W, 30, th->green);
            draw_text(f_sml, banner, CONTENT_X + 12, 63, th->green, CONTENT_W - 24);
        } else {
            draw_text(f_sml, "Copy, move, backup or restore saves between Celeste NX and Official Switch Celeste.", CONTENT_X, 62, th->muted, CONTENT_W);
        }

        int col_gap = 20;
        int col_w = (CONTENT_W - col_gap) / 2;
        int lx = CONTENT_X, rx = CONTENT_X + col_w + col_gap;

        draw_text(f_med, "Celeste NX (Mods)", lx, 98, th->accent, col_w);
        char sw_hdr[96];
        if (sw_user_count > 0) {
            if (sw_user_count > 1)
                snprintf(sw_hdr, sizeof(sw_hdr), "Official Switch: %s [X]", sw_users[sw_user_idx].user_name);
            else
                snprintf(sw_hdr, sizeof(sw_hdr), "Official Switch: %s", sw_users[sw_user_idx].user_name);
        } else {
            snprintf(sw_hdr, sizeof(sw_hdr), "Official Switch (No user)");
        }
        draw_text(f_med, sw_hdr, rx, 98, th->green, col_w);

        for (int i = 0; i < 3; i++) {
            int ry = 136 + i * 116;
            // Left column: Celeste NX slot
            bool lsel = !focus_side && saves_row == i && saves_col == 0;
            bool lsrc = (save_pick_mode == SAVE_PICK_COPY || save_pick_mode == SAVE_PICK_MOVE) && save_action_col == 0 && save_action_slot == i;
            draw_rect_c(lx, ry, col_w, 102, lsel ? th->card_sel : (lsrc ? th->card_act : th->card));
            if (lsel) draw_border_c(lx, ry, col_w, 102, th->border_sel);
            else if (lsrc) draw_border_c(lx, ry, col_w, 102, th->green);
            char t1[96], s1[128], s2[96];
            if (nx_slots[i].exists) {
                char tbuf[32];
                SavesFormatTime(nx_slots[i].time_ticks, tbuf, sizeof(tbuf));
                snprintf(t1, sizeof(t1), "Slot %d  -  %s%s", i + 1, nx_slots[i].player_name, lsrc ? " [SOURCE]" : "");
                snprintf(s1, sizeof(s1), "%d berries  |  %d deaths  |  %s", nx_slots[i].strawberries, nx_slots[i].deaths, tbuf);
                snprintf(s2, sizeof(s2), "%d mod save(s)", nx_slots[i].mod_save_count);
            } else {
                snprintf(t1, sizeof(t1), "Slot %d  -  (Empty)", i + 1);
                snprintf(s1, sizeof(s1), save_pick_mode != SAVE_PICK_NONE ? "Press (A) to place here" : "Empty slot");
                s2[0] = 0;
            }
            draw_text(f_med, t1, lx + 16, ry + 12, lsel ? th->accent : th->text, col_w - 32);
            draw_text(f_sml, s1, lx + 16, ry + 46, nx_slots[i].exists ? th->green : th->muted, col_w - 32);
            if (s2[0]) draw_text(f_sml, s2, lx + 16, ry + 72, th->muted, col_w - 32);

            // Right column: Official Switch slot
            bool rsel = !focus_side && saves_row == i && saves_col == 1;
            bool rsrc = (save_pick_mode == SAVE_PICK_COPY || save_pick_mode == SAVE_PICK_MOVE) && save_action_col == 1 && save_action_slot == i && save_src_user == sw_user_idx;
            draw_rect_c(rx, ry, col_w, 102, rsel ? th->card_sel : (rsrc ? th->card_act : th->card));
            if (rsel) draw_border_c(rx, ry, col_w, 102, th->border_sel);
            else if (rsrc) draw_border_c(rx, ry, col_w, 102, th->green);
            bool has_sw = (sw_user_count > 0 && sw_users[sw_user_idx].has_celeste_save);
            const SaveSlotInfo *sws = has_sw ? &sw_users[sw_user_idx].slots[i] : NULL;
            if (sws && sws->exists) {
                char tbuf[32];
                SavesFormatTime(sws->time_ticks, tbuf, sizeof(tbuf));
                snprintf(t1, sizeof(t1), "Slot %d  -  %s%s", i + 1, sws->player_name, rsrc ? " [SOURCE]" : "");
                snprintf(s1, sizeof(s1), "%d berries  |  %d deaths  |  %s", sws->strawberries, sws->deaths, tbuf);
                snprintf(s2, sizeof(s2), "Auto-backup before any write");
            } else if (has_sw) {
                snprintf(t1, sizeof(t1), "Slot %d  -  (Empty)", i + 1);
                snprintf(s1, sizeof(s1), save_pick_mode != SAVE_PICK_NONE ? "Press (A) to place here" : "Empty Switch slot");
                s2[0] = 0;
            } else {
                snprintf(t1, sizeof(t1), "Slot %d  -  (Not found)", i + 1);
                snprintf(s1, sizeof(s1), "Launch official Celeste once first");
                s2[0] = 0;
            }
            draw_text(f_med, t1, rx + 16, ry + 12, rsel ? th->accent : th->text, col_w - 32);
            draw_text(f_sml, s1, rx + 16, ry + 46, (sws && sws->exists) ? th->green : th->muted, col_w - 32);
            if (s2[0]) draw_text(f_sml, s2, rx + 16, ry + 72, th->muted, col_w - 32);
        }

        // Bottom full-width Restore from Backup button
        int by = 496;
        bool bsel = !focus_side && saves_row == 3 && save_pick_mode == SAVE_PICK_NONE;
        draw_rect_c(CONTENT_X, by, CONTENT_W, 74, bsel ? th->card_sel : th->card);
        if (bsel) draw_border_c(CONTENT_X, by, CONTENT_W, 74, th->border_sel);
        char bak_title[96];
        if (save_pick_mode != SAVE_PICK_NONE) {
            snprintf(bak_title, sizeof(bak_title), "Cancel %s", save_pick_mode == SAVE_PICK_MOVE ? "Move" : (save_pick_mode == SAVE_PICK_COPY ? "Copy" : "Restore"));
            draw_text(f_med, bak_title, CONTENT_X + 20, by + 22, th->red, CONTENT_W - 40);
        } else {
            snprintf(bak_title, sizeof(bak_title), "Restore from Backup (%d available)", save_backup_count);
            draw_text(f_med, bak_title, CONTENT_X + 20, by + 10, bsel ? th->accent : th->text, CONTENT_W - 40);
            draw_text(f_sml, "Restores any backup from SavesBackup/ into Celeste NX or Official Switch Celeste.", CONTENT_X + 20, by + 42, th->muted, CONTENT_W - 40);
        }
    } else if (active_page == SIDE_UPDATES) {
        draw_text(f_big, "Updates & Recovery", CONTENT_X, 20, th->accent, 500);
        char ver[64], repo[128], info[256];
        UpdaterGetInstalledVersion(ver, sizeof(ver));
        UpdaterGetRepo(repo, sizeof(repo));
        snprintf(info, sizeof(info), "Version: %s   |   Repo: %s   |   Backup: %s",
                 ver, repo, UpdaterHasBackup() ? "Available" : "None");
        draw_text(f_sml, info, CONTENT_X, 70, th->muted, CONTENT_W);

        const char *items[3] = {
            "Check & Update Celeste NX / Everest",
            "Update Mods in Active Profile",
            "Rollback to Previous Backup"
        };
        const char *descs[3] = {
            "Downloads the latest GitHub Release, backs up current files, preserves icon/NACP.",
            "Checks installed mods in the active profile against maddie480.ovh and updates them.",
            "Restores previous celeste-nx.nro, Celeste.dll, FNA.dll and 000-CelesteNX.zip."
        };
        for (int i = 0; i < 3; i++) {
            int ry = 122 + i * 96;
            bool sel = !focus_side && upd_cursor == i;
            draw_rect_c(CONTENT_X, ry, CONTENT_W, 82, sel ? th->card_sel : th->card);
            if (sel) draw_border_c(CONTENT_X, ry, CONTENT_W, 82, th->border_sel);
            draw_text(f_med, items[i], CONTENT_X + 22, ry + 12, sel ? th->accent : th->text, CONTENT_W - 44);
            draw_text(f_sml, descs[i], CONTENT_X + 22, ry + 46, th->muted, CONTENT_W - 44);
        }
    } else if (active_page == SIDE_SETTINGS) {
        draw_text(f_big, "Settings", CONTENT_X, 18, th->accent, 420);
        char repo[128];
        UpdaterGetRepo(repo, sizeof(repo));
        char s0[64], s1[64], s2[160];
        snprintf(s0, sizeof(s0), "Theme: %s", light_theme ? "Light" : "Dark");
        snprintf(s1, sizeof(s1), "Background Music: %s", music_enabled ? "ON" : "OFF");
        snprintf(s2, sizeof(s2), "GitHub Updates Repo: %s", repo);
        const char *sitems[4] = { s0, s1, s2, "Clear Mod Database Cache" };
        const char *sdescs[4] = {
            "Switch between Dark and Light appearance (saved automatically).",
            "Play Celeste loading music in the background (saved automatically).",
            "GitHub owner/repo used for Celeste NX releases (stored in update-repo.txt).",
            "Deletes cached everest_update.yaml so the next check fetches fresh data."
        };
        for (int i = 0; i < 4; i++) {
            int ry = 88 + i * 92;
            bool sel = !focus_side && settings_cursor == i;
            draw_rect_c(CONTENT_X, ry, CONTENT_W, 78, sel ? th->card_sel : th->card);
            if (sel) draw_border_c(CONTENT_X, ry, CONTENT_W, 78, th->border_sel);
            draw_text(f_med, sitems[i], CONTENT_X + 22, ry + 12, sel ? th->accent : th->text, CONTENT_W - 44);
            draw_text(f_sml, sdescs[i], CONTENT_X + 22, ry + 44, th->muted, CONTENT_W - 44);
        }
    }

    // Bottom status bar (Nintendo Switch safe-zone style)
    draw_rect_c(0, WIN_H - 46, WIN_W, 46, th->footer_bg);
    draw_rect_c(0, WIN_H - 46, WIN_W, 2, th->side_line);
    const char *fhint = (active_page == SIDE_BROWSER && showing_detail)
        ? "(A) Select   (B) Close   (Left/Right) Sidebar / Buttons / Description   (L/R) Screenshots"
        : inside_pack
        ? "(A) Mod Actions   (B) Back to Profiles   (L/R) Switch Tab   (+) Exit"
        : "(A) Select   (B) Back / Menu   (L/R) Switch Tab   (Drag) Scroll   (+) Exit";
    draw_text(f_sml, fhint, 24, WIN_H - 33, th->muted, WIN_W - 48);

    // Async progress overlay (skip for silent background screenshot fetches)
    if (job.running && !job.silent) {
        SDL_Color dim = { 0, 0, 0, 175 };
        draw_rect_c(0, 0, WIN_W, WIN_H, dim);
        draw_rect_c(240, 230, WIN_W - 480, 230, th->modal_bg);
        draw_rect_c(240, 230, WIN_W - 480, 4, th->border_sel);
        draw_text(f_big, "Working...", 276, 254, th->accent, 600);
        draw_text(f_med, job.prog.status, 276, 304, th->text, WIN_W - 552);
        draw_rect_c(276, 358, WIN_W - 552, 22, th->bar_bg);
        if (job.prog.total > 0) {
            double frac = job.prog.downloaded / job.prog.total;
            if (frac < 0) frac = 0;
            if (frac > 1) frac = 1;
            draw_rect_c(276, 358, (int)((WIN_W - 552) * frac), 22, th->bar_fill);
            char dl[64], a[24], b[24];
            MgrFormatBytes((uint64_t)job.prog.downloaded, a, sizeof(a));
            MgrFormatBytes((uint64_t)job.prog.total, b, sizeof(b));
            snprintf(dl, sizeof(dl), "%s / %s (%.0f%%)", a, b, frac * 100.0);
            draw_text(f_sml, dl, 276, 396, th->muted, 500);
        }
        draw_text_right(f_sml, "(B) Cancel", WIN_W - 276, 396, th->red);
    } else if (pop_kind == POP_MULTI_PACK) {
        SDL_Color dim = { 0, 0, 0, 175 };
        draw_rect_c(0, 0, WIN_W, WIN_H, dim);
        int px = 260, pw = WIN_W - 520, py = 74, ph = 572;
        draw_rect_c(px, py, pw, ph, th->modal_bg);
        draw_rect_c(px, py, pw, 4, th->border_sel);
        draw_text(f_big, "Select Target Profiles", px + 28, py + 18, th->accent, pw - 56);
        draw_text(f_sml, "Toggle profiles with (A) or Tap, then choose Install below.", px + 28, py + 56, th->muted, pw - 56);

        enum { MVIS = 7, MROW = 48 };
        int ly = py + 94;
        for (int i = multi_scroll; i < multi_count && i < multi_scroll + MVIS; i++) {
            int ry = ly + (i - multi_scroll) * MROW;
            bool sel = (multi_cursor == i);
            draw_rect_c(px + 28, ry, pw - 74, MROW - 6, sel ? th->card_sel : th->card);
            if (sel) draw_border_c(px + 28, ry, pw - 74, MROW - 6, th->border_sel);
            char row[140];
            snprintf(row, sizeof(row), "[%c]  %s", multi_sel[i] ? 'X' : ' ', packs[multi_indices[i]].label);
            draw_text(f_med, row, px + 44, ry + 8, multi_sel[i] ? th->green : (sel ? th->accent : th->text), pw - 110);
        }
        draw_scrollbar(px + pw - 34, ly, MVIS * MROW - 6, multi_scroll, MVIS, multi_count);

        int sel_n = multi_selected_count();
        char ibtn[64];
        snprintf(ibtn, sizeof(ibtn), "Install into %d selected profile(s)", sel_n);
        int by0 = ly + MVIS * MROW + 10;
        bool s0 = (multi_cursor == multi_count);
        draw_rect_c(px + 28, by0, pw - 56, 44, s0 ? th->play_sel : th->play_bg);
        if (s0) draw_border_c(px + 28, by0, pw - 56, 44, th->play_border);
        SDL_Color white = { 255, 255, 255, 255 };
        draw_text(f_med, ibtn, px + 46, by0 + 9, white, pw - 92);

        bool s1 = (multi_cursor == multi_count + 1);
        draw_rect_c(px + 28, by0 + 52, pw - 56, 44, s1 ? th->card_sel : th->card);
        if (s1) draw_border_c(px + 28, by0 + 52, pw - 56, 44, th->border_sel);
        draw_text(f_med, "Cancel", px + 46, by0 + 61, s1 ? th->accent : th->text, pw - 92);
    } else if (pop_kind != POP_NONE) {
        SDL_Color dim = { 0, 0, 0, 175 };
        draw_rect_c(0, 0, WIN_W, WIN_H, dim);
        int row_h = (pop_opt_count > 5) ? 46 : 52;
        int btn_h = (pop_opt_count > 5) ? 40 : 44;
        int ph = 136 + pop_opt_count * row_h;
        int py = (WIN_H - ph) / 2;
        int px = 290, pw = WIN_W - 580;
        draw_rect_c(px, py, pw, ph, th->modal_bg);
        draw_rect_c(px, py, pw, 4, th->border_sel);
        draw_text(f_big, pop_title, px + 28, py + 20, th->accent, pw - 56);
        draw_text(f_sml, pop_body, px + 28, py + 58, th->muted, pw - 56);
        for (int i = 0; i < pop_opt_count; i++) {
            int by = py + 104 + i * row_h;
            bool sel = (pop_cursor == i);
            draw_rect_c(px + 28, by, pw - 56, btn_h, sel ? th->card_sel : th->card);
            if (sel) draw_border_c(px + 28, by, pw - 56, btn_h, th->border_sel);
            draw_text(f_med, pop_opts[i], px + 46, by + (btn_h - 26) / 2, sel ? th->accent : th->text, pw - 92);
        }
    }

    SDL_RenderPresent(ren);
}

static void execute_popup_choice(int idx) {
    PopKind k = pop_kind;
    pop_kind = POP_NONE;

    if (k == POP_MESSAGE) {
        return;
    } else if (k == POP_UPDATED_RESTART) {
        if (idx == 0) {
            restart_manager_on_exit = true;
            running = false;
        }
        return;
    } else if (k == POP_ASK_SWITCH) {
        if (idx == 0) {
            MgrSetActivePack(pop_target);
            refresh_packs();
            pack_cursor = 0;
            pack_scroll = 0;
        }
    } else if (k == POP_PACK_ACTIONS) {
        const MgrPack *p = (pack_cursor >= 0 && pack_cursor < pack_count) ? &packs[pack_cursor] : NULL;
        if (!p) return;
        if (idx == 0) {
            MgrSetActivePack(p->name);
            launch_game_on_exit = true;
            running = false;
        } else if (idx == 1) {
            MgrSetActivePack(p->name);
            refresh_packs();
            pack_cursor = 0;
            pack_scroll = 0;
        } else if (idx == 2 && !p->is_vanilla) {
            opened_pack = *p;
            pack_mod_count = MgrScanMods(&opened_pack, pack_mods, MGR_MAX_MODS);
            mod_cursor = mod_scroll = 0;
            inside_pack = true;
        } else if (idx == 3 && !p->is_vanilla) {
            job.upd_pack = *p;
            job.upd_list = mod_updates;
            job.upd_count = 0;
            start_job(JOB_CHECK_MOD_UPDATES);
        } else if (idx == 4 && !p->is_vanilla) {
            char suggested[96], raw[96] = "", clean[96];
            snprintf(suggested, sizeof(suggested), "%s Copy", p->name);
            if (!ask_keyboard("Duplicate Profile As", suggested, raw, sizeof(raw))) return;
            sanitize_pack_name(raw, clean, sizeof(clean));
            if (find_pack_by_name(clean)) {
                show_message("Already Exists", "A profile with that name already exists.");
                return;
            }
            job.dup_src = *p;
            snprintf(job.dup_name, sizeof(job.dup_name), "%s", clean);
            start_job(JOB_DUPLICATE_PACK);
        } else if (idx == 5 && p->is_default) {
            static const char *opts[2] = { "Clear All Default Mods", "Cancel" };
            open_popup(POP_CONFIRM_CLEAR_DEFAULT, "Clear Default Profile",
                       "Remove all user mod .zip files in Mods/? (Keeps 000-CelesteNX.zip)", opts, 2);
        } else if (idx == 5 && !p->is_default && !p->is_vanilla) {
            static const char *opts[2] = { "Delete Profile", "Cancel" };
            char body[160];
            snprintf(body, sizeof(body), "Delete \"%s\" and all its mods?", p->name);
            snprintf(pop_target, sizeof(pop_target), "%s", p->name);
            open_popup(POP_CONFIRM_DELETE_PACK, "Confirm Delete", body, opts, 2);
        }
    } else if (k == POP_CONFIRM_CLEAR_DEFAULT) {
        if (idx == 0) {
            char err[128] = "";
            int n = MgrClearDefaultPack(err, sizeof(err));
            if (n >= 0) {
                refresh_packs();
                char msg[96];
                snprintf(msg, sizeof(msg), "Removed %d user mod(s) from Default (Mods).", n);
                show_message("Default Cleared", msg);
            } else {
                show_message("Error", err);
            }
        }
    } else if (k == POP_CONFIRM_DELETE_PACK) {
        if (idx == 0) {
            char err[128] = "";
            if (MgrDeletePack(pop_target, err, sizeof(err))) refresh_packs();
            else show_message("Error", err);
        }
    } else if (k == POP_MOD_ACTIONS) {
        if (mod_cursor < 0 || mod_cursor >= pack_mod_count) return;
        if (idx == 0) {
            MgrToggleMod(&pack_mods[mod_cursor]);
        } else if (idx == 1) {
            if (MgrDeleteMod(&pack_mods[mod_cursor])) {
                pack_mod_count = MgrScanMods(&opened_pack, pack_mods, MGR_MAX_MODS);
                if (mod_cursor >= pack_mod_count && pack_mod_count > 0) mod_cursor = pack_mod_count - 1;
                refresh_packs();
            }
        }
    } else if (k == POP_SORT) {
        if (idx >= 0 && idx < SORT_COUNT) {
            browse_sort = (BrowseSort)idx;
            if (browse_kind == BROWSE_SEARCH) browse_kind = BROWSE_MAPS;
            trigger_browser_fetch(false);
        }
    } else if (k == POP_MORE_CATS) {
        if (idx >= 0 && idx < 7) {
            browse_kind = (BrowseKind)(BROWSE_HELPERS + idx);
            trigger_browser_fetch(false);
        }
    } else if (k == POP_BROWSER_INSTALL) {
        const BrowseMod *m = showing_detail ? &detail_mod : ((browse_cursor >= 0 && browse_cursor < browse_count) ? &browse_mods[browse_cursor] : NULL);
        if (!m) return;
        if (idx == 0) {
            const MgrPack *ap = get_active_pack_obj();
            if (!ap || ap->is_vanilla) {
                show_message("Cannot Install", "Active profile is Vanilla. Choose \"Install in selected profiles...\" or \"Install as new profile\".");
                return;
            }
            job.inst_mod = *m;
            snprintf(job.inst_dir, sizeof(job.inst_dir), "%s", ap->dir);
            snprintf(job.inst_pack_name, sizeof(job.inst_pack_name), "%s", ap->name);
            job.inst_is_new_pack = false;
            start_job(JOB_INSTALL_MOD);
        } else if (idx == 1) {
            open_multi_pack_picker();
        } else if (idx == 2) {
            char suggested[96], raw[96] = "", pname[96];
            sanitize_pack_name(m->name, suggested, sizeof(suggested));
            if (!ask_keyboard("New Profile Name", suggested, raw, sizeof(raw))) return;
            sanitize_pack_name(raw, pname, sizeof(pname));
            const MgrPack *existing = find_pack_by_name(pname);
            if (existing) {
                static const char *opts[3] = { "Install into existing profile", "Choose another name", "Cancel" };
                char body[180];
                snprintf(body, sizeof(body), "A profile named \"%s\" already exists.", existing->name);
                snprintf(pop_target, sizeof(pop_target), "%s", existing->name);
                open_popup(POP_DUPLICATE_PACK, "Profile Already Exists", body, opts, 3);
                return;
            }
            char err[128] = "";
            if (!MgrCreatePack(pname, err, sizeof(err))) {
                show_message("Error", err);
                return;
            }
            job.inst_mod = *m;
            snprintf(job.inst_dir, sizeof(job.inst_dir), "%s/Profiles/%s", CELESTE_DIR, pname);
            snprintf(job.inst_pack_name, sizeof(job.inst_pack_name), "%s", pname);
            job.inst_is_new_pack = true;
            start_job(JOB_INSTALL_MOD);
        }
    } else if (k == POP_DUPLICATE_PACK) {
        const BrowseMod *m = showing_detail ? &detail_mod : ((browse_cursor >= 0 && browse_cursor < browse_count) ? &browse_mods[browse_cursor] : NULL);
        if (!m) return;
        if (idx == 0) {
            const MgrPack *existing = find_pack_by_name(pop_target);
            if (!existing || existing->is_vanilla) {
                show_message("Cannot Install", "Cannot install mods into that profile.");
                return;
            }
            job.inst_mod = *m;
            snprintf(job.inst_dir, sizeof(job.inst_dir), "%s", existing->dir);
            snprintf(job.inst_pack_name, sizeof(job.inst_pack_name), "%s", existing->name);
            job.inst_is_new_pack = false;
            start_job(JOB_INSTALL_MOD);
        } else if (idx == 1) {
            char suggested[96], raw[96] = "", pname[96];
            snprintf(suggested, sizeof(suggested), "%s 2", pop_target);
            if (!ask_keyboard("Choose Another Profile Name", suggested, raw, sizeof(raw))) return;
            sanitize_pack_name(raw, pname, sizeof(pname));
            if (find_pack_by_name(pname)) {
                show_message("Already Exists", "A profile with that name also exists. Please try another name.");
                return;
            }
            char err[128] = "";
            if (!MgrCreatePack(pname, err, sizeof(err))) {
                show_message("Error", err);
                return;
            }
            job.inst_mod = *m;
            snprintf(job.inst_dir, sizeof(job.inst_dir), "%s/Profiles/%s", CELESTE_DIR, pname);
            snprintf(job.inst_pack_name, sizeof(job.inst_pack_name), "%s", pname);
            job.inst_is_new_pack = true;
            start_job(JOB_INSTALL_MOD);
        }
    } else if (k == POP_CONFIRM_MOD_UPDATES) {
        if (idx == 0) {
            job.upd_list = mod_updates;
            job.upd_count = mod_update_count;
            start_job(JOB_APPLY_MOD_UPDATES);
        }
    } else if (k == POP_CONFIRM_RELEASE) {
        if (idx == 0) {
            job.rel_info = latest_release;
            start_job(JOB_APPLY_RELEASE);
        }
    } else if (k == POP_SAVE_ACTIONS) {
        char err[128] = "";
        bool is_sw = (save_action_col == 1);
        // 0=Copy, 1=Move, 2=Backup, 3=Delete, 4=Cancel
        if (idx == 0 || idx == 1) {
            save_src_user = sw_user_idx;
            save_pick_mode = (idx == 1) ? SAVE_PICK_MOVE : SAVE_PICK_COPY;
            saves_col = 1 - save_action_col; // start cursor on the opposite column for convenience
            saves_row = save_action_slot;
        } else if (idx == 2) {
            char bname[96] = "";
            bool ok = is_sw
                ? SavesBackupSwitchSlot(sw_users[sw_user_idx].uid, save_action_slot, bname, sizeof(bname), err, sizeof(err))
                : SavesBackupSlot(save_action_slot, bname, sizeof(bname), err, sizeof(err));
            if (ok) {
                refresh_saves();
                char msg[160];
                snprintf(msg, sizeof(msg), "Backed up to %s.", bname);
                show_message("Backup Created", msg);
            } else {
                show_message("Backup Failed", err);
            }
        } else if (idx == 3) {
            static const char *del_opts[2] = { "Delete Slot", "Cancel" };
            char body[180];
            if (is_sw) {
                snprintf(body, sizeof(body), "Delete Official Switch Slot %d (%s)? (Auto-backed up first)",
                         save_action_slot + 1, sw_users[sw_user_idx].slots[save_action_slot].player_name);
            } else {
                snprintf(body, sizeof(body), "Delete Celeste NX Slot %d (%s) and its mod saves?",
                         save_action_slot + 1, nx_slots[save_action_slot].player_name);
            }
            open_popup(POP_SAVE_DELETE_CONFIRM, "Confirm Delete Save", body, del_opts, 2);
        }
    } else if (k == POP_SAVE_OVERWRITE_CONFIRM) {
        if (idx == 0) execute_save_transfer();
        else save_pick_mode = SAVE_PICK_NONE;
    } else if (k == POP_SAVE_DELETE_CONFIRM) {
        if (idx == 0) {
            char err[128] = "";
            bool ok = (save_action_col == 1)
                ? SavesDeleteSwitchSlot(sw_users[sw_user_idx].uid, save_action_slot, err, sizeof(err))
                : SavesDeleteSlot(save_action_slot, err, sizeof(err));
            if (ok) {
                refresh_saves();
                char msg[128];
                snprintf(msg, sizeof(msg), "%s Slot %d deleted.",
                         save_action_col == 1 ? "Official Switch" : "Celeste NX", save_action_slot + 1);
                show_message("Save Deleted", msg);
            } else {
                show_message("Delete Failed", err);
            }
        }
    } else if (k == POP_SAVE_BACKUP_LIST) {
        if (idx >= 0 && idx < save_backup_count) {
            save_selected_bak = idx;
            save_pick_mode = SAVE_PICK_RESTORE;
            saves_col = 0;
            saves_row = 0;
        }
    }
}

static void activate_filter(int idx) {
    if (idx < 4) {
        browse_kind = (BrowseKind)idx;
        trigger_browser_fetch(false);
    } else if (idx == 4) {
        static const char *cats[8] = { "Helpers", "UI", "Assets", "Dialog", "Effects", "Other/Misc", "WiPs", "Cancel" };
        open_popup(POP_MORE_CATS, "More Categories", "Choose a GameBanana category:", cats, 8);
    } else if (idx == 5) {
        char q[128] = "";
        if (ask_keyboard("Search Celeste Mods (GameBanana)", browse_query, q, sizeof(q))) {
            snprintf(browse_query, sizeof(browse_query), "%s", q);
            browse_kind = BROWSE_SEARCH;
            trigger_browser_fetch(false);
        }
    } else if (idx == 6) {
        static const char *sorts[5] = { "Downloads", "Likes", "Views", "Latest", "Cancel" };
        open_popup(POP_SORT, "Sort Mods By", "Choose sort order:", sorts, 5);
        pop_cursor = (int)browse_sort;
    }
}

static void create_new_pack_flow(void) {
    char pname[96] = "";
    if (!ask_keyboard("New Mod Profile Name", "", pname, sizeof(pname))) return;
    char clean[96];
    sanitize_pack_name(pname, clean, sizeof(clean));
    if (find_pack_by_name(clean)) {
        show_message("Already Exists", "A profile with that name already exists.");
        return;
    }
    char err[128] = "";
    if (MgrCreatePack(clean, err, sizeof(err))) {
        refresh_packs();
        ask_switch_to_pack(clean, "Profile Created");
    } else {
        show_message("Error", err);
    }
}

int main(int argc, char **argv) {
    (void)argc; (void)argv;
    socketInitializeDefault();
    plInitialize(PlServiceType_User);
    psmInitialize();
    NetInit();
    cfg_load();

    SDL_Init(SDL_INIT_VIDEO | SDL_INIT_AUDIO | SDL_INIT_JOYSTICK);
    IMG_Init(IMG_INIT_PNG | IMG_INIT_JPG);
    TTF_Init();
    win = SDL_CreateWindow("Celeste NX Manager", 0, 0, WIN_W, WIN_H, SDL_WINDOW_FULLSCREEN);
    ren = SDL_CreateRenderer(win, -1, SDL_RENDERER_ACCELERATED | SDL_RENDERER_PRESENTVSYNC);

    PlFontData sfont;
    if (R_SUCCEEDED(plGetSharedFontByType(&sfont, PlSharedFontType_Standard))) {
        f_big = TTF_OpenFontRW(SDL_RWFromConstMem(sfont.address, (int)sfont.size), 1, 28);
        f_med = TTF_OpenFontRW(SDL_RWFromConstMem(sfont.address, (int)sfont.size), 1, 22);
        f_sml = TTF_OpenFontRW(SDL_RWFromConstMem(sfont.address, (int)sfont.size), 1, 17);
    }

    music_init();

    padConfigureInput(8, HidNpadStyleSet_NpadStandard);
    PadState pad;
    padInitializeDefault(&pad);
    hidInitializeTouchScreen();

    pack_mods = (MgrMod *)calloc(MGR_MAX_MODS, sizeof(MgrMod));
    mod_updates = (ModUpdate *)calloc(128, sizeof(ModUpdate));
    refresh_packs();
    refresh_saves();
    if (pthread_create(&bg_upd_thread, NULL, bg_upd_worker, NULL) == 0) bg_upd_started = true;

    int rep_dir = 0, rep_ticks = 0;
    bool touching = false, dragged = false;
    int touch_start_x = 0, touch_start_y = 0, touch_last_y = 0, drag_accum = 0;

    while (running && appletMainLoop()) {
        if (bg_upd_started && !bg_upd_joined && bg_upd_done) {
            pthread_join(bg_upd_thread, NULL);
            bg_upd_joined = true;
            if (bg_upd_found) {
                update_available = true;
                latest_release = bg_rel;
                if (pop_kind == POP_NONE && !job.running) {
                    static const char *opts[2] = { "Download & Install Release", "Later" };
                    char body[180];
                    snprintf(body, sizeof(body), "Celeste NX %s is available. Update now?", latest_release.tag);
                    open_popup(POP_CONFIRM_RELEASE, "Update Available", body, opts, 2);
                }
            }
        }
        if (job.done) {
            pthread_join(job_thread, NULL);
            job.done = false;
            if (job.kind == JOB_FETCH_SS) {
                detail_ss_loading = false;
                if (job.ok && showing_detail) {
                    SDL_Surface *s = IMG_Load(job.ss_path);
                    if (s) {
                        if (bg_upd_started && !bg_upd_joined) pthread_detach(bg_upd_thread);
    detail_clear_tex();
                        detail_tex = SDL_CreateTextureFromSurface(ren, s);
                        detail_tex_w = s->w;
                        detail_tex_h = s->h;
                        SDL_FreeSurface(s);
                    }
                }
            } else if (!job.ok) {
                show_message("Error", job.err[0] ? job.err : "Operation failed");
            } else if (job.kind == JOB_FETCH_BROWSER) {
                if (job.b_append) {
                    if (job.b_count == 0) browse_has_more = false;
                    else browse_count += job.b_count;
                } else {
                    browse_count = job.b_count;
                    browse_cursor = browse_scroll = 0;
                    browse_has_more = (browse_kind != BROWSE_SEARCH && job.b_count > 0);
                }
                browse_loaded = true;
                browser_filter_focus = false;
            } else if (job.kind == JOB_INSTALL_MOD) {
                refresh_packs();
                if (job.inst_is_new_pack) {
                    ask_switch_to_pack(job.inst_pack_name, "Installed in New Profile");
                } else {
                    show_message("Installed", job.result_msg);
                }
            } else if (job.kind == JOB_INSTALL_MOD_MULTI) {
                refresh_packs();
                show_message("Installed", job.result_msg);
            } else if (job.kind == JOB_DUPLICATE_PACK) {
                refresh_packs();
                ask_switch_to_pack(job.dup_name, "Profile Duplicated");
            } else if (job.kind == JOB_CHECK_MOD_UPDATES) {
                mod_update_count = job.upd_count;
                if (mod_update_count > 0) {
                    static const char *opts[2] = { "Download & Apply Updates", "Cancel" };
                    open_popup(POP_CONFIRM_MOD_UPDATES, "Mod Updates Available", job.result_msg, opts, 2);
                } else {
                    show_message("Up to Date", job.result_msg);
                }
            } else if (job.kind == JOB_APPLY_MOD_UPDATES) {
                show_message("Mods Updated", job.result_msg);
            } else if (job.kind == JOB_CHECK_RELEASE) {
                latest_release = job.rel_info;
                if (latest_release.has_asset) {
                    char cur[64] = "";
                    UpdaterGetInstalledVersion(cur, sizeof(cur));
                    bool same = cur[0] && latest_release.tag[0] && strcasecmp(strip_v(cur), strip_v(latest_release.tag)) == 0;
                    char body[180];
                    if (same) {
                        update_available = false;
                        static const char *opts[2] = { "Reinstall Release", "Cancel" };
                        snprintf(body, sizeof(body), "You already have %s installed. Reinstall anyway?", latest_release.tag);
                        open_popup(POP_CONFIRM_RELEASE, "Already Up to Date", body, opts, 2);
                        pop_cursor = 1;
                    } else {
                        update_available = true;
                        static const char *opts[2] = { "Download & Install Release", "Cancel" };
                        snprintf(body, sizeof(body), "Install %s (%s)? Current files will be backed up.", latest_release.tag, latest_release.asset_name);
                        open_popup(POP_CONFIRM_RELEASE, "Update Available", body, opts, 2);
                    }
                } else {
                    show_message("Release Found", "Latest release has no Switch update zip yet.");
                }
            } else if (job.kind == JOB_APPLY_RELEASE) {
                update_available = false;
                if (envHasNextLoad()) {
                    static const char *opts[2] = { "Restart Manager Now", "Later" };
                    open_popup(POP_UPDATED_RESTART, "Updated", job.result_msg, opts, 2);
                } else {
                    show_message("Updated", job.result_msg);
                }
            }
        }

        SDL_Event ev;
        while (SDL_PollEvent(&ev)) {
            if (ev.type == SDL_QUIT) running = false;
        }
        padUpdate(&pad);
        u64 down = padGetButtonsDown(&pad);
        u64 held = padGetButtons(&pad);

        // Touch with vertical drag-scroll + release-to-tap
        HidTouchScreenState touch = {0};
        hidGetTouchScreenStates(&touch, 1);
        bool tap = false;
        int tx = -1, ty = -1;
        if (touch.count > 0) {
            int cx = (int)touch.touches[0].x, cy = (int)touch.touches[0].y;
            if (!touching) {
                touching = true;
                dragged = false;
                touch_start_x = cx;
                touch_start_y = cy;
                touch_last_y = cy;
                drag_accum = 0;
            } else if ((!job.running || job.silent) && pop_kind == POP_NONE && cx >= CONTENT_X) {
                int dy = cy - touch_last_y;
                touch_last_y = cy;
                if (abs(cy - touch_start_y) > 18) dragged = true;
                if (dragged) {
                    if (active_page == SIDE_BROWSER && showing_detail && cx >= CONTENT_X + 450) {
                        detail_scroll -= dy;
                        int max_sc = detail_total_h - 516;
                        if (max_sc < 0) max_sc = 0;
                        if (detail_scroll < 0) detail_scroll = 0;
                        if (detail_scroll > max_sc) detail_scroll = max_sc;
                    } else {
                        drag_accum += dy;
                        int step = 52;
                        while (drag_accum <= -step) {
                            drag_accum += step;
                            if (active_page == SIDE_PACKS && !inside_pack && pack_scroll + 10 < pack_count + 1) pack_scroll++;
                            else if (active_page == SIDE_PACKS && inside_pack && mod_scroll + 10 < pack_mod_count) mod_scroll++;
                            else if (active_page == SIDE_BROWSER && !showing_detail) {
                                if (browse_scroll + 8 < browse_count) browse_scroll++;
                                if (browse_scroll + 8 >= browse_count && browse_has_more && !job.running) trigger_browser_fetch(true);
                            }
                        }
                        while (drag_accum >= step) {
                            drag_accum -= step;
                            if (active_page == SIDE_PACKS && !inside_pack && pack_scroll > 0) pack_scroll--;
                            else if (active_page == SIDE_PACKS && inside_pack && mod_scroll > 0) mod_scroll--;
                            else if (active_page == SIDE_BROWSER && !showing_detail && browse_scroll > 0) browse_scroll--;
                        }
                    }
                }
            }
        } else if (touching) {
            touching = false;
            if (!dragged) {
                tap = true;
                tx = touch_start_x;
                ty = touch_start_y;
            }
        }

        if (job.running && !job.silent) {
            if (down & HidNpadButton_B) job.prog.cancel = true;
            render_ui();
            continue;
        }

        // Popup handling
        if (pop_kind == POP_MULTI_PACK) {
            int total_m = multi_count + 2;
            if (down & (HidNpadButton_Up | HidNpadButton_StickLUp)) {
                multi_cursor = (multi_cursor + total_m - 1) % total_m;
                if (multi_cursor < multi_count) {
                    if (multi_cursor < multi_scroll) multi_scroll = multi_cursor;
                    else if (multi_cursor >= multi_scroll + 7) multi_scroll = multi_cursor - 6;
                }
            } else if (down & (HidNpadButton_Down | HidNpadButton_StickLDown)) {
                multi_cursor = (multi_cursor + 1) % total_m;
                if (multi_cursor < multi_count) {
                    if (multi_cursor < multi_scroll) multi_scroll = multi_cursor;
                    else if (multi_cursor >= multi_scroll + 7) multi_scroll = multi_cursor - 6;
                }
            } else if (down & HidNpadButton_B) {
                pop_kind = POP_NONE;
            } else if (down & HidNpadButton_A) {
                if (multi_cursor < multi_count) {
                    multi_sel[multi_cursor] = !multi_sel[multi_cursor];
                } else if (multi_cursor == multi_count) {
                    int nsel = 0;
                    for (int i = 0; i < multi_count; i++) {
                        if (multi_sel[i]) snprintf(job.inst_dirs[nsel++], 384, "%s", packs[multi_indices[i]].dir);
                    }
                    if (nsel == 0) {
                        show_message("No Profiles Selected", "Select at least one profile first.");
                    } else {
                        pop_kind = POP_NONE;
                        const BrowseMod *m = showing_detail ? &detail_mod : &browse_mods[browse_cursor];
                        job.inst_mod = *m;
                        job.inst_dir_count = nsel;
                        start_job(JOB_INSTALL_MOD_MULTI);
                    }
                } else {
                    pop_kind = POP_NONE;
                }
            } else if (tap) {
                int px = 260, pw = WIN_W - 520, py = 74, ph = 572, ly = py + 94;
                int by0 = ly + 7 * 48 + 10;
                bool handled = false;
                for (int i = multi_scroll; i < multi_count && i < multi_scroll + 7; i++) {
                    if (hit(tx, ty, px + 28, ly + (i - multi_scroll) * 48, pw - 74, 42)) {
                        multi_cursor = i;
                        multi_sel[i] = !multi_sel[i];
                        handled = true;
                        break;
                    }
                }
                if (!handled && hit(tx, ty, px + 28, by0, pw - 56, 44)) {
                    int nsel = 0;
                    for (int i = 0; i < multi_count; i++) {
                        if (multi_sel[i]) snprintf(job.inst_dirs[nsel++], 384, "%s", packs[multi_indices[i]].dir);
                    }
                    if (nsel == 0) show_message("No Profiles Selected", "Select at least one profile first.");
                    else {
                        pop_kind = POP_NONE;
                        const BrowseMod *m = showing_detail ? &detail_mod : &browse_mods[browse_cursor];
                        job.inst_mod = *m;
                        job.inst_dir_count = nsel;
                        start_job(JOB_INSTALL_MOD_MULTI);
                    }
                } else if (!handled && (hit(tx, ty, px + 28, by0 + 52, pw - 56, 44) || !hit(tx, ty, px, py, pw, ph))) {
                    pop_kind = POP_NONE;
                }
            }
            render_ui();
            continue;
        } else if (pop_kind != POP_NONE) {
            if (down & (HidNpadButton_Up | HidNpadButton_StickLUp)) pop_cursor = (pop_cursor + pop_opt_count - 1) % pop_opt_count;
            else if (down & (HidNpadButton_Down | HidNpadButton_StickLDown)) pop_cursor = (pop_cursor + 1) % pop_opt_count;
            else if (down & HidNpadButton_A) execute_popup_choice(pop_cursor);
            else if (down & HidNpadButton_B) pop_kind = POP_NONE;
            else if (tap) {
                int row_h = (pop_opt_count > 5) ? 46 : 52;
                int btn_h = (pop_opt_count > 5) ? 40 : 44;
                int ph = 136 + pop_opt_count * row_h;
                int py = (WIN_H - ph) / 2, px = 290, pw = WIN_W - 580;
                bool inside = false;
                for (int i = 0; i < pop_opt_count; i++) {
                    if (hit(tx, ty, px + 28, py + 104 + i * row_h, pw - 56, btn_h)) {
                        execute_popup_choice(i);
                        inside = true;
                        break;
                    }
                }
                if (!inside && !hit(tx, ty, px, py, pw, ph)) pop_kind = POP_NONE;
            }
            render_ui();
            continue;
        }

        // L/R: inside Mod Details cycle screenshots; inside Mod Browser cycle main categories; otherwise switch sidebar tabs
        if (down & HidNpadButton_L) {
            if (active_page == SIDE_BROWSER && showing_detail) {
                if (detail_mod.screenshot_count > 1) {
                    detail_ss_idx = (detail_ss_idx + detail_mod.screenshot_count - 1) % detail_mod.screenshot_count;
                    detail_fetch_ss();
                }
            } else if (active_page == SIDE_BROWSER && !focus_side) {
                int k = (browse_kind < 4) ? (((int)browse_kind + 3) % 4) : 0;
                activate_filter(k);
            } else {
                close_mod_detail();
                int p = (int)active_page - 1;
                if (p < SIDE_PACKS) p = SIDE_SETTINGS;
                active_page = (SideItem)p;
                side_cursor = p;
                focus_side = false;
                inside_pack = false;
                if (active_page == SIDE_BROWSER && !browse_loaded) trigger_browser_fetch(false);
            }
        } else if (down & HidNpadButton_R) {
            if (active_page == SIDE_BROWSER && showing_detail) {
                if (detail_mod.screenshot_count > 1) {
                    detail_ss_idx = (detail_ss_idx + 1) % detail_mod.screenshot_count;
                    detail_fetch_ss();
                }
            } else if (active_page == SIDE_BROWSER && !focus_side) {
                int k = (browse_kind < 4) ? (((int)browse_kind + 1) % 4) : 0;
                activate_filter(k);
            } else {
                close_mod_detail();
                int p = (int)active_page + 1;
                if (p > SIDE_SETTINGS) p = SIDE_PACKS;
                active_page = (SideItem)p;
                side_cursor = p;
                focus_side = false;
                inside_pack = false;
                if (active_page == SIDE_BROWSER && !browse_loaded) trigger_browser_fetch(false);
            }
        }

        // Touch on sidebar
        if (tap && tx < SIDE_W) {
            for (int i = 0; i < SIDE_COUNT; i++) {
                if (hit(tx, ty, 16, side_btn_y(i), SIDE_W - 32, 48)) {
                    if (i == SIDE_PLAY) { launch_game_on_exit = true; running = false; }
                    else {
                        close_mod_detail();
                        active_page = (SideItem)i;
                        side_cursor = i;
                        focus_side = false;
                        inside_pack = false;
                        if (active_page == SIDE_BROWSER && !browse_loaded) trigger_browser_fetch(false);
                    }
                }
            }
            render_ui();
            continue;
        }

        // Touch on content area
        if (tap && tx >= CONTENT_X && ty < WIN_H - 46) {
            focus_side = false;
            if (active_page == SIDE_PACKS) {
                if (!inside_pack) {
                    enum { VISIBLE = 10, ROW_H = 59, Y0 = 76 };
                    int total_rows = pack_count + 1;
                    for (int r = pack_scroll; r < total_rows && r < pack_scroll + VISIBLE; r++) {
                        if (hit(tx, ty, CONTENT_X, Y0 + (r - pack_scroll) * ROW_H, CONTENT_W - 20, ROW_H - 7)) {
                            pack_cursor = r;
                            if (r < pack_count) open_pack_actions(&packs[r]);
                            else create_new_pack_flow();
                            break;
                        }
                    }
                } else {
                    enum { VISIBLE = 10, ROW_H = 59, Y0 = 76 };
                    for (int i = mod_scroll; i < pack_mod_count && i < mod_scroll + VISIBLE; i++) {
                        if (hit(tx, ty, CONTENT_X, Y0 + (i - mod_scroll) * ROW_H, CONTENT_W - 20, ROW_H - 7)) {
                            mod_cursor = i;
                            open_mod_actions(&pack_mods[i]);
                            break;
                        }
                    }
                }
            } else if (active_page == SIDE_BROWSER) {
                if (showing_detail) {
                    if (hit(tx, ty, CONTENT_X, 414, 430, 52)) {
                        detail_focus = 0;
                        detail_btn = 0;
                        open_browser_install(&detail_mod);
                    } else if (hit(tx, ty, CONTENT_X, 480, 430, 52)) {
                        detail_focus = 0;
                        detail_btn = 1;
                        close_mod_detail();
                    } else if (hit(tx, ty, CONTENT_X + 450, 94, CONTENT_W - 450, 566)) {
                        detail_focus = 1;
                    } else if (hit(tx, ty, CONTENT_X, 94, 430, 260) && detail_mod.screenshot_count > 1) {
                        detail_ss_idx = (detail_ss_idx + 1) % detail_mod.screenshot_count;
                        detail_fetch_ss();
                    }
                } else {
                    int fx = CONTENT_X;
                    int fw[7] = { 82, 64, 82, 124, 96, 98, 208 };
                    for (int i = 0; i < 7; i++) {
                        if (hit(tx, ty, fx, 64, fw[i], 38)) { activate_filter(i); break; }
                        fx += fw[i] + 8;
                    }
                    enum { VISIBLE = 8, ROW_H = 69, Y0 = 114 };
                    for (int i = browse_scroll; i < browse_count && i < browse_scroll + VISIBLE; i++) {
                        if (hit(tx, ty, CONTENT_X, Y0 + (i - browse_scroll) * ROW_H, CONTENT_W - 20, ROW_H - 7)) {
                            browse_cursor = i;
                            browser_filter_focus = false;
                            open_mod_detail(&browse_mods[i]);
                            break;
                        }
                    }
                }
            } else if (active_page == SIDE_SAVES) {
                int col_gap = 20, col_w = (CONTENT_W - col_gap) / 2;
                int lx = CONTENT_X, rx = CONTENT_X + col_w + col_gap;
                if (sw_user_count > 1 && hit(tx, ty, rx, 92, col_w, 38)) {
                    sw_user_idx = (sw_user_idx + 1) % sw_user_count;
                }
                for (int i = 0; i < 3; i++) {
                    int ry = 136 + i * 116;
                    if (hit(tx, ty, lx, ry, col_w, 102)) { saves_col = 0; saves_row = i; down |= HidNpadButton_A; break; }
                    if (hit(tx, ty, rx, ry, col_w, 102)) { saves_col = 1; saves_row = i; down |= HidNpadButton_A; break; }
                }
                if (hit(tx, ty, CONTENT_X, 496, CONTENT_W, 74)) {
                    if (save_pick_mode != SAVE_PICK_NONE) save_pick_mode = SAVE_PICK_NONE;
                    else { saves_row = 3; down |= HidNpadButton_A; }
                }
            } else if (active_page == SIDE_UPDATES) {
                for (int i = 0; i < 3; i++) {
                    if (hit(tx, ty, CONTENT_X, 122 + i * 96, CONTENT_W, 82)) {
                        upd_cursor = i;
                        down |= HidNpadButton_A;
                        break;
                    }
                }
            } else if (active_page == SIDE_SETTINGS) {
                for (int i = 0; i < 4; i++) {
                    if (hit(tx, ty, CONTENT_X, 88 + i * 92, CONTENT_W, 78)) {
                        settings_cursor = i;
                        down |= HidNpadButton_A;
                        break;
                    }
                }
            }
        }

        if (down & HidNpadButton_Plus) {
            running = false;
            continue;
        }

        // Vertical repeat
        int dir = 0;
        if (down & (HidNpadButton_Up | HidNpadButton_StickLUp)) dir = -1;
        else if (down & (HidNpadButton_Down | HidNpadButton_StickLDown)) dir = 1;
        else if (held & (HidNpadButton_Up | HidNpadButton_StickLUp)) { if (rep_dir == -1 && ++rep_ticks > 18 && rep_ticks % 4 == 0) dir = -1; else if (rep_dir != -1) { rep_dir = -1; rep_ticks = 0; } }
        else if (held & (HidNpadButton_Down | HidNpadButton_StickLDown)) { if (rep_dir == 1 && ++rep_ticks > 18 && rep_ticks % 4 == 0) dir = 1; else if (rep_dir != 1) { rep_dir = 1; rep_ticks = 0; } }
        else { rep_dir = 0; rep_ticks = 0; }

        if (focus_side) {
            if (dir) {
                side_cursor = (side_cursor + dir + SIDE_COUNT) % SIDE_COUNT;
                if (side_cursor >= SIDE_PACKS && side_cursor <= SIDE_SETTINGS) {
                    active_page = (SideItem)side_cursor;
                    inside_pack = false;
                    if (active_page == SIDE_BROWSER && !browse_loaded) trigger_browser_fetch(false);
                    if (active_page == SIDE_SAVES) refresh_saves();
                }
            }
            if (down & HidNpadButton_A) {
                if (side_cursor == SIDE_PLAY) { launch_game_on_exit = true; running = false; }
                else {
                    active_page = (SideItem)side_cursor;
                    focus_side = false;
                    if (active_page == SIDE_BROWSER && !browse_loaded) trigger_browser_fetch(false);
                }
            } else if (down & (HidNpadButton_Right | HidNpadButton_StickLRight)) {
                if (side_cursor >= SIDE_PACKS && side_cursor <= SIDE_SETTINGS) {
                    active_page = (SideItem)side_cursor;
                    if (active_page == SIDE_BROWSER && !browse_loaded) trigger_browser_fetch(false);
                }
                focus_side = false;
            } else if (down & HidNpadButton_B) {
                running = false;
            }
        } else if (active_page == SIDE_PACKS) {
            if (!inside_pack) {
                int total_rows = pack_count + 1;
                if (dir && total_rows > 0) {
                    pack_cursor = (pack_cursor + dir + total_rows) % total_rows;
                    if (pack_cursor < pack_scroll) pack_scroll = pack_cursor;
                    else if (pack_cursor >= pack_scroll + 10) pack_scroll = pack_cursor - 9;
                }
                if (down & (HidNpadButton_Left | HidNpadButton_StickLLeft | HidNpadButton_B)) {
                    focus_side = true;
                    side_cursor = SIDE_PACKS;
                } else if (down & HidNpadButton_A) {
                    if (pack_cursor < pack_count) open_pack_actions(&packs[pack_cursor]);
                    else create_new_pack_flow();
                }
            } else {
                if (dir && pack_mod_count > 0) {
                    mod_cursor = (mod_cursor + dir + pack_mod_count) % pack_mod_count;
                    if (mod_cursor < mod_scroll) mod_scroll = mod_cursor;
                    else if (mod_cursor >= mod_scroll + 10) mod_scroll = mod_cursor - 9;
                }
                if (down & HidNpadButton_B) inside_pack = false;
                else if (down & (HidNpadButton_Left | HidNpadButton_StickLLeft)) { focus_side = true; side_cursor = SIDE_PACKS; }
                else if ((down & HidNpadButton_A) && pack_mod_count > 0) open_mod_actions(&pack_mods[mod_cursor]);
            }
        } else if (active_page == SIDE_BROWSER) {
            if (showing_detail) {
                if (detail_focus == 0) {
                    // Left column: Install Mod (top) / Close (bottom)
                    if (dir) detail_btn = 1 - detail_btn;
                    if (down & (HidNpadButton_Left | HidNpadButton_StickLLeft)) {
                        focus_side = true;
                        side_cursor = SIDE_BROWSER;
                    } else if (down & (HidNpadButton_Right | HidNpadButton_StickLRight)) {
                        detail_focus = 1;
                    } else if (down & HidNpadButton_A) {
                        if (detail_btn == 0) open_browser_install(&detail_mod);
                        else close_mod_detail();
                    } else if (down & HidNpadButton_B) {
                        close_mod_detail();
                    }
                    // Right stick can also scroll description directly
                    int rdir = (held & HidNpadButton_StickRUp) ? -1 : ((held & HidNpadButton_StickRDown) ? 1 : 0);
                    if (rdir) {
                        int max_sc = detail_total_h - 516;
                        if (max_sc > 0) {
                            detail_scroll += rdir * 36;
                            if (detail_scroll < 0) detail_scroll = 0;
                            if (detail_scroll > max_sc) detail_scroll = max_sc;
                        }
                    }
                } else {
                    // Right column: Description scroll
                    int sdir = dir;
                    if (!sdir && (held & HidNpadButton_StickRUp)) sdir = -1;
                    else if (!sdir && (held & HidNpadButton_StickRDown)) sdir = 1;
                    if (sdir) {
                        int max_sc = detail_total_h - 516;
                        if (max_sc > 0) {
                            detail_scroll += sdir * 40;
                            if (detail_scroll < 0) detail_scroll = 0;
                            if (detail_scroll > max_sc) detail_scroll = max_sc;
                        }
                    }
                    if (down & (HidNpadButton_Left | HidNpadButton_StickLLeft | HidNpadButton_B)) {
                        detail_focus = 0;
                    }
                }
            } else if (browser_filter_focus) {
                if (down & (HidNpadButton_Left | HidNpadButton_StickLLeft)) {
                    if (browser_filter_cursor == 0) { focus_side = true; side_cursor = SIDE_BROWSER; }
                    else browser_filter_cursor--;
                } else if (down & (HidNpadButton_Right | HidNpadButton_StickLRight)) {
                    if (browser_filter_cursor < 6) browser_filter_cursor++;
                } else if (dir > 0 && browse_count > 0) {
                    browser_filter_focus = false;
                } else if (down & HidNpadButton_A) {
                    activate_filter(browser_filter_cursor);
                } else if (down & HidNpadButton_B) {
                    focus_side = true; side_cursor = SIDE_BROWSER;
                }
            } else {
                if (dir < 0 && browse_cursor == 0) {
                    browser_filter_focus = true;
                } else if (dir && browse_count > 0) {
                    browse_cursor += dir;
                    if (browse_cursor < 0) browse_cursor = 0;
                    if (browse_cursor >= browse_count) browse_cursor = browse_count - 1;
                    if (browse_cursor < browse_scroll) browse_scroll = browse_cursor;
                    else if (browse_cursor >= browse_scroll + 8) browse_scroll = browse_cursor - 7;
                    if (dir > 0 && browse_cursor >= browse_count - 2 && browse_has_more && !job.running) {
                        trigger_browser_fetch(true);
                    }
                }
                if (down & (HidNpadButton_Left | HidNpadButton_StickLLeft | HidNpadButton_B)) {
                    focus_side = true; side_cursor = SIDE_BROWSER;
                } else if ((down & HidNpadButton_A) && browse_count > 0) {
                    open_mod_detail(&browse_mods[browse_cursor]);
                }
            }
        } else if (active_page == SIDE_SAVES) {
            int max_rows = (save_pick_mode != SAVE_PICK_NONE) ? 3 : 4;
            if (dir) saves_row = (saves_row + dir + max_rows) % max_rows;
            if ((down & HidNpadButton_X) && sw_user_count > 1) sw_user_idx = (sw_user_idx + 1) % sw_user_count;
            if (down & (HidNpadButton_Right | HidNpadButton_StickLRight)) {
                if (saves_row < 3 && saves_col == 0) saves_col = 1;
            } else if (down & (HidNpadButton_Left | HidNpadButton_StickLLeft)) {
                if (saves_row < 3 && saves_col == 1) saves_col = 0;
                else if (save_pick_mode == SAVE_PICK_NONE) { focus_side = true; side_cursor = SIDE_SAVES; }
            } else if (down & HidNpadButton_B) {
                if (save_pick_mode != SAVE_PICK_NONE) save_pick_mode = SAVE_PICK_NONE;
                else { focus_side = true; side_cursor = SIDE_SAVES; }
            } else if (down & HidNpadButton_A) {
                if (save_pick_mode != SAVE_PICK_NONE) {
                    if (saves_row < 3) pick_save_destination(saves_col, saves_row);
                } else if (saves_row < 3) {
                    save_action_col = saves_col;
                    save_action_slot = saves_row;
                    if (saves_col == 0) {
                        if (!nx_slots[saves_row].exists) {
                            show_message("Empty Slot", "Select a filled slot and choose Copy or Move to place it here.");
                        } else {
                            static const char *opts[5] = { "Copy", "Move", "Backup Slot", "Delete Slot", "Cancel" };
                            char title[64], body[160];
                            snprintf(title, sizeof(title), "Celeste NX - Slot %d (%s)", saves_row + 1, nx_slots[saves_row].player_name);
                            snprintf(body, sizeof(body), "%d berries | %d deaths | %d mod save(s)",
                                     nx_slots[saves_row].strawberries, nx_slots[saves_row].deaths, nx_slots[saves_row].mod_save_count);
                            open_popup(POP_SAVE_ACTIONS, title, body, opts, 5);
                        }
                    } else {
                        bool has_sw = (sw_user_count > 0 && sw_users[sw_user_idx].has_celeste_save);
                        if (!has_sw || !sw_users[sw_user_idx].slots[saves_row].exists) {
                            show_message("Empty Switch Slot", "Select a filled slot and choose Copy or Move to place it here.");
                        } else {
                            const SaveSlotInfo *sws = &sw_users[sw_user_idx].slots[saves_row];
                            static const char *opts[5] = { "Copy", "Move", "Backup Slot", "Delete Slot", "Cancel" };
                            char title[80], body[160];
                            snprintf(title, sizeof(title), "Switch (%s) - Slot %d", sw_users[sw_user_idx].user_name, saves_row + 1);
                            snprintf(body, sizeof(body), "%s | %d berries | %d deaths", sws->player_name, sws->strawberries, sws->deaths);
                            open_popup(POP_SAVE_ACTIONS, title, body, opts, 5);
                        }
                    }
                } else {
                    refresh_saves();
                    if (save_backup_count <= 0) {
                        show_message("No Backups", "No save backups found in SavesBackup/.");
                    } else {
                        int show_n = save_backup_count > 6 ? 6 : save_backup_count;
                        static char bak_labels[7][96];
                        const char *opts[7];
                        for (int i = 0; i < show_n; i++) {
                            snprintf(bak_labels[i], sizeof(bak_labels[i]), "%s (%s)", save_backups[i].name, save_backups[i].summary);
                            opts[i] = bak_labels[i];
                        }
                        opts[show_n] = "Cancel";
                        open_popup(POP_SAVE_BACKUP_LIST, "Restore Save Backup", "Select a backup to restore:", opts, show_n + 1);
                    }
                }
            }
        } else if (active_page == SIDE_UPDATES) {
            if (dir) upd_cursor = (upd_cursor + dir + 3) % 3;
            if (down & (HidNpadButton_Left | HidNpadButton_StickLLeft | HidNpadButton_B)) {
                focus_side = true; side_cursor = SIDE_UPDATES;
            } else if (down & HidNpadButton_A) {
                if (upd_cursor == 0) {
                    start_job(JOB_CHECK_RELEASE);
                } else if (upd_cursor == 1) {
                    const MgrPack *ap = get_active_pack_obj();
                    if (!ap || ap->is_vanilla) show_message("No Active Mods", "Active profile is Vanilla.");
                    else {
                        job.upd_pack = *ap;
                        job.upd_list = mod_updates;
                        job.upd_count = 0;
                        start_job(JOB_CHECK_MOD_UPDATES);
                    }
                } else if (upd_cursor == 2) {
                    char err[128] = "";
                    if (UpdaterRollback(err, sizeof(err))) show_message("Rollback Complete", "Previous version restored from backup/.");
                    else show_message("Rollback Failed", err);
                }
            }
        } else if (active_page == SIDE_SETTINGS) {
            if (dir) settings_cursor = (settings_cursor + dir + 4) % 4;
            if (down & (HidNpadButton_Left | HidNpadButton_StickLLeft | HidNpadButton_B)) {
                focus_side = true; side_cursor = SIDE_SETTINGS;
            } else if (down & HidNpadButton_A) {
                if (settings_cursor == 0) {
                    toggle_theme();
                } else if (settings_cursor == 1) {
                    toggle_music();
                } else if (settings_cursor == 2) {
                    char cur[128], next[128];
                    UpdaterGetRepo(cur, sizeof(cur));
                    if (ask_keyboard("GitHub Updates Repository (owner/repo)", cur, next, sizeof(next))) {
                        if (UpdaterSetRepo(next)) show_message("Saved", "Update repository updated.");
                        else show_message("Error", "Could not write update-repo.txt.");
                    }
                } else if (settings_cursor == 3) {
                    remove(CELESTE_DIR "/tmp/everest_update.yaml");
                    show_message("Cache Cleared", "Temporary mod database cache deleted.");
                }
            }
        }

        render_ui();
    }

    if (bg_upd_started && !bg_upd_joined) pthread_detach(bg_upd_thread);
    detail_clear_tex();
    music_shutdown();
    free(pack_mods);
    free(mod_updates);
    if (f_big) TTF_CloseFont(f_big);
    if (f_med) TTF_CloseFont(f_med);
    if (f_sml) TTF_CloseFont(f_sml);
    TTF_Quit();
    IMG_Quit();
    SDL_DestroyRenderer(ren);
    SDL_DestroyWindow(win);
    SDL_Quit();
    NetExit();
    psmExit();
    plExit();
    socketExit();

    if (launch_game_on_exit && envHasNextLoad()) {
        remove(CELESTE_DIR "/launch-manager.flag");
        remove(CELESTE_DIR "/switch-profile.flag");
        envSetNextLoad(CELESTE_NRO, CELESTE_NRO);
    } else if (restart_manager_on_exit && envHasNextLoad()) {
        envSetNextLoad("sdmc:/switch/celeste-nx-manager/celeste-nx-manager.nro",
                       "sdmc:/switch/celeste-nx-manager/celeste-nx-manager.nro");
    }
    return 0;
}
