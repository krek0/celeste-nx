using System.Runtime.InteropServices;
using Celeste.Mod;
using Mono.Cecil.Cil;
using Monocle;
using MonoMod.Cil;

namespace CelesteNX;

/// <summary>
/// Leaving or restarting a room looks for each of its objects in the list of all objects, with a virtual call
/// to Equals on every object before the right one. Compare the references first: the result is the same.
/// Several mods modify this method. This change comes after theirs, so they find the instructions they expect.
/// </summary>
internal static class EntityRemoval {
    private static bool loaded;

    /// <summary>Call it when all mods are loaded.</summary>
    public static void Load() {
        if (loaded) return;
        loaded = true;
        IL.Monocle.EntityList.UpdateLists += Replace;
        IL.Monocle.EntityList.Add_Entity += ReplaceAdd;
    }

    public static void Unload() {
        if (loaded) { IL.Monocle.EntityList.UpdateLists -= Replace; IL.Monocle.EntityList.Add_Entity -= ReplaceAdd; }
        loaded = false;
    }

    private static void Replace(ILContext il) {
        var c = new ILCursor(il);
        if (!c.TryGotoNext(i => i.MatchCallvirt<List<Entity>>("Remove"))) {
            Logger.Warn("CelesteNX", "No removal found in EntityList.UpdateLists, left as it is");
            return;
        }
        c.Next!.OpCode = OpCodes.Call;
        c.Next.Operand = il.Import(typeof(EntityRemoval).GetMethod(nameof(Remove), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!);
        // Between two objects, a large room that starts again can show the next picture of its curtain.
        c.Index = 0;
        while (c.TryGotoNext(MoveType.After, i => i.MatchCallvirt<Entity>("Added") || i.MatchCallvirt<Entity>("Awake") || i.MatchCallvirt<Entity>("Removed")))
            c.Emit(OpCodes.Call, typeof(RoomRestart).GetMethod(nameof(RoomRestart.Between))!);
    }

    private static void ReplaceAdd(ILContext il) => new ILCursor(il).Emit(OpCodes.Call, typeof(RoomRestart).GetMethod(nameof(RoomRestart.Between))!);

    private static bool Remove(List<Entity> list, Entity entity) {
        Span<Entity> items = CollectionsMarshal.AsSpan(list);
        for (int i = 0; i < items.Length; i++) {
            if (!ReferenceEquals(items[i], entity)) continue;
            list.RemoveAt(i);
            return true;
        }
        return list.Remove(entity);
    }
}
