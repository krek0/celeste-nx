using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Celeste;
using Celeste.Mod;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;

namespace CelesteNX;

/// <summary>
/// Each decal takes the number at the end of its name away with a regular expression, again each time its room starts, and a room can have a
/// thousand. The same name always gives the same answer: it is remembered.
/// </summary>
internal static class DecalNames {
    private static readonly ConcurrentDictionary<string, string> known = new(StringComparer.Ordinal);
    private static ILHook? hook;

    public static void Load() {
        if (hook != null) return;
        if (typeof(Decal).GetMethod("orig_ctor") is not { } method) { Logger.Warn("CelesteNX", "No name found in Decal, left as it is"); return; }
        hook = new ILHook(method, il => {
            var c = new ILCursor(il);
            if (!c.TryGotoNext(i => i.MatchLdstr("\\d+$"), i => true, i => i.MatchCall<Regex>(nameof(Regex.Replace)))) {
                Logger.Warn("CelesteNX", "No number taken away in Decal, left as it is");
                return;
            }
            c.Index += 2;
            c.Next!.OpCode = OpCodes.Call;
            c.Next.Operand = il.Import(typeof(DecalNames).GetMethod(nameof(Replace))!);
        });
    }

    public static void Unload() { hook?.Dispose(); hook = null; }

    public static string Replace(string name, string pattern, string replacement) {
        if (known.TryGetValue(name, out string? result)) return result;
        return known[name] = Regex.Replace(name, pattern, replacement);
    }
}
