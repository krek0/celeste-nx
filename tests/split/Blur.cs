// Blurs made of random places drawn with four reads (SplitShader_FewReads), against the exact average of what the mod asks for. v blur folder library
using System.Runtime.InteropServices; using Microsoft.Xna.Framework; using Microsoft.Xna.Framework.Graphics;
class Blur : Game {
    const int W = 1602, H = 902; readonly string folder; int bad, found;
    Blur(string folder) { this.folder = folder; new GraphicsDeviceManager(this) { PreferredBackBufferWidth = 320, PreferredBackBufferHeight = 180, GraphicsProfile = GraphicsProfile.HiDef, SynchronizeWithVerticalRetrace = false }; }
    protected override void LoadContent() {
        var d = GraphicsDevice; var batch = new SpriteBatch(d); var r = new Random(3); var data = new Color[W * H];
        // Blocks of 5 pixels, as the game enlarged: the edges are what a blur of one pixel changes.
        var blocks = new Color[(W / 5 + 1) * (H / 5 + 1)]; for (int i = 0; i < blocks.Length; i++) blocks[i] = new Color(r.Next(256), r.Next(256), r.Next(256), 255);
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) data[y * W + x] = blocks[y / 5 * (W / 5 + 1) + x / 5];
        var image = new Texture2D(d, W, H); image.SetData(data); var mask = new Texture2D(d, 1, 1); mask.SetData(new[] { Color.White }); var same = new RenderTarget2D(d, W, H); var larger = new RenderTarget2D(d, W + 2, H + 2);
        foreach (var file in Directory.GetFiles(folder).OrderBy(f => f, StringComparer.Ordinal)) {
            Effect e; try { e = new Effect(d, File.ReadAllBytes(file)); } catch { continue; }
            if (e.Parameters["blur_radius"] == null || e.Parameters["mask_tex"] == null || !file.Contains("Grainy")) continue;
            found++;
            foreach (var (far, sampler, name) in new[] { (.5f, SamplerState.LinearWrap, "half a pixel"), (.8f, SamplerState.LinearWrap, "0.8 pixel"), (1f, SamplerState.LinearWrap, "a pixel"), (1.3f, SamplerState.LinearWrap, "more than a pixel"), (.8f, SamplerState.LinearWrap, "another size") }) {
                e.Parameters["blur_radius"].SetValue(far / W * .9999f); e.Parameters["mask_tex"].SetValue(mask);
                var target = name == "another size" ? larger : same; d.SetRenderTarget(target); d.Clear(Color.Transparent); batch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, sampler, DepthStencilState.None, RasterizerState.CullNone, e, Matrix.Identity); batch.Draw(image, Vector2.Zero, Color.White); batch.End(); d.SetRenderTarget(null);
                var seen = new Color[W * H]; target.GetData(0, new Rectangle(0, 0, W, H), seen, 0, W * H); double sum = 0, square = 0, wide = 0, with = 0, blur = 0; int count = 0;
                float a = far / 4, b = far * H / W / 4; // Of each neighbour, across and down
                for (int y = 2; y < H - 2; y++) { double run = 0; for (int x = 2; x < W - 2; x++) {
                    float Row(int j) => data[j * W + x].R * (1 - 2 * a) + (data[j * W + x - 1].R + data[j * W + x + 1].R) * a; double right = Row(y) * (1 - 2 * b) + (Row(y - 1) + Row(y + 1)) * b, gap = seen[y * W + x].R - right, change = right - data[y * W + x].R; with += gap * change; blur += change * change;
                    sum += gap; square += gap * gap; count++; run += gap; if (x % 64 == 63) { wide += run * run / 64; run = 0; } } }
                Console.WriteLine($"BLUR {Path.GetFileName(file)}, {name}: {sum / count:0.000} from the average, grain {Math.Sqrt(square / count):0.000}, over a row {Math.Sqrt(wide / count):0.000}, strength {1 + with / blur:0.000}, sum {MemoryMarshal.AsBytes(seen.AsSpan()).ToArray().Aggregate(17u, (h, v) => h * 31 + v)}"); }
        }
        if (found == 0) Console.WriteLine("no such blur"); Exit();
    }
    public static int Run(string folder) { using var v = new Blur(folder); v.Run(); return v.bad; }
}
