// The surface of the water in the game that Everest changed on a PC, and in ours, which leaves out what the camera does not
// see: the same drops at the same moments. Whatever touches the screen has to be the same, and every height that is asked for.
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Celeste;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;

const int Pictures = 400, Lakes = 24;
if (args.Length < 2) return 1;
var watch = new double[2]; var results = new (float[] Mesh, float[] Asked)[2][];
for (int i = 0; i < 2; i++) {
    string folder = Path.GetFullPath(args[i]);
    var world = new AssemblyLoadContext(folder);
    world.Resolving += (w, name) => File.Exists(Path.Combine(folder, name.Name + ".dll")) ? w.LoadFromAssemblyPath(Path.Combine(folder, name.Name + ".dll")) : null;
    var play = world.LoadFromAssemblyPath(typeof(Play).Assembly.Location).GetType("Play")!.GetMethod("Run")!;
    results[i] = ((float[] Mesh, float[] Asked)[]) play.Invoke(null, [Lakes, Pictures, watch.AsMemory(i, 1)])!;
}
int seen = 0, hidden = 0, wrong = 0, asked = 0;
for (int k = 0; k < results[0].Length; k++) {
    var (a, askedA) = results[0][k]; var (b, askedB) = results[1][k];
    asked += askedA.Length;
    if (!MemoryMarshal.AsBytes<float>(askedA).SequenceEqual(MemoryMarshal.AsBytes<float>(askedB))) { wrong++; Console.WriteLine($"WRONG: a height that was asked for, picture {k}"); }
    float left = a[0], top = a[1];
    for (int t = 2; t < a.Length; t += 9) {   // corners of a triangle: x, y, colour
        bool Touches(float[] m) => Math.Min(m[t], Math.Min(m[t + 3], m[t + 6])) <= left + 321 && Math.Max(m[t], Math.Max(m[t + 3], m[t + 6])) >= left - 1
            && Math.Min(m[t + 1], Math.Min(m[t + 4], m[t + 7])) <= top + 181 && Math.Max(m[t + 1], Math.Max(m[t + 4], m[t + 7])) >= top - 1;
        if (!Touches(a) && !Touches(b)) { hidden++; continue; }
        seen++;
        if (!MemoryMarshal.AsBytes(a.AsSpan(t, 9)).SequenceEqual(MemoryMarshal.AsBytes(b.AsSpan(t, 9))) && wrong++ < 5) Console.WriteLine($"WRONG: picture {k}, triangle {t / 9} at {a[t]} {a[t + 1]}, now {b[t]} {b[t + 1]}");
    }
}
Console.WriteLine($"water: {seen} triangles on the screen, {hidden} beside it, {asked} heights asked for, {watch[0]:0} ms before, {watch[1]:0} ms now, {wrong} wrong");
return wrong != 0 || seen < 100000 || hidden < 100000 || watch[1] > watch[0] ? 1 : 0;

public static class Play {
    public static (float[], float[])[] Run(int lakes, int pictures, Memory<double> time) {
        const BindingFlags any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        typeof(Engine).GetProperty("DeltaTime", any)!.GetSetMethod(true)!.Invoke(null, [1f / 60]);
        var level = (Level) RuntimeHelpers.GetUninitializedObject(typeof(Level));
        level.Camera = new Camera(320, 180);
        typeof(Water).GetField("_Updating", any)?.SetValue(null, level);
        var mesh = typeof(Water.Surface).GetField("mesh", any)!;
        var all = new List<(float[], float[])>(); var dice = new Random(8); var clock = new System.Diagnostics.Stopwatch();
        for (int lake = 0; lake < lakes; lake++) {
            Calc.Random = new Random(lake);
            Vector2 outwards = (lake % 4) switch { 0 or 3 => -Vector2.UnitY, 1 => Vector2.UnitX, _ => lake % 8 == 2 ? Vector2.UnitY : -Vector2.UnitX }, along = outwards.Perpendicular();
            float width = lake % 6 == 0 ? 8 * dice.Next(1, 12) : 8 * dice.Next(60, 500);
            var surface = new Water.Surface(new Vector2(dice.Next(-900, 900), dice.Next(-900, 900)), outwards, width, 8 * dice.Next(2, 60));
            Vector2 Somewhere() => surface.Position + along * (float) (dice.NextDouble() - 0.5) * width;
            for (int i = 0; i < pictures; i++) {
                if (dice.Next(4) == 0) surface.DoRipple(Somewhere(), (float) dice.NextDouble() * 2);
                if (dice.Next(60) == 0) { if (surface.Tensions.Count > 2) surface.RemoveTension(surface.Tensions[0]); else surface.SetTension(Somewhere(), (float) dice.NextDouble()); }
                if (i % 50 == 0) level.Camera.Position = Somewhere() - new Vector2(dice.Next(-40, 360), dice.Next(i % 100 == 0 ? -20 : -400, i % 100 == 0 ? 200 : 600));
                level.Camera.Position += new Vector2(dice.Next(-3, 4), dice.Next(-3, 4));
                clock.Start(); surface.Update(); clock.Stop();
                var asked = new float[6]; for (int k = 0; k < 6; k++) asked[k] = k % 2 == 0 ? surface.GetSurfaceHeight(Somewhere()) : surface.GetSurfaceHeight((float) dice.NextDouble() * (width + 40) - 20);
                if (i % 5 != 0) continue;
                var points = (VertexPositionColor[]) mesh.GetValue(surface)!; var kept = new float[2 + points.Length * 3];
                kept[0] = level.Camera.Position.X; kept[1] = level.Camera.Position.Y;
                for (int p = 0; p < points.Length; p++) { kept[2 + p * 3] = points[p].Position.X; kept[3 + p * 3] = points[p].Position.Y; kept[4 + p * 3] = BitConverter.UInt32BitsToSingle(points[p].Color.PackedValue); }
                all.Add((kept, asked));
            }
        }
        time.Span[0] = clock.Elapsed.TotalMilliseconds;
        return all.ToArray();
    }
}
