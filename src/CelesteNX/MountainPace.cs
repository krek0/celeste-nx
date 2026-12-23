using System.Runtime.CompilerServices;
using Celeste;
using Monocle;

namespace CelesteNX;

/// <summary>
/// On a television, a page of options over the mountain takes the graphics chip a little more than one picture: with the list of
/// all mods, one picture in fourteen was late, a small jerk four times a second. Under such a page the mountain hardly moves and
/// is darkened: it is drawn every other picture, and the page itself stays at 60.
/// </summary>
internal static class MountainPace {
    /// <summary>Changed by the unattended measurements.</summary>
    public static bool Enabled = true;
    private static bool kept;

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "buffer")] private static extern ref VirtualRenderTarget Buffer(MountainModel model);

    public static void Load() => On.Celeste.MountainModel.BeforeRender += BeforeRender;
    public static void Unload() => On.Celeste.MountainModel.BeforeRender -= BeforeRender;

    private static void BeforeRender(On.Celeste.MountainModel.orig_BeforeRender orig, MountainModel self, Scene scene) {
        // The camera travels at full speed, and a picture is only kept once.
        kept = Enabled && !kept && scene is Overworld { Mountain: { Animating: false } mountain } && mountain.Model == self
            && Buffer(self) is { IsDisposed: false } && Page(scene);
        if (!kept) orig(self, scene);
    }

    private static bool Page(Scene scene) {
        EntityList entities = scene.Entities;
        for (int i = entities.Count - 1; i >= 0; i--)
            if (entities[i] is TextMenu { Visible: true }) return true;
        return false;
    }
}
