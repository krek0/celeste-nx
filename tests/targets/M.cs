// TargetContents (FNA): targets that are the screen and a margin. Run once with FNA3D_WHOLE_TARGETS=1 and once without: the screen has to be the same, except in the first pictures after a change.
using Microsoft.Xna.Framework; using Microsoft.Xna.Framework.Graphics;
class M : Game {
    const int W = 96, H = 54, TW = 121, TH = 72; readonly StreamWriter to; readonly string spoil = Environment.GetEnvironmentVariable("SPOIL") ?? ""; int limited;
    public M(string file) { to = new StreamWriter(file); new GraphicsDeviceManager(this) { PreferredBackBufferWidth = W, PreferredBackBufferHeight = H, GraphicsProfile = GraphicsProfile.HiDef, SynchronizeWithVerticalRetrace = false }; }
    protected override void LoadContent() {
        var d = GraphicsDevice; var b = new SpriteBatch(d); var two = new DualTextureEffect(d); var random = new Random(5); var noise = new Texture2D(d, 40, 40); noise.SetData(Enumerable.Range(0, 1600).Select(_ => new Color(random.Next(256), random.Next(256), random.Next(256), 255) * (random.Next(4) / 3f)).ToArray());
        var t = Enumerable.Range(0, 4).Select(_ => new RenderTarget2D(d, TW, TH, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.PreserveContents)).ToArray(); var scissor = new RasterizerState { CullMode = CullMode.None, ScissorTestEnable = true }; var data = new Color[W * H];
        void Into(RenderTarget2D? target, Color clear) { d.SetRenderTarget(target); d.Clear(clear); }
        void Fill(RenderTarget2D target, Color clear, RasterizerState? how = null) { Into(target, clear); if (how != null) d.ScissorRectangle = new Rectangle(random.Next(30), random.Next(20), random.Next(1, 90), random.Next(1, 60)); b.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp, DepthStencilState.None, how ?? RasterizerState.CullNone); for (int i = 0; i < 12; i++) b.Draw(noise, new Vector2(random.Next(-20, TW), random.Next(-20, TH)), Color.White); b.End(); }
        void Show(Texture2D image, Vector2 at, float scale = 1, BlendState? blend = null) { b.Begin(SpriteSortMode.Deferred, blend ?? BlendState.AlphaBlend, SamplerState.LinearWrap, DepthStencilState.None, RasterizerState.CullNone); b.Draw(image, at, null, Color.White, 0, Vector2.Zero, scale, SpriteEffects.None, 0); b.End(); }
        void Two(Texture2D one, Texture2D other, float reach) { two.Texture = one; two.Texture2 = other; d.BlendState = BlendState.AlphaBlend; d.DepthStencilState = DepthStencilState.None; d.RasterizerState = RasterizerState.CullNone; d.SamplerStates[0] = d.SamplerStates[1] = SamplerState.LinearWrap; two.CurrentTechnique.Passes[0].Apply(); d.DrawUserPrimitives(PrimitiveType.TriangleStrip, new P[] { new(-1, 1, 0, 0), new(1, 1, 1 + reach, 0), new(-1, -1, 0, 1 + reach), new(1, -1, 1 + reach, 1 + reach) }, 0, 2, P.Declaration); }
        // What a mod may do with them, for each picture
        var ways = new (string Name, Action<int> Draw)[] {
            ("shown", _ => { Fill(t[0], Color.Transparent); Into(null, Color.Navy); Show(t[0], Vector2.Zero); }),
            ("through another", _ => { Fill(t[0], Color.Transparent); Fill(t[1], Color.Black); Show(t[0], Vector2.Zero); Into(null, Color.Navy); Show(t[1], Vector2.Zero); }),
            ("copied to another", _ => { Fill(t[0], Color.Black); Into(t[1], Color.Transparent); Show(t[0], Vector2.Zero); Into(null, Color.Navy); Show(t[1], Vector2.Zero, 1, BlendState.NonPremultiplied); }),
            ("copied, then drawn to", _ => { Fill(t[0], Color.Black); Into(t[1], Color.Transparent); Show(t[0], Vector2.Zero); Show(noise, new Vector2(70, 30)); Into(null, Color.Navy); Show(t[1], Vector2.Zero); }),
            ("moved", _ => { Fill(t[0], Color.Transparent); Fill(t[1], Color.Black); Show(t[0], new Vector2(-9, -7)); Into(null, Color.Navy); Show(t[1], Vector2.Zero); }),
            ("smaller", _ => { Fill(t[0], Color.Transparent); Into(null, Color.Navy); Show(t[0], Vector2.Zero, .7f); }),
            ("read by an effect", _ => { Fill(t[0], Color.Transparent); Fill(t[2], Color.Gray); Into(t[1], Color.Black); Two(t[2], t[0], .1f); Into(null, Color.Navy); Show(t[1], Vector2.Zero); }),
            ("with a scissor", _ => { Fill(t[0], Color.Transparent, scissor); Fill(t[1], Color.Black); Show(t[0], Vector2.Zero); Fill(t[3], Color.Transparent, scissor); Into(null, Color.Navy); Show(t[1], Vector2.Zero); Show(t[3], Vector2.Zero); }),
            ("two at once", _ => { d.SetRenderTargets(t[0], t[1]); d.Clear(Color.Transparent); Fill(t[1], Color.Transparent); Fill(t[0], Color.Transparent); Into(null, Color.Navy); Show(t[0], Vector2.Zero); Show(t[1], Vector2.Zero); }),
            ("in a corner", _ => { Fill(t[0], Color.Transparent); Into(null, Color.Navy); d.Viewport = new Viewport(20, 10, 50, 30); Show(t[0], Vector2.Zero); d.Viewport = new Viewport(0, 0, W, H); }),
            ("made once", n => { if (n == 0) Fill(t[0], Color.Transparent); Into(null, Color.Navy); Show(t[0], n < 60 ? Vector2.Zero : new Vector2(-n % 25, 0)); }),
            // As DBBHelper does: two targets that swap each time, one read by an effect and the other shown, and a copy that nobody reads.
            ("swapped", n => { Fill(t[2], Color.Transparent); for (int i = 0; i < 2; i++) { Into(t[i], Color.Black); Show(t[2], Vector2.Zero); } d.SetRenderTarget(t[n & 1]); Two(t[1 - (n & 1)], t[1 - (n & 1)], .05f); Into(null, Color.Navy); Show(t[n & 1], Vector2.Zero); }),
            ("swapped, kept", n => { d.SetRenderTarget(t[n & 1]); Two(t[1 - (n & 1)], t[2], .05f); if (n % 8 == 0) Fill(t[2], Color.Transparent); Into(null, Color.Navy); Show(t[n & 1], Vector2.Zero); }),
            ("a copy for nobody", n => { Fill(t[2], Color.Transparent); for (int i = 0; i < 2; i++) { Into(t[i], Color.Black); Show(t[2], Vector2.Zero); } Into(null, Color.Navy); Show(t[0], Vector2.Zero); }),
            ("a copy for later", n => { Fill(t[2], Color.Transparent); for (int i = 0; i < 2; i++) { Into(t[i], Color.Black); Show(t[2], Vector2.Zero); } Into(null, Color.Navy); Show(t[0], Vector2.Zero); if (n > 70) Show(t[1], new Vector2(0, 5)); }),
            ("made for a while", n => { if (n < 25) Fill(t[0], Color.Transparent); Into(null, Color.Navy); Show(t[0], n < 40 ? Vector2.Zero : new Vector2(-20, -10)); }),
        };
        for (int round = 0; round < 40; round++) {
            // Two pictures without the targets: the limits of the last round go. What was drawn with a limit, never drawn again and then shown moved has no margin: known, see TargetContents.
            for (int n = 0; n < 2; n++) { Into(null, Color.Navy); d.Present(); }
            var way = ways[round < ways.Length ? round : random.Next(ways.Length)];
            for (int n = 0; n < 90; n++) {
                random = new Random(round * 1000 + n); way.Draw(n); d.GetBackBufferData(data); uint h = 2166136261; foreach (var c in data) h = (h ^ (c.PackedValue & 0xffffff)) * 16777619;
                to.WriteLine($"{(n < 4 ? "~" : "")}{round} {way.Name} {n} {h:x8}"); d.Present();
                foreach (var one in t) if (V.Get(one, "state") is { } s) foreach (var turn in (Array) V.Get(s, "Turns")!) if ((int) V.Get(turn, "LimitW")! is > 0 and var w) { limited++; if (spoil == "margin") V.Set(turn, "LimitW", w - 30); }
            }
        }
        to.Dispose(); Console.WriteLine($"        margins: 3600 pictures, {limited} times a target had a limit"); Exit();
    }
    struct P : IVertexType { public Vector3 At; public Vector2 A, B; public P(float x, float y, float u, float v) { At = new(x, y, 0); A = B = new(u, v); } public static readonly VertexDeclaration Declaration = new(new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0), new VertexElement(12, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0), new VertexElement(20, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 1)); readonly VertexDeclaration IVertexType.VertexDeclaration => Declaration; }
}
