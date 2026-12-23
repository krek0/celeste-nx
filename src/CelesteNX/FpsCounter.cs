using System.Diagnostics;
using Celeste;
using Celeste.Mod;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;

namespace CelesteNX;

/// <summary>Draws frames per second, the worst frame and managed memory in the top left corner, and the speeds of the console.</summary>
internal sealed class FpsCounter {
    private long windowStart, last, worst;
    private int frames;
    private string text = "";

    public void Load() => On.Monocle.Engine.RenderCore += Render;
    public void Unload() => On.Monocle.Engine.RenderCore -= Render;

    private void Render(On.Monocle.Engine.orig_RenderCore orig, Engine self) {
        orig(self);
        Picture();
    }

    /// <summary>One more picture is ready: counts it and writes on it.</summary>
    public void Picture() {
        long now = Stopwatch.GetTimestamp();
        if (last == 0) windowStart = now;
        else { frames++; worst = Math.Max(worst, now - last); }
        last = now;
        if (now - windowStart >= Stopwatch.Frequency / 2) {
            double fps = frames * (double) Stopwatch.Frequency / (now - windowStart);
            text = NxModule.Options.ShowFps ? $"{fps:0} FPS  max {worst * 1000.0 / Stopwatch.Frequency:0} ms  C# {GC.GetTotalMemory(false) >> 20} MB" : "";
            if (NxModule.Options.ShowSpeeds && RoomSpeed.Now is { } speed) text += $"{(text == "" ? "" : "  ")}CPU {speed.Processor} MHz  RAM {speed.Memory} MHz  GPU {speed.Chip} MHz";
            windowStart = now; frames = 0; worst = 0;
        }
        // GameLoader fills the fonts on another thread: a font is visible before its sizes are.
        if (text == "" || Engine.Scene is null or GameLoader || Dialog.Language == null) return;
        if (Fonts.Get(Dialog.Language.FontFace) is not { Sizes.Count: > 0 }) return;
        Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp,
            DepthStencilState.None, RasterizerState.CullNone, null, Engine.ScreenMatrix);
        ActiveFont.DrawOutline(text, new Vector2(16f, 8f), Vector2.Zero, Vector2.One * 0.5f, Color.Lime, 2f, Color.Black);
        Draw.SpriteBatch.End();
    }
}
