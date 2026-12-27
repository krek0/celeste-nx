// TargetContents (FNA): random drawing with the real graphics engine. Run once with FNA3D_EVERY_COPY=1 and once without: every picture that is read has to be the same.
using System.Reflection; using System.Runtime.InteropServices; using Microsoft.Xna.Framework; using Microsoft.Xna.Framework.Graphics;
class V : Game {
    const int W = 96, H = 54; const BindingFlags all = BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    readonly int episodes; readonly int only; readonly StreamWriter to; SpriteBatch batch = null!; Texture2D noise = null!; readonly List<RenderTarget2D> targets = new(); DualTextureEffect two = null!; BasicEffect one = null!; Random random = null!; readonly List<string> log = new();
    int checks, copies, layouts, sharing, views, waiting, empty, parts, clips, zeros; Rectangle lastClip; readonly string spoil = Environment.GetEnvironmentVariable("SPOIL") ?? "";
    static readonly Color[] colors = { Color.Transparent, Color.Transparent, Color.Black, Color.Black, Color.White, new Color(60, 10, 90, 128), new Color(0, 0, 0, 100) };
    static readonly BlendState mask = new() { ColorSourceBlend = Blend.SourceAlpha, ColorDestinationBlend = Blend.InverseSourceAlpha, AlphaBlendFunction = BlendFunction.Add };
    static readonly BlendState noAlpha = new() { ColorSourceBlend = Blend.One, ColorDestinationBlend = Blend.InverseSourceAlpha, AlphaSourceBlend = Blend.One, AlphaDestinationBlend = Blend.InverseSourceAlpha, ColorWriteChannels = ColorWriteChannels.Red | ColorWriteChannels.Green | ColorWriteChannels.Blue };
    static readonly BlendState[] blends = { BlendState.AlphaBlend, BlendState.AlphaBlend, BlendState.AlphaBlend, BlendState.Opaque, BlendState.Additive, BlendState.NonPremultiplied, mask, noAlpha };
    static readonly DepthStencilState[] depths = { DepthStencilState.None, DepthStencilState.None, DepthStencilState.Default, DepthStencilState.DepthRead };
    static readonly SamplerState[] samplers = { SamplerState.PointClamp, SamplerState.LinearWrap, SamplerState.LinearClamp, SamplerState.PointWrap };
    static readonly RasterizerState scissor = new() { CullMode = CullMode.None, ScissorTestEnable = true };
    static readonly RasterizerState[] rasters = { RasterizerState.CullNone, RasterizerState.CullNone, RasterizerState.CullNone, RasterizerState.CullCounterClockwise, RasterizerState.CullClockwise, scissor };

    V(int episodes, int only, string file) { this.episodes = episodes; this.only = only; to = new StreamWriter(file); var m = new GraphicsDeviceManager(this) { PreferredBackBufferWidth = W, PreferredBackBufferHeight = H, PreferredDepthStencilFormat = DepthFormat.Depth24Stencil8, SynchronizeWithVerticalRetrace = false }; IsFixedTimeStep = false; }
    T Any<T>(IList<T> list) => list[random.Next(list.Count)];
    void Say(string what) { if (only >= 0) { log.Add(what); to.WriteLine("    " + what); to.Flush(); } }
    RenderTarget2D Make(int kind) { var t = kind switch { 6 => new RenderTarget2D(GraphicsDevice, W, H, false, SurfaceFormat.Color, DepthFormat.Depth24Stencil8, 0, RenderTargetUsage.PreserveContents), 7 => new RenderTarget2D(GraphicsDevice, W, H), 8 => new RenderTarget2D(GraphicsDevice, W + 20, H + 9, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.PreserveContents), _ => new RenderTarget2D(GraphicsDevice, W, H, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.PreserveContents) }; return t; }
    int Id(Texture t) => t == noise ? -1 : targets.IndexOf((RenderTarget2D) t);
    bool Bound(Texture t) => GraphicsDevice.GetRenderTargets().Any(b => b.RenderTarget == t);
    Texture2D Source() { for (int i = 0; i < 20; i++) { Texture2D t = random.Next(4) == 0 ? noise : Any(targets); if (!Bound(t)) return t; } return noise; }
    static uint Hash(Color[] data, uint keep) { uint h = 2166136261; foreach (var c in data) h = (h ^ (c.PackedValue & keep)) * 16777619; return h; }
    // Only a part of an image: the same as in the whole one. Read in one run only, so that anything it leaves behind is seen in the other pictures.
    readonly Random partly = new(5); readonly bool reads = Environment.GetEnvironmentVariable("PARTS") != null; int partsRead;
    void Part(Texture2D t, Color[] whole) {
        if (!reads) return;
        int x = partly.Next(t.Width), y = partly.Next(t.Height), w = partly.Next(1, t.Width - x + 1), h = partly.Next(1, t.Height - y + 1); var part = new Color[w * h + 2]; t.GetData(0, new Rectangle(x, y, w, h), part, 1, w * h); partsRead++;
        for (int k = 0; k < w * h; k++) if (part[k + 1] != whole[(y + k / w) * t.Width + x + k % w]) throw new Exception($"part {x},{y} {w}x{h} of {t.Width}x{t.Height}: other pixels");
        if (part[0] != default || part[^1] != default) throw new Exception("read past the part");
    }
    void Check(int i) { var t = targets[i]; var data = new Color[t.Width * t.Height]; t.GetData(data); Part(t, data); to.WriteLine($"{checks++} target {i} {Hash(data, uint.MaxValue):x8}"); if (only >= 0) { var g = data.GroupBy(c => c.PackedValue).OrderByDescending(x => x.Count()).Take(3); Say($"has {string.Join(", ", g.Select(x => $"{x.Key:x8} {x.Count()}"))}"); } }
    void Screen() { var data = new Color[W * H]; GraphicsDevice.GetBackBufferData(data); to.WriteLine($"{checks++} screen {Hash(data, 0xffffff):x8}"); if (only >= 0) { var g = data.GroupBy(c => c.PackedValue & 0xffffff).OrderByDescending(x => x.Count()).Take(3); Say($"has {string.Join(", ", g.Select(x => $"{x.Key:x8} {x.Count()}"))}"); } }

    void Step() {
        var d = GraphicsDevice; int what = random.Next(140); if (what >= 120) { Little(); return; } if (what >= 100) { Chain(); return; }
        if (what < 16) { int i = random.Next(-2, targets.Count); Say($"target {Math.Max(i, -1)}"); d.SetRenderTarget(i < 0 ? null : targets[i]); }
        else if (what < 18) { var pick = Enumerable.Range(0, 6).OrderBy(_ => random.Next()).Take(random.Next(2, 4)).ToArray(); Say("targets " + string.Join(" ", pick)); d.SetRenderTargets(pick.Select(i => new RenderTargetBinding(targets[i])).ToArray()); }
        else if (what < 34) { var c = Any(colors); Say($"clear {c}"); if (random.Next(8) == 0) d.Clear(ClearOptions.Target, c, 1, 0); else if (random.Next(12) == 0 && (d.GetRenderTargets().Length == 0 || Bound(targets[6]) && d.GetRenderTargets().Length == 1)) d.Clear(ClearOptions.DepthBuffer, c, Any(new[] { 0f, .5f, 1f }), 0); else d.Clear(c); }
        else if (what < 62) { // A copy of a whole image, or nearly
            var s = Source(); var b = Any(blends); var z = Any(depths); var r = Any(rasters); var at = random.Next(8) == 0 ? new Vector2(random.Next(-2, 3), 0) : Vector2.Zero; var tint = random.Next(10) == 0 ? Color.White * .5f : Color.White; float layer = random.Next(10) == 0 ? .5f : 0; Say($"copy {Id(s)} blend {Array.IndexOf(blends, b)} depth {Array.IndexOf(depths, z)} raster {Array.IndexOf(rasters, r)} at {at} {tint} {layer}");
            if (random.Next(3) == 0) d.Clear(Any(colors));
            batch.Begin(random.Next(9) == 0 ? SpriteSortMode.Immediate : SpriteSortMode.Deferred, b, Any(samplers), z, r, null, random.Next(12) == 0 ? Matrix.CreateScale(1.5f) : Matrix.Identity); batch.Draw(s, at, null, tint, 0, Vector2.Zero, 1, random.Next(12) == 0 ? SpriteEffects.FlipVertically : SpriteEffects.None, layer); batch.End(); copies++;
        }
        else if (what < 78) { // Small images, any way
            var b = Any(blends); var z = Any(depths); var sort = Any(new[] { SpriteSortMode.Deferred, SpriteSortMode.Deferred, SpriteSortMode.BackToFront, SpriteSortMode.Texture }); batch.Begin(sort, b, Any(samplers), z, Any(rasters)); int n = random.Next(1, 5); bool same = random.Next(2) == 0; var s = Source();
            for (int i = 0; i < n; i++) { if (!same) s = Source(); Say($"sprite {Id(s)} blend {Array.IndexOf(blends, b)} depth {Array.IndexOf(depths, z)}"); batch.Draw(s, new Vector2(random.Next(W), random.Next(H)), new Rectangle(random.Next(20), random.Next(20), 30, 20), Any(new[] { Color.White, Color.White, new Color(200, 100, 50, 200) }), random.Next(3) * .4f, new Vector2(5, 5), .5f + random.Next(4) * .5f, SpriteEffects.None, Any(new[] { 0f, .5f, 1f })); } batch.End();
        }
        else if (what < 86) { // Two images read by the same effect
            var a = Source(); var b = Source(); Say($"two {Id(a)} {Id(b)}"); d.BlendState = Any(blends); d.DepthStencilState = Any(depths); d.RasterizerState = RasterizerState.CullNone; d.SamplerStates[0] = d.SamplerStates[1] = SamplerState.PointClamp; two.Texture = a; two.Texture2 = b; two.CurrentTechnique.Passes[0].Apply(); float x = random.Next(-10, 8) * .1f, y = random.Next(-10, 8) * .1f;
            var v = new VertexPositionTwo[] { new(x, y, 0, 0), new(x + .9f, y, 1, 0), new(x, y + .9f, 0, 1), new(x + .9f, y + .9f, 1, 1) }; d.DrawUserPrimitives(PrimitiveType.TriangleStrip, v, 0, 2, VertexPositionTwo.Declaration); d.Textures[1] = null;
        }
        else if (what < 89) { int i = random.Next(targets.Count); Say($"data {i}"); var c = new Color[12]; Array.Fill(c, new Color(random.Next(256), random.Next(256), 7, random.Next(256))); if (!Bound(targets[i])) targets[i].SetData(0, new Rectangle(random.Next(W - 4), random.Next(H - 3), 4, 3), c, 0, 12); }
        else if (what < 91) { int i = random.Next(targets.Count); if (!Bound(targets[i])) { Say($"new {i}"); var was = targets[i]; targets[i] = Make(i); if (random.Next(2) == 0) was.Dispose(); else { var t = new Thread(was.Dispose); t.Start(); t.Join(); } var old = d.GetRenderTargets(); d.SetRenderTarget(targets[i]); d.Clear(colors[5]); d.SetRenderTargets(old); } }
        else if (what < 93) { Say("view"); if (random.Next(2) == 0) d.Viewport = new Viewport(random.Next(9), random.Next(9), W - 20, H - 20); else d.ScissorRectangle = new Rectangle(random.Next(9), random.Next(9), W - 20, H - 20); }
        else if (what < 94) { Say("show"); d.Present(); d.SetRenderTarget(targets[0]); d.SetRenderTarget(null); d.Clear(colors[5]); }
        else if (what < 97) { int i = random.Next(targets.Count); Say($"check {i}"); Check(i); }
        else { Say("check screen"); Screen(); }
    }
    // What the game does for its texts: a few small images in a large target that was empty, and the whole of it drawn elsewhere, larger, smaller or moved.
    void Little() {
        var d = GraphicsDevice; int from = random.Next(targets.Count), into = random.Next(-1, targets.Count); if (into == from) into = -1; d.SetRenderTarget(targets[from]); d.Clear(random.Next(6) == 0 ? Any(colors) : Color.Transparent); int cx = random.Next(-5, W), cy = random.Next(-5, H); Say($"little {from} to {into}");
        for (int k = random.Next(0, 3); k > 0; k--) {
            if (random.Next(8) == 0) d.Viewport = new Viewport(random.Next(9), random.Next(9), W - 20, H - 20); var m = random.Next(4) switch { 0 => Matrix.CreateRotationZ(random.Next(-9, 9) * .1f) * Matrix.CreateTranslation(random.Next(30), random.Next(20), 0), 1 => Matrix.CreateScale(random.Next(1, 5) * .4f, random.Next(1, 5) * .4f, 1), 2 when random.Next(5) == 0 => new Matrix(1, 0, 0, .002f, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1), _ => Matrix.Identity };
            batch.Begin(Any(new[] { SpriteSortMode.Deferred, SpriteSortMode.Deferred, SpriteSortMode.BackToFront, SpriteSortMode.Immediate }), Any(blends), Any(samplers), DepthStencilState.None, Any(rasters), random.Next(12) == 0 ? one : null, m);
            for (int n = random.Next(1, 5); n > 0; n--) { var s = random.Next(6) == 0 ? Source() : noise; batch.Draw(s, new Vector2(cx + random.Next(12), cy + random.Next(8)), new Rectangle(random.Next(20), random.Next(20), random.Next(1, 12), random.Next(1, 9)), Color.White, random.Next(3) == 0 ? random.Next(60) * .1f : 0, new Vector2(random.Next(4), random.Next(4)), new Vector2(random.Next(1, 6) * .5f, random.Next(1, 6) * .5f), (SpriteEffects) random.Next(4), 0); }
            batch.End(); if (random.Next(9) == 0) { d.BlendState = Any(blends); d.DepthStencilState = DepthStencilState.None; d.RasterizerState = RasterizerState.CullNone; one.Alpha = .5f; one.CurrentTechnique.Passes[0].Apply(); d.DrawUserPrimitives(PrimitiveType.TriangleStrip, new VertexPositionColor[] { new(new Vector3(.1f, .1f, 0), Color.White), new(new Vector3(.9f, .2f, 0), Color.White), new(new Vector3(.2f, -.9f, 0), Color.White) }, 0, 1); }
        }
        if (random.Next(3) == 0) { d.SetRenderTarget(null); if (random.Next(3) == 0) d.Clear(Any(colors)); var over = targets[from]; batch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp, random.Next(5) == 0 ? Any(depths) : DepthStencilState.Default, random.Next(5) == 0 ? Any(rasters) : RasterizerState.CullNone, null, random.Next(5) == 0 ? Matrix.Identity : Matrix.CreateScale(1.05f)); batch.Draw(over, new Vector2(-1, -1), null, Color.White, 0, Vector2.Zero, 1, SpriteEffects.None, random.Next(9) == 0 ? .5f : 0); batch.End(); if (random.Next(2) == 0) { batch.Begin(SpriteSortMode.Deferred, Any(blends), SamplerState.PointClamp, Any(depths), RasterizerState.CullNone); batch.Draw(noise, new Vector2(random.Next(40), random.Next(20)), null, Color.White, 0, Vector2.Zero, 1, SpriteEffects.None, random.Next(2) * .5f); batch.End(); } }
        for (int k = random.Next(1, 3); k > 0; k--) {
            if (into == from) continue; d.SetRenderTarget(into < 0 ? null : targets[into]); if (random.Next(3) == 0) d.Clear(Any(colors)); if (random.Next(6) == 0) d.Viewport = new Viewport(random.Next(9), random.Next(9), W - 20, H - 20); var s = targets[from]; var at = random.Next(3) == 0 ? new Vector2(random.Next(-20, 20), random.Next(-20, 20) * .3f) : new Vector2(-1, -1); var scale = new Vector2(random.Next(1, 9) * .33f, random.Next(1, 9) * .33f);
            batch.Begin(SpriteSortMode.Deferred, Any(blends), Any(samplers), Any(depths), Any(rasters), random.Next(12) == 0 ? one : null, random.Next(2) == 0 ? Matrix.CreateScale(.667f) : random.Next(8) == 0 ? Matrix.CreateRotationZ(.2f) : Matrix.Identity);
            batch.Draw(s, at, random.Next(3) == 0 ? new Rectangle(random.Next(-3, 20), random.Next(-3, 20), W - 20, H - 25) : null, random.Next(5) == 0 ? Color.White * .4f : Color.White, random.Next(12) == 0 ? .5f : 0, Vector2.Zero, scale, random.Next(9) == 0 ? (SpriteEffects) random.Next(4) : SpriteEffects.None, 0); batch.End(); into = random.Next(-1, targets.Count);
        }
    }

    // What mods do for effects on the whole screen: the same picture goes from one target to another.
    void Chain() {
        var d = GraphicsDevice; int from = random.Next(6); if (random.Next(2) == 0) { d.SetRenderTarget(targets[from]); d.Clear(Any(colors)); batch.Begin(); batch.Draw(noise, new Vector2(random.Next(-9, 9), 0), Color.White); batch.End(); }
        for (int n = random.Next(1, 5); n > 0; n--) { int into = random.Next(-1, 6); if (into == from) continue; bool clear = random.Next(3) != 0; Say($"chain {from} to {into} {(clear ? "cleared" : "")}"); d.SetRenderTarget(into < 0 ? null : targets[into]); if (clear) d.Clear(random.Next(4) == 0 ? Color.Transparent : Color.Black); batch.Begin(SpriteSortMode.Deferred, random.Next(5) == 0 ? BlendState.Opaque : BlendState.AlphaBlend, SamplerState.LinearWrap, into < 0 && random.Next(2) == 0 ? DepthStencilState.Default : DepthStencilState.None, RasterizerState.CullNone); batch.Draw(targets[from], Vector2.Zero, Color.White); batch.End(); copies++; Look(); if (into >= 0 && random.Next(2) == 0) from = into; }
    }
    struct VertexPositionTwo : IVertexType { public Vector3 P; public Vector2 A, B; public VertexPositionTwo(float x, float y, float u, float v) { P = new(x, y, 0); A = B = new(u, v); } public static readonly VertexDeclaration Declaration = new(new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0), new VertexElement(12, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0), new VertexElement(20, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 1)); VertexDeclaration IVertexType.VertexDeclaration => Declaration; }

    // What the engine is keeping for later. SPOIL breaks it on purpose: the test then has to fail.
    internal static object? Get(object? o, string n) { for (var t = o?.GetType(); t != null; t = t.BaseType) if (t.GetField(n, all|BindingFlags.DeclaredOnly) is { } f) return f.GetValue(o); return null; }
    internal static void Set(object o, string n, object? v) => o.GetType().GetField(n, all)!.SetValue(o, v);
    void Look() {
        var contents = Get(GraphicsDevice, "Contents")!; if (!(bool) Get(contents, "Enabled")!) return; if ((IntPtr) Get(contents, "screenCopy")! != 0) { waiting++; if (spoil == "screen") Set(contents, "screenCopy", IntPtr.Zero); } if (spoil == "clear") Set(contents, "targetClear", false); if ((bool) Get(contents, "depthKnown")! && (float) Get(contents, "screenDepth")! == 0) zeros++; if (spoil == "depth") { Set(contents, "depthKnown", true); Set(contents, "screenDepth", 0f); } var clip = (Rectangle) Get(contents, "clip")!; if (clip != lastClip) { lastClip = clip; clips++; }
        foreach (var t in targets) if (Get(t, "state") is { } s) { if ((bool) Get(s, "Sparse")! && (int) Get(s, "Right")! > 0) { parts++; if (spoil == "filled") { Set(s, "Right", (int) Get(s, "Right")! - 8); Set(s, "Bottom", (int) Get(s, "Bottom")! - 8); } } if (Get(Get(s, "Shared"), "Spares") is List<IntPtr> { Count: > 0 }) { sharing++; if (spoil == "own") Set(s, "Shared", null); } if ((bool) Get(s, "View")!) { views++; if (spoil == "view") Set(s, "View", false); } if (spoil == "solid" && !Bound(t) && random.Next(1) == 0 && !(bool) Get(s, "Solid")!) { Set(s, "Solid", true); Set(s, "Color", Vector4.Zero); } }
    }

    // The console writes the sprites down in two other layouts: all three have to be understood the same way.
    int Layouts() {
        var T = typeof(SpriteBatch); FieldInfo F(string n) => T.GetField(n, all)!; var ask = T.GetMethod("IsWholeAtOrigin", all)!; var records = Array.CreateInstance(F("records").FieldType.GetElementType()!, 2048); int wrong = 0, yes = 0;
        for (int i = 0; i < 4000; i++) {
            var s = random.Next(2) == 0 ? noise : targets[0]; bool Rare() => random.Next(14) == 0; var at = new Vector2(Rare() ? 1 : 0, Rare() ? .5f : 0); var m = Rare() ? Matrix.CreateScale(2) : Rare() ? Matrix.CreateTranslation(3, 0, 0) : at.X == 1 ? Matrix.CreateTranslation(-1, 0, 0) : Matrix.Identity; Rectangle? part = Rare() ? new Rectangle(0, 0, s.Width, s.Height - 1) : random.Next(2) == 0 ? new Rectangle(0, 0, s.Width, s.Height) : null; var tint = Rare() ? Color.Gray : Color.White; float turn = Rare() ? .3f : 0, layer = Rare() ? .5f : 0; var origin = Rare() ? new Vector2(2, 2) : Vector2.Zero; float size = Rare() ? .9f : 1; var flip = Rare() ? SpriteEffects.FlipHorizontally : SpriteEffects.None; bool rectangle = random.Next(2) == 0; var answers = new bool[2];
            for (int k = 0; k < 2; k++) { F("records").SetValue(batch, k == 1 ? records : null); batch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone, null, m); if (rectangle) batch.Draw(s, new Rectangle((int) at.X, (int) at.Y, (int) (s.Width * size), s.Height), part, tint, turn, origin, flip, layer); else batch.Draw(s, at, part, tint, turn, origin, size, flip, layer); answers[k] = (bool) ask.Invoke(batch, new object[] { s })!; F("numSprites").SetValue(batch, 0); batch.End(); }
            if (answers[0] != answers[1]) wrong++; if (answers[0]) yes++;
        }
        // The corners, wherever they are
        var place = T.GetMethod("Place", all)!;
        unsafe {
            float* x = stackalloc float[4], y = stackalloc float[4]; var both = new string[2]; object Of(float* p) => System.Reflection.Pointer.Box(p, typeof(float*)); string Say(double v) => Math.Round(v, 3).ToString("0.000");
            for (int i = 0; i < 4000; i++) {
                float A(int k) => random.Next(-k, k) * .37f; var at = new Vector2(A(200), A(200)); var part = random.Next(3) == 0 ? (Rectangle?) null : new Rectangle(random.Next(30), random.Next(20), random.Next(1, 40), random.Next(1, 30)); var origin = random.Next(2) == 0 ? Vector2.Zero : new Vector2(A(20), A(20)); float turn = random.Next(2) == 0 ? 0 : A(20); var scale = new Vector2(A(9), A(9)); var flip = (SpriteEffects) random.Next(4); bool rectangle = random.Next(2) == 0;
                for (int k = 0; k < 2; k++) { F("records").SetValue(batch, k == 1 ? records : null); batch.Begin(); if (rectangle) batch.Draw(noise, new Rectangle((int) at.X, (int) at.Y, (int) A(90), (int) A(90)) is var r && k == 0 ? (last = r) : last, part, Color.Red, turn, origin, flip, .2f); else batch.Draw(noise, at, part, Color.Red, turn, origin, scale, flip, .2f);
                    var given = new object?[] { 0, Of(x), Of(y), null, null }; place.Invoke(batch, given); var v = (Vector4) given[3]!; both[k] = string.Join(" ", Enumerable.Range(0, 4).Select(n => Say(x[n]) + "," + Say(y[n]))) + $" {Say(v.X)} {Say(v.Y)} {Say(v.Z)} {Say(v.W)} {given[4]}"; F("numSprites").SetValue(batch, 0); batch.End(); }
                if (Off(both[0], both[1])) { if (wrong++ < 3) Console.WriteLine($"      {both[0]}\n      {both[1]}"); }
            }
        }
        F("records").SetValue(batch, null); Console.WriteLine($"        layouts: 4000 sprites, {yes} whole images, {wrong} understood differently"); return yes > 300 ? wrong : 1;
    }
    // Full-sized layers with a small drawing in each. Mix them with runs of ordinary textures,
    // keep any user scissor and draw again after the last layer, which can be entirely empty.
    void Layers() {
        var d = GraphicsDevice;
        using var tile = new Texture2D(d, 1, 1);
        tile.SetData(new[] { Color.White });
        for (int i = 0; i < 80; i++) {
            for (int j = 0; j < 5; j++) {
                d.SetRenderTarget(targets[j]); d.Clear(Color.Transparent);
                if (j == 4 && i % 2 == 0) continue;
                batch.Begin();
                batch.Draw(noise, new Rectangle((j * 18 + i * 7) % W - 3, (i + j * 9) % H - 2, 15, 11), Color.White);
                batch.End();
                if (spoil == "layers" && Get(targets[j], "state") is { } state) Set(state, "Right", 0);
            }
            int into = i % 4 == 0 ? -1 : 5;
            d.SetRenderTarget(into < 0 ? null : targets[into]); d.Clear(Color.CornflowerBlue);
            d.ScissorRectangle = new Rectangle(9, 5, W - 19, H - 7);
            var mode = i % 5 == 0 ? SpriteSortMode.FrontToBack : SpriteSortMode.Deferred;
            var sample = samplers[i % samplers.Length];
            var transform = Matrix.CreateTranslation(i % 7 - 3.25f, 0.125f, 0);
            batch.Begin(mode, BlendState.AlphaBlend, sample, DepthStencilState.None,
                i % 3 == 0 ? scissor : RasterizerState.CullNone, null, transform);
            for (int j = 0; j < 5; j++) {
                var from = j == 2 ? new Rectangle(4, 3, W - 5, H - 4) : (Rectangle?) null;
                batch.Draw(targets[j], new Rectangle(-j, j, W + j, H - j), from, Color.White,
                    j == 3 && i % 2 == 0 ? .08f : 0f, Vector2.Zero, j == 1 && i % 3 == 0 ? SpriteEffects.FlipHorizontally : SpriteEffects.None, j * .2f);
                if (j != 1) continue;
                for (int k = 0; k < 5; k++)
                    batch.Draw(k % 2 == 0 ? noise : tile, new Rectangle(k * 19, H - 7, 18, 6), Color.White);
            }
            batch.End();
            if (mode == SpriteSortMode.Deferred && d.Textures[0] != targets[4]) throw new Exception("last layer not bound");
            batch.Begin();
            batch.Draw(tile, new Rectangle(0, 0, W, 2), Color.Red);
            batch.End();
            if (into < 0) Screen(); else { d.SetRenderTarget(null); Check(into); }
        }
    }

    Rectangle last;
    static bool Off(string a, string b) => a.Split(' ', ',').Zip(b.Split(' ', ',')).Any(p => Math.Abs(double.Parse(p.First) - double.Parse(p.Second)) > .01);
    protected override void LoadContent() {
        batch = new SpriteBatch(GraphicsDevice); two = new DualTextureEffect(GraphicsDevice); one = new BasicEffect(GraphicsDevice); random = new Random(1); noise = new Texture2D(GraphicsDevice, W, H); var n = new Color[W * H]; for (int i = 0; i < n.Length; i++) { int a = random.Next(3) == 0 ? 255 : random.Next(256); n[i] = new Color(random.Next(a + 1), random.Next(a + 1), random.Next(a + 1), a); } noise.SetData(n);
        for (int i = 0; i < 9; i++) targets.Add(Make(i));
        layouts = Layouts();
        Layers();
        for (int e = 0; e < episodes; e++) {
            random = new Random(1000 + e); GraphicsDevice.SetRenderTarget(null); GraphicsDevice.Clear(colors[5]); foreach (var t in targets) { GraphicsDevice.SetRenderTarget(t); GraphicsDevice.Clear(Any(colors)); } GraphicsDevice.SetRenderTarget(null); GraphicsDevice.Clear(Color.Black);
            bool quiet = only >= 0 && e != only; var keep = to; if (!quiet) to.WriteLine($"episode {e}");
            for (int i = 0; i < 60; i++) { Step(); Look(); }
            Screen(); for (int i = 0; i < targets.Count; i++) Check(i); if (only >= 0 && e == only) break;
        }
        to.Flush(); Console.WriteLine($"        {episodes} episodes, {checks} pictures read, {copies} copies asked; seen after a step: {sharing} targets without a texture of their own, {views} read as opaque, {waiting} copies to the screen waiting, {parts} targets with little in them; {clips} drawn in part, {zeros} screens of depth 0"); Environment.Exit(layouts == 0 ? 0 : 1);
    }
    static int Main(string[] a) {
        NativeLibrary.SetDllImportResolver(typeof(Game).Assembly, (n, _, _) => n.Contains("FNA3D") ? NativeLibrary.Load(a[2]) : n.Contains("SDL2") ? NativeLibrary.Load("libSDL2-2.0.so.0") : 0);
        if (a[0] == "margins") { using var m = new M(a[3]); m.Run(); return 0; }
        using var v = new V(int.Parse(a[0]), int.Parse(a[1]), a[3]); v.Run(); return 1;
    }
}
