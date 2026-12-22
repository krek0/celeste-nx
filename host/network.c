// The network is asked for when something first wants it, by the runtime (pal_networking.c, in patches/coreclr.patch).
// A game that never uses it starts nothing. Without a connection the answer comes at once, or after the few seconds
// that the console needs to say so; it is asked again later, for somebody who turns the network on in the meantime.
#include <stdio.h>
#include <switch.h>

#define AGAIN 5     // Seconds before asking again
#define PATIENCE 8  // Seconds for the console to connect

static Mutex lock;
static bool sockets;
static NifmRequest request;
static u64 refused;

static bool connected(void) {
    NifmInternetConnectionType type; NifmInternetConnectionStatus status; u32 strength;
    return R_SUCCEEDED(nifmGetInternetConnectionStatus(&type, &strength, &status)) && status == NifmInternetConnectionStatus_Connected;
}

// 1 when there is a network.
int HostNetworkReady(void) {
    static bool asked;
    mutexLock(&lock);
    bool good = sockets && connected();
    if (!good && refused && armTicksToNs(armGetSystemTick() - refused) < AGAIN * 1000000000ULL) { mutexUnlock(&lock); return 0; }
    if (!good) {
        Result rc = asked ? 0 : nifmInitialize(NifmServiceType_User);
        if (R_SUCCEEDED(rc) && !asked) {
            rc = nifmCreateRequest(&request, true);
            asked = R_SUCCEEDED(rc);
            if (!asked) nifmExit();
        }
        if (R_SUCCEEDED(rc) && !connected() && R_SUCCEEDED(rc = nifmRequestSubmit(&request))) {
            const u64 start = armGetSystemTick();
            while (!connected() && armTicksToNs(armGetSystemTick() - start) < PATIENCE * 1000000000ULL) {
                NifmRequestState state;
                if (R_FAILED(nifmGetRequestState(&request, &state)) || state == NifmRequestState_Invalid || state == NifmRequestState_Unknown1) break;
                svcSleepThread(50000000);
            }
        }
        good = R_SUCCEEDED(rc) && connected();
        if (good && !sockets) {
            // A call that waits keeps a session of the service for itself. A mod that listens on several threads would stop all the others with the usual 3.
            // Everything that is on its way shares this memory (6.4 MB, 2 usually): 16 connections used it up, and a site on another continent
            // sends no more at a time than what one of them can hold.
            SocketInitConfig config = *socketGetDefaultInitConfig();
            config.num_bsd_sessions = 12;
            config.tcp_rx_buf_size = 128 << 10;
            config.tcp_rx_buf_max_size = 512 << 10;
            config.sb_efficiency = 8;
            rc = socketInitialize(&config);
            good = sockets = R_SUCCEEDED(rc);
        }
        refused = good ? 0 : armGetSystemTick();
        printf("HOST network: %s, %08x\n", good ? "ready" : "none", rc);
    }
    mutexUnlock(&lock);
    return good;
}
