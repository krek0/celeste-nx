using System.Reflection;
using Celeste;
using Celeste.Mod;
using Microsoft.Xna.Framework;
using Monocle;
using MonoMod.RuntimeDetour;

namespace CelesteNX;

/// <summary>
/// Some shortcuts built into the game leave a method out while nothing it depends on has changed.
/// They are only right as long as no mod changes what is inside that method: each is off until this says so.
/// Mods that add something before or after the method are fine: they are still called.
/// </summary>
internal static class Untouched {
    private static readonly Dictionary<MethodBase, FieldInfo> shortcuts = [];

    /// <summary>Call it when all mods are loaded.</summary>
    public static void Load() {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        if (shortcuts.Count > 0) return;
        // An older Everest does not have the field.
        if (typeof(CassetteBlock).GetMethod("UpdateVisualState", all, []) is { } method && typeof(CassetteBlock).GetField("_MaySettle", all) is { } field)
            shortcuts[method] = field;
        if (typeof(TileGrid).GetMethod("RenderAt", all, [typeof(Vector2)]) is { } tiles && typeof(TileGrid).GetField("_MaySkipEmpty", all) is { } empty)
            shortcuts[tiles] = empty;
        if (shortcuts.Count == 0) return;
        DetourManager.ILHookApplied += Changed;
        DetourManager.ILHookUndone += Changed;
        foreach (MethodBase one in shortcuts.Keys) Look(one);
    }

    public static void Unload() {
        if (shortcuts.Count == 0) return;
        DetourManager.ILHookApplied -= Changed;
        DetourManager.ILHookUndone -= Changed;
        foreach (FieldInfo field in shortcuts.Values) field.SetValue(null, false);
        shortcuts.Clear();
    }

    private static void Changed(ILHookInfo info) { if (shortcuts.ContainsKey(info.Method.Method)) Look(info.Method.Method); }

    private static void Look(MethodBase method) {
        string[] mods = [.. DetourManager.GetDetourInfo(method).ILHooks.Select(hook => hook.ManipulatorMethod.Module.Assembly.GetName().Name ?? "?").Distinct()];
        shortcuts[method].SetValue(null, mods.Length == 0);
        Logger.Info("CelesteNX", $"{method.DeclaringType?.Name}.{method.Name} " + (mods.Length == 0 ? "has its shortcut" : $"runs whole: {string.Join(", ", mods)} changes it"));
    }
}
