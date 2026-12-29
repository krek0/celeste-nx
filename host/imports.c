#include <stdio.h>
#include <stdlib.h>
#include <unistd.h>
#include <malloc.h>
#include <sys/stat.h>
#include <errno.h>
#include <SDL2/SDL.h>
#include <string.h>
#include "coreclr-libnx.h"
#include "nxvm.h"
#include "paths.h"
#include <switch.h>
extern void* monomod_libnx_exception_helper(int);
extern void* PAL_LoadLibraryDirect(const char*);
extern void* PAL_GetProcAddressDirect(void*,const char*);
extern int PAL_FreeLibraryDirect(void*);
extern void* CelesteFmodResolve(const char*,const char*);
extern unsigned __nx_nv_transfermem_size;
extern char *fake_heap_start, *fake_heap_end;
// Keep the console's own logo screen until SDL presents the first game frame
// (SWITCH_GLES_SwapWindow), as retail games do. Visible with a HOME menu entry.
bool __nx_applet_auto_notifyrunning = false;
// memory.c
extern void CelesteNativeMemory(uint64_t *used, uint64_t *taken);
extern uint64_t CelesteNativeFree(void), CelesteNativeLargest(void);
// For the size of the mountain in the menus.
int CelesteHandheld(void) { return appletGetOperationMode() == AppletOperationMode_Handheld; }
int CelesteSmallScreen(void) { return CelesteHandheld(); }
// The loading screen (loading.c) draws until the game creates its GL context.
// SDL then calls CelesteLoadingStop, which frees the display for the EGL surface.
extern void BootCacheStart(void);
extern void BootCacheSetListPath(const char *path);
extern void ShadersSetPaths(const char *index_path, const char *data_path);
extern void PacksScan(void); // packs.c
extern void LoadingChoosePack(u64); // loading.c
extern bool LoadingStart(u64);
extern int CelesteLoadingActive(void);
extern void CelesteLoadingStop(void), CelesteLoadingDone(void), CelesteLoadingWaitConfirm(void);
extern void CelesteLoadingStep(const char*, const char*, const char*);
extern const char *CelesteActiveProfile(void);
extern int CelesteLoadingDraw(unsigned char*, int);
// src/coreclr/vm/tieredcompilation.cpp, in patches/coreclr.patch
extern int CelesteHotMethods(void **methods, int start, int max);
extern int CelesteOptimizeEarly(void **methods, int count);
extern int CelesteBetterCompilations(void);
extern int CelesteRefusedCompilations(void);
extern int CelesteFirstMethods(void **methods, int start, int max);
extern int CelestePrepareMethods(void **methods, int count);
extern int CelesteHeapTypes(const char *path);
// bootcache.c
extern int CelestePackedBank(const char *path);
// clocks.c
extern unsigned CelesteSpeed(int part), CelesteSetSpeed(int part, unsigned mhz);
extern int CelesteChipLoad(void);
extern long long CelesteRunningTime(void);
extern void CelesteSetLoadBoost(int enabled);
extern int CelesteBattery(int *milliamps, int *millivolts);
// Everest restart hook (e.g. after toggling an Everest setting).
static bool start_again;
void HostStartAgain(void) { start_again = true; }
static void run_start_again(void) {
    u64 self = 0;
    if (!start_again) return;
    svcGetInfo(&self, InfoType_ProgramId, CUR_PROCESS_HANDLE, 0);
    if ((self >> 56) != 0x01) appletRestartProgram(NULL, 0);
}
// SDL_switchswkb.c, for KeyboardHint in src/CelesteNX
extern int SWITCH_KeyboardClosed(void);
// tls.c, for System.Net.Security
extern void *CelesteTlsOpen(const char*, const char*);
extern void CelesteTlsClose(void*), CelesteTlsEnd(void*), CelesteTlsReason(int, char*, int);
extern int CelesteTlsHandshake(void*, const void*, int), CelesteTlsWrong(void*), CelesteTlsTake(void*, void*, int), CelesteTlsWrite(void*, const void*, int);
extern int CelesteTlsRead(void*, const void*, int, void*, int, int*), CelesteTlsAbout(void*, char*, int);
// ahead.c
extern int CelesteAhead(void **functions, int count);
// jitinterface (compiled from coreclr/src/coreclr/tools/aot/jitinterface for on-Switch crossgen2)
extern void *AllocException(const void *message, int messageLength);
extern void FreeException(void *pException);
extern const void *GetExceptionMessage(const void *pException);
extern void *GetJitHost(void *pConfigProvider);
extern int JitCompileMethod(void **ppException, void *pJit, void *thisHandle, void **callbacks, void *methodInfo, unsigned flags, unsigned char **entryAddress, unsigned int *nativeSizeOfCode);
extern int JitGetProcessorFeatures(void);
extern void JitProcessShutdownWork(void *pJit);
extern void JitSetOs(void *pJit, int os);

// Bridge for crossgen2's clrjitilc imports: CoreCLR already initialized the in-process ARM64 RyuJIT.
static void *celeste_crossgen_jitStartup(void *host) { (void)host; return NULL; }
static void *celeste_crossgen_getJit(void) { return coreclr_libnx_get_jit(); }
static unsigned int celeste_crossgen_getLikelyClasses(void *a, unsigned int b, void *c, unsigned int d, void *e, int f) { (void)a;(void)b;(void)c;(void)d;(void)e;(void)f; return 0; }
static unsigned int celeste_crossgen_getLikelyMethods(void *a, unsigned int b, void *c, unsigned int d, void *e, int f) { (void)a;(void)b;(void)c;(void)d;(void)e;(void)f; return 0; }

static bool updater_mode = false;
const char *HostEntryAssembly(void) { return updater_mode ? "system/SwitchUpdater.dll" : NULL; }

extern void CelesteUsualSpeed(void);
extern void LoadingMusicWait(void);
extern void UpdaterIoStart(void);
extern void UpdaterIoStats(void);
int HostCanAutoRestart(void) {
    if (envHasNextLoad()) return 0;
    u64 self = 0;
    svcGetInfo(&self, InfoType_ProgramId, CUR_PROCESS_HANDLE, 0);
    return (self >> 56) != 0x01 ? 1 : 0;
}
void HostUpdaterExit(int restart) {
    UpdaterIoStats();
    LoadingMusicWait();
    CelesteLoadingStop();
    CelesteUsualSpeed();
    fflush(NULL);
    if (restart && !envHasNextLoad()) {
        u64 self = 0;
        svcGetInfo(&self, InfoType_ProgramId, CUR_PROCESS_HANDLE, 0);
        if ((self >> 56) != 0x01) {
            appletRestartProgram(NULL, 0);
        }
    }
}
// The same library has several names: SDL2, SDL2.dll, libSDL2-2.0.so.0.
static bool same(const char *asked,const char *name) {
    if(!strncmp(asked,"lib",3))asked+=3;
    size_t n=strlen(name);
    return !strncmp(asked,name,n)&&(!asked[n]||asked[n]=='.'||asked[n]=='-');
}
void* HostResolvePInvoke(const char *library,const char *entry){
    if(library && entry && !strcmp(library,"__Internal")) {
#define EXPORT(name) if(!strcmp(entry,#name))return (void*)name
        EXPORT(coreclr_libnx_get_jit);EXPORT(coreclr_libnx_jit_get_compile_callback);EXPORT(coreclr_libnx_jit_set_compile_callback);
        EXPORT(coreclr_libnx_memory_granularity);EXPORT(coreclr_libnx_memory_allocate);EXPORT(coreclr_libnx_memory_free);
        EXPORT(coreclr_libnx_memory_readable);EXPORT(coreclr_libnx_memory_patch);EXPORT(monomod_libnx_exception_helper);
        EXPORT(CelesteHotMethods);EXPORT(CelesteOptimizeEarly);EXPORT(CelesteBetterCompilations);EXPORT(CelesteSetLoadBoost);EXPORT(CelesteHandheld);EXPORT(CelesteNativeMemory);EXPORT(CelesteNativeFree);EXPORT(CelesteNativeLargest);EXPORT(CelesteLoadingStep);EXPORT(CelesteLoadingDone);EXPORT(CelesteLoadingWaitConfirm);EXPORT(CelesteLoadingDraw);EXPORT(CelesteActiveProfile);
        EXPORT(CelesteRefusedCompilations);EXPORT(CelesteFirstMethods);EXPORT(CelestePrepareMethods);EXPORT(CelesteHeapTypes);
        EXPORT(HostStartAgain);EXPORT(HostCanAutoRestart);EXPORT(HostUpdaterExit);EXPORT(SWITCH_KeyboardClosed);EXPORT(CelesteTlsOpen);EXPORT(CelesteTlsClose);EXPORT(CelesteTlsEnd);EXPORT(CelesteTlsReason);EXPORT(CelesteTlsHandshake);
        EXPORT(CelesteTlsWrong);EXPORT(CelesteTlsTake);EXPORT(CelesteTlsWrite);EXPORT(CelesteTlsRead);EXPORT(CelesteTlsAbout);
        EXPORT(CelesteAhead);EXPORT(CelestePackedBank);
        EXPORT(CelesteSpeed);EXPORT(CelesteSetSpeed);EXPORT(CelesteChipLoad);EXPORT(CelesteRunningTime);EXPORT(CelesteBattery);
#undef EXPORT
    }
    if(!library||!entry)return 0;
    if(!strcmp(library,"clrjitilc") || !strncmp(library,"clrjit",6)) {
        if(!strcmp(entry,"jitStartup")) return (void*)celeste_crossgen_jitStartup;
        if(!strcmp(entry,"getJit")) return (void*)celeste_crossgen_getJit;
        if(!strcmp(entry,"getLikelyClasses")) return (void*)celeste_crossgen_getLikelyClasses;
        if(!strcmp(entry,"getLikelyMethods")) return (void*)celeste_crossgen_getLikelyMethods;
        return 0;
    }
    if(!strcmp(library,"jitinterface") || !strncmp(library,"jitinterface_",13) || !strncmp(library,"libjitinterface",15)) {
#define JEXPORT(name) if(!strcmp(entry,#name)) return (void*)name
        JEXPORT(AllocException); JEXPORT(FreeException); JEXPORT(GetExceptionMessage);
        JEXPORT(GetJitHost); JEXPORT(JitCompileMethod); JEXPORT(JitGetProcessorFeatures);
        JEXPORT(JitProcessShutdownWork); JEXPORT(JitSetOs);
#undef JEXPORT
        return 0;
    }
    void *audio=CelesteFmodResolve(same(library,"fmod")?"fmod":same(library,"fmodstudio")?"fmodstudio":library,entry);if(audio)return audio;
    static const char *const names[]={"SDL2","FNA3D","FAudio","theorafile","theorafilebun","lua54"};
    bool ours=false;for(unsigned i=0;i<sizeof(names)/sizeof(*names);i++)ours|=same(library,names[i]);
    if(!ours)return 0;
    void *module=PAL_LoadLibraryDirect(0);if(!module)return 0;
    void *result=PAL_GetProcAddressDirect(module,entry);PAL_FreeLibraryDirect(module);
    if(!result)printf("HOST %s has no function %s\n",library,entry);
    return result;
}

// SDL's homebrew preference policy uses cwd. Keep saves private to this port.
int HostConfigureApplication(void) {
    u64 application_start = armGetSystemTick();
    HostBaseDirInit(NULL);
    {
        char p1[320], p2[320];
        HostPath(p1, sizeof(p1), "system");
        mkdir(p1, 0777);
        HostPath(p1, sizeof(p1), "system/boot-list.txt");
        BootCacheSetListPath(p1);
        HostPath(p1, sizeof(p1), "system/shaders.idx");
        HostPath(p2, sizeof(p2), "system/shaders.bin");
        ShadersSetPaths(p1, p2);
    }
    CelesteSetLoadBoost(1);
    {
        char upd_flag[320];
        struct stat ust;
        HostPath(upd_flag, sizeof(upd_flag), "system/update-everest.flag");
        if (stat(upd_flag, &ust) != 0) HostPath(upd_flag, sizeof(upd_flag), "update-everest.flag");
        if (stat(upd_flag, &ust) == 0) {
            updater_mode = true;
            setenv("DOTNET_JitNoInline", "1", 1);
            printf("HOST update-everest.flag detected: entering SwitchUpdater mode\n");
        }
    }
    if (updater_mode) {
        UpdaterIoStart();
    } else {
        atexit(run_start_again);
        PacksScan();
        LoadingChoosePack(application_start);
        application_start = armGetSystemTick();
        BootCacheStart();
    }
#ifdef CELESTE_NXLINK_STDIO
    // Optional test transport already provided by libnx and the nxlink launcher.
    // Keep BSD/socket lifetime through process exit, including runtime workers.
    Result network = socketInitializeDefault();
    if (R_FAILED(network)) {
        fprintf(stderr, "HOST nxlink socket initialization failed result=%08x\n", network);
        return 1;
    }
    if (nxlinkStdio() < 0) {
        perror("HOST nxlink stdout/stderr connection");
        return 1;
    }
    printf("HOST live nxlink stdout/stderr enabled\n");
#endif
    // Set libnx's supported NV service budget before the graphics driver starts.
    __nx_nv_transfermem_size = (unsigned)CELESTE_NV_TRANSFER_MIB << 20;
    printf("HOST NV transfer memory=%u\n", __nx_nv_transfermem_size);
    if (!LoadingStart(application_start)) printf("HOST loading screen absent\n");
    // libnx reserves the native heap up front; mallinfo's current arena is not
    // the whole available heap. Report the actual loader/libnx-provided extent.
    printf("HOST native heap extent=%zu\n", (size_t)(fake_heap_end - fake_heap_start));
    // Configure the existing shared allocator before CoreCLR/BCL initialize it.
    // This is physical data backing, separate from native graphics, audio and
    // executable-code allocations. The runtime's GC reads this actual capacity.
    const size_t managed_pool = (size_t)CELESTE_MANAGED_POOL_MIB << 20;
    if (!nxvm_init_protected(managed_pool) || nxvm_stats().capacity != managed_pool) {
        fprintf(stderr, "HOST managed pool initialization failed requested=%zu actual=%zu\n",
                managed_pool, nxvm_stats().capacity);
        return 1;
    }
    printf("HOST managed pool=%zu virtual arena=%zu\n", managed_pool, nxvm_virtual_capacity());
    // Use the upstream GC tuning option, without changing reservation semantics.
    // Keep room in the shared arena for GC bookkeeping and other PAL/BCL users.
    const size_t gc_region = (size_t)CELESTE_GC_REGION_MIB << 20;
    if (gc_region + ((size_t)64 << 20) > nxvm_virtual_capacity()) {
        fprintf(stderr, "HOST GC region leaves insufficient shared virtual space\n");
        return 1;
    }
    char region_config[32];
    snprintf(region_config, sizeof(region_config), "%zx", gc_region);
    if (setenv("DOTNET_GCRegionRange", region_config, 1) != 0) return 1;
    printf("HOST configured GC region=%zu\n", gc_region);
    // The default limit is 75% of the pool, 1152 MiB of 1536, less than the region set aside just above.
    // Large pictures then fail with an out of memory error on the heaviest maps. dotnet-env.txt can change it.
    if (setenv("DOTNET_GCHeapHardLimit", region_config, 1) != 0) return 1;
    // By default the three heaps take 4 MiB, or 32 MiB for large objects, at a time. The region was used up with
    // 180 MiB of it empty, and then .NET stops the game for more than a second to move everything together.
    if (setenv("DOTNET_GCRegionSize", "100000", 1) != 0) return 1;
    char tmp_dir[320], env_file[320], expected_prefs[280];
    if (chdir(HostSdDir()) != 0) { perror("Celeste working directory"); return 1; }
    HostPath(tmp_dir, sizeof(tmp_dir), "system/tmp");
    if (mkdir(tmp_dir, 0777) != 0 && errno != EEXIST) {
        perror("Celeste temporary directory"); return 1;
    }
    struct stat temp;
    if (stat(tmp_dir, &temp) != 0 || !S_ISDIR(temp.st_mode)) return 1;
    snprintf(expected_prefs, sizeof(expected_prefs), "%s/system/tmp", HostBaseDir());
    setenv("TMPDIR", expected_prefs, 1);
    // Existing Everest option: preserve the error log without launching a viewer.
    setenv("EVEREST_NO_ERRORLOG_ON_CRASH", "1", 1);
    // log.txt already has these lines, and standard output is a file next to it.
    setenv("EVEREST_LOG_FILE_ONLY", "1", 1);
    setenv("FNA3D_FORCE_DRIVER", "OpenGL", 1);
    setenv("FNA_AUDIO_DISABLE_SOUND", "1", 1);
    setenv("FNA3D_OPENGL_DISABLE_LATESWAPTEAR", "1", 1);
    // Managed files are precompiled for this runtime. Without the extra profiling
    // tier the console optimizes the hot methods much sooner.
    setenv("DOTNET_ReadyToRun", "1", 1);
    // There is no data about languages here (ICU). Mods ask for "en-US" by name: they get the neutral rules, not an error.
    setenv("DOTNET_SYSTEM_GLOBALIZATION_PREDEFINED_CULTURES_ONLY", "0", 1);
    setenv("DOTNET_TieredPGO", "0", 1);
    // The compiler notes each inlined method for profilers that would come later, under a lock that its threads wait for.
    setenv("DOTNET_ProfApi_RejitOnAttach", "0", 1);
    // By default hot methods stay slow until 100 ms pass without any new method:
    // that hardly happens while loading, and the first room started at 8 fps.
    setenv("DOTNET_TC_CallCountingDelayMs", "0", 1);
    // The default 6 MB for new objects means 680 collections while loading, and pauses while playing.
    setenv("DOTNET_GCgen0size", "0x4000000", 1);
    // Parallel collection on the three application cores. Leave scheduling
    // to Horizon. The optional settings below can still override these defaults.
    setenv("DOTNET_gcServer", "1", 1);
    setenv("DOTNET_GCHeapCount", "3", 1);
    setenv("DOTNET_GCNoAffinitize", "1", 1);
    // Optional settings for measurements, one per line: DOTNET_name=value, CELESTE64_name=value or FNA3D_name=value.
    HostPath(env_file, sizeof(env_file), "system/dotnet-env.txt");
    FILE *settings = fopen(env_file, "r");
    if (settings) {
        char line[256];
        while (fgets(line, sizeof(line), settings)) {
            line[strcspn(line, "\r\n")] = 0;
            char *value = strchr(line, '=');
            if (!value || (strncmp(line, "DOTNET_", 7) != 0 && strncmp(line, "CELESTE64_", 10) != 0 && strncmp(line, "FNA3D_", 6) != 0)) continue;
            *value++ = 0;
            setenv(line, value, 1);
            printf("HOST setting %s=%s\n", line, value);
        }
        fclose(settings);
    }
    char *prefs = SDL_GetPrefPath(NULL, "Celeste");
    printf("HOST SDL=%s preferences=%s\n", SDL_GetPlatform(), prefs ? prefs : "(null)");
    snprintf(expected_prefs, sizeof(expected_prefs), "%s/", HostBaseDir());
    int failed = !prefs || strcmp(prefs, expected_prefs);
    SDL_free(prefs);
    return failed != 0;
}
