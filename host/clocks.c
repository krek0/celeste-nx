// Speeds of the processor and the memory, for the loading screens and the few rooms that need more than a game usually gets.
// Never above what Nintendo itself uses: 1785 MHz for the processor (its loading mode), 1600 MHz for the memory,
// and for the graphics chip 460 MHz in the hands, 768 in the dock. The console goes back to its usual speeds as soon as it can.
#include <stdio.h>
#include <stdlib.h>
#include <switch.h>

enum { CPU, GPU, MEMORY, PARTS };
static const PcvModuleId modules[PARTS] = { PcvModuleId_CpuBus, PcvModuleId_GPU, PcvModuleId_EMC };
static ClkrstSession sessions[PARTS];
static bool changed[PARTS];
static int ready = -1;
static Mutex lock;

static bool Handheld(void) { return appletGetOperationMode() == AppletOperationMode_Handheld; }
static u32 Usual(int part) {
    if (part == CPU) return 1020000000;
    if (part == MEMORY) return Handheld() ? 1331200000 : 1600000000;
    return Handheld() ? 307200000 : 768000000;
}
static u32 Most(int part) {
    if (part == CPU) return 1785000000;
    if (part == MEMORY) return 1600000000;
    return Handheld() ? 460800000 : 768000000;
}

static void GiveBack(int part) {
    if (changed[part]) clkrstSetClockRate(&sessions[part], Usual(part));
    changed[part] = false;
}
void CelesteUsualSpeed(void) {
    mutexLock(&lock);
    for (int part = 0; part < PARTS; part++) GiveBack(part);
    mutexUnlock(&lock);
}

static bool Start(void) {
    if (ready >= 0) return ready;
    ready = 0;
    if (R_FAILED(clkrstInitialize())) return false;
    for (int part = 0; part < PARTS; part++) if (R_FAILED(clkrstOpenSession(&sessions[part], modules[part], 3))) return false;
    psmInitialize();
    u32 found[PARTS] = {0};
    for (int part = 0; part < PARTS; part++) clkrstGetClockRate(&sessions[part], &found[part]);
    printf("HOST speeds found: processor %u, graphics %u, memory %u MHz\n", found[CPU] / 1000000, found[GPU] / 1000000, found[MEMORY] / 1000000);
    atexit(CelesteUsualSpeed);
    return ready = 1;
}

// With a nearly empty battery the console refuses its own faster modes: so does this.
static bool Tired(void) {
    static u64 asked;
    static bool tired;
    const u64 now = armGetSystemTick();
    if (asked && armTicksToNs(now - asked) < 10000000000ull) return tired;
    asked = now;
    PsmBatteryVoltageState state;
    return tired = R_SUCCEEDED(psmGetBatteryVoltageState(&state)) && state != PsmBatteryVoltageState_Normal;
}

// Speed now, in MHz; 0 when unknown.
unsigned CelesteSpeed(int part) {
    u32 rate = 0;
    mutexLock(&lock);
    const bool known = part >= 0 && part < PARTS && Start() && R_SUCCEEDED(clkrstGetClockRate(&sessions[part], &rate));
    mutexUnlock(&lock);
    return known ? rate / 1000000 : 0;
}

// Asks for a speed in MHz, 0 for the usual one. The console only knows some speeds: takes the first one that is enough.
// Returns what it will be, or 0 when nothing changed.
unsigned CelesteSetSpeed(int part, unsigned mhz) {
    u32 rates[64], best = 0;
    s32 count = 0;
    PcvClockRatesListType type;
    if (part < 0 || part >= PARTS) return 0;
    mutexLock(&lock);
    if (!Start()) goto end;
    if (!mhz) { GiveBack(part); best = Usual(part); goto end; }
    if (Tired()) { GiveBack(part); goto end; }
    if (R_FAILED(clkrstGetPossibleClockRates(&sessions[part], rates, 64, &type, &count)) || type != PcvClockRatesListType_Discrete) goto end;
    const u32 most = Most(part), enough = mhz * 1000000 < most ? mhz * 1000000 : most;
    for (s32 i = 0; i < count; i++) if (rates[i] >= enough && rates[i] <= most && (!best || rates[i] < best)) best = rates[i];
    if (best && R_FAILED(clkrstSetClockRate(&sessions[part], best))) best = 0;
    if (best) changed[part] = true;
end:
    mutexUnlock(&lock);
    return best / 1000000;
}

// How busy the graphics chip was during the last 1/60 s, in thousandths, from the console itself. -1 when unknown.
int CelesteChipLoad(void) {
    static u32 chip;
    static int open = -1;
    u32 load = 0;
    if (open < 0) open = R_SUCCEEDED(nvInitialize()) && R_SUCCEEDED(nvOpen(&chip, "/dev/nvhost-ctrl-gpu"));
    // NVGPU_GPU_IOCTL_PMU_GET_GPU_LOAD, as Status Monitor Overlay reads it.
    return open && R_SUCCEEDED(nvIoctl(chip, 0x80044715, &load)) ? (int)load : -1;
}

// How long the calling thread ran since it started, in nanoseconds: the time it waited for something is not in it. 0 when unknown.
long long CelesteRunningTime(void) {
    static u32 kind;
    u64 ticks = 0;
    if (!kind) kind = hosversionAtLeast(13, 0, 0) ? InfoType_ThreadTickCount : InfoType_ThreadTickCountDeprecated;
    return R_SUCCEEDED(svcGetInfo(&ticks, kind, CUR_THREAD_HANDLE, UINT64_MAX)) ? (long long)armTicksToNs(ticks) : 0;
}

// Nintendo's own loading mode: processor at 1785 MHz, but a very slow graphics chip. Only while nothing is animated.
// The memory is not part of that mode, and loading is mostly memory. The console sets every speed again when the mode changes.
void CelesteSetLoadBoost(int enabled) {
    CelesteUsualSpeed();
    Result result = appletSetCpuBoostMode(enabled ? ApmCpuBoostMode_FastLoad : ApmCpuBoostMode_Normal);
    if (enabled) CelesteSetSpeed(MEMORY, 1600);
    printf("HOST load boost=%d result=%08x at %lu ms\n", enabled, result, armTicksToNs(armGetSystemTick()) / 1000000);
}

// Battery, for the measurements: milliamperes (negative when it empties) and millivolts, from its gauge. Only reads. Nothing useful when plugged in.
int CelesteBattery(int *milliamps, int *millivolts) {
    static I2cSession gauge;
    static int open = -1;
    if (open < 0) open = R_SUCCEEDED(i2cInitialize()) && R_SUCCEEDED(i2cOpenSession(&gauge, I2cDevice_Max17050));
    if (!open) return 0;
    s16 values[2];
    static const u8 registers[2] = { 0x0a, 0x09 }; // Current, VCell
    for (int i = 0; i < 2; i++) {
        // Commands: send one byte, the register; then receive two.
        const u8 commands[] = { 0 | I2cTransactionOption_Start << 6, 1, registers[i], (u8)(1 | I2cTransactionOption_All << 6), 2 };
        if (R_FAILED(i2csessionExecuteCommandList(&gauge, &values[i], 2, commands, sizeof(commands)))) return 0;
    }
    *milliamps = (int)(values[0] * 1.5625 / 10); // steps of 1.5625 microvolts, 5 milliohms, amplified twice
    *millivolts = (int)((u16)values[1] * 0.078125);
    return 1;
}
