using System.Diagnostics; using System.IO.Compression; using System.Reflection; using System.Runtime.Loader;
// Prepares the mods of a folder with Everest's own code, on the PC, as the console does the first time: v GAME MODS OUTPUT
const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
string dir = args[0], output = args[2];
AssemblyLoadContext.Default.Resolving += (c, n) => { foreach (string d in new[] { dir, dir + "/everest-lib" }) { string p = Path.Combine(d, n.Name + ".dll"); if (File.Exists(p)) return c.LoadFromAssemblyPath(p); } return null; };
Assembly game = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(dir, "Celeste.dll"));
Type T(string name) => game.GetType(name, true)!;
Type everest = T("Celeste.Mod.Everest"), loader = T("Celeste.Mod.Everest+Loader"), metadata = T("Celeste.Mod.EverestModuleMetadata"), context = T("Celeste.Mod.EverestModuleAssemblyContext");
void Set(Type type, string name, object value) {
    if (type.GetProperty(name, all) is { } p) p.GetSetMethod(true)!.Invoke(null, [value]); else type.GetField(name, all)!.SetValue(null, value);
}
Directory.CreateDirectory(output);
var thrown = new Dictionary<string, int>();
AppDomain.CurrentDomain.FirstChanceException += (_, e) => { string what = e.Exception.GetType().Name + ": " + e.Exception.Message.Split('\n')[0]; lock (thrown) thrown[what] = thrown.GetValueOrDefault(what) + 1; };
Set(everest, "PathGame", dir); Set(loader, "PathMods", args[1]); Set(loader, "PathCache", output);
Activator.CreateInstance(T("Celeste.Mod.Core.CoreModule"));
object deserializer = T("Celeste.Mod.YamlHelper").GetField("Deserializer", all)!.GetValue(null)!;
MethodInfo read = deserializer.GetType().GetMethods().First(m => m.Name == "Deserialize" && m.IsGenericMethod && m.GetParameters() is [{ ParameterType.Name: "String" }]).MakeGenericMethod(metadata.MakeArrayType());
object? Get(object o, string name) => metadata.GetProperty(name, all)?.GetValue(o) ?? metadata.GetField(name, all)?.GetValue(o);
IEnumerable<string> Needs(object meta) => new[] { "Dependencies", "OptionalDependencies" }.SelectMany(n => ((System.Collections.IEnumerable) Get(meta, n)!).Cast<object>().Select(d => (string) Get(d, "Name")!));
var waiting = new List<object>();
foreach (string zip in Directory.GetFiles(args[1], "*.zip").Order(StringComparer.Ordinal)) {
    using ZipArchive archive = ZipFile.OpenRead(zip);
    ZipArchiveEntry? yaml = archive.Entries.FirstOrDefault(e => e.FullName is "everest.yaml" or "everest.yml" or "metadata.yaml");
    if (yaml == null) { Console.WriteLine("no everest.yaml in " + zip); continue; }
    using StreamReader text = new(yaml.Open());
    foreach (object meta in (Array) read.Invoke(deserializer, [text.ReadToEnd()])!) {
        metadata.GetProperty("PathArchive", all)!.SetValue(meta, zip); metadata.GetMethod("PostParse", all)!.Invoke(meta, null);
        waiting.Add(meta);
    }
}
int failed = 0; double total = 0;
while (waiting.Count > 0) {
    var names = waiting.Select(m => (string) Get(m, "Name")!).ToHashSet();
    object meta = waiting.FirstOrDefault(m => !Needs(m).Any(n => names.Contains(n) && n != (string) Get(m, "Name")!)) ?? waiting[0];
    waiting.Remove(meta);
    object own = context.GetConstructor(all, [metadata])!.Invoke([meta]);
    metadata.GetProperty("AssemblyContext", all)?.SetValue(meta, own); metadata.GetField("AssemblyContext", all)?.SetValue(meta, own);
    if (Get(meta, "DLL") is not string { Length: > 0 } dll) continue;
    long start = Stopwatch.GetTimestamp();
    try { if (context.GetMethod("LoadAssemblyFromModPath", all)!.Invoke(own, [dll, null]) == null) throw new Exception("nothing"); }
    catch (Exception e) { failed++; Console.WriteLine($"FAILED {Get(meta, "Name")}: {(e.InnerException ?? e).ToString()[..Math.Min(700, (e.InnerException ?? e).ToString().Length)]}"); }
    double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds; total += ms;
    Console.WriteLine($"{ms,7:0} ms  {Get(meta, "Name")}");
}
foreach (var (what, times) in thrown.OrderByDescending(t => t.Value).Take(8)) Console.WriteLine($"{times} times {what}");
Console.WriteLine($"{total / 1000:0.0} s, {failed} failed, pauses {GC.GetTotalPauseDuration().TotalSeconds:0.0} s, compiled {System.Runtime.JitInfo.GetCompilationTime().TotalSeconds:0.0} s");
return failed == 0 ? 0 : 1;
