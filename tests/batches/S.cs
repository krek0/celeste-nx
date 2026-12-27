// SpriteBatch.FlushBatch with grouped draws: the same sequence (texture, first picture, count) as one draw for each change of texture; the first and the last by the ordinary way.
using System.Reflection; using System.Runtime.CompilerServices; using System.Runtime.InteropServices; using Microsoft.Xna.Framework.Graphics; using MonoMod.RuntimeDetour;
unsafe class S {
    const BindingFlags all = BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    static void Set(object o, string n, object? v) { for (Type? t = o.GetType(); t != null; t = t.BaseType) if (t.GetField(n, all|BindingFlags.DeclaredOnly) is { } f) { f.SetValue(o, v); return; } throw new Exception("field " + n); }
    static T New<T>() { var o = (T) RuntimeHelpers.GetUninitializedObject(typeof(T)); GC.SuppressFinalize(o!); return o; }
    struct Run { public IntPtr Texture; public int First, Count; }
    static readonly List<(int Id, int First, int Count, bool Usual)> log = new(); static readonly Run[] buffer = new Run[1 << 16]; static delegate* unmanaged[Cdecl]<Run*, int> take;
    static void Drain() { int n; fixed (Run* b = buffer) n = take(b); for (int i = 0; i < n; i++) log.Add(((int) buffer[i].Texture - 1000, buffer[i].First, buffer[i].Count, false)); }
    delegate void Prep(SpriteBatch s); delegate void Draw(SpriteBatch s, Texture t, int first, int count); delegate int Update(SpriteBatch s, int start, int count);
    static int Main() {
        var lib = NativeLibrary.Load("/o/libFNA3D.so"); take = (delegate* unmanaged[Cdecl]<Run*, int>) NativeLibrary.GetExport(lib, "Take"); var calls = (delegate* unmanaged[Cdecl]<int, int>) NativeLibrary.GetExport(lib, "Calls");
        try { NativeLibrary.SetDllImportResolver(typeof(SpriteBatch).Assembly, (n, _, _) => n.Contains("FNA3D") ? lib : 0); } catch (InvalidOperationException) { }
        var T = typeof(SpriteBatch); var ids = new Dictionary<Texture, int>(ReferenceEqualityComparer.Instance as IEqualityComparer<Texture>); int at = 0;
        using var a = new Hook(T.GetMethod("PrepRenderState", all)!, (Action<Prep, SpriteBatch>) ((_, _) => { }));
        using var b = new Hook(T.GetMethod("DrawPrimitives", all)!, (Action<Draw, SpriteBatch, Texture, int, int>) ((_, _, t, f, c) => { Drain(); log.Add((ids[t], f, c, true)); }));
        using var u = new Hook(T.GetMethod("UpdateVertexBuffer", all)!, (Func<Update, SpriteBatch, int, int, int>) ((_, _, start, count) => { int r = at; at = (at + count) % 5000; return r; }));
        var device = New<GraphicsDevice>(); Set(device, "GLDevice", (IntPtr) 1); var modified = new bool[16]; Set(device, "modifiedSamplers", modified);
        var states = (SamplerStateCollection) RuntimeHelpers.GetUninitializedObject(typeof(SamplerStateCollection)); Set(states, "samplers", new[] { New<SamplerState>() }); Set(states, "modifiedSamplers", new bool[16]); Set(device, "<SamplerStates>k__BackingField", states); Set(device, "Contents", RuntimeHelpers.GetUninitializedObject(typeof(SpriteBatch).Assembly.GetType("Microsoft.Xna.Framework.Graphics.TargetContents")!));
        var indices = New<IndexBuffer>(); Set(device, "<Indices>k__BackingField", indices);
        var batch = New<SpriteBatch>(); Set(batch, "graphicsDevice", device); Set(batch, "sortMode", SpriteSortMode.Deferred); var runs = T.GetField("runs", all)!; int most = (int) (T.GetField("MAX_SPRITES", all|BindingFlags.Static)?.GetRawConstantValue() ?? 2048);
        var textures = new Texture2D[300]; for (int i = 0; i < textures.Length; i++) { textures[i] = New<Texture2D>(); Set(textures[i], "texture", (IntPtr) (i % 37 == 5 ? 0 : 1000 + i)); ids[textures[i]] = i; }
        var random = new Random(9); int wrong = 0, draws = 0, grouped = 0, rounds = 0; var flush = T.GetMethod("FlushBatch", all)!.CreateDelegate<Action<SpriteBatch>>();
        for (int round = 0; round < 6000; round++, rounds++) {
            bool refused = round % 10 == 9; calls(refused ? 1 : 0); runs.SetValue(batch, round % 10 == 8 ? null : Array.CreateInstance(runs.FieldType.GetElementType()!, random.Next(3) == 0 ? 3 : 256));
            int count = random.Next(4) switch { 0 => random.Next(1, 5), 1 => random.Next(1, most * 2 + 50), _ => random.Next(1, 700) }, few = random.Next(1, textures.Length), stay = random.Next(1, 9); var info = new Texture2D[Math.Max(count, most)];
            for (int i = 0; i < count; i++) info[i] = i > 0 && random.Next(stay) != 0 ? info[i - 1] : textures[random.Next(few)];
            Set(batch, "textureInfo", info); Set(batch, "numSprites", count); log.Clear(); int first = at; modified[0] = false;
            var want = new List<(int Id, int First, int Count, bool Usual)>(); int p = first;
            for (int start = 0; start < count; start += most) { int n = Math.Min(most, count - start), o = 0; for (int i = 1; i <= n; i++) if (i == n || info[start + i] != info[start + i - 1]) { want.Add((ids[info[start + o]], p + o, i - o, o == 0 || i == n)); o = i; } p = (p + n) % 5000; }
            try { flush(batch); } catch (Exception e) { Console.WriteLine($"        tour {round}, {count} images, {log.Count} envois notes sur {want.Count}, runs {(runs.GetValue(batch) as Array)?.Length} : {e.GetType().Name}"); foreach (var f in T.GetFields(all).Where(f => !f.FieldType.IsValueType && f.GetValue(batch) == null)) Console.WriteLine("            nul : " + f.Name); return 1; } Drain();
            bool same = log.Count == want.Count; for (int i = 0; same && i < want.Count; i++) { same = log[i].Id == want[i].Id && log[i].First == want[i].First && log[i].Count == want[i].Count && (log[i].Usual || !want[i].Usual); if (!log[i].Usual) grouped++; }
            if (same && log.Exists(l => !l.Usual) && !modified[0]) same = false;
            draws += want.Count; if (!same && wrong++ < 4) Console.WriteLine($"        wrong : {log.Count} envois instead of {want.Count} pour {count} images");
        }
        Console.WriteLine($"        {rounds} lots, {draws} envois dont {grouped} groupes en {calls(0)} appels, {wrong} wrong"); bool good = wrong == 0 && grouped > draws / 2; Console.WriteLine(good ? "ALL GOOD" : "FAILED"); return good ? 0 : 1;
    }
}
