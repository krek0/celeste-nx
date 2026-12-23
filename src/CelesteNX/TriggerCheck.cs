using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Celeste;
using Celeste.Mod;
using Microsoft.Xna.Framework;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Monocle;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;

namespace CelesteNX;

/// <summary>
/// At every update the player is tested against every trigger of the room, up to 1700 in the largest ones, and nearly all are far away.
/// Two plain rectangles that do not overlap never collide: answer that directly, and leave everything else to the usual methods.
/// Turned off as soon as a mod that is not known to be fine with it changes one of those methods.
/// </summary>
internal static unsafe class TriggerCheck {
    // See Nearby in Everest, and host/ahead.c.
    private static nint askColliders, askParts;
    private static bool native;
    // They only add their own kinds of colliders, or ignore some collisions.
    private static readonly HashSet<string> Known = ["VivHelper", "SorbetHelper", "EeveeHelper"];
    private static readonly HashSet<MethodBase> watched = [], round = [];
    private static ILHook? hook;
    private static bool enabled;
    private static readonly FieldInfo? skipFar =
        typeof(Collide).GetField("SkipFar", BindingFlags.Static | BindingFlags.NonPublic);
    // Same for circles and lists of colliders: they have methods of their own.
    private static readonly FieldInfo? skipFarRound = skipFar == null ? null
        : typeof(Collide).GetField("SkipFarRound", BindingFlags.Static | BindingFlags.NonPublic);
    /// <summary>Kept so that the reads are not optimized away.</summary>
    private static float seen;

    /// <summary>Call it when all mods are loaded.</summary>
    public static void Load() {
        if (hook != null) return;
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        MethodInfo? update = typeof(Player).GetMethod("orig_Update", all);
        Type? nearby = typeof(Player).Assembly.GetType("Celeste.Mod.Helpers.Nearby");
        native = nearby?.GetField("Native", all)?.GetValue(null) is true;
        askColliders = nearby?.GetField("Colliders", all)?.GetValue(null) as nint? ?? 0;
        askParts = nearby?.GetField("Parts", all)?.GetValue(null) as nint? ?? 0;
        native &= askColliders != 0 && askParts != 0;
        MethodInfo?[] methods = [
            typeof(Entity).GetMethod(nameof(Entity.CollideCheck), all, [typeof(Entity)]),
            typeof(Collide).GetMethod(nameof(Collide.Check), all, [typeof(Entity), typeof(Entity)]),
            typeof(Collider).GetMethod(nameof(Collider.Collide), all, [typeof(Entity)]),
            typeof(Collider).GetMethod(nameof(Collider.Collide), all, [typeof(Collider)]),
            typeof(Hitbox).GetMethod(nameof(Hitbox.Collide), all, [typeof(Hitbox)]),
            typeof(Hitbox).GetMethod(nameof(Hitbox.Intersects), all, [typeof(Hitbox)])
        ];
        if (update == null || methods.Contains(null)) {
            Logger.Warn("CelesteNX", "Collision methods not found, triggers left as they are");
            return;
        }
        foreach (MethodInfo? method in methods) watched.Add(method!);
        methods = [
            typeof(Hitbox).GetMethod(nameof(Hitbox.Collide), all, [typeof(ColliderList)]),
            typeof(Hitbox).GetMethod(nameof(Hitbox.Collide), all, [typeof(Circle)]),
            typeof(ColliderList).GetMethod(nameof(ColliderList.Collide), all, [typeof(Hitbox)]),
            typeof(Circle).GetMethod(nameof(Circle.Collide), all, [typeof(Hitbox)]),
            typeof(Collide).GetMethod(nameof(Collide.RectToCircle), all, [typeof(float), typeof(float), typeof(float), typeof(float), typeof(Vector2), typeof(float)])
        ];
        if (!methods.Contains(null)) foreach (MethodInfo? method in methods) round.Add(method!);
        check = typeof(PlayerCollider).GetMethod(nameof(PlayerCollider.Check), all, [typeof(Player)]);
        DetourManager.DetourApplied += Detoured;
        DetourManager.DetourUndone += Detoured;
        DetourManager.ILHookApplied += Changed;
        DetourManager.ILHookUndone += Changed;
        Look();
        hook = new ILHook(update, Replace);
    }

    public static void Unload() {
        if (hook == null) return;
        DetourManager.DetourApplied -= Detoured;
        DetourManager.DetourUndone -= Detoured;
        DetourManager.ILHookApplied -= Changed;
        DetourManager.ILHookUndone -= Changed;
        hook.Dispose(); hook = null; stale = false; colliders = null; watched.Clear(); round.Clear(); check = null; skipColliders = false;
        enabled = false; skipFar?.SetValue(null, false); skipFarRound?.SetValue(null, false);
    }

    // Some mods change these methods only while one of their entities is loaded.
    private static void Detoured(DetourInfo info) { if (watched.Contains(info.Method.Method) || round.Contains(info.Method.Method) || info.Method.Method == check) Look(); }
    private static void Changed(ILHookInfo info) {
        if (watched.Contains(info.Method.Method) || round.Contains(info.Method.Method) || info.Method.Method == check) Look();
        // A later change of the loop comes after this one and was not looked at.
        else if (hook != null && info.Method.Method == hook.Method && info.ManipulatorMethod.Module.Assembly != typeof(TriggerCheck).Assembly) stale = true;
    }

    private static void Look() {
        SortedSet<string> unknown = Strangers(watched), others = Strangers(round);
        bool far = unknown.Count == 0, farRound = far && round.Count > 0 && others.Count == 0;
        if (!enabled || !far)
            Logger.Info("CelesteNX", far ? $"Far triggers are skipped{(skipFar == null ? "" : ", and other far collisions")}" : $"Far triggers are not skipped: {string.Join(", ", unknown)} changes collisions");
        if (skipFarRound != null && far && farRound != enabledRound)
            Logger.Info("CelesteNX", farRound ? "Far circles and lists of colliders are skipped too" : $"Far circles are not skipped: {string.Join(", ", others)} changes collisions");
        enabled = far; enabledRound = farRound;
        // The same shortcut for every other collision between two entities.
        skipFar?.SetValue(null, far); skipFarRound?.SetValue(null, farRound);
        LookAtColliders();
    }
    private static bool enabledRound;

    private static SortedSet<string> Strangers(HashSet<MethodBase> methods) {
        SortedSet<string> unknown = [];
        foreach (MethodBase method in methods) {
            MethodDetourInfo info = DetourManager.GetDetourInfo(method);
            foreach (DetourInfo detour in info.Detours) if (Unknown(detour.Entry) is { } name) unknown.Add($"{name} ({method.Name})");
            foreach (ILHookInfo change in info.ILHooks) if (Unknown(change.ManipulatorMethod) is { } name) unknown.Add($"{name} ({method.Name})");
        }
        return unknown;
    }

    private static string? Unknown(MethodBase method) {
        string name = method.Module.Assembly.GetName().Name ?? "?";
        return Known.Contains(name) ? null : name;
    }

    private static void Replace(ILContext il) {
        ReplaceTriggers(il);
        ReplaceColliders(il);
    }

    private static void ReplaceTriggers(ILContext il) {
        var c = new ILCursor(il);
        if (!c.TryGotoNext(MoveType.After, i => i.MatchCallvirt<Tracker>("GetEntities") && i.Operand is Mono.Cecil.GenericInstanceMethod g && g.GenericArguments[0].FullName == typeof(Trigger).FullName)) {
            Logger.Warn("CelesteNX", "No trigger loop found in Player.Update, left as it is");
            return;
        }
        int list = c.Index;
        Instruction? start = c.Prev;
        while (start != null && !start.MatchLdarg(0)) start = start.Previous;
        // Scene.Tracker.GetEntities, with nothing else on the stack.
        if (start?.Next is not { } scene || !scene.MatchCall<Entity>("get_Scene") || scene.Next is not { } tracker || !tracker.MatchCallvirt<Scene>("get_Tracker") || tracker.Next != c.Prev) start = null;
        if (!c.TryGotoNext(i => i.MatchCastclass<Trigger>()) || !c.TryGotoNext(i => i.MatchCall<Entity>(nameof(Entity.CollideCheck)) || i.MatchCallvirt<Entity>(nameof(Entity.CollideCheck))) || c.Next!.Operand is Mono.Cecil.GenericInstanceMethod) {
            Logger.Warn("CelesteNX", "No trigger test found in Player.Update, left as it is");
            return;
        }
        Instruction test = c.Next;
        ExceptionHandler? loop = il.Body.ExceptionHandlers.FirstOrDefault(h => h.HandlerType == ExceptionHandlerType.Finally && h.HandlerEnd != null
            && il.Instrs.IndexOf(h.TryStart) >= list && il.Instrs.IndexOf(h.TryStart) <= c.Index && il.Instrs.IndexOf(h.TryEnd) > c.Index);
        // A far trigger that was not touched before must go through nothing but the test. What happens to the others does not matter.
        bool usual = start != null && loop != null;
        busy.Clear();
        if (usual && Strange(loop!, test) is { } strange) {
            Logger.Info("CelesteNX", $"The trigger loop does more than in the game, {strange}: the player is tested against each trigger");
            usual = false;
        }
        MethodReference Mine(string name) => il.Import(typeof(TriggerCheck).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!);
        test.OpCode = OpCodes.Call; test.Operand = Mine(nameof(Touches));
        if (!usual) {
            c.Index = list;
            c.Emit(OpCodes.Call, Mine(nameof(Ahead)));
            return;
        }
        // The jumps out of the loop go through the new test.
        Instruction end = loop!.HandlerEnd;
        c.Goto(end, MoveType.AfterLabel);
        c.Emit(OpCodes.Ldarg_0);
        if (loop.HandlerEnd == end) loop.HandlerEnd = c.Prev;
        c.Emit(OpCodes.Call, Mine(nameof(Again))); c.Emit(OpCodes.Brtrue, il.DefineLabel(start!));
        c.Index = list;
        c.Emit(OpCodes.Ldarg_0); c.Emit(OpCodes.Call, Mine(nameof(Near)));
    }

    // Follow the loop as it goes for a trigger that is far away: null if there is nothing in it but the test.
    private static string? Strange(ExceptionHandler loop, Instruction test) {
        HashSet<Instruction> seen = [];
        bool tested = false;
        Instruction? quiet = null;
        for (Instruction? i = loop.TryStart, before = null; ; (before, i) = (i, Next(i, before))) {
            if (i == null || i == loop.TryEnd) return "it ends in an unknown way";
            if (!seen.Add(i)) return tested ? null : "the test was not found on the way";
            if (i == test) { tested = true; continue; }
            switch (i.OpCode.Code) {
                case Code.Nop: case Code.Br: case Code.Br_S: case Code.Castclass: case Code.Ldarg_0: case Code.Ldarg: case Code.Ldarg_S:
                case Code.Ldloc_0: case Code.Ldloc_1: case Code.Ldloc_2: case Code.Ldloc_3: case Code.Ldloc: case Code.Ldloc_S: case Code.Ldloca: case Code.Ldloca_S:
                case Code.Stloc_0: case Code.Stloc_1: case Code.Stloc_2: case Code.Stloc_3: case Code.Stloc: case Code.Stloc_S:
                    continue;
                case Code.Brtrue: case Code.Brtrue_S: case Code.Brfalse: case Code.Brfalse_S:
                    if (Answer(before) == null) return $"it depends on {before}";
                    continue;
                case Code.Ldfld: case Code.Call: case Code.Callvirt:
                    if (Answer(i) != null || i.Operand is MethodReference { Name: "get_Current" }) continue;
                    return Describe(i);
                default:
                    // MonoMod loads a mod's delegate with two numbers and a call, then calls it.
                    if (!i.MatchLdcI4(out _) || i.Next is not { } hash || !hash.MatchLdcI4(out _) || hash.Next is not { } get || Added(get) is not { } added) return $"{i}";
                    if (!tested || get.Next is not { } call || Busy(added) is not { } field) return $"{added.Method.DeclaringType?.FullName}.{added.Method.Name}";
                    busy.Add((added.Target!, field));
                    seen.Add(hash); seen.Add(get);
                    quiet = i = call;
                    continue;
            }
        }

        // What these give for a far trigger, while there are more of them.
        bool? Answer(Instruction? i) => i == test || i != null && i == quiet ? false : i?.Operand is MemberReference { Name: var name }
            ? name is "Triggered" or "get_Triggered" ? false : name == "MoveNext" ? true : null : null;
        Instruction? Next(Instruction? i, Instruction? before) => i!.OpCode.Code switch {
            Code.Br or Code.Br_S => Target(i),
            Code.Brtrue or Code.Brtrue_S => Answer(before) == true ? Target(i) : i.Next,
            Code.Brfalse or Code.Brfalse_S => Answer(before) == false ? Target(i) : i.Next,
            _ => i.Next
        };
        Instruction? Target(Instruction i) => i.Operand is ILLabel label ? label.Target : i.Operand as Instruction;
    }

    private static string Describe(Instruction call) => Added(call) is { } added ? $"{added.Method.DeclaringType?.FullName}.{added.Method.Name}" : $"{call.Operand}";

    // The delegate that a mod put here.
    private static Delegate? Added(Instruction call) {
        try {
            if (call.Operand is GenericInstanceMethod { Name: "GetValueTUnsafe" } && call.Previous?.Previous is { } first
                && first.MatchLdcI4(out int index) && call.Previous.MatchLdcI4(out int hash))
                return typeof(MonoMod.Utils.DynamicReferenceManager).GetMethod("GetValueTUnsafe", BindingFlags.Static | BindingFlags.NonPublic, [typeof(int), typeof(int)])
                    ?.MakeGenericMethod(typeof(Delegate)).Invoke(null, [index, hash]) as Delegate;
        } catch (Exception e) { Logger.Verbose("CelesteNX", $"{e}"); }
        return null;
    }

    // EmHelper gives the result of the test back as it is, unless the room has a Walkeline that sets off triggers too: a field of the mod says so.
    private static FieldInfo? Busy(Delegate added) => added.Target is EverestModule module && module.GetType().Assembly.GetName().Name == "EmHelper"
        && added.Method.Name.Contains("Walkeline_triggerupdate") && module.GetType().GetField("LevelHasTriggerHappyWalkeline") is { } field && field.FieldType == typeof(bool) ? field : null;
    private static readonly List<(object Module, FieldInfo Field)> busy = [];
    private static bool EachMatters() {
        foreach (var (module, field) in busy) if (field.GetValue(module) is not false) return true;
        return false;
    }

    private const int Minimum = 100, Group = 32, Eight = 8;

    // More triggers than the processor cache holds: ask for several of them at once, so that it waits once.
    private static List<Entity> Ahead(List<Entity> triggers) {
        if (!enabled || triggers.Count < Minimum) return triggers;
        ReadOnlySpan<Entity> all = CollectionsMarshal.AsSpan(triggers);
        float sum = 0;
        for (int start = 0; start < all.Length; start += Group) {
            ReadOnlySpan<Entity> group = all.Slice(start, Math.Min(Group, all.Length - start));
            foreach (Entity trigger in group) sum += trigger.Position.X;
            foreach (Entity trigger in group) if (trigger.Collider is { } collider) sum += collider.Position.X;
        }
        seen = sum;
        return triggers;
    }

    private static readonly List<Entity> near = [];
    private static readonly List<int> places = [];
    private static List<Entity>? whole;
    private static int cursor, movedAt;
    private static (Vector2 At, Collider? Collider, Vector2 Offset, float Width, float Height) seenPlayer;

    private static (Vector2, Collider?, Vector2, float, float) See(Player player) => player.Collider is { } c && c.GetType() == typeof(Hitbox)
        ? (player.Position, c, c.Position, Width(Unsafe.As<Hitbox>(c)), Height(Unsafe.As<Hitbox>(c))) : (player.Position, player.Collider, default, 0, 0);

    // The loop has nothing to do for a trigger that is far away and was not touched before: give it the others only, in the same order.
    // A trigger may move the player, and the next ones then see the new place: Again starts a second round for them.
    private static List<Entity> Near(List<Entity> triggers, Player player) {
        int from = 0;
        bool more = rounds > 0;
        if (more) from = movedAt + 1;
        else {
            whole = null;
            if (stale) {
                // From the next update on.
                Refresh();
                return triggers;
            }
            if (!enabled || triggers.Count < Minimum || EachMatters()) return triggers;
        }
        seenPlayer = See(player);
        if (player.Collider is not { } mine || mine.GetType() != typeof(Hitbox) || mine.Entity != player) {
            if (!more) return triggers;
            // It was moved and changed: the usual test for the rest.
            seenPlayer = See(player); cursor = 0; movedAt = -1;
            near.Clear(); places.Clear();
            for (int i = from; i < triggers.Count; i++) { near.Add(triggers[i]); places.Add(i); }
            return near;
        }
        whole = triggers; cursor = 0; movedAt = -1;
        // Same sums, in the same order, as Hitbox.Intersects.
        float left = player.Position.X + mine.Position.X, top = player.Position.Y + mine.Position.Y,
            right = left + seenPlayer.Width, bottom = top + seenPlayer.Height;
        ReadOnlySpan<Entity> all = CollectionsMarshal.AsSpan(triggers);
        HashSet<Entity>? done = null;
        if (from > 0) done = new HashSet<Entity>(near, ReferenceEqualityComparer.Instance);
        near.Clear(); places.Clear();
        float sum = 0;
        int step = native ? Eight : Group;
        for (int start = from; start < all.Length; start += step) {
            // More triggers than the processor cache holds: ask for several of them at once, so that it waits once.
            ReadOnlySpan<Entity> group = all.Slice(start, Math.Min(step, all.Length - start));
            if (native) {
                fixed (nint* first = &Unsafe.As<Entity, nint>(ref MemoryMarshal.GetReference(all))) ((delegate* unmanaged[Cdecl, SuppressGCTransition]<nint*, int, int, void>) askColliders)(first, all.Length, start);
            } else {
                foreach (Entity trigger in group) sum += trigger.Position.X;
                foreach (Entity trigger in group) if (trigger.Collider is { } collider) sum += collider.Position.X;
            }
            for (int i = 0; i < group.Length; i++) {
                Entity trigger = group[i];
                if (trigger.Collider is { } other && other.GetType() == typeof(Hitbox) && other.Entity == trigger && !Unsafe.As<Trigger>(trigger).Triggered) {
                    Hitbox box = Unsafe.As<Hitbox>(other);
                    float x = trigger.Position.X + box.Position.X, y = trigger.Position.Y + box.Position.Y;
                    if (!(right > x && left < x + Width(box) && bottom > y && top < y + Height(box))) continue;
                }
                if (done != null && done.Contains(trigger)) continue;
                near.Add(trigger); places.Add(start + i);
            }
        }
        seen = sum;
        return near;
    }

    private static bool Touches(Entity player, Entity trigger) {
        if (whole != null) {
            if (movedAt < 0 && cursor > 0 && See((Player) player) != seenPlayer) movedAt = places[cursor - 1];
            cursor++;
        } else if (enabled && player.Collider is { } mine && trigger.Collider is { } other && mine.GetType() == typeof(Hitbox) && other.GetType() == typeof(Hitbox)
            && mine.Entity == player && other.Entity == trigger) {
            // Same sums, in the same order, as Hitbox.Intersects.
            Hitbox a = Unsafe.As<Hitbox>(mine), b = Unsafe.As<Hitbox>(other);
            float left = player.Position.X + a.Position.X, top = player.Position.Y + a.Position.Y, x = trigger.Position.X + b.Position.X, y = trigger.Position.Y + b.Position.Y;
            if (!(left + Width(a) > x && left < x + Width(b) && top + Height(a) > y && top < y + Height(b))) return false;
        }
        return player.CollideCheck(trigger);
    }

    /// <summary>After the loop: whether to go through it again.</summary>
    private static bool Again(Player player) {
        if (whole == null) return false;
        if (movedAt < 0 && cursor > 0 && See(player) != seenPlayer) movedAt = places[cursor - 1];
        if (movedAt >= 0 && ++rounds < 8 && player.Scene != null) return true;
        whole = null; rounds = 0;
        near.Clear(); places.Clear();
        return false;
    }
    private static int rounds;
    private static bool stale;

    /// <summary>Some mods change the loop when a level loads: come after them again. It takes 0.4 s, so better before the first picture.</summary>
    public static void Refresh() {
        if (!stale || hook == null) return;
        stale = false;
        hook.Undo(); hook.Apply();
    }

    // The player is also tested against everything that can hurt or bounce, up to 1000 in the largest rooms, through what each mod adds to that test.
    // Most of these are turned off or far away: the answer is no, and none of the mods below does anything with it.
    private static MethodInfo? check;
    private static bool fineColliders, skipColliders;
    private static readonly List<FieldInfo> listening = [];

    private static void LookAtColliders() {
        if (check == null) return;
        bool before = fineColliders;
        listening.Clear();
        SortedSet<string> unknown = [];
        MethodDetourInfo info = DetourManager.GetDetourInfo(check);
        foreach (DetourInfo detour in info.Detours) {
            MethodBase method = detour.Entry;
            switch (method.Module.Assembly.GetName().Name) {
                case "IsaMods": break; // Only says no while going back in time.
                case "vitmod" when method.DeclaringType?.GetField("hasOnEntityCollide", BindingFlags.Static | BindingFlags.NonPublic) is { } field && field.FieldType == typeof(bool):
                    listening.Add(field); // Notes the answers while this is true.
                    break;
                case var name: unknown.Add(name ?? "?"); break;
            }
        }
        foreach (ILHookInfo change in info.ILHooks) unknown.Add(change.ManipulatorMethod.Module.Assembly.GetName().Name ?? "?");
        fineColliders = unknown.Count == 0;
        if (hook == null || fineColliders != before)
            Logger.Info("CelesteNX", fineColliders ? "Far or disabled player colliders are skipped" : $"Player colliders are all tested: {string.Join(", ", unknown)} changes the test");
    }

    private static void ReplaceColliders(ILContext il) {
        if (check == null) return;
        var c = new ILCursor(il);
        if (!c.TryGotoNext(MoveType.After, i => i.MatchCallvirt<Tracker>("GetComponents") && i.Operand is GenericInstanceMethod g && g.GenericArguments[0].FullName == typeof(PlayerCollider).FullName)) {
            Logger.Warn("CelesteNX", "No loop on player colliders found in Player.Update, left as it is");
            return;
        }
        int list = c.Index;
        // component.Check(this), and on to the next one if not. Anything else in there needs each answer.
        if (!c.TryGotoNext(i => i.MatchCallvirt<PlayerCollider>(nameof(PlayerCollider.Check))) || c.Prev is not { } self || !self.MatchLdarg(0) || self.Previous?.MatchCastclass<PlayerCollider>() != true
            || c.Next!.Next is not { } no || !no.MatchBrfalse(out ILLabel? next) || next == null) {
            Logger.Info("CelesteNX", "The loop on player colliders is not the one of the game: each one is tested");
            return;
        }
        MethodReference Mine(string name) => il.Import(typeof(TriggerCheck).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!);
        c.Goto(self, MoveType.Before);
        ILLabel test = il.DefineLabel(self);
        c.Emit(OpCodes.Dup); c.Emit(OpCodes.Ldarg_0); c.Emit(OpCodes.Call, Mine(nameof(Misses))); c.Emit(OpCodes.Brfalse, test);
        c.Emit(OpCodes.Pop); c.Emit(OpCodes.Br, next);
        c.Index = list;
        c.Emit(OpCodes.Call, Mine(nameof(Colliders)));
    }

    /// <summary>Before each loop.</summary>
    private static List<Component> Colliders(List<Component> all) {
        skipColliders = enabled && fineColliders;
        foreach (FieldInfo field in listening) if (field.GetValue(null) is not false) skipColliders = false;
        colliders = null; untilNext = int.MaxValue;
        if (skipColliders && all.Count >= Minimum) {
            colliders = all; ahead = 0; untilNext = Few;
            ReadColliders();
            // Stay one group ahead.
            if (!native) ReadColliders();
        }
        return all;
    }

    // Same as Ahead, but the loop is the one of the game: read the next few each time it is through with as many.
    private const int Few = 16;
    private static List<Component>? colliders;
    private static int ahead, untilNext = int.MaxValue;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReadColliders() {
        ReadOnlySpan<Component> all = CollectionsMarshal.AsSpan(colliders);
        if (ahead >= all.Length) { colliders = null; untilNext = int.MaxValue; return; }
        if (native) {
            untilNext = Eight;
            fixed (nint* first = &Unsafe.As<Component, nint>(ref MemoryMarshal.GetReference(all))) ((delegate* unmanaged[Cdecl, SuppressGCTransition]<nint*, int, int, void>) askParts)(first, all.Length, ahead);
            ahead += Eight;
            return;
        }
        untilNext = Few;
        ReadOnlySpan<Component> group = all.Slice(ahead, Math.Min(Few, all.Length - ahead));
        ahead += group.Length;
        float sum = 0;
        foreach (Component one in group) if (one?.Entity != null) sum++;
        foreach (Component one in group) if (one?.Entity is { } entity) sum += entity.Position.X;
        foreach (Component one in group)
            if (one?.Entity is { Collidable: true } entity && one.GetType() == typeof(PlayerCollider) && (Unsafe.As<PlayerCollider>(one).Collider ?? entity.Collider) is { } collider) sum += collider.Position.X;
        seen = sum;
    }

    /// <summary>Whether PlayerCollider.Check is sure to say no.</summary>
    private static bool Misses(PlayerCollider one, Player player) {
        if (--untilNext == 0) ReadColliders();
        if (!skipColliders || one.Entity is not { } entity) return false;
        if (!entity.Collidable) return true;
        if (one.FeatherCollider != null || (one.Collider ?? entity.Collider) is not { } other || player.Collider is not { } mine || mine.GetType() != typeof(Hitbox) || mine.Entity != player) return false;
        // Its own collider takes the place of that of the entity during the test.
        if (one.Collider == null && other.Entity != entity) return false;
        Hitbox box = Unsafe.As<Hitbox>(mine);
        float left = player.Position.X + box.Position.X, top = player.Position.Y + box.Position.Y, right = left + Width(box), bottom = top + Height(box);
        if (other.GetType() != typeof(ColliderList)) return PartMisses(entity, other, left, top, right, bottom);
        if (Unsafe.As<ColliderList>(other).colliders is not { } parts) return false;
        foreach (Collider part in parts) if (part == null || !PartMisses(entity, part, left, top, right, bottom)) return false;
        return true;
    }

    private static bool PartMisses(Entity entity, Collider other, float left, float top, float right, float bottom) {
        float x = entity.Position.X + other.Position.X, y = entity.Position.Y + other.Position.Y;
        if (other.GetType() == typeof(Hitbox)) {
            // Same sums, in the same order, as Hitbox.Intersects.
            Hitbox box = Unsafe.As<Hitbox>(other);
            return !(right > x && left < x + Width(box) && bottom > y && top < y + Height(box));
        }
        if (!enabledRound || other.GetType() != typeof(Circle)) return false;
        // Clearly outside of the square around the circle. Anything closer gets the usual test.
        float reach = Unsafe.As<Circle>(other).Radius + 0.1f;
        return reach > 0f && (x + reach < left || x - reach > right || y + reach < top || y - reach > bottom);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "width")] private static extern ref float Width(Hitbox hitbox);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "height")] private static extern ref float Height(Hitbox hitbox);
}
