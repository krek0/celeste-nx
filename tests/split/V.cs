// Effects drawn in two parts (FNA3D_Driver_OpenGL_split.h): every effect of a folder of mods, with settings and images chosen at random. v folder library file: writes the pictures. v compare a b seen: compares them.
using System.Reflection; using System.Runtime.InteropServices; using Microsoft.Xna.Framework; using Microsoft.Xna.Framework.Graphics;
class V : Game {
    const int W = 400, H = 225; readonly string folder; readonly BinaryWriter to; SpriteBatch batch = null!; readonly bool moves = Environment.GetEnvironmentVariable("MOVES") != null; // Many pictures in a row of what moves, instead of a few of everything
    readonly List<Texture2D> images = new(); int drawn, refused;
    V(string folder, string file) { this.folder = folder; to = new BinaryWriter(File.Create(file)); new GraphicsDeviceManager(this) { PreferredBackBufferWidth = W, PreferredBackBufferHeight = H, GraphicsProfile = GraphicsProfile.HiDef, SynchronizeWithVerticalRetrace = false }; }
    Texture2D Image(Random r, int w, int h, int kind) {
        var data = new Color[w * h]; double a = r.NextDouble() * 6, b = r.NextDouble() * .1 + .01, c = r.NextDouble() * .1 + .01;
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) data[y * w + x] = kind switch {
            0 => new Color(r.Next(256), r.Next(256), r.Next(256), 255),
            1 => new Color((float) (.5 + .5 * Math.Sin(a + x * b)), (float) (.5 + .5 * Math.Sin(y * c)), (float) (.5 + .5 * Math.Cos(x * c + y * b)), 1f),
            _ => (x / 40 + y / 30) % 2 == 0 ? Color.Transparent : Color.White };
        var t = new Texture2D(GraphicsDevice, w, h); t.SetData(data); return t;
    }
    // The same settings for the same number, whatever was drawn before.
    void Set(Effect e, int seed) {
        var r = new Random(seed); int next = 0; var flat = Matrix.CreateOrthographicOffCenter(0, W, H, 0, 0, 1); float F() => (float) (r.NextDouble() * (r.Next(5) == 0 ? 6 : 1.2));
        foreach (var p in e.Parameters) {
            int many = p.Elements?.Count ?? 0, n = Math.Max(1, many);
            if (p.ParameterType is EffectParameterType.Texture or EffectParameterType.Texture2D) { p.SetValue(images[(seed + next++) % images.Count]); continue; }
            if (p.ParameterType == EffectParameterType.Bool) { if (many == 0) p.SetValue(r.Next(2) == 0); continue; }
            if (p.ParameterType == EffectParameterType.Int32) { if (many == 0) p.SetValue(r.Next(1, 6)); continue; }
            if (p.ParameterType != EffectParameterType.Single) continue;
            if (p.ParameterClass == EffectParameterClass.Matrix) { var m = p.Name.Contains("View", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("World") ? Matrix.Identity : flat; if (p.RowCount == 4 && p.ColumnCount == 4 && many == 0) p.SetValue(m); continue; }
            if (many > 0) { if (p.ColumnCount == 1) p.SetValue(Enumerable.Range(0, n).Select(_ => F()).ToArray()); else if (p.ColumnCount == 4) p.SetValue(Enumerable.Range(0, n).Select(_ => new Vector4(F(), F(), F(), F())).ToArray()); else if (p.ColumnCount == 2) p.SetValue(Enumerable.Range(0, n).Select(_ => new Vector2(F(), F())).ToArray()); continue; }
            switch (p.ColumnCount) { case 1: p.SetValue(F()); break; case 2: p.SetValue(new Vector2(F(), F())); break; case 3: p.SetValue(new Vector3(F(), F(), F())); break; case 4: p.SetValue(new Vector4(F(), F(), F(), F())); break; }
        }
    }
    void Move(Effect e, int frame) { foreach (var p in e.Parameters) if (p.Name.Contains("time", StringComparison.OrdinalIgnoreCase) && p.ParameterType == EffectParameterType.Single && (p.Elements?.Count ?? 0) == 0) { if (p.ColumnCount == 1) p.SetValue(3 + frame / 60f); else if (p.ColumnCount == 2) p.SetValue(new Vector2(3 + frame / 60f, 1 + frame / 90f)); } }
    protected override void LoadContent() {
        var r = new Random(5); batch = new SpriteBatch(GraphicsDevice); for (int i = 0; i < 6; i++) images.Add(Image(r, i % 2 == 0 ? 320 : 96, i % 2 == 0 ? 180 : 64, i % 3));
        var plain = new BasicEffect(GraphicsDevice) { VertexColorEnabled = true }; var corner = new[] { new VertexPositionColor(new(-1, 1, 0), Color.Red), new VertexPositionColor(new(-0.99f, 1, 0), Color.Red), new VertexPositionColor(new(-1, 0.99f, 0), Color.Red) };
        var small = new RenderTarget2D(GraphicsDevice, W, H); var shown = new RenderTarget2D(GraphicsDevice, W, H); var other = new RenderTarget2D(GraphicsDevice, W, H, false, SurfaceFormat.Color, DepthFormat.Depth24Stencil8, 0, RenderTargetUsage.PreserveContents); var data = new Color[W * H]; var bytes = new byte[W * H * 4];
        var blends = new[] { BlendState.Opaque, BlendState.AlphaBlend, BlendState.Additive }; var cut = new RasterizerState { CullMode = CullMode.None, ScissorTestEnable = true };
        foreach (var file in Directory.GetFiles(folder).OrderBy(f => f, StringComparer.Ordinal)) {
            Effect e; try { e = new Effect(GraphicsDevice, File.ReadAllBytes(file)); } catch (Exception x) { refused++; Console.WriteLine($"        {Path.GetFileName(file)}: {x.GetType().Name}"); continue; }
            Console.WriteLine($"EFFECT {Path.GetFileName(file)}");
            if (moves && !e.Parameters.Any(p => p.Name.Contains("time", StringComparison.OrdinalIgnoreCase) && p.ParameterType == EffectParameterType.Single)) { e.Dispose(); continue; }
            for (int t = 0; t < e.Techniques.Count; t++) for (int seed = 0; seed < 6; seed++) {
                for (int i = 0; i < 35; i++) GraphicsDevice.Present(); // Another room
                var target = seed == 3 ? null : seed == 4 ? other : small; bool through = seed == 5; e.CurrentTechnique = e.Techniques[t]; Set(e, seed * 100 + t); GraphicsDevice.ScissorRectangle = new Rectangle(30, 20, W - 90, H - 50);
                for (int frame = 0; frame < (moves ? 64 : 9); frame++) {
                    Move(e, moves ? frame : 0); GraphicsDevice.SetRenderTarget(target); GraphicsDevice.Clear(through ? Color.Transparent : new Color(40, 90, 20, 255)); if (seed == 2) GraphicsDevice.Viewport = new Viewport(24, 10, W - 60, H - 30);
                    batch.Begin(SpriteSortMode.Immediate, through ? BlendState.AlphaBlend : blends[seed % 3], seed % 2 == 0 ? SamplerState.PointClamp : SamplerState.LinearWrap, seed == 4 ? DepthStencilState.Default : DepthStencilState.None, seed == 1 ? cut : RasterizerState.CullNone, e);
                    // What moves is seen from a camera that moves too: the same thing at each point of the screen, but not the same corners
                    var place = seed == 0 ? new Rectangle(0, 0, W, H) : new Rectangle(13, 9, W - 40, H - 31); if (moves && seed % 2 == 1) { place.X -= frame * 3 / 2; place.Y -= frame / 2; }
                    batch.Draw(images[seed % images.Count], place, moves ? place : null, Color.White); batch.End();
                    // As DBBHelper does: a target of its own, shown through its alpha
                    if (through) { GraphicsDevice.SetRenderTarget(shown); GraphicsDevice.Clear(new Color(40, 90, 20, 255)); batch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, SamplerState.LinearWrap, DepthStencilState.None, RasterizerState.CullNone); batch.Draw(small, Vector2.Zero, Color.White); batch.End();
                        // Something without an image comes next: the target stays bound, but this does not show it
                        plain.CurrentTechnique.Passes[0].Apply(); GraphicsDevice.BlendState = BlendState.AlphaBlend; GraphicsDevice.DrawUserPrimitives(PrimitiveType.TriangleList, corner, 0, 1); }
                    // What follows must not notice anything
                    batch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone); batch.Draw(images[2], new Vector2(300, 150), Color.White * .5f); batch.End();
                    if (moves ? frame >= 61 : frame is 1 or 8) { if (through) { GraphicsDevice.SetRenderTarget(null); shown.GetData(data); } else if (target == null) GraphicsDevice.GetBackBufferData(data); else { GraphicsDevice.SetRenderTarget(null); target.GetData(data); } MemoryMarshal.AsBytes(data.AsSpan()).CopyTo(bytes); to.Write($"{Path.GetFileName(file)} {t} settings {seed} picture {frame}"); to.Write(bytes); drawn++; }
                    GraphicsDevice.SetRenderTarget(null); GraphicsDevice.Present();
                }
            }
            e.Dispose();
        }
        to.Flush(); to.Dispose(); Console.WriteLine($"        {drawn} pictures, {refused} effects refused"); Exit();
    }
    static int Compare(string one, string two, int seen, int few) {
        using var a = new BinaryReader(File.OpenRead(one)); using var b = new BinaryReader(File.OpenRead(two)); int pictures = 0, same = 0, bad = 0, grainy = 0; var loose = (Environment.GetEnvironmentVariable("LOOSE") ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries); var worst = new List<(int, string)>();
        while (a.BaseStream.Position < a.BaseStream.Length && b.BaseStream.Position < b.BaseStream.Length) {
            string n = a.ReadString(); if (b.ReadString() != n) { Console.WriteLine("        not the same pictures"); return 1; }
            byte[] x = a.ReadBytes(W * H * 4), y = b.ReadBytes(W * H * 4); int most = 0, over = 0, far = 0; bool screen = n.Contains("settings 3");
            for (int i = 0; i < x.Length; i++) { if (screen && i % 4 == 3) continue; int d = Math.Abs(x[i] - y[i]); if (d > most) most = d; if (d > seen) over++; if (d > 16) far++; }
            pictures++; if (most == 0) same++; // Fine grain, drawn with the looser rule: 4 points of 100 may differ, 4 of 1000 by more than 16
            if (loose.Any(l => n.StartsWith(l + " "))) { grainy++; if (over > x.Length / 1000 * 40 || far > x.Length / 1000 * 4) bad++; }
            else if (over > x.Length / 1000 * few) bad++; if (most > seen) worst.Add((over, $"{n}: {most} at most, {over * 100.0 / x.Length:0.000} % over {seen}"));
        }
        Console.WriteLine($"        {pictures} pictures, {same} the same to the bit, {worst.Count} with a point over {seen}, {bad} with more than {few} in 1000{(loose.Length > 0 ? $" (or too many of {grainy} with grain)" : "")}"); foreach (var (_, w) in worst.OrderByDescending(w => w.Item1).Take(12)) Console.WriteLine("          " + w); return bad == 0 && pictures > 0 && a.BaseStream.Position == a.BaseStream.Length && b.BaseStream.Position == b.BaseStream.Length ? 0 : 1;
    }
    static int Main(string[] a) {
        if (a[0] == "compare") return Compare(a[1], a[2], int.Parse(a[3]), a.Length > 4 ? int.Parse(a[4]) : 1);
        NativeLibrary.SetDllImportResolver(typeof(Game).Assembly, (n, _, _) => n.Contains("FNA3D") ? NativeLibrary.Load(a[a[0] == "blur" ? 2 : 1]) : n.Contains("SDL2") ? NativeLibrary.Load("libSDL2-2.0.so.0") : 0);
        if (a[0] == "blur") return Blur.Run(a[1]);
        using var v = new V(a[0], a[2]); v.Run(); return 0;
    }
}
