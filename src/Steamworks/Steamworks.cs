namespace Steamworks;

// The game bought on Steam asks this library for its language, its achievements and its statistics. There is no Steam on the console:
// these answers make it do what the version of itch.io does. Only what the game and Everest call is here.

public struct AppId_t(uint value) { public uint m_AppId = value; }
public struct SteamAPICall_t { public ulong m_SteamAPICall; }

public static class SteamAPI {
    public static bool RestartAppIfNecessary(AppId_t game) => false;
    public static bool Init() => true;
    public static void RunCallbacks() { }
}

public static class SteamApps {
    public static string GetCurrentGameLanguage() => "english";
}

public static class SteamUserStats {
    // Without them, the game never asks for a statistic.
    public static bool RequestCurrentStats() => false;
    public static SteamAPICall_t RequestGlobalStats(int days) => default;
    public static bool GetStat(string name, out int value) { value = 0; return false; }
    public static bool SetStat(string name, int value) => false;
    public static bool GetGlobalStat(string name, out long value) { value = 0; return false; }
    public static bool StoreStats() => false;
    public static bool GetAchievement(string name, out bool achieved) { achieved = false; return false; }
    public static bool SetAchievement(string name) => false;
}
