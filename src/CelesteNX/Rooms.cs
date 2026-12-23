using System.Runtime.CompilerServices;
using Celeste;
using Celeste.Mod;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;

namespace CelesteNX;

/// <summary>
/// Speeds up very large rooms without changing what they do or show. The frequent work is built
/// into this port's Everest and FNA: hooking functions called thousands of times per step costs
/// more than it saves on the console. This only decides when to use it.
/// </summary>
public static class Rooms {
    /// <summary>Each part can be switched off while playing, for comparisons.</summary>
    public static bool Cull = true, Lights = true, Lists = true, Collect = true;
    /// <summary>Set by the unattended measurements.</summary>
    public static bool Count;

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "bounds")] internal static extern ref Rectangle? Bounds(LightOcclude light);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "components")] internal static extern ref List<Component> All(ComponentList list);

    internal static void Load() {
        On.Celeste.Level.BeforeRender += Before;
        On.Celeste.Level.Render += Main;
        On.Monocle.Entity.Awake += Awake;
        Try("collections", GentleCollect.Load);
        Try("the mountain", MountainSize.Load);
        Try("the mountain under the options", MountainPace.Load);
    }

    // The game works without any of these: one that fails must not take it down.
    private static void Try(string what, Action load) {
        try { load(); }
        catch (Exception e) {
            Logger.Error("CelesteNX", $"No shortcut for {what}, the usual code runs");
            Logger.LogDetailed(e, "CelesteNX");
        }
    }

    internal static void Initialize() {
        Try("removed entities", EntityRemoval.Load);
        Try("names of decals", DecalNames.Load);
        Try("collisions", TriggerCheck.Load);
        Try("idle entities", BusyEntities.Load);
        Try("unchanged entities", Untouched.Load);
    }

    internal static void Unload() {
        On.Celeste.Level.BeforeRender -= Before;
        On.Celeste.Level.Render -= Main;
        On.Monocle.Entity.Awake -= Awake;
        GentleCollect.Unload();
        MountainSize.Unload();
        MountainPace.Unload();
        EntityRemoval.Unload();
        DecalNames.Unload();
        TriggerCheck.Unload();
        BusyEntities.Unload();
        Untouched.Unload();
    }

    private static void Awake(On.Monocle.Entity.orig_Awake orig, Entity self, Scene scene) {
        orig(self, scene);
        if (Lights && self.Components.Count >= LightGroup.Minimum) LightGroup.Attach(self);
    }

    // The test uses the current view and transform, so it is exact in every pass: water, reflections, lights...
    private static void Before(On.Celeste.Level.orig_BeforeRender orig, Level self) {
        SpriteBatch.CullOffscreen = Cull;
        try { orig(self); }
        finally { SpriteBatch.CullOffscreen = false; }
    }

    private static void Main(On.Celeste.Level.orig_Render orig, Level self) {
        SpriteBatch.CullOffscreen = Cull;
        try { orig(self); }
        finally { SpriteBatch.CullOffscreen = false; }
    }
}
