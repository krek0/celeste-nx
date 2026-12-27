// Loaded twice, once for each FNA: the same random Draw calls, then the corners they give.
using System.Reflection; using System.Runtime.InteropServices; using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework; using Microsoft.Xna.Framework.Graphics;
public static unsafe class D {
    const BindingFlags all = BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    static void Set(object o, string n, object v) { for (Type? t = o.GetType(); t != null; t = t.BaseType) if (t.GetField(n, all|BindingFlags.DeclaredOnly) is { } f) { f.SetValue(o, v); return; } throw new Exception("field " + n); }
    static object Get(object o, string n) => o.GetType().GetField(n, all)!.GetValue(o)!;
    public static byte[] Run(int seed, int count, IntPtr corners, out bool recorded) {
        var batch = (SpriteBatch) RuntimeHelpers.GetUninitializedObject(typeof(SpriteBatch)); var T = typeof(SpriteBatch);
        var vertex = T.GetNestedType("VertexPositionColorTexture4", all)!; var record = T.GetNestedType("SpriteRecord", all); recorded = record != null && corners != 0;
        Set(batch, "vertexInfo", Array.CreateInstance(vertex, count)); Set(batch, "textureInfo", new Texture2D[count]); Set(batch, "beginCalled", true); Set(batch, "sortMode", SpriteSortMode.Deferred);
        if (recorded) { Set(batch, "records", Array.CreateInstance(record!, count)); Set(batch, "recording", true); }
        var r = new Random(seed); float F(float a, float b) => a + (b - a) * r.NextSingle();
        int[] sizes = { 1, 2, 8, 13, 64, 100, 128, 320, 1024, 1922, 4096 };
        var textures = new Texture2D[60];
        for (int i = 0; i < textures.Length; i++) { textures[i] = (Texture2D) RuntimeHelpers.GetUninitializedObject(typeof(Texture2D)); GC.SuppressFinalize(textures[i]); Set(textures[i], "<Width>k__BackingField", sizes[r.Next(sizes.Length)]); Set(textures[i], "<Height>k__BackingField", sizes[r.Next(sizes.Length)]); }
        for (int i = 0; i < count; i++) {
            var t = textures[r.Next(textures.Length)]; Rectangle? s = r.Next(4) == 0 ? null : new Rectangle(r.Next(-3, t.Width), r.Next(-3, t.Height), r.Next(0, t.Width + 5), r.Next(0, t.Height + 5));
            if (r.Next(6) == 0) s = new Rectangle(0, 0, t.Width, t.Height);
            var at = new Vector2(F(-500, 2500), F(-500, 1500)); if (r.Next(3) == 0) at = new Vector2(r.Next(-50, 400), r.Next(-50, 400));
            var color = new Color(r.Next(256), r.Next(256), r.Next(256), r.Next(256)); float turn = r.Next(3) != 0 ? 0f : F(-9, 9), depth = r.Next(4) == 0 ? F(0, 1) : 0f;
            var origin = r.Next(3) == 0 ? Vector2.Zero : new Vector2(F(-20, 90), F(-20, 90)); var effects = (SpriteEffects) r.Next(4); var scale = r.Next(3) == 0 ? Vector2.One : new Vector2(F(-3, 3), F(-3, 3));
            switch (r.Next(4)) {
                case 0: batch.Draw(t, at, s, color, turn, origin, scale, effects, depth); break;
                case 1: batch.Draw(t, at, s, color, turn, origin, scale.X, effects, depth); break;
                case 2: batch.Draw(t, new Rectangle(r.Next(-50, 900), r.Next(-50, 900), r.Next(-3, 300), r.Next(-3, 300)), s, color, turn, origin, effects, depth); break;
                default: batch.Draw(t, at, s, color); break;
            }
        }
        if ((int) Get(batch, "numSprites") != count) throw new Exception("pictures lost");
        var result = new byte[count * 96];
        var pin = GCHandle.Alloc(Get(batch, recorded ? "records" : "vertexInfo"), GCHandleType.Pinned);
        fixed (byte* to = result)
            if (recorded) ((delegate* unmanaged[Cdecl]<void*, void*, int, void>) corners)(to, (void*) pin.AddrOfPinnedObject(), count);
            else Buffer.MemoryCopy((void*) pin.AddrOfPinnedObject(), to, result.Length, result.Length);
        pin.Free(); return result;
    }
}
