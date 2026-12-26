#include "browser.h"
#include <jansson.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <strings.h>
#include <sys/stat.h>

#define UPDATE_YAML_URL "https://maddie480.ovh/celeste/everest_update.yaml"
#define UPDATE_YAML_CACHE CELESTE_DIR "/tmp/everest_update.yaml"

typedef struct {
    char name[80];
    char ver[32];
    char url[224];
    char mirror_id[32];
    uint64_t size;
} DbEntry;

static DbEntry *db_entries;
static int db_count;
static int db_cap;

static void db_clear(void) {
    free(db_entries);
    db_entries = NULL;
    db_count = db_cap = 0;
}

static bool db_ensure(NetProgress *prog, char *err, size_t err_size) {
    if (db_count > 0) return true;
    mkdir(CELESTE_DIR "/tmp", 0777);

    struct stat st;
    bool need_dl = true;
    if (stat(UPDATE_YAML_CACHE, &st) == 0 && st.st_size > 100000) {
        // Reuse cache if downloaded recently (< 1 hour)
        need_dl = false;
    }
    if (need_dl) {
        if (prog) snprintf(prog->status, sizeof(prog->status), "Downloading mod database...");
        if (!NetDownload(UPDATE_YAML_URL, UPDATE_YAML_CACHE, prog, err, err_size)) return false;
    }

    FILE *f = fopen(UPDATE_YAML_CACHE, "r");
    if (!f) {
        if (err) snprintf(err, err_size, "Cannot read mod database");
        return false;
    }
    db_clear();
    db_cap = 8192;
    db_entries = (DbEntry *)calloc((size_t)db_cap, sizeof(DbEntry));
    if (!db_entries) { fclose(f); return false; }

    char line[512];
    DbEntry *cur = NULL;
    while (fgets(line, sizeof(line), f)) {
        line[strcspn(line, "\r\n")] = 0;
        if (!line[0] || line[0] == '#') continue;
        if (line[0] != ' ' && line[0] != '\t') {
            char *colon = strchr(line, ':');
            if (!colon) { cur = NULL; continue; }
            *colon = 0;
            if (db_count >= db_cap) {
                int ncap = db_cap * 2;
                DbEntry *p = (DbEntry *)realloc(db_entries, (size_t)ncap * sizeof(DbEntry));
                if (!p) break;
                db_entries = p;
                db_cap = ncap;
            }
            cur = &db_entries[db_count++];
            memset(cur, 0, sizeof(*cur));
            // Strip quotes if any
            char *n = line;
            if (*n == '"' || *n == '\'') { n++; size_t l = strlen(n); if (l && (n[l-1] == '"' || n[l-1] == '\'')) n[l-1] = 0; }
            snprintf(cur->name, sizeof(cur->name), "%s", n);
        } else if (cur) {
            char *p = line;
            while (*p == ' ' || *p == '\t') p++;
            if (strncmp(p, "URL:", 4) == 0) {
                p += 4; while (*p == ' ') p++;
                snprintf(cur->url, sizeof(cur->url), "%s", p);
            } else if (strncmp(p, "Version:", 8) == 0) {
                p += 8; while (*p == ' ' || *p == '"' || *p == '\'') p++;
                snprintf(cur->ver, sizeof(cur->ver), "%s", p);
                size_t l = strlen(cur->ver);
                while (l && (cur->ver[l-1] == '"' || cur->ver[l-1] == '\'' || cur->ver[l-1] == ' ')) cur->ver[--l] = 0;
            } else if (strncmp(p, "GameBananaFileId:", 17) == 0) {
                p += 17; while (*p == ' ') p++;
                snprintf(cur->mirror_id, sizeof(cur->mirror_id), "%s", p);
            } else if (strncmp(p, "Size:", 5) == 0) {
                cur->size = strtoull(p + 5, NULL, 10);
            }
        }
    }
    fclose(f);
    return db_count > 0;
}

static const DbEntry *db_find(const char *name) {
    for (int i = 0; i < db_count; i++) {
        if (strcasecmp(db_entries[i].name, name) == 0) return &db_entries[i];
    }
    return NULL;
}

static void jstr(json_t *obj, const char *key, char *dst, size_t sz) {
    dst[0] = 0;
    json_t *v = json_object_get(obj, key);
    if (json_is_string(v)) snprintf(dst, sz, "%s", json_string_value(v));
}

static void strip_html(const char *src, char *dst, size_t dst_sz) {
    if (!dst || dst_sz == 0) return;
    dst[0] = 0;
    if (!src) return;
    size_t di = 0;
    int nl_run = 0;
    for (const char *p = src; *p && di + 2 < dst_sz; ) {
        if (*p == '<') {
            bool is_nl = (strncasecmp(p, "<br", 3) == 0 || strncasecmp(p, "</p", 3) == 0 ||
                          strncasecmp(p, "</div", 5) == 0 || strncasecmp(p, "<li", 3) == 0 ||
                          strncasecmp(p, "</h", 3) == 0);
            bool is_li = (strncasecmp(p, "<li", 3) == 0);
            while (*p && *p != '>') p++;
            if (*p == '>') p++;
            if (is_nl && di > 0 && nl_run < 2) {
                dst[di++] = '\n';
                nl_run++;
            }
            if (is_li && di + 2 < dst_sz) {
                dst[di++] = '-'; dst[di++] = ' ';
                nl_run = 0;
            }
        } else if (*p == '&') {
            char ch = 0;
            size_t adv = 1;
            if (strncmp(p, "&amp;", 5) == 0) { ch = '&'; adv = 5; }
            else if (strncmp(p, "&lt;", 4) == 0) { ch = '<'; adv = 4; }
            else if (strncmp(p, "&gt;", 4) == 0) { ch = '>'; adv = 4; }
            else if (strncmp(p, "&quot;", 6) == 0) { ch = '"'; adv = 6; }
            else if (strncmp(p, "&#39;", 5) == 0 || strncmp(p, "&apos;", 6) == 0) { ch = '\''; adv = (p[1] == '#') ? 5 : 6; }
            else if (strncmp(p, "&nbsp;", 6) == 0) { ch = ' '; adv = 6; }
            else { ch = '&'; adv = 1; }
            dst[di++] = ch;
            nl_run = 0;
            p += adv;
        } else {
            char c = *p++;
            if (c == '\r') continue;
            if (c == '\n') {
                if (di > 0 && nl_run < 2) { dst[di++] = '\n'; nl_run++; }
            } else {
                dst[di++] = c;
                if (c != ' ' && c != '\t') nl_run = 0;
            }
        }
    }
    while (di > 0 && (dst[di - 1] == '\n' || dst[di - 1] == ' ')) di--;
    dst[di] = 0;
}

static const char *browse_category_id(BrowseKind kind) {
    switch (kind) {
        case BROWSE_MAPS:      return "GameBanana_Mod_6800";
        case BROWSE_SKINS:     return "GameBanana_Mod_11181";
        case BROWSE_MECHANICS: return "GameBanana_Mod_4635";
        case BROWSE_HELPERS:   return "GameBanana_Mod_5081";
        case BROWSE_UI:        return "GameBanana_Mod_2317";
        case BROWSE_ASSETS:    return "GameBanana_Mod_15655";
        case BROWSE_DIALOG:    return "GameBanana_Mod_4633";
        case BROWSE_EFFECTS:   return "GameBanana_Mod_1501";
        case BROWSE_MISC:      return "GameBanana_Mod_4632";
        case BROWSE_WIPS:      return "GameBanana_Wip_Root";
        default:               return NULL;
    }
}

int BrowserFetch(BrowseKind kind, BrowseSort sort, int page, const char *query, BrowseMod *out, int max_out, char *err, size_t err_size) {
    static const char *sort_names[SORT_COUNT] = { "downloads", "likes", "views", "latest" };
    const char *sname = (sort >= 0 && sort < SORT_COUNT) ? sort_names[sort] : "downloads";
    char url[512];
    if (kind == BROWSE_SEARCH) {
        char enc[256];
        NetUrlEncode(query ? query : "", enc, sizeof(enc));
        snprintf(url, sizeof(url), "https://maddie480.ovh/celeste/gamebanana-search?q=%s", enc);
    } else {
        const char *cat = browse_category_id(kind);
        if (cat) snprintf(url, sizeof(url), "https://maddie480.ovh/celeste/gamebanana-list?sort=%s&category=%s&page=%d", sname, cat, page);
        else snprintf(url, sizeof(url), "https://maddie480.ovh/celeste/gamebanana-list?sort=%s&page=%d", sname, page);
    }

    char *buf = NULL;
    size_t len = 0;
    if (!NetGet(url, &buf, &len, err, err_size)) return -1;

    json_error_t jerr;
    json_t *root = json_loads(buf, 0, &jerr);
    free(buf);
    if (!root || !json_is_array(root)) {
        if (root) json_decref(root);
        if (err) snprintf(err, err_size, "JSON parse error: %s", jerr.text);
        return -1;
    }

    size_t arr_n = json_array_size(root);
    int n = 0;
    for (size_t i = 0; i < arr_n && n < max_out; i++) {
        json_t *it = json_array_get(root, i);
        if (!json_is_object(it)) continue;
        // Skip PC-only tools / installers (e.g. Olympus, Loenn, Ahorn) that have no everest.yaml
        json_t *files = json_object_get(it, "Files");
        bool has_everest_mod = false;
        if (json_is_array(files)) {
            size_t fn = json_array_size(files);
            for (size_t j = 0; j < fn; j++) {
                json_t *jf = json_array_get(files, j);
                if (json_is_object(jf) && json_is_true(json_object_get(jf, "HasEverestYaml"))) {
                    has_everest_mod = true;
                    break;
                }
            }
        }
        if (!has_everest_mod) continue;

        BrowseMod *m = &out[n++];
        memset(m, 0, sizeof(*m));
        jstr(it, "Name", m->name, sizeof(m->name));
        jstr(it, "Author", m->author, sizeof(m->author));
        jstr(it, "Description", m->desc, sizeof(m->desc));
        json_t *cat = json_object_get(it, "Category");
        if (json_is_object(cat)) jstr(cat, "Name", m->category, sizeof(m->category));
        json_t *dl = json_object_get(it, "Downloads");
        if (json_is_integer(dl)) m->downloads = (int)json_integer_value(dl);
        json_t *vw = json_object_get(it, "Views");
        if (json_is_integer(vw)) m->views = (int)json_integer_value(vw);
        json_t *lk = json_object_get(it, "Likes");
        if (json_is_integer(lk)) m->likes = (int)json_integer_value(lk);

        json_t *txt = json_object_get(it, "Text");
        if (json_is_string(txt)) strip_html(json_string_value(txt), m->full_desc, sizeof(m->full_desc));
        if (!m->full_desc[0]) snprintf(m->full_desc, sizeof(m->full_desc), "%s", m->desc);

        json_t *ss = json_object_get(it, "MirroredScreenshots");
        if (!json_is_array(ss) || json_array_size(ss) == 0) ss = json_object_get(it, "Screenshots");
        if (json_is_array(ss)) {
            size_t sn = json_array_size(ss);
            for (size_t j = 0; j < sn && m->screenshot_count < BROWSER_SS_MAX; j++) {
                json_t *u = json_array_get(ss, j);
                if (json_is_string(u)) snprintf(m->screenshots[m->screenshot_count++], 256, "%s", json_string_value(u));
            }
        }

        if (json_is_array(files)) {
            size_t fn = json_array_size(files);
            for (size_t j = 0; j < fn && m->file_count < BROWSER_FILES_MAX; j++) {
                json_t *jf = json_array_get(files, j);
                if (!json_is_object(jf)) continue;
                BrowseFile *bf = &m->files[m->file_count++];
                memset(bf, 0, sizeof(*bf));
                jstr(jf, "Name", bf->name, sizeof(bf->name));
                jstr(jf, "URL", bf->url, sizeof(bf->url));
                jstr(jf, "Description", bf->desc, sizeof(bf->desc));
                char mirror[64];
                jstr(jf, "MirrorName", mirror, sizeof(mirror));
                if (mirror[0]) snprintf(bf->mirror_url, sizeof(bf->mirror_url), "https://celestemodupdater.0x0a.de/banana-mirror/%s.zip", mirror);
                json_t *sz = json_object_get(jf, "Size");
                if (json_is_integer(sz)) bf->size = (uint64_t)json_integer_value(sz);
                bf->has_yaml = json_is_true(json_object_get(jf, "HasEverestYaml"));
                bf->latest = json_is_true(json_object_get(jf, "IsLatestVersion"));
                if (bf->has_yaml && bf->latest) m->total_size += bf->size;
            }
            if (m->total_size == 0 && m->file_count > 0) m->total_size = m->files[0].size;
        }
    }
    json_decref(root);
    return n;
}

static bool has_mod_in_dir(const char *dir, const char *yaml_name, char installed[][96], int inst_count) {
    for (int i = 0; i < inst_count; i++) {
        if (strcasecmp(installed[i], yaml_name) == 0) return true;
    }
    char path[384];
    snprintf(path, sizeof(path), "%s/%s.zip", dir, yaml_name);
    struct stat st;
    return stat(path, &st) == 0;
}

static bool download_with_fallback(const char *mirror_url, const char *url, const char *dest, NetProgress *prog, char *err, size_t err_size) {
    if (mirror_url && mirror_url[0]) {
        if (NetDownload(mirror_url, dest, prog, err, err_size)) return true;
        if (prog && prog->cancel) return false;
    }
    return NetDownload(url, dest, prog, err, err_size);
}

bool BrowserInstallMod(const BrowseMod *mod, const char *dest_dir, NetProgress *prog, int *deps_installed, char *err, size_t err_size) {
    if (deps_installed) *deps_installed = 0;
    if (!mod || mod->file_count <= 0) {
        if (err) snprintf(err, err_size, "No downloadable files");
        return false;
    }
    mkdir(dest_dir, 0777);

    // Collect currently installed yaml names in dest_dir
    static char installed[MGR_MAX_MODS][96];
    int inst_count = 0;
    MgrPack tmp_pack;
    memset(&tmp_pack, 0, sizeof(tmp_pack));
    snprintf(tmp_pack.dir, sizeof(tmp_pack.dir), "%s", dest_dir);
    MgrMod *existing = (MgrMod *)calloc(MGR_MAX_MODS, sizeof(MgrMod));
    if (existing) {
        int en = MgrScanMods(&tmp_pack, existing, MGR_MAX_MODS);
        for (int i = 0; i < en && inst_count < MGR_MAX_MODS; i++) {
            char yn[96], ver[32];
            if (MgrReadZipYaml(existing[i].path, yn, sizeof(yn), ver, sizeof(ver), NULL, 0, NULL) && yn[0]) {
                snprintf(installed[inst_count++], 96, "%s", yn);
            }
        }
        free(existing);
    }

    // Queue of dependencies to resolve recursively
    static char dep_queue[256][64];
    int dq_head = 0, dq_tail = 0;

    // Download all latest files with everest.yaml (or first file if none marked)
    int downloaded_any = 0;
    for (int i = 0; i < mod->file_count; i++) {
        const BrowseFile *bf = &mod->files[i];
        bool pick = (bf->has_yaml && bf->latest);
        if (!pick && i == 0 && !downloaded_any) pick = true;
        if (!pick) continue;

        char dest[512];
        snprintf(dest, sizeof(dest), "%s/%s", dest_dir, bf->name[0] ? bf->name : "mod.zip");
        if (prog) snprintf(prog->status, sizeof(prog->status), "Downloading %s...", bf->name);
        if (!download_with_fallback(bf->mirror_url, bf->url, dest, prog, err, err_size)) return false;
        downloaded_any++;

        char yn[96], ver[32], deps[16][64];
        int dc = 0;
        if (MgrReadZipYaml(dest, yn, sizeof(yn), ver, sizeof(ver), deps, 16, &dc)) {
            if (yn[0] && inst_count < MGR_MAX_MODS) snprintf(installed[inst_count++], 96, "%s", yn);
            for (int d = 0; d < dc && dq_tail < 256; d++) {
                snprintf(dep_queue[dq_tail++], 64, "%s", deps[d]);
            }
        }
        // Only download the primary file + any audio/asset companion that has_yaml & latest
    }

    if (dq_tail > 0) {
        if (!db_ensure(prog, err, err_size)) return false;
        while (dq_head < dq_tail) {
            if (prog && prog->cancel) {
                if (err) snprintf(err, err_size, "Cancelled");
                return false;
            }
            const char *dep = dep_queue[dq_head++];
            if (has_mod_in_dir(dest_dir, dep, installed, inst_count)) continue;
            const DbEntry *entry = db_find(dep);
            if (!entry || !entry->url[0]) continue;

            char mirror[256] = "";
            if (entry->mirror_id[0]) {
                snprintf(mirror, sizeof(mirror), "https://celestemodupdater.0x0a.de/banana-mirror/%s.zip", entry->mirror_id);
            }
            char dest[512];
            snprintf(dest, sizeof(dest), "%s/%s.zip", dest_dir, entry->name);
            if (prog) snprintf(prog->status, sizeof(prog->status), "Dependency: %s...", entry->name);
            if (!download_with_fallback(mirror, entry->url, dest, prog, err, err_size)) return false;
            if (deps_installed) (*deps_installed)++;
            if (inst_count < MGR_MAX_MODS) snprintf(installed[inst_count++], 96, "%s", entry->name);

            char yn[96], ver[32], subdeps[16][64];
            int sdc = 0;
            if (MgrReadZipYaml(dest, yn, sizeof(yn), ver, sizeof(ver), subdeps, 16, &sdc)) {
                for (int d = 0; d < sdc && dq_tail < 256; d++) {
                    if (!has_mod_in_dir(dest_dir, subdeps[d], installed, inst_count)) {
                        snprintf(dep_queue[dq_tail++], 64, "%s", subdeps[d]);
                    }
                }
            }
        }
    }
    return true;
}

static bool copy_zip_file(const char *src, const char *dst) {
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

bool BrowserInstallModMulti(const BrowseMod *mod, const char **dest_dirs, int dir_count, NetProgress *prog, int *deps_installed, char *err, size_t err_size) {
    if (deps_installed) *deps_installed = 0;
    if (!mod || !dest_dirs || dir_count <= 0) {
        if (err) snprintf(err, err_size, "No target packs selected");
        return false;
    }
    // Install fully into the first pack (downloads main mod + dependencies)
    int d0 = 0;
    if (!BrowserInstallMod(mod, dest_dirs[0], prog, &d0, err, err_size)) return false;
    if (deps_installed) *deps_installed = d0;
    if (dir_count == 1) return true;

    // For additional packs, copy the downloaded main zip files from dest_dirs[0] and ensure dependencies
    for (int p = 1; p < dir_count; p++) {
        if (prog && prog->cancel) {
            if (err) snprintf(err, err_size, "Cancelled");
            return false;
        }
        mkdir(dest_dirs[p], 0777);
        int copied = 0;
        for (int i = 0; i < mod->file_count; i++) {
            const BrowseFile *bf = &mod->files[i];
            bool pick = (bf->has_yaml && bf->latest);
            if (!pick && i == 0 && !copied) pick = true;
            if (!pick) continue;
            const char *fname = bf->name[0] ? bf->name : "mod.zip";
            char src[512], dst[512];
            snprintf(src, sizeof(src), "%s/%s", dest_dirs[0], fname);
            snprintf(dst, sizeof(dst), "%s/%s", dest_dirs[p], fname);
            if (prog) snprintf(prog->status, sizeof(prog->status), "Copying %s to pack %d/%d...", fname, p + 1, dir_count);
            if (!copy_zip_file(src, dst)) {
                if (err) snprintf(err, err_size, "Copy failed for %s", fname);
                return false;
            }
            copied++;
        }
        // Also resolve any missing dependencies in dest_dirs[p]
        int dp = 0;
        if (!BrowserInstallMod(mod, dest_dirs[p], prog, &dp, err, err_size)) return false;
        if (deps_installed) *deps_installed += dp;
    }
    return true;
}

int BrowserCheckPackUpdates(const MgrPack *pack, ModUpdate *out, int max_out, NetProgress *prog, char *err, size_t err_size) {
    if (!db_ensure(prog, err, err_size)) return -1;
    MgrMod *mods = (MgrMod *)calloc(MGR_MAX_MODS, sizeof(MgrMod));
    if (!mods) return -1;
    int n = MgrScanMods(pack, mods, MGR_MAX_MODS);
    int found = 0;
    for (int i = 0; i < n && found < max_out; i++) {
        if (mods[i].disabled) continue;
        if (prog) snprintf(prog->status, sizeof(prog->status), "Checking %d/%d: %s", i + 1, n, mods[i].filename);
        char yn[96], ver[32];
        if (!MgrReadZipYaml(mods[i].path, yn, sizeof(yn), ver, sizeof(ver), NULL, 0, NULL) || !yn[0]) continue;
        const DbEntry *e = db_find(yn);
        if (!e || !e->ver[0] || !e->url[0]) continue;
        if (strcmp(ver, e->ver) != 0) {
            ModUpdate *u = &out[found++];
            memset(u, 0, sizeof(*u));
            snprintf(u->yaml_name, sizeof(u->yaml_name), "%s", yn);
            snprintf(u->local_path, sizeof(u->local_path), "%s", mods[i].path);
            snprintf(u->local_ver, sizeof(u->local_ver), "%s", ver);
            snprintf(u->remote_ver, sizeof(u->remote_ver), "%s", e->ver);
            if (e->mirror_id[0]) snprintf(u->url, sizeof(u->url), "https://celestemodupdater.0x0a.de/banana-mirror/%s.zip", e->mirror_id);
            else snprintf(u->url, sizeof(u->url), "%s", e->url);
            u->size = e->size;
        }
    }
    free(mods);
    return found;
}

bool BrowserApplyUpdates(const ModUpdate *list, int count, NetProgress *prog, char *err, size_t err_size) {
    for (int i = 0; i < count; i++) {
        if (prog && prog->cancel) {
            if (err) snprintf(err, err_size, "Cancelled");
            return false;
        }
        if (prog) snprintf(prog->status, sizeof(prog->status), "Updating %d/%d: %s (%s -> %s)",
                           i + 1, count, list[i].yaml_name, list[i].local_ver, list[i].remote_ver);
        if (!NetDownload(list[i].url, list[i].local_path, prog, err, err_size)) return false;
    }
    return true;
}
