using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Celeste.Mod;
using MonoMod.RuntimeDetour;
using MonoMod.Utils;

namespace CelesteNX;

/// <summary>
/// The code that the mods added to the game: hooks, delegates written into methods of the game, events of Everest. A first jump or a first dash
/// calls a hundred of them at once, and each one waits for .NET to compile it. All of them are known once the mods are loaded, whatever the
/// mods are and even if nobody played with them yet.
/// </summary>
internal static class HookedMethods {
    // How far to follow the calls that these methods make in their own mod.
    private const int Depth = 2;
    private static readonly OpCode[] one = new OpCode[256], two = new OpCode[256];

    /// <summary>Each method once, those that the game calls itself first.</summary>
    public static IEnumerable<MethodBase> List() {
        foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            if (field.GetValue(null) is OpCode code) (code.Size == 1 ? one : two)[code.Value & 255] = code;
        var known = new HashSet<MethodBase>();
        List<MethodBase> level = Added().Where(m => Useful(m) && known.Add(m)).ToList();
        for (int depth = 0; level.Count > 0; depth++) {
            var next = new List<MethodBase>();
            foreach (MethodBase method in level) {
                yield return method;
                foreach (MethodBase called in Machine(method)) if (Useful(called) && known.Add(called)) { yield return called; next.AddRange(depth < Depth ? Calls(called).Where(c => Useful(c) && known.Add(c)) : []); }
                if (depth < Depth) foreach (MethodBase called in Calls(method)) if (Useful(called) && known.Add(called)) next.Add(called);
            }
            level = next;
        }
    }

    private static IEnumerable<MethodBase> Added() {
        const BindingFlags Hidden = BindingFlags.Static | BindingFlags.NonPublic;
        // The hooks of each method of the game.
        if (typeof(DetourManager).GetField("detourStates", Hidden)?.GetValue(null) is IDictionary states)
            foreach (MethodBase hooked in states.Keys.Cast<MethodBase>().ToArray()) {
                MethodDetourInfo info = DetourManager.GetDetourInfo(hooked);
                var entries = new List<MethodBase>();
                using (info.WithLock()) foreach (DetourInfo detour in info.Detours) entries.Add(detour.Entry);
                foreach (MethodBase entry in entries) yield return entry;
            }
        else Logger.Warn("CelesteNX", "The list of hooks has another name: they are not prepared");
        // The delegates that hooks wrote into its code.
        if (typeof(DynamicReferenceManager).GetField("cells", Hidden)?.GetValue(null) is Array cells) {
            FieldInfo? value = null;
            foreach (object? cell in cells) {
                if (cell?.GetType().Name != "RefCell") continue;
                value ??= cell.GetType().GetField("Value");
                if (value?.GetValue(cell) is Delegate added) foreach (Delegate part in added.GetInvocationList()) yield return part.Method;
            }
        }
        // The events of Everest.
        foreach (Type type in typeof(Everest.Events).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            foreach (FieldInfo field in type.GetFields(Hidden | BindingFlags.Public))
                if (typeof(Delegate).IsAssignableFrom(field.FieldType) && field.GetValue(null) is Delegate handlers)
                    foreach (Delegate part in handlers.GetInvocationList()) yield return part.Method;
    }

    // The game, FNA and .NET are compiled ahead of time.
    private static bool Useful(MethodBase method) => method is not DynamicMethod && !method.IsAbstract && !method.ContainsGenericParameters && !method.IsGenericMethod
        && method.DeclaringType is { IsGenericType: false } type && !type.Assembly.IsDynamic && type.Assembly != typeof(global::Celeste.Celeste).Assembly
        && type.Assembly.IsCollectible == false && (method.MethodImplementationFlags & (MethodImplAttributes.InternalCall | MethodImplAttributes.Runtime)) == 0;

    // A method with "yield" or "await" only makes an object: its code is in that object.
    private static IEnumerable<MethodBase> Machine(MethodBase method) {
        Type? machine = null;
        try { machine = method.GetCustomAttribute<StateMachineAttribute>()?.StateMachineType; } catch (Exception) { }
        if (machine == null || machine.ContainsGenericParameters) yield break;
        foreach (MethodInfo part in machine.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            if (part.Name.EndsWith("MoveNext") || part.Name.EndsWith("IEnumerator.get_Current")) yield return part;
    }

    private static List<MethodBase> Calls(MethodBase method) {
        var calls = new List<MethodBase>();
        try {
            if (method.GetMethodBody()?.GetILAsByteArray() is not { } code) return calls;
            for (int at = 0; at < code.Length; ) {
                OpCode op = code[at] == 0xFE ? two[code[at + 1]] : one[code[at]];
                at += op.Size;
                if (op.OperandType == OperandType.InlineMethod) {
                    try {
                        if (method.Module.ResolveMethod(BitConverter.ToInt32(code, at)) is { } called && called.Module == method.Module) calls.Add(called);
                    } catch (Exception e) when (e is ArgumentException or TypeLoadException or FileNotFoundException or MissingMemberException or BadImageFormatException) { }
                }
                at += op.OperandType switch {
                    OperandType.InlineNone => 0,
                    OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                    OperandType.InlineVar => 2,
                    OperandType.InlineI8 or OperandType.InlineR => 8,
                    OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(code, at),
                    _ => 4
                };
            }
        } catch (Exception e) when (e is TypeLoadException or FileNotFoundException or MissingMemberException or BadImageFormatException or InvalidOperationException or IndexOutOfRangeException) { }
        return calls;
    }
}
