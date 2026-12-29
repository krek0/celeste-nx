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
/// At every update the player is tested against every trigger (up to 1700) and every PlayerCollider (up to 1700),
/// and nearly all are far away. Uses a 2D Uniform Spatial Grid in Compressed Sparse Row format (Teschner et al.,
/// VMV 2003; Ericson, Real-Time Collision Detection, 2004) to reduce O(N) per-frame scans to O(1) cell lookups
/// while preserving exact list order and multi-round re-evaluation when a callback moves the player.
/// Turned off as soon as a mod that is not known to be fine with it changes collision methods.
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

    private const byte MovedMark = 0x40;
    private static int moveStamp;
    private static readonly Dictionary<Type, bool> overridesUpdateCache = [];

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
        On.Celeste.Platform.MoveStaticMovers += OnMoveStaticMovers;
        Look();
        hook = new ILHook(update, Replace);
    }

    public static void Unload() {
        if (hook == null) return;
        On.Celeste.Platform.MoveStaticMovers -= OnMoveStaticMovers;
        DetourManager.DetourApplied -= Detoured;
        DetourManager.DetourUndone -= Detoured;
        DetourManager.ILHookApplied -= Changed;
        DetourManager.ILHookUndone -= Changed;
        hook.Dispose(); hook = null; stale = false; colliders = null; watched.Clear(); round.Clear(); check = null; skipColliders = false;
        enabled = false; skipFar?.SetValue(null, false); skipFarRound?.SetValue(null, false);
        Forget();
    }

    /// <summary>Log spatial grid stats and drop references to entities of a finished scene.</summary>
    public static void Forget() {
        if (trigQueries > 100 || pcQueries > 100) {
            Logger.Info("CelesteNX",
                $"SpatialGrid broadphase: triggers {trigChecked}/{trigTotal} ({trigQueries} q, st={triggerGrid.StaticCount}, dyn={triggerGrid.DynamicCount}); " +
                $"playerColliders {pcChecked}/{pcTotal} ({pcQueries} q, st={pcGrid.StaticCount}, dyn={pcGrid.DynamicCount})");
        }
        trigQueries = trigTotal = trigChecked = 0;
        pcQueries = pcTotal = pcChecked = 0;
        triggerGrid.Clear();
        pcGrid.Clear();
        activeTriggered.Clear();
        lastTrigReturned.Clear();
        near.Clear(); places.Clear(); whole = null; rounds = 0;
        nearPC.Clear(); pcPlaces.Clear(); pcWhole = null; pcRounds = 0;
    }

    private static void OnMoveStaticMovers(On.Celeste.Platform.orig_MoveStaticMovers orig, Platform self, Vector2 amount) {
        if ((amount.X != 0f || amount.Y != 0f) && !(self is CassetteBlock && amount.X == 0f && MathF.Abs(amount.Y) <= 2f)) {
            List<StaticMover> movers = StaticMovers(self);
            if (movers != null) {
                ReadOnlySpan<StaticMover> span = CollectionsMarshal.AsSpan(movers);
                for (int i = 0; i < span.Length; i++) {
                    if (span[i]?.Entity is { } ent) {
                        ref byte m = ref Marks(ent);
                        if ((m & MovedMark) == 0) {
                            m |= MovedMark;
                            moveStamp++;
                        }
                    }
                }
            }
        }
        orig(self, amount);
    }

    private static bool OverridesUpdate(Type type) {
        if (overridesUpdateCache.TryGetValue(type, out bool ov)) return ov;
        try {
            ov = type.GetMethod(nameof(Entity.Update), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, [])?.DeclaringType != typeof(Entity);
        } catch (AmbiguousMatchException) {
            ov = true;
        }
        return overridesUpdateCache[type] = ov;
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

    // ---------------- 2D Uniform Spatial Grid (Compressed Sparse Row) ----------------
    // Teschner et al. (VMV 2003), Ericson (Real-Time Collision Detection, 2004).
    private sealed class Grid2D {
        internal const int CellShift = 7; // 128x128 px cells
        internal const int MaxCellsPerItem = 32;
        private const int MaxQueryCells = 16;
        private const int MaxGridCells = 16384;

        public object? Source;
        public int Version = -1, MoveStamp = -1;
        public int StaticCount, DynamicCount;
        public int[] DynamicIdx = [];

        private int minCx, minCy, widthC, heightC, cellCount;
        private int[] offsets = [];
        private int[] cellEntries = [];
        private int[] cellCounts = [];
        // Scratch storage during Rebuild (bounds of static items)
        private int[] staticIdx = [];
        private int[] sCx0 = [], sCy0 = [], sCx1 = [], sCy1 = [];

        public void Clear() {
            Source = null;
            Version = MoveStamp = -1;
            StaticCount = DynamicCount = cellCount = 0;
        }

        public void BeginBuild(object source, int ver, int mStamp, int capacity) {
            Source = source;
            Version = ver;
            MoveStamp = mStamp;
            StaticCount = 0;
            DynamicCount = 0;
            cellCount = 0;
            if (staticIdx.Length < capacity) {
                int cap = Math.Max(capacity, 128);
                staticIdx = new int[cap];
                DynamicIdx = new int[cap];
                sCx0 = new int[cap]; sCy0 = new int[cap];
                sCx1 = new int[cap]; sCy1 = new int[cap];
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddDynamic(int idx) => DynamicIdx[DynamicCount++] = idx;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryAddStatic(int idx, float x0, float y0, float x1, float y1) {
            if (!float.IsFinite(x0) || !float.IsFinite(y0) || !float.IsFinite(x1) || !float.IsFinite(y1)
                || x1 < x0 || y1 < y0
                || MathF.Abs(x0) > 1e7f || MathF.Abs(y0) > 1e7f || MathF.Abs(x1) > 1e7f || MathF.Abs(y1) > 1e7f) {
                DynamicIdx[DynamicCount++] = idx;
                return false;
            }
            int cx0 = (int) MathF.Floor(x0) >> CellShift;
            int cy0 = (int) MathF.Floor(y0) >> CellShift;
            int cx1 = (int) MathF.Floor(x1) >> CellShift;
            int cy1 = (int) MathF.Floor(y1) >> CellShift;
            int span = (cx1 - cx0 + 1) * (cy1 - cy0 + 1);
            if (span <= 0 || span > MaxCellsPerItem) {
                DynamicIdx[DynamicCount++] = idx;
                return false;
            }
            int k = StaticCount++;
            staticIdx[k] = idx;
            sCx0[k] = cx0; sCy0[k] = cy0;
            sCx1[k] = cx1; sCy1[k] = cy1;
            return true;
        }

        public void FinishBuild() {
            if (StaticCount == 0) { cellCount = 0; return; }
            int gMinX = int.MaxValue, gMinY = int.MaxValue, gMaxX = int.MinValue, gMaxY = int.MinValue;
            for (int k = 0; k < StaticCount; k++) {
                if (sCx0[k] < gMinX) gMinX = sCx0[k];
                if (sCy0[k] < gMinY) gMinY = sCy0[k];
                if (sCx1[k] > gMaxX) gMaxX = sCx1[k];
                if (sCy1[k] > gMaxY) gMaxY = sCy1[k];
            }
            long wC = (long) gMaxX - gMinX + 1;
            long hC = (long) gMaxY - gMinY + 1;
            if (wC <= 0 || hC <= 0 || wC * hC > MaxGridCells) {
                // Degenerate sparse coordinates: merge static into dynamic preserving ascending order.
                for (int k = 0; k < StaticCount; k++) DynamicIdx[DynamicCount++] = staticIdx[k];
                Array.Sort(DynamicIdx, 0, DynamicCount);
                StaticCount = 0;
                cellCount = 0;
                return;
            }
            minCx = gMinX; minCy = gMinY;
            widthC = (int) wC; heightC = (int) hC;
            cellCount = widthC * heightC;
            if (offsets.Length < cellCount + 1) {
                offsets = new int[cellCount + 1];
                cellCounts = new int[cellCount];
            } else {
                Array.Clear(cellCounts, 0, cellCount);
            }
            int totalEntries = 0;
            for (int k = 0; k < StaticCount; k++) {
                int cx0 = sCx0[k] - minCx, cy0 = sCy0[k] - minCy;
                int cx1 = sCx1[k] - minCx, cy1 = sCy1[k] - minCy;
                for (int cy = cy0; cy <= cy1; cy++) {
                    int row = cy * widthC;
                    for (int cx = cx0; cx <= cx1; cx++) {
                        cellCounts[row + cx]++;
                        totalEntries++;
                    }
                }
            }
            int acc = 0;
            for (int c = 0; c < cellCount; c++) {
                offsets[c] = acc;
                acc += cellCounts[c];
                cellCounts[c] = offsets[c];
            }
            offsets[cellCount] = acc;
            if (cellEntries.Length < totalEntries)
                cellEntries = new int[Math.Max(totalEntries, 256)];
            for (int k = 0; k < StaticCount; k++) {
                int idx = staticIdx[k];
                int cx0 = sCx0[k] - minCx, cy0 = sCy0[k] - minCy;
                int cx1 = sCx1[k] - minCx, cy1 = sCy1[k] - minCy;
                for (int cy = cy0; cy <= cy1; cy++) {
                    int row = cy * widthC;
                    for (int cx = cx0; cx <= cx1; cx++)
                        cellEntries[cellCounts[row + cx]++] = idx;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryQueryStatic(float x0, float y0, float x1, float y1, Span<int> buf, out ReadOnlySpan<int> result) {
            if (cellCount == 0) { result = default; return true; }
            if (!float.IsFinite(x0) || !float.IsFinite(y0) || !float.IsFinite(x1) || !float.IsFinite(y1)
                || x1 < x0 || y1 < y0
                || MathF.Abs(x0) > 1e7f || MathF.Abs(y0) > 1e7f || MathF.Abs(x1) > 1e7f || MathF.Abs(y1) > 1e7f) {
                result = default;
                return false;
            }
            int cx0 = ((int) MathF.Floor(x0) >> CellShift) - minCx;
            int cy0 = ((int) MathF.Floor(y0) >> CellShift) - minCy;
            int cx1 = ((int) MathF.Floor(x1) >> CellShift) - minCx;
            int cy1 = ((int) MathF.Floor(y1) >> CellShift) - minCy;
            if (cx1 < 0 || cy1 < 0 || cx0 >= widthC || cy0 >= heightC) {
                result = default;
                return true;
            }
            if (cx0 < 0) cx0 = 0;
            if (cy0 < 0) cy0 = 0;
            if (cx1 >= widthC) cx1 = widthC - 1;
            if (cy1 >= heightC) cy1 = heightC - 1;
            // Single-cell fast path: cellEntries slice is already strictly ascending & duplicate-free.
            if (cx0 == cx1 && cy0 == cy1) {
                int cell = cy0 * widthC + cx0;
                int s = offsets[cell], e = offsets[cell + 1];
                result = cellEntries.AsSpan(s, e - s);
                return true;
            }
            if ((cx1 - cx0 + 1) * (cy1 - cy0 + 1) > MaxQueryCells) {
                result = default;
                return false;
            }
            int count = 0;
            for (int cy = cy0; cy <= cy1; cy++) {
                int row = cy * widthC;
                for (int cx = cx0; cx <= cx1; cx++) {
                    int cell = row + cx;
                    int s = offsets[cell], e = offsets[cell + 1];
                    if (count + (e - s) > buf.Length) { result = default; return false; }
                    for (int p = s; p < e; p++) buf[count++] = cellEntries[p];
                }
            }
            for (int i = 1; i < count; i++) {
                int key = buf[i], j = i - 1;
                while (j >= 0 && buf[j] > key) { buf[j + 1] = buf[j]; j--; }
                buf[j + 1] = key;
            }
            int unique = 0;
            for (int i = 0; i < count; i++) {
                int v = buf[i];
                if (unique == 0 || buf[unique - 1] != v) buf[unique++] = v;
            }
            result = buf.Slice(0, unique);
            return true;
        }
    }

    // ---------------- Trigger spatial grid ----------------
    private static readonly Grid2D triggerGrid = new();
    private static readonly List<int> activeTriggered = [];
    private static readonly List<int> lastTrigReturned = [];
    private static long trigQueries, trigTotal, trigChecked;

    private static void RebuildTriggerGrid(List<Entity> triggers, int ver) {
        ReadOnlySpan<Entity> all = CollectionsMarshal.AsSpan(triggers);
        triggerGrid.BeginBuild(triggers, ver, moveStamp, all.Length);
        activeTriggered.Clear();
        lastTrigReturned.Clear();
        for (int i = 0; i < all.Length; i++) {
            Entity t = all[i];
            if (t is Trigger tr && tr.Triggered)
                activeTriggered.Add(i);
            if (t == null || (Marks(t) & MovedMark) != 0 || t.Components.Count != 0 || OverridesUpdate(t.GetType())
                || t.Collider is not { } col || col.GetType() != typeof(Hitbox) || col.Entity != t) {
                triggerGrid.AddDynamic(i);
                continue;
            }
            Hitbox box = Unsafe.As<Hitbox>(col);
            float x = t.Position.X + box.Position.X, y = t.Position.Y + box.Position.Y;
            triggerGrid.TryAddStatic(i, x, y, x + Width(box), y + Height(box));
        }
        triggerGrid.FinishBuild();
    }

    private static void RefreshActiveTriggered(ReadOnlySpan<Entity> all) {
        // Retain still-triggered entries and add any trigger returned on the previous update that became Triggered.
        int w = 0;
        for (int i = 0; i < activeTriggered.Count; i++) {
            int idx = activeTriggered[i];
            if ((uint) idx < (uint) all.Length && all[idx] is Trigger tr && tr.Triggered)
                activeTriggered[w++] = idx;
        }
        activeTriggered.RemoveRange(w, activeTriggered.Count - w);
        for (int i = 0; i < lastTrigReturned.Count; i++) {
            int idx = lastTrigReturned[i];
            if ((uint) idx < (uint) all.Length && all[idx] is Trigger tr && tr.Triggered && !activeTriggered.Contains(idx))
                activeTriggered.Add(idx);
        }
        lastTrigReturned.Clear();
        if (activeTriggered.Count > 1) activeTriggered.Sort();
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

        int ver = EntityListVersion(triggers);
        if (!ReferenceEquals(triggerGrid.Source, triggers) || triggerGrid.Version != ver || triggerGrid.MoveStamp != moveStamp)
            RebuildTriggerGrid(triggers, ver);
        else if (!more)
            RefreshActiveTriggered(all);

        Span<int> cellBuf = stackalloc int[256];
        if (triggerGrid.TryQueryStatic(left, top, right, bottom, cellBuf, out ReadOnlySpan<int> stat)) {
            trigQueries++;
            trigTotal += all.Length;
            ReadOnlySpan<int> dyn = triggerGrid.DynamicIdx.AsSpan(0, triggerGrid.DynamicCount);
            ReadOnlySpan<int> act = CollectionsMarshal.AsSpan(activeTriggered);
            // 3-way ascending merge of stat, dyn, act starting at >= from
            int si = 0, di = 0, ai = 0;
            if (from > 0) {
                while (si < stat.Length && stat[si] < from) si++;
                while (di < dyn.Length && dyn[di] < from) di++;
                while (ai < act.Length && act[ai] < from) ai++;
            }
            int lastIdx = -1;
            while (si < stat.Length || di < dyn.Length || ai < act.Length) {
                int sV = si < stat.Length ? stat[si] : int.MaxValue;
                int dV = di < dyn.Length ? dyn[di] : int.MaxValue;
                int aV = ai < act.Length ? act[ai] : int.MaxValue;
                int idx;
                if (sV <= dV && sV <= aV) { idx = sV; si++; }
                else if (dV <= aV) { idx = dV; di++; }
                else { idx = aV; ai++; }
                if (idx == lastIdx) continue;
                lastIdx = idx;
                trigChecked++;
                Entity trigger = all[idx];
                if (trigger != null && trigger.Collider is { } other && other.GetType() == typeof(Hitbox) && other.Entity == trigger && !Unsafe.As<Trigger>(trigger).Triggered) {
                    Hitbox box = Unsafe.As<Hitbox>(other);
                    float x = trigger.Position.X + box.Position.X, y = trigger.Position.Y + box.Position.Y;
                    if (!(right > x && left < x + Width(box) && bottom > y && top < y + Height(box))) continue;
                }
                if (done != null && done.Contains(trigger)) continue;
                near.Add(trigger); places.Add(idx); lastTrigReturned.Add(idx);
            }
            return near;
        }

        // Fallback linear scan if query spanned too many cells
        float sum = 0;
        int step = native ? Eight : Group;
        for (int start = from; start < all.Length; start += step) {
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
                near.Add(trigger); places.Add(start + i); lastTrigReturned.Add(start + i);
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

    // ---------------- PlayerCollider spatial grid ----------------
    // The player is also tested against everything that can hurt or bounce, up to 1700 in the largest rooms, through what each mod adds to that test.
    // Most of these are turned off or far away: the answer is no, and none of the mods below does anything with it.
    private static MethodInfo? check;
    private static bool fineColliders, skipColliders;
    private static readonly List<FieldInfo> listening = [];

    private static readonly Grid2D pcGrid = new();
    private static readonly List<Component> nearPC = [];
    private static readonly List<int> pcPlaces = [];
    private static List<Component>? pcWhole;
    private static int pcCursor, pcMovedAt, pcRounds;
    private static (Vector2 At, Collider? Collider, Vector2 Offset, float Width, float Height) pcSeenPlayer;
    private static long pcQueries, pcTotal, pcChecked;

    // Tier-2 verified-static PlayerColliders (e.g. CustomSpinner): quick once-per-frame position+collider check
    private static Entity[] pcVerEnt = [];
    private static PlayerCollider[] pcVerComp = [];
    private static Collider[] pcVerCol = [];
    private static float[] pcVerX = [], pcVerY = [];
    private static int pcVerCount;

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
                case "SkinModHelperPlus": break; // Only sets OverrideTracked around orig(self, player) for particles spawned on collide.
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

    private static bool UsualColliderLoop(ExceptionHandler loop, Instruction checkCall) {
        HashSet<Instruction> visited = [];
        bool sawCheck = false;
        for (Instruction? i = loop.TryStart; i != null && i != loop.TryEnd; i = i.Next) {
            if (!visited.Add(i)) break;
            if (i == checkCall) { sawCheck = true; continue; }
            switch (i.OpCode.Code) {
                case Code.Nop: case Code.Br: case Code.Br_S: case Code.Brtrue: case Code.Brtrue_S: case Code.Brfalse: case Code.Brfalse_S:
                case Code.Leave: case Code.Leave_S: case Code.Castclass:
                case Code.Ldarg_0: case Code.Ldarg: case Code.Ldarg_S:
                case Code.Ldloc_0: case Code.Ldloc_1: case Code.Ldloc_2: case Code.Ldloc_3: case Code.Ldloc: case Code.Ldloc_S: case Code.Ldloca: case Code.Ldloca_S:
                case Code.Stloc_0: case Code.Stloc_1: case Code.Stloc_2: case Code.Stloc_3: case Code.Stloc: case Code.Stloc_S:
                    continue;
                case Code.Call: case Code.Callvirt:
                    if (i.Operand is MethodReference { Name: "get_Current" or "MoveNext" or "get_Dead" or "set_Collider" }) continue;
                    return false;
                default:
                    return false;
            }
        }
        return sawCheck;
    }

    private static void ReplaceColliders(ILContext il) {
        if (check == null) return;
        var c = new ILCursor(il);
        if (!c.TryGotoNext(MoveType.After, i => i.MatchCallvirt<Tracker>("GetComponents") && i.Operand is GenericInstanceMethod g && g.GenericArguments[0].FullName == typeof(PlayerCollider).FullName)) {
            Logger.Warn("CelesteNX", "No loop on player colliders found in Player.Update, left as it is");
            return;
        }
        int list = c.Index;
        Instruction? start = c.Prev;
        while (start != null && !start.MatchLdarg(0)) start = start.Previous;
        if (start?.Next is not { } scene || !scene.MatchCall<Entity>("get_Scene") || scene.Next is not { } tracker || !tracker.MatchCallvirt<Scene>("get_Tracker") || tracker.Next != c.Prev) start = null;
        // component.Check(this), and on to the next one if not. Anything else in there needs each answer.
        if (!c.TryGotoNext(i => i.MatchCallvirt<PlayerCollider>(nameof(PlayerCollider.Check))) || c.Prev is not { } self || !self.MatchLdarg(0) || self.Previous?.MatchCastclass<PlayerCollider>() != true
            || c.Next!.Next is not { } no || !no.MatchBrfalse(out ILLabel? next) || next == null) {
            Logger.Info("CelesteNX", "The loop on player colliders is not the one of the game: each one is tested");
            return;
        }
        Instruction checkCall = c.Next;
        ExceptionHandler? loop = il.Body.ExceptionHandlers.FirstOrDefault(h => h.HandlerType == ExceptionHandlerType.Finally && h.HandlerEnd != null
            && il.Instrs.IndexOf(h.TryStart) >= list && il.Instrs.IndexOf(h.TryStart) <= c.Index && il.Instrs.IndexOf(h.TryEnd) > c.Index);
        bool usual = start != null && loop != null && UsualColliderLoop(loop, checkCall);
        MethodReference Mine(string name) => il.Import(typeof(TriggerCheck).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!);
        c.Goto(self, MoveType.Before);
        ILLabel test = il.DefineLabel(self);
        c.Emit(OpCodes.Dup); c.Emit(OpCodes.Ldarg_0); c.Emit(OpCodes.Call, Mine(usual ? nameof(MissesTracked) : nameof(Misses))); c.Emit(OpCodes.Brfalse, test);
        c.Emit(OpCodes.Pop); c.Emit(OpCodes.Br, next);
        if (!usual) {
            c.Index = list;
            c.Emit(OpCodes.Call, Mine(nameof(Colliders)));
            return;
        }
        Instruction end = loop!.HandlerEnd;
        c.Goto(end, MoveType.AfterLabel);
        c.Emit(OpCodes.Ldarg_0);
        if (loop.HandlerEnd == end) loop.HandlerEnd = c.Prev;
        c.Emit(OpCodes.Call, Mine(nameof(AgainColliders))); c.Emit(OpCodes.Brtrue, il.DefineLabel(start!));
        c.Index = list;
        c.Emit(OpCodes.Ldarg_0); c.Emit(OpCodes.Call, Mine(nameof(NearColliders)));
    }

    private static bool TryColliderBounds(Entity entity, Collider col, out float x0, out float y0, out float x1, out float y1) {
        if (col.GetType() == typeof(Hitbox)) {
            Hitbox box = Unsafe.As<Hitbox>(col);
            x0 = entity.Position.X + box.Position.X;
            y0 = entity.Position.Y + box.Position.Y;
            x1 = x0 + Width(box);
            y1 = y0 + Height(box);
            return true;
        }
        if (enabledRound && col.GetType() == typeof(Circle)) {
            Circle circle = Unsafe.As<Circle>(col);
            float r = circle.Radius + 0.25f;
            if (r <= 0f) { x0 = y0 = x1 = y1 = 0f; return false; }
            float cx = entity.Position.X + circle.Position.X, cy = entity.Position.Y + circle.Position.Y;
            x0 = cx - r; y0 = cy - r; x1 = cx + r; y1 = cy + r;
            return true;
        }
        if (enabledRound && col.GetType() == typeof(ColliderList)) {
            Collider[]? parts = Unsafe.As<ColliderList>(col).colliders;
            if (parts == null || parts.Length == 0) { x0 = y0 = x1 = y1 = 0f; return false; }
            x0 = y0 = float.PositiveInfinity;
            x1 = y1 = float.NegativeInfinity;
            for (int i = 0; i < parts.Length; i++) {
                Collider p = parts[i];
                if (p == null || !TryColliderBounds(entity, p, out float px0, out float py0, out float px1, out float py1))
                    return false;
                if (px0 < x0) x0 = px0;
                if (py0 < y0) y0 = py0;
                if (px1 > x1) x1 = px1;
                if (py1 > y1) y1 = py1;
            }
            return x1 >= x0 && y1 >= y0;
        }
        x0 = y0 = x1 = y1 = 0f;
        return false;
    }

    private static void RebuildColliderGrid(List<Component> all, int ver) {
        ReadOnlySpan<Component> span = CollectionsMarshal.AsSpan(all);
        pcGrid.BeginBuild(all, ver, moveStamp, span.Length);
        if (pcVerEnt.Length < span.Length) {
            int cap = Math.Max(span.Length, 128);
            pcVerEnt = new Entity[cap];
            pcVerComp = new PlayerCollider[cap];
            pcVerCol = new Collider[cap];
            pcVerX = new float[cap];
            pcVerY = new float[cap];
        }
        pcVerCount = 0;
        for (int i = 0; i < span.Length; i++) {
            if (span[i] is not PlayerCollider pc || pc.GetType() != typeof(PlayerCollider) || pc.Entity is not { } entity
                || (Marks(entity) & MovedMark) != 0 || pc.FeatherCollider != null) {
                pcGrid.AddDynamic(i);
                continue;
            }
            Collider? col = pc.Collider ?? entity.Collider;
            if (col == null || (pc.Collider == null && col.Entity != entity) || !TryColliderBounds(entity, col, out float x0, out float y0, out float x1, out float y1)) {
                pcGrid.AddDynamic(i);
                continue;
            }
            bool isSpike = entity.GetType() == typeof(Spikes);
            if (isSpike) {
                // Pad by +-4 px so 2-px CassetteBlock ShiftSize shifts stay strictly inside indexed cells.
                pcGrid.TryAddStatic(i, x0 - 4f, y0 - 4f, x1 + 4f, y1 + 4f);
                continue;
            }
            bool added = pcGrid.TryAddStatic(i, x0, y0, x1, y1);
            if (added) {
                // Tier-2 verified-static (e.g. CustomSpinner or externally moved entities): verified with a cheap O(k) float check per frame.
                int k = pcVerCount++;
                pcVerEnt[k] = entity;
                pcVerComp[k] = pc;
                pcVerCol[k] = col;
                pcVerX[k] = entity.Position.X;
                pcVerY[k] = entity.Position.Y;
            }
        }
        pcGrid.FinishBuild();
    }

    private static bool VerifyTier2Colliders() {
        bool moved = false;
        for (int k = 0; k < pcVerCount; k++) {
            Entity e = pcVerEnt[k];
            PlayerCollider pc = pcVerComp[k];
            Collider? col = pc.Collider ?? e.Collider;
            if (e.Position.X != pcVerX[k] || e.Position.Y != pcVerY[k] || !ReferenceEquals(col, pcVerCol[k]) || pc.FeatherCollider != null) {
                Marks(e) |= MovedMark;
                moved = true;
            }
        }
        if (moved) moveStamp++;
        return moved;
    }

    private static List<Component> NearColliders(List<Component> all, Player player) {
        int from = 0;
        bool more = pcRounds > 0;
        if (more) from = pcMovedAt + 1;
        else {
            pcWhole = null;
            skipColliders = enabled && fineColliders;
            foreach (FieldInfo field in listening) if (field.GetValue(null) is not false) skipColliders = false;
            colliders = null; untilNext = int.MaxValue;
            if (!skipColliders || all.Count < Minimum) return all;
        }
        pcSeenPlayer = See(player);
        if (player.Collider is not { } mine || mine.GetType() != typeof(Hitbox) || mine.Entity != player) {
            if (!more) return Colliders(all);
            pcCursor = 0; pcMovedAt = -1;
            nearPC.Clear(); pcPlaces.Clear();
            for (int i = from; i < all.Count; i++) { nearPC.Add(all[i]); pcPlaces.Add(i); }
            return nearPC;
        }
        pcWhole = all; pcCursor = 0; pcMovedAt = -1;
        float left = player.Position.X + mine.Position.X, top = player.Position.Y + mine.Position.Y,
            right = left + pcSeenPlayer.Width, bottom = top + pcSeenPlayer.Height;
        ReadOnlySpan<Component> span = CollectionsMarshal.AsSpan(all);
        HashSet<Component>? done = null;
        if (from > 0) done = new HashSet<Component>(nearPC, ReferenceEqualityComparer.Instance);
        nearPC.Clear(); pcPlaces.Clear();

        int ver = ComponentListVersion(all);
        if (!ReferenceEquals(pcGrid.Source, all) || pcGrid.Version != ver || pcGrid.MoveStamp != moveStamp)
            RebuildColliderGrid(all, ver);
        else if (!more && pcVerCount > 0 && VerifyTier2Colliders())
            RebuildColliderGrid(all, ver);

        Span<int> cellBuf = stackalloc int[256];
        if (pcGrid.TryQueryStatic(left, top, right, bottom, cellBuf, out ReadOnlySpan<int> stat)) {
            pcQueries++;
            pcTotal += span.Length;
            ReadOnlySpan<int> dyn = pcGrid.DynamicIdx.AsSpan(0, pcGrid.DynamicCount);
            int si = 0, di = 0;
            if (from > 0) {
                while (si < stat.Length && stat[si] < from) si++;
                while (di < dyn.Length && dyn[di] < from) di++;
            }
            while (si < stat.Length || di < dyn.Length) {
                int sV = si < stat.Length ? stat[si] : int.MaxValue;
                int dV = di < dyn.Length ? dyn[di] : int.MaxValue;
                int idx;
                if (sV < dV) { idx = sV; si++; }
                else { idx = dV; di++; }
                pcChecked++;
                Component comp = span[idx];
                if (comp is PlayerCollider pc && MissesWithBounds(pc, player, left, top, right, bottom))
                    continue;
                if (done != null && done.Contains(comp)) continue;
                nearPC.Add(comp); pcPlaces.Add(idx);
            }
            return nearPC;
        }
        // Fallback if query overflowed cell buffer
        pcWhole = null; pcRounds = 0;
        return Colliders(all);
    }

    private static bool MissesTracked(PlayerCollider one, Player player) {
        if (pcWhole != null) {
            if (pcMovedAt < 0 && pcCursor > 0 && See(player) != pcSeenPlayer) pcMovedAt = pcPlaces[pcCursor - 1];
            pcCursor++;
            // Already filtered in NearColliders when player hadn't moved; still re-check in case a previous callback moved player or toggled Collidable.
            return Misses(one, player);
        }
        return Misses(one, player);
    }

    private static bool AgainColliders(Player player) {
        if (pcWhole == null) return false;
        if (pcMovedAt < 0 && pcCursor > 0 && See(player) != pcSeenPlayer) pcMovedAt = pcPlaces[pcCursor - 1];
        if (pcMovedAt >= 0 && ++pcRounds < 8 && player.Scene != null && !player.Dead) return true;
        pcWhole = null; pcRounds = 0;
        nearPC.Clear(); pcPlaces.Clear();
        return false;
    }

    /// <summary>Before each loop (fallback path and unit-test entry point).</summary>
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool MissesWithBounds(PlayerCollider one, Player player, float left, float top, float right, float bottom) {
        if (!skipColliders || one.Entity is not { } entity) return false;
        if (!entity.Collidable) return true;
        if (one.FeatherCollider != null || (one.Collider ?? entity.Collider) is not { } other) return false;
        if (one.Collider == null && other.Entity != entity) return false;
        if (other.GetType() != typeof(ColliderList)) return PartMisses(entity, other, left, top, right, bottom);
        if (Unsafe.As<ColliderList>(other).colliders is not { } parts) return false;
        foreach (Collider part in parts) if (part == null || !PartMisses(entity, part, left, top, right, bottom)) return false;
        return true;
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
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")] private static extern ref int EntityListVersion(List<Entity> list);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")] private static extern ref int ComponentListVersion(List<Component> list);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_marks")] private static extern ref byte Marks(Entity entity);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "staticMovers")] private static extern ref List<StaticMover> StaticMovers(Platform platform);
}
