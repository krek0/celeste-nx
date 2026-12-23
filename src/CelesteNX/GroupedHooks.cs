using System.Diagnostics;
using System.Reflection;
using Celeste.Mod;
using MonoMod.RuntimeDetour;

namespace CelesteNX;

/// <summary>
/// Extended Variant Mode adds all its hooks at once when a level first needs them.
/// Compile the hooked methods together, on several cores, as Everest does while mods load.
/// </summary>
internal static class GroupedHooks {
    private static Hook? hook;

    public static void Load() {
        EverestModule? module = Everest.Modules.FirstOrDefault(m => m.GetType().FullName == "ExtendedVariants.Module.ExtendedVariantsModule");
        MethodInfo? method = module?.GetType().GetMethod("hookStuffRightNow", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, Type.EmptyTypes);
        if (method != null) hook = new Hook(method, (Action<Action<object>, object>) Together);
    }

    public static void Unload() { hook?.Dispose(); hook = null; }

    private static void Together(Action<object> orig, object self) {
        long start = Stopwatch.GetTimestamp();
        DetourManager.DeferUpdates(LoadGroup.OfGame);
        try { orig(self); }
        finally {
            TimeSpan hooked = Stopwatch.GetElapsedTime(start);
            IReadOnlyList<Exception> errors = DetourManager.ApplyDeferredUpdates(Math.Clamp(Environment.ProcessorCount, 1, 3), out int methods);
            foreach (Exception error in errors) {
                Logger.Error("CelesteNX", "A hook of Extended Variant Mode could not be applied");
                Logger.LogDetailed(error);
            }
            Logger.Info("CelesteNX", $"Extended Variant Mode hooks: {hooked.TotalMilliseconds:0} ms, then {methods} methods in {(Stopwatch.GetElapsedTime(start) - hooked).TotalMilliseconds:0} ms");
        }
    }
}
