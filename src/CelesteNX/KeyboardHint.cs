using System.Runtime.InteropServices;
using Celeste;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;

namespace CelesteNX;

/// <summary>
/// The keyboard of the console closes once something was typed, and some windows of mods stay open after that, for more.
/// Says for a few seconds how to bring it back, or how to leave. The buttons are read in SDL_switchswkb.c.
/// </summary>
internal static class KeyboardHint {
    private const int After = 500, Until = 8000; // Milliseconds. Most windows close at once: nothing to say.

    [DllImport("__Internal")] private static extern int SWITCH_KeyboardClosed();

    public static void Load() => On.Monocle.Engine.RenderCore += Render;
    public static void Unload() => On.Monocle.Engine.RenderCore -= Render;

    private static void Render(On.Monocle.Engine.orig_RenderCore orig, Engine self) {
        orig(self);
        if (SWITCH_KeyboardClosed() is < After or > Until || Engine.Scene is null or GameLoader) return;
        Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp,
            DepthStencilState.None, RasterizerState.CullNone, null, Engine.ScreenMatrix);
        ActiveFont.DrawOutline("Press the left stick to write, B to leave", new Vector2(960f, 1064f), new Vector2(0.5f, 1f), Vector2.One * 0.6f, Color.White, 2f, Color.Black);
        Draw.SpriteBatch.End();
    }
}
