using System.Diagnostics;
using System.Reflection;
using Celeste;
using Celeste.Mod;
using Microsoft.Xna.Framework;
using Monocle;
using MonoMod.RuntimeDetour;

namespace CelesteNX;

/// <summary>
/// Many mods only add their hooks when a level that needs them starts to load, often a hundred at once,
/// and each one compiles a method of the game again. Compile these methods once, on several cores.
/// Hooks added before the game's own code are in place when it starts, as they would be otherwise.
/// The same when the first room is made and when a map is left: mods put and remove others there.
/// What only runs once somebody plays waits for the end of all that: most mods change the update of the player.
/// </summary>
internal static class LoadGroup {
    private static bool open, beginning, waiting;
    private static long start;

    private delegate void Loading(LevelLoader self, Session session, Vector2? startPosition);
    private static Hook? inner, outer, starting, leaving, leavingBegin, overworld, roomInner, roomOuter;
    private static MethodBase Loader => typeof(LevelLoader).GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
        new[] { typeof(Session), typeof(Vector2?) }) ?? throw new MissingMethodException("LevelLoader");

    // Hooks with a configuration, which those of older mods always get, run first, and the others then run from the newest to the oldest.
    /// <summary>Call it before other mods load: the oldest hook without a configuration is the closest to the game.</summary>
    public static void LoadInner() {
        inner = new Hook(Loader, (Action<Loading, LevelLoader, Session, Vector2?>) Inner);
        roomInner = new Hook(Room, (Action<Making, Level, Player.IntroTypes, bool>) RoomInner);
    }
    private delegate void Making(Level self, Player.IntroTypes intro, bool isFromLoader);
    private static MethodBase Room => typeof(Level).GetMethod("LoadLevel", [typeof(Player.IntroTypes), typeof(bool)]) ?? throw new MissingMethodException("LoadLevel");
    /// <summary>Call it once all mods are loaded.</summary>
    public static void LoadOuter() {
        var first = new DetourConfig("CelesteNXGroup", int.MaxValue, null, null, int.MaxValue);
        outer = new Hook(Loader, (Action<Loading, LevelLoader, Session, Vector2?>) Outer, first);
        roomOuter = new Hook(Room, (Action<Making, Level, Player.IntroTypes, bool>) RoomOuter, first);
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        starting = new Hook(typeof(LevelLoader).GetMethod("StartLevel", any, Type.EmptyTypes) ?? throw new MissingMethodException("StartLevel"), (Action<Action<LevelLoader>, LevelLoader>) Starting, first);
        leaving = new Hook(typeof(LevelExit).GetConstructor(any, [typeof(LevelExit.Mode), typeof(Session), typeof(HiresSnow)]) ?? throw new MissingMethodException("LevelExit"),
            (Action<Exit, LevelExit, LevelExit.Mode, Session, HiresSnow?>) Leaving, first);
        leavingBegin = new Hook(typeof(LevelExit).GetMethod("Begin", any, Type.EmptyTypes) ?? throw new MissingMethodException("LevelExit.Begin"),
            (Action<Action<LevelExit>, LevelExit>) LeavingBegin, first);
        overworld = new Hook(typeof(OverworldLoader).GetConstructor(any, [typeof(Overworld.StartMode), typeof(HiresSnow)]) ?? throw new MissingMethodException("OverworldLoader"),
            (Action<OverworldCtor, OverworldLoader, Overworld.StartMode, HiresSnow?>) OverworldLoading, first);
    }
    private delegate void Exit(LevelExit self, LevelExit.Mode mode, Session session, HiresSnow? snow);
    private delegate void OverworldCtor(OverworldLoader self, Overworld.StartMode startMode, HiresSnow? snow);

    public static void Unload() {
        inner?.Dispose();
        outer?.Dispose();
        starting?.Dispose();
        leaving?.Dispose();
        leavingBegin?.Dispose();
        overworld?.Dispose();
        roomInner?.Dispose();
        roomOuter?.Dispose();
        inner = outer = starting = leaving = leavingBegin = overworld = roomInner = roomOuter = null;
    }

    private static void Outer(Loading orig, LevelLoader self, Session session, Vector2? startPosition) {
        DetourManager.KeepBodies = true; // The mods are loaded: from now on the same hooks come and go with the maps.
        Open(OfGame);
        try { orig(self, session, startPosition); }
        finally { Close(Later); }
    }

    // A map that starts again: the level before is drawn once more, maybe with images that a mod has just thrown away with its hook.
    private static Func<MethodBase, bool>? Later => Engine.Scene is Level ? null : Played;

    // The game makes the first room here, with what mods just added to it: only what runs once somebody plays can wait.
    private static void Starting(Action<LevelLoader> orig, LevelLoader self) {
        beginning = true;
        Open(WhilePlaying);
        try { orig(self); }
        finally {
            beginning = false;
            // It changes one of the largest methods again when a mod did: once for both.
            TriggerCheck.Refresh();
            Close(null);
        }
    }

    // Some mods add theirs just before the first room is made, and the game needs them for it.
    private static void RoomOuter(Making orig, Level self, Player.IntroTypes intro, bool isFromLoader) {
        if (beginning) Open(OfGame);
        orig(self, intro, isFromLoader);
    }
    private static void RoomInner(Making orig, Level self, Player.IntroTypes intro, bool isFromLoader) {
        if (beginning) { Close(WhilePlaying); open = true; }
        orig(self, intro, isFromLoader);
    }

    private static void Leaving(Exit orig, LevelExit self, LevelExit.Mode mode, Session session, HiresSnow? snow) {
        bool already = open;
        if (!already) Open(OfGame);
        try { orig(self, mode, session, snow); }
        finally { if (!already) Close(null); }
    }

    private static void LeavingBegin(Action<LevelExit> orig, LevelExit self) {
        bool already = open;
        if (!already) Open(OfGame);
        try { orig(self); }
        finally { if (!already) Close(null); }
    }

    private static void OverworldLoading(OverworldCtor orig, OverworldLoader self, Overworld.StartMode startMode, HiresSnow? snow) {
        bool already = open;
        if (!already) Open(OfGame);
        try { orig(self, startMode, snow); }
        finally { if (!already) Close(null); }
    }

    /// <summary>What draws, what runs at each picture, and the routines, which advance at each picture too.</summary>
    internal static bool WhilePlaying(MethodBase method) => OfGame(method)
        && (method.Name.EndsWith("Update", StringComparison.Ordinal) || method.Name.Contains("Render", StringComparison.Ordinal) || method.Name == "MoveNext");

    /// <summary>The same, of what does not run yet while a map loads.</summary>
    private static bool Played(MethodBase method) {
        if (!WhilePlaying(method)) return false;
        Type type = method.DeclaringType!;
        while (type.DeclaringType is { } around) type = around;
        return type == typeof(Level) || typeof(Entity).IsAssignableFrom(type);
    }

    /// <summary>A level is there without what comes before it: nothing waits any longer.</summary>
    public static void Settle() { if (waiting) { open = true; Close(null); } }

    // Some mods add their hooks before the game's own code, others after it, while another thread already loads the level.
    private static void Inner(Loading orig, LevelLoader self, Session session, Vector2? startPosition) {
        bool grouped = open;
        Close(Later);
        orig(self, session, startPosition);
        if (grouped) Open(OfGame);
    }

    private static void Open(Func<MethodBase, bool> waits) {
        if (!open) start = Stopwatch.GetTimestamp();
        open = true;
        DetourManager.DeferUpdates(Here(waits));
    }
    private static Func<MethodBase, bool> Here(Func<MethodBase, bool> waits) {
        int thread = Environment.CurrentManagedThreadId;
        return method => Environment.CurrentManagedThreadId == thread && waits(method);
    }

    private static void Close(Func<MethodBase, bool>? keep) {
        if (!open) return;
        open = false;
        waiting = keep != null;
        TimeSpan hooked = Stopwatch.GetElapsedTime(start);
        int reused = DetourManager.BodiesReused;
        IReadOnlyList<Exception> errors = DetourManager.ApplyDeferredUpdates(Math.Clamp(Environment.ProcessorCount, 1, 3), out int methods, keep == null ? null : Here(keep));
        foreach (Exception error in errors) {
            Logger.Error("CelesteNX", "A hook that a mod added for this level could not be applied");
            Logger.LogDetailed(error);
        }
        if (methods > 0) Logger.Info("CelesteNX", $"Hooks for this level: {hooked.TotalMilliseconds:0} ms, then {methods} methods, {DetourManager.BodiesReused - reused} known, in {(Stopwatch.GetElapsedTime(start) - hooked).TotalMilliseconds:0} ms");
    }

    /// <summary>Mods may call their own methods in the meantime: only those of the game wait.</summary>
    internal static bool OfGame(MethodBase method) => method.DeclaringType is { } type && type.Assembly == typeof(global::Celeste.Celeste).Assembly
        && type.FullName?.StartsWith("Celeste.Mod.") == false;
}
