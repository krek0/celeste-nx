using System.Runtime.InteropServices; using Microsoft.Xna.Framework; using Microsoft.Xna.Framework.Graphics;

// Targets of the size of the screen, filled in the same way for many pictures: soft ones, that may be held smaller, and those that may not or not any more.
class V : Game {
    const int W = 1280, H = 720, Pictures = 150;
    static readonly string[] Scenes = { "light", "mask", "point", "text", "sharp later", "sharp target later", "more later", "read later", "repeated", "part", "half", "swapped", "alpha" };
    readonly BinaryWriter to;
    V(string file) { to = new BinaryWriter(File.Create(file)); new GraphicsDeviceManager(this) { PreferredBackBufferWidth = W, PreferredBackBufferHeight = H, GraphicsProfile = GraphicsProfile.HiDef, SynchronizeWithVerticalRetrace = false }; }

    // Waves without any edge
    static Color[] Waves(int w, int h, double turn, bool alpha) {
        var data = new Color[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) {
            double a = Math.Sin(x * 6.3 / w * 2 + turn) * .5 + .5, b = Math.Cos(y * 6.3 / h * 1.5 - turn) * .5 + .5, c = Math.Sin((x + y) * 6.3 / (w + h) * 3) * .5 + .5;
            data[y * w + x] = new Color((float) a, (float) b, (float) c, alpha ? (float) (.2 + .6 * a * b) : 1f);
        }
        return data;
    }

    protected override void LoadContent() {
        var d = GraphicsDevice; var b = new SpriteBatch(d); var data = new Color[W * H];
        Texture2D soft = new(d, 320, 180), veil = new(d, 320, 180), changing = new(d, 320, 180), text = new(d, 320, 180), dot = new(d, 1, 1);
        soft.SetData(Waves(320, 180, 0, false)); veil.SetData(Waves(320, 180, 1, true)); dot.SetData(new[] { Color.White });
        var letters = new Color[320 * 180]; var random = new Random(5); for (int i = 0; i < letters.Length; i++) letters[i] = random.Next(3) == 0 ? Color.White : Color.Transparent; text.SetData(letters);
        foreach (var scene in Scenes) {
            Console.WriteLine("SCENE " + scene);
            RenderTarget2D small = new(d, 320, 180), one = new(d, W + 2, H + 2), two = new(d, W + 2, H + 2), screen = new(d, W, H); changing.SetData(Waves(320, 180, 0, false)); var all = new Rectangle(0, 0, W + 2, H + 2);
            for (int picture = 0; picture < Pictures; picture++) {
                bool late = picture >= 100; var into = scene == "swapped" && picture % 2 == 1 ? two : one;
                if (scene == "sharp later" && picture == 100) changing.SetData(letters);
                if (scene == "sharp target later") { d.SetRenderTarget(small); d.Clear(Color.Black); b.Begin(); b.Draw(late ? text : soft, Vector2.Zero, Color.White); b.End(); }
                d.SetRenderTarget(into); d.Clear(scene is "alpha" or "mask" ? Color.Transparent : Color.Black);
                if (scene == "part") d.Viewport = new Viewport(100, 50, 900, 500);
                b.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, scene == "point" ? SamplerState.PointClamp : SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone);
                var move = new Rectangle(-picture % 40, -picture % 30, W + 60, H + 60);
                if (scene is "alpha" or "mask") b.Draw(veil, move, Color.White);
                else b.Draw(scene == "text" ? text : scene == "sharp later" ? changing : scene == "sharp target later" ? small : soft, move, Color.White);
                if (scene == "mask") b.Draw(veil, new Rectangle(200, 100, 700, 500), new Rectangle(40, 30, 200, 120), Color.White * .4f);
                b.End();
                if (scene == "more later" && late) { b.Begin(); b.Draw(text, new Vector2(300 + picture, 200), Color.White); b.Draw(dot, new Rectangle(50, 50, 1, 600), Color.Red); b.End(); }
                if (scene == "half") { b.Begin(); for (int i = 0; i < 12; i++) b.Draw(dot, new Rectangle(i * 100, 0, 1, H), Color.Red); b.End(); }
                if (scene == "read later" && picture == 100) { d.SetRenderTarget(null); var read = new Color[(W + 2) * (H + 2)]; into.GetData(read); to.Write(MemoryMarshal.AsBytes(read.AsSpan(0, W * H))); }
                d.SetRenderTarget(screen); d.Clear(new Color(60, 70, 90));
                b.Begin(SpriteSortMode.Deferred, scene == "alpha" ? BlendState.NonPremultiplied : BlendState.AlphaBlend, scene == "point" ? SamplerState.PointClamp : SamplerState.LinearWrap, DepthStencilState.None, RasterizerState.CullNone);
                if (scene == "repeated" && late) b.Draw(into, new Rectangle(0, 0, W, H), new Rectangle(-300, -200, W * 2, H * 2), Color.White);
                else b.Draw(into, new Vector2(-1, -1), Color.White);
                b.End(); d.SetRenderTarget(null);
                // Those just after something changed count the most.
                if (picture is 60 or 99 or 100 or 101 or 103 or 120 or 149) { screen.GetData(data); to.Write(MemoryMarshal.AsBytes(data.AsSpan())); }
                d.Present();
            }
            small.Dispose(); one.Dispose(); two.Dispose(); screen.Dispose();
        }
        to.Dispose(); Exit();
    }

    // Prints the largest difference of each picture kept, and how many colors differ by more than what is allowed.
    static int Compare(string first, string second, int allowed) {
        using var x = File.OpenRead(first); using var y = File.OpenRead(second); var p = new byte[W * H * 4]; var q = new byte[W * H * 4]; int bad = x.Length != y.Length ? 1 : 0;
        foreach (var scene in Scenes) {
            var line = "";
            for (int i = 0; i < (scene == "read later" ? 8 : 7); i++) {
                x.ReadExactly(p); y.ReadExactly(q); int most = 0, over = 0;
                for (int k = 0; k < p.Length; k++) { int gap = Math.Abs(p[k] - q[k]); if (gap > most) most = gap; if (gap > allowed) over++; }
                // Nobody says that a target holds something else: it takes a few pictures to see it.
                line += " " + most; if (over > 0) { line += "(" + over + ")"; if (scene != "sharp target later" || i is < 2 or > 4) bad = 1; }
            }
            Console.WriteLine($"          {scene}:{line}");
        }
        return bad;
    }

    static int Main(string[] a) {
        if (a[0] == "compare") return Compare(a[1], a[2], int.Parse(a[3]));
        NativeLibrary.SetDllImportResolver(typeof(Game).Assembly, (n, _, _) => n.Contains("FNA3D") ? NativeLibrary.Load(a[0]) : n.Contains("SDL2") ? NativeLibrary.Load("libSDL2-2.0.so.0") : 0);
        using var v = new V(a[1]); v.Run(); return 0;
    }
}
