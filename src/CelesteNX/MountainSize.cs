using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Celeste;
using Monocle;

namespace CelesteNX;

/// <summary>
/// The mountain of the menus is drawn as large as a television, then shrunk to the 1280x720 screen of the
/// console when it is not docked. Draw it at the size of that screen; the menus above it do not change.
/// </summary>
internal static class MountainSize {
    private const int Width = 1280, Height = 720;
    private static bool missing;

    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CelesteHandheld();

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "buffer")] private static extern ref VirtualRenderTarget Buffer(MountainModel model);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "blurA")] private static extern ref VirtualRenderTarget BlurA(MountainModel model);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "blurB")] private static extern ref VirtualRenderTarget BlurB(MountainModel model);

    public static void Load() => On.Celeste.MountainModel.ResetRenderTargets += Reset;
    public static void Unload() => On.Celeste.MountainModel.ResetRenderTargets -= Reset;

    private static bool Handheld() {
        if (missing) return false;
        try { return CelesteHandheld() != 0; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { missing = true; return false; }
    }

    private static void Reset(On.Celeste.MountainModel.orig_ResetRenderTargets orig, MountainModel self) {
        if (Engine.ViewWidth <= Width || self.LockBufferResizing || !Handheld()) { orig(self); return; }
        if (Buffer(self) is { IsDisposed: false, Width: Width }) return;
        self.DisposeTargets();
        Buffer(self) = VirtualContent.CreateRenderTarget("mountain-a", Width, Height, true, false);
        BlurA(self) = VirtualContent.CreateRenderTarget("mountain-blur-a", Width / 2, Height / 2);
        BlurB(self) = VirtualContent.CreateRenderTarget("mountain-blur-b", Width / 2, Height / 2);
    }
}
