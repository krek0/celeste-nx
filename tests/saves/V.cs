// The files of the mods as Everest writes them on a PC, and as ours does, which leaves alone those that already hold the same:
// the same names and bytes after every save, and nothing written when nothing changed.
using System.Reflection;
using System.Runtime.Loader;
using Celeste.Mod;

if (args.Length < 2) return 1;
var folders = new[] { "plain", "ours" }; var plays = new Func<int, int, int>[2]; var random = new Random(4);
for (int i = 0; i < 2; i++) {
    string folder = Path.GetFullPath(args[i]);
    Environment.SetEnvironmentVariable("EVEREST_SAVEPATH", Path.GetFullPath(folders[i]));   // read once by each game
    var world = new AssemblyLoadContext(folder);
    world.Resolving += (w, name) => File.Exists(Path.Combine(folder, name.Name + ".dll")) ? w.LoadFromAssemblyPath(Path.Combine(folder, name.Name + ".dll")) : null;
    plays[i] = world.LoadFromAssemblyPath(typeof(Play).Assembly.Location).GetType("Play")!.GetMethod("Save")!.CreateDelegate<Func<int, int, int>>();
    plays[i](0, 0);
}
Dictionary<string, (string Bytes, DateTime At)> Look(string folder) => Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(p => Path.GetRelativePath(folder, p), p => (Convert.ToHexString(File.ReadAllBytes(p)), File.GetLastWriteTimeUtc(p)));
int saves = 0, wrong = 0, written = 0, left = 0; var before = Look("ours");
for (int round = 0; round < 400; round++) {
    int what = random.Next(4) == 0 ? 0 : random.Next(1, 1 << 12), seed = random.Next(6);
    for (int i = 0; i < 2; i++) plays[i](what, seed);
    // Somebody else changed a file, by as many letters or not
    if (random.Next(8) == 0) { string one = Directory.GetFiles("ours", "*", SearchOption.AllDirectories).OrderBy(p => p).First(); byte[] data = File.ReadAllBytes(one); if (data.Length > 0) data[^1] ^= 1; File.WriteAllBytes(one, random.Next(2) == 0 ? data : [.. data, 7]); before = Look("ours"); continue; }
    var plain = Look("plain"); var ours = Look("ours"); saves++;
    if (!plain.Keys.Order().SequenceEqual(ours.Keys.Order()) || plain.Any(f => ours[f.Key].Bytes != f.Value.Bytes)) { if (wrong++ < 5) Console.WriteLine($"WRONG: files differ after save {round}: {string.Join(", ", plain.Keys.Union(ours.Keys).Where(k => !plain.ContainsKey(k) || !ours.ContainsKey(k) || plain[k].Bytes != ours[k].Bytes))}"); }
    foreach (var (name, file) in ours) if (before.TryGetValue(name, out var was) && was.Bytes == file.Bytes) { if (was.At != file.At) wrong++; left++; } else written++;
    before = ours;
}
Console.WriteLine($"saves: {saves}, {written} files written, {left} left alone, {wrong} wrong");
return wrong != 0 || written < 200 || left < 200 ? 1 : 0;

public static class Play {
    public class Choices : EverestModuleSettings { public int Number { get; set; } public string Text { get; set; } = "a"; public bool Yes { get; set; } }
    public class Raw : EverestModuleBinarySettings { public int Number; public override void Read(BinaryReader reader) => Number = reader.ReadInt32(); public override void Write(BinaryWriter writer) { for (int i = 0; i < Number * 900; i++) writer.Write(Number + i); } }
    public class Kept : EverestModuleSaveData { public List<int> Numbers { get; set; } = []; }
    public class Now : EverestModuleSession { public string Room { get; set; } = "a"; }
    public abstract class Mod : EverestModule { public override void Load() { } public override void Unload() { } public override Type SaveDataType => typeof(Kept); public override Type SessionType => typeof(Now); }
    public class First : Mod { public override Type SettingsType => typeof(Choices); }
    public class Second : Mod { public override Type SettingsType => typeof(Raw); }
    static readonly Mod[] mods = [new First { Metadata = new EverestModuleMetadata { Name = "First" } }, new Second { Metadata = new EverestModuleMetadata { Name = "Second" } }];
    // Two bits of "what" for each file: as it was, another content, or none
    public static int Save(int what, int seed) {
        for (int i = 0; i < 2; i++, what >>= 6) {
            Mod mod = mods[i];
            typeof(EverestModule).GetField("ForceSaveDataFlush", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(mod, 1000);
            mod._Settings ??= i == 0 ? new Choices() : new Raw(); mod._SaveData ??= new Kept(); mod._Session ??= new Now();
            if ((what & 1) != 0) { if (mod._Settings is Choices c) { c.Number = seed; c.Text = new string('b', seed * 7); } else ((Raw) mod._Settings).Number = seed; }
            if ((what & 4) != 0) ((Kept) mod._SaveData).Numbers = Enumerable.Range(seed, seed * 40).ToList();
            if ((what & 16) != 0) ((Now) mod._Session).Room = "room " + seed;
            mod.SaveSettings();
            mod.WriteSaveData(1, (what & 12) == 8 ? null : mod.SerializeSaveData(1));
            mod.WriteSession(1, (what & 48) == 32 ? null : mod.SerializeSession(1));
        }
        return 0;
    }
}
