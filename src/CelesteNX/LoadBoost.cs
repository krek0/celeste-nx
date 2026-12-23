using System.Runtime.InteropServices;
using Celeste;
using Celeste.Mod;
using Monocle;

namespace CelesteNX;

/// <summary>
/// Keeps the console's own loading mode (faster processor, slower graphics) while something is loading,
/// and only then: it is switched off before the player gets control.
/// </summary>
internal static class LoadBoost {
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern void CelesteSetLoadBoost(int enabled);

    private static bool active, starting;

    public static void Load() {
        // Not Engine.OnSceneTransition: the game does not call that one when the menu replaces its loading screen.
        On.Celeste.Celeste.OnSceneTransition += SceneTransition;
        On.Celeste.GameLoader.Begin += GameLoaderBegin;
        Everest.Events.GameLoader.OnLoadThread += Loaded;
    }

    public static void Unload() {
        On.Celeste.Celeste.OnSceneTransition -= SceneTransition;
        On.Celeste.GameLoader.Begin -= GameLoaderBegin;
        Everest.Events.GameLoader.OnLoadThread -= Loaded;
        Set(false);
    }

    private static void GameLoaderBegin(On.Celeste.GameLoader.orig_Begin orig, GameLoader self) {
        starting = true;
        orig(self); // Everest ends the startup boost here, with most of the loading still to come.
        if (starting) { active = false; Set(true); }
    }

    private static void Loaded() { starting = false; Set(false); }

    private static void SceneTransition(On.Celeste.Celeste.orig_OnSceneTransition orig, Celeste.Celeste self, Scene from, Scene to) {
        if (to is not GameLoader) Set(to is LevelLoader or OverworldLoader);
        orig(self, from, to);
        if (from is OverworldLoader && to is Overworld) GentleCollect.MenusOpen();
    }

    private static void Set(bool enabled) {
        if (active == enabled) return;
        active = enabled;
        try { CelesteSetLoadBoost(enabled ? 1 : 0); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }
}
