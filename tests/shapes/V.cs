// Mods change the inside of the methods of the game (IL hooks): they look for an instruction, and name the variables by their number.
// A method that this port changes keeps the variables of the original at their numbers, new ones come after, and it still makes the same calls in the same order.
// Only those that the mods of the given folders change: IL.Celeste.X.Method += ..., or new ILHook(typeof(X).GetMethod("Method"), ...).
// v original.dll ours.dll folders
using System.IO.Compression; using Mono.Cecil; using Mono.Cecil.Cil;

static string Name(MethodReference m) => m.DeclaringType.FullName + "::" + m.Name + "(" + string.Join(",", m.Parameters.Select(p => p.ParameterType.Name)) + ")";
static IEnumerable<TypeDefinition> Types(IEnumerable<TypeDefinition> types) => types.SelectMany(t => Types(t.NestedTypes).Prepend(t));
static Dictionary<string, MethodDefinition> Read(string file) {
    var all = new Dictionary<string, MethodDefinition>();
    foreach (var m in Types(ModuleDefinition.ReadModule(file).Types).SelectMany(t => t.Methods)) if (m.HasBody) all[m.FullName] = m;
    return all;
}
// The compiler numbers what it writes.
static string Written(string name) => name.Contains('<') ? System.Text.RegularExpressions.Regex.Replace(name, @"(<>9|b|DisplayClass|DisplayStruct|d)__\d+(_\d+)?", "$1__") : name;
// What a hook can look for: calls, fields and constants.
static List<string> Marks(MethodDefinition m) => m.Body.Instructions.Where(i => i.Operand is MemberReference or string || i.OpCode.Code is Code.Ldc_R4 or Code.Ldc_R8 or Code.Ret)
    .Select(i => i.Operand switch { MethodReference r => "call " + Written(Name(r)), FieldReference f => "field " + Written(f.FullName), TypeReference t => "type " + t.FullName, null => i.OpCode.Name, var o => o.ToString()! }).ToList();
static bool Within(List<string> few, List<string> many, out string? missing) {
    int at = 0; missing = null;
    foreach (string one in few) { int found = many.IndexOf(one, at); if (found < 0) { missing = one; return false; } at = found + 1; }
    return true;
}


// "Celeste.Level::Update" to the mods that change it
var hooked = new Dictionary<string, SortedSet<string>>(); int libraries = 0; var read = new HashSet<string>();
void Hooked(string method, string mod) { if (!hooked.TryGetValue(method, out var mods)) hooked[method] = mods = []; mods.Add(mod); }
foreach (string file in args.Skip(2).SelectMany(f => Directory.GetFiles(f, "*.zip"))) {
    using var zip = ZipFile.OpenRead(file); string mod = Path.GetFileNameWithoutExtension(file);
    // The program of the mod and those next to it. Some mods come with others that nobody loads.
    var about = zip.Entries.FirstOrDefault(e => e.FullName is "everest.yaml" or "everest.yml"); if (about == null) continue;
    string[] folders = new StreamReader(about.Open()).ReadToEnd().Split('\n').Select(l => l.Trim(' ', '-', '\r')).Where(l => l.StartsWith("DLL:")).Select(l => (Path.GetDirectoryName(l[4..].Split(" #")[0].Trim(' ', '"', '\'').Replace('\\', '/')) ?? "")).ToArray();
    foreach (var entry in zip.Entries.Where(e => e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !e.Name.StartsWith("MMHOOK") && folders.Contains(Path.GetDirectoryName(e.FullName) ?? "", StringComparer.OrdinalIgnoreCase))) {
        if (!read.Add($"{entry.Name} {entry.Crc32}")) continue;
        var data = new MemoryStream(); using (var from = entry.Open()) from.CopyTo(data); data.Position = 0;
        ModuleDefinition module; try { module = ModuleDefinition.ReadModule(data); } catch (BadImageFormatException) { continue; }
        libraries++;
        foreach (var one in module.GetMemberReferences()) if (one.Name.StartsWith("add_") && one.DeclaringType.FullName is var type && type.StartsWith("IL.")) Hooked(type[3..] + "::" + one.Name[4..], mod);
        foreach (var body in Types(module.Types).SelectMany(t => t.Methods).Where(m => m.HasBody).Select(m => m.Body.Instructions)) {
            var made = body.Where(i => i.OpCode.Code == Code.Newobj && i.Operand is MethodReference { DeclaringType.Name: "Hook" or "ILHook" }).ToList();
            if (made.All(i => ((MethodReference) i.Operand).DeclaringType.Name == "ILHook") && made.Count > 0) {
                foreach (string type in body.Select(i => i.Operand).OfType<TypeReference>().Select(t => t.FullName).Where(n => n.StartsWith("Celeste.") || n.StartsWith("Monocle.")).Distinct())
                    foreach (string text in body.Select(i => i.Operand).OfType<string>().Distinct()) Hooked(type + "::" + text, mod);
            } else foreach (var one in made.Where(i => ((MethodReference) i.Operand).DeclaringType.Name == "ILHook")) {
                // Both kinds in one method: the last name before, and the last type before that name.
                var named = one; while (named != null && named.OpCode.Code != Code.Ldstr) named = named.Previous;
                var typed = named; while (typed != null && typed.OpCode.Code != Code.Ldtoken) typed = typed.Previous;
                if (typed?.Operand is TypeReference type) Hooked(type.FullName + "::" + (string) named!.Operand, mod);
            }
        }
    }
}
// The names of the hooks have the types of the arguments when there are several methods, and "ctor" for ".ctor".
string? By(MethodDefinition m) {
    string type = m.DeclaringType.FullName, name = m.Name.TrimStart('.'); var mods = new SortedSet<string>();
    foreach (string way in new[] { name, m.Name, "orig_" + name, name.StartsWith("orig_") ? name[5..] : name, name + "_" + string.Join("_", m.Parameters.Select(p => p.ParameterType.Name)) }.Distinct())
        if (hooked.TryGetValue(type + "::" + way, out var some)) mods.UnionWith(some);
    return mods.Count == 0 ? null : string.Join(", ", mods);
}

// Not used when Everest has the events that replace it, and it has them.
string[] known = ["Microsoft.Xna.Framework.Graphics.Texture2D Monocle.VirtualTexture::get_Texture_Safe(), changed by CollabUtils2"];
var before = Read(args[0]); var after = Read(args[1]);
int same = 0, kept = 0, wrong = 0, free = 0;
foreach (var (name, one) in before.OrderBy(p => p.Key, StringComparer.Ordinal)) {
    // Not what Everest itself is made of, nor what the compiler writes: mods change the game.
    if (one.DeclaringType.FullName.StartsWith("Celeste.Mod.") || name.Contains('<') && one.DeclaringType.Name.Contains("<>c") || one.DeclaringType.Name.Contains("<PrivateImplementationDetails>")) continue;
    string? why = null;
    if (!after.TryGetValue(name, out var two)) why = "gone";
    else {
        string[] a = one.Body.Variables.Select(v => v.VariableType.FullName).ToArray(), b = two.Body.Variables.Select(v => v.VariableType.FullName).ToArray();
        List<string> x = Marks(one), y = Marks(two);
        if (a.SequenceEqual(b) && x.SequenceEqual(y)) { same++; continue; }
        if (a.Length > b.Length || !a.SequenceEqual(b.Take(a.Length))) why = $"variables [{string.Join(" ", a.Select(v => v.Split('.')[^1]))}] then [{string.Join(" ", b.Select(v => v.Split('.')[^1]))}]";
        else if (!Within(x, y, out string? missing)) why = "no longer has, in this order: " + missing;
    }
    if (why == null) { kept++; if (Environment.GetEnvironmentVariable("ALL") != null && By(one) is { } those) Console.WriteLine($"more  {name}, changed by {those}"); continue; }
    if (By(one) is not { } mods) { free++; if (Environment.GetEnvironmentVariable("ALL") != null) Console.WriteLine($"free  {name} : {why}"); continue; }
    if (known.Contains($"{name}, changed by {mods}")) { free++; continue; }
    wrong++; Console.WriteLine($"WRONG {name}, changed by {mods} : {why}");
}
Console.WriteLine($"{same} methods as they were, {kept} with something more, {free} different where no mod looks; {libraries} libraries change {hooked.Count} methods, {wrong} wrong");
return wrong != 0 || same < 1000 || hooked.Count < 10 ? 1 : 0;
