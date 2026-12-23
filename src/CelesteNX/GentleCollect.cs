using System.Reflection;
using System.Runtime;
using Celeste;
using Celeste.Mod;
using Mono.Cecil.Cil;
using Monocle;
using MonoMod.Cil;

namespace CelesteNX;

/// <summary>
/// The game stops to look through its whole memory at every death and every change of scene.
/// With hundreds of megabytes of maps that takes seconds. The full stop is kept for when memory runs low.
/// </summary>
internal static class GentleCollect {
    private const long Low = 1100L << 20, High = 900L << 20, Settle = 16L << 20;
    /// <summary>Changed by the unattended measurements.</summary>
    public static long Enough = 96L << 20;
    /// <summary>Below this, a map is loaded without looking through everything: the images need the other cores. Changed by the unattended measurements.</summary>
    public static long Calm = 800L << 20;
    private static long lastAllocated, lastFull;
    private static bool started;

    public static void Load() {
        IL.Monocle.Engine.OnSceneTransition += SceneChange;
        IL.Celeste.Level.Reload += Reload;
    }

    public static void Unload() {
        IL.Monocle.Engine.OnSceneTransition -= SceneChange;
        IL.Celeste.Level.Reload -= Reload;
        GCSettings.LatencyMode = GCLatencyMode.Interactive;
    }

    private static void SceneChange(ILContext il) => Replace(il, nameof(SceneChanged));
    private static void Reload(ILContext il) => Replace(il, nameof(RoomRestarts));

    private static void Replace(ILContext il, string replacement) {
        var c = new ILCursor(il);
        if (!c.TryGotoNext(i => i.MatchCall(typeof(GC), nameof(GC.Collect))) || !c.Next!.Next.MatchCall(typeof(GC), nameof(GC.WaitForPendingFinalizers))) {
            Logger.Warn("CelesteNX", $"No collection found in {il.Method.Name}, left as it is");
            return;
        }
        c.Next.OpCode = OpCodes.Call;
        c.Next.Operand = il.Import(typeof(GentleCollect).GetMethod(replacement, BindingFlags.Static | BindingFlags.NonPublic)!);
        c.Index++;
        c.Next!.OpCode = OpCodes.Nop;
        c.Next.Operand = null;
    }

    // GC.Collect first waits until the search on the other cores is over, up to 1.6 s for a map that loads quickly.
    // The runtime itself does not wait when it looks at recent objects by its own decision: neither of its two flags asks for that.
    private static readonly Action<int, int, bool>? collect = Unflagged();
    private static Action<int, int, bool>? Unflagged() {
        try {
            return typeof(GC).GetMethod("_Collect", BindingFlags.Static | BindingFlags.NonPublic, [typeof(int), typeof(int), typeof(bool)])?.CreateDelegate<Action<int, int, bool>>();
        } catch (ArgumentException) { return null; }
    }

    private static void Recent() {
        if (collect != null) collect(1, 0, false);
        else GC.Collect(1, GCCollectionMode.Forced, true);
    }

    private static long Since => GC.GetTotalAllocatedBytes() - lastAllocated;

    private static void SceneChanged() {
        BusyEntities.Forget();
        if (Engine.Scene is Level) { LoadGroup.Settle(); TriggerCheck.Refresh(); }
        // Old objects with too many holes between them: .NET stops everything for more than a second to move them,
        // unless told that it must not. It then works on the other cores. While loading, the stop is shorter overall.
        if (Rooms.Collect) GCSettings.LatencyMode = Engine.Scene is Level ? GCLatencyMode.SustainedLowLatency : GCLatencyMode.Interactive;
        if (Full()) return;
        if (Engine.Scene is Level) {
            // Before the first picture of a level: sort what was just loaded. Otherwise the first two collections
            // while playing have to, and each stops the game for up to 0.6 s. An object moves up one generation each time.
            if (Since < Settle) return;
            Recent();
            Recent();
        } else {
            // Look through everything on the other cores, behind the loading screen or a menu. It takes one or two seconds, more than
            // the load of a small map: the first seconds of the game would be slower. So not at each map, unless memory runs low.
            if (Engine.Scene is LevelLoader && GC.GetTotalMemory(false) < Calm) return;
            long since = GC.GetTotalAllocatedBytes() - lastFull;
            if ((Engine.Scene is LevelLoader && GC.GetTotalMemory(false) < High ? since / 4 : since) < Enough) return;
            GC.Collect(2, GCCollectionMode.Forced, false, false);
            lastFull = GC.GetTotalAllocatedBytes();
        }
        lastAllocated = GC.GetTotalAllocatedBytes();
    }

    /// <summary>The menus replace their loading screen. The game itself does not look through its memory there.</summary>
    public static void MenusOpen() {
        if (started || !Rooms.Collect) return;
        // As before the first picture of a level: sort what was just loaded while the loading screen is still there. The menus stopped
        // for up to 0.7 s a few seconds later otherwise. Packing the whole memory here took 1.3 s, for nothing more to see.
        started = true;
        long before = GC.GetTotalMemory(false), begin = System.Diagnostics.Stopwatch.GetTimestamp();
        Recent();
        Recent();
        lastAllocated = GC.GetTotalAllocatedBytes();
        Logger.Info("CelesteNX", $"Memory sorted before the menus: {before >> 20} to {GC.GetTotalMemory(false) >> 20} MB in {System.Diagnostics.Stopwatch.GetElapsedTime(begin).TotalMilliseconds:0} ms");
    }

    // The screen is black: only look at what is recent, which is short. Looking through everything
    // on the other cores slows the game down after the player is back.
    internal static void RoomRestarts() {
        // While the curtain closes, a stop would show: once it is closed.
        if (RoomRestart.Later(RoomRestarts)) return;
        if (Full() || Since < Enough) return;
        Recent();
        lastAllocated = GC.GetTotalAllocatedBytes();
    }

    private static bool Full() {
        if (Rooms.Collect && GC.GetTotalMemory(false) <= Low) return false;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        lastAllocated = lastFull = GC.GetTotalAllocatedBytes();
        return true;
    }
}
