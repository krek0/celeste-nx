using System.Reflection; using System.Runtime.InteropServices; using System.Runtime.Loader;
object[] Run(string folder, int seed, int count, IntPtr corners) {
    var c = new AssemblyLoadContext(folder); c.Resolving += (_, n) => File.Exists($"/o/{folder}/{n.Name}.dll") ? c.LoadFromAssemblyPath($"/o/{folder}/{n.Name}.dll") : null;
    var a = new object[] { seed, count, corners, false }; var bytes = c.LoadFromAssemblyPath("/o/dout/d.dll").GetType("D")!.GetMethod("Run")!.Invoke(null, a)!; return new[] { bytes, a[3] };
}
var native = NativeLibrary.GetExport(NativeLibrary.Load("/o/sprites.so"), "CelesteSprites"); int wrong = 0, total = 0, bad = 0;
for (int seed = 1; seed <= 6; seed++) {
    const int count = 200000; var before = Run("ancien", seed, count, 0); var after = Run("neuf", seed, count, native);
    if (!(bool) after[1]) { Console.WriteLine("FAILED   the new FNA does not record"); return 1; }
    var x = MemoryMarshal.Cast<byte, uint>((byte[]) before[0]); var y = MemoryMarshal.Cast<byte, uint>((byte[]) after[0]);
    for (int i = 0; i < count; i++, total++) { bool same = true; int k = 0; for (int j = 0; j < 24; j++) { float p = BitConverter.UInt32BitsToSingle(x[i*24+j]), q = BitConverter.UInt32BitsToSingle(y[i*24+j]); if (x[i*24+j] != y[i*24+j] && !(float.IsNaN(p) && float.IsNaN(q))) { same = false; k = j; } }
        if (!same) { wrong++; if (bad++ < 5) Console.WriteLine($"        image {i} nombre {k} : {BitConverter.UInt32BitsToSingle(x[i*24+k]):R} / {BitConverter.UInt32BitsToSingle(y[i*24+k]):R}"); } }
}
Console.WriteLine($"        {total} images, {wrong} different"); Console.WriteLine(wrong == 0 ? "ALL GOOD" : "FAILED"); return wrong == 0 ? 0 : 1;
