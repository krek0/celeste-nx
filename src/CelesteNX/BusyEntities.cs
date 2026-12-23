using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Celeste;
using Celeste.Mod;
using Mono.Cecil.Cil;
using Monocle;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;

namespace CelesteNX;

/// <summary>
/// Half of the entities of a large room are triggers and decorations with nothing to do in Update, and as many draw nothing,
/// yet the game and some mods go through all of them every time. Go through the others only, in the same order.
/// An entity is left out when neither its type nor the types of its components have a method of their own, and nobody
/// listens to its updates. It is back the next time once a component is added to it or somebody listens to it.
/// The interface is drawn by going through all of them again for the few with its tag: their tags are kept as well.
/// Turned off as soon as a mod changes the empty methods, or changes the loop in a way that is not known to be fine with it.
/// </summary>
internal static class BusyEntities {
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    // vitmod, XaphanHelper and FrostHelper wrap the call for one entity, for example to change the time or the colors during that call only.
    // XaphanHelper changes what a Lookout draws, which has a sprite.
    private static readonly Loop updates = new(0, "update", nameof(Entity.Update), ["Update"], ["vitmod", "XaphanHelper", "FrostTempleHelper"]),
        renders = new(2, "draw", nameof(Entity.Render), ["Render", "RenderOnly", "RenderOnlyFullMatch", "RenderExcept"], ["XaphanHelper", "FrostTempleHelper"]);
    private static bool loaded;
    private static Hook? before, after, tagged;

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")] private static extern ref int Version(List<Entity> list);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "PreUpdate")] private static extern ref Action<Entity>? PreUpdate(Entity entity);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "PostUpdate")] private static extern ref Action<Entity>? PostUpdate(Entity entity);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_marks")] private static extern ref byte Marks(Entity entity);

    /// <summary>Call it when all mods are loaded.</summary>
    public static void Load() {
        if (loaded) return;
        EventInfo? pre = typeof(Entity).GetEvent("PreUpdate"), post = typeof(Entity).GetEvent("PostUpdate");
        if (pre?.AddMethod == null || post?.AddMethod == null || typeof(Entity).GetField("_marks", Any)?.FieldType != typeof(byte)
            || typeof(Entity).GetField("PreUpdate", Any) == null || typeof(Entity).GetField("PostUpdate", Any) == null
            || typeof(Entity).GetProperty("Tag")?.SetMethod == null || !updates.Find() || !renders.Find()) {
            Logger.Warn("CelesteNX", "Update or Render methods not found, all entities are visited as usual");
            return;
        }
        loaded = true;
        Type? nearby = typeof(Entity).Assembly.GetType("Celeste.Mod.Helpers.Nearby");
        var update = nearby?.GetMethod("BeginUpdate", Any, [typeof(List<Entity>)])?.CreateDelegate<Action<List<Entity>>>();
        if (update != null) updates.ReadAhead = (list, _) => update(list);
        renders.ReadAhead = nearby?.GetMethod("BeginRender", Any, [typeof(List<Entity>), typeof(bool)])?.CreateDelegate<Action<List<Entity>, bool>>();
        On.Monocle.ComponentList.Add_Component += Added;
        before = new Hook(pre.AddMethod, Listened);
        after = new Hook(post.AddMethod, Listened);
        tagged = new Hook(typeof(Entity).GetProperty("Tag")!.SetMethod!, Tagged);
        DetourManager.DetourApplied += Detoured;
        DetourManager.DetourUndone += Detoured;
        DetourManager.ILHookApplied += Changed;
        DetourManager.ILHookUndone += Changed;
        updates.Start(); renders.Start();
    }

    public static void Unload() {
        if (!loaded) return;
        loaded = false;
        updates.Stop(); renders.Stop();
        DetourManager.DetourApplied -= Detoured;
        DetourManager.DetourUndone -= Detoured;
        DetourManager.ILHookApplied -= Changed;
        DetourManager.ILHookUndone -= Changed;
        On.Monocle.ComponentList.Add_Component -= Added;
        before?.Dispose(); after?.Dispose(); tagged?.Dispose();
    }

    /// <summary>Do not keep the entities of a scene that is over.</summary>
    public static void Forget() { updates.Forget(); renders.Forget(); }

    private static void Detoured(DetourInfo info) { updates.Changed(info.Method.Method); renders.Changed(info.Method.Method); }
    private static void Changed(ILHookInfo info) { updates.Changed(info.Method.Method); renders.Changed(info.Method.Method); }

    private static void Added(On.Monocle.ComponentList.orig_Add_Component orig, ComponentList self, Component component) {
        updates.Touch(self.Entity); renders.Touch(self.Entity);
        orig(self, component);
    }

    private static void Listened(Action<Entity, Action<Entity>> orig, Entity self, Action<Entity> listener) {
        updates.Touch(self);
        orig(self, listener);
    }

    private static void Tagged(Action<Entity, int> orig, Entity self, int tags) {
        if (self.Tag != tags) renders.TouchTags(self);
        orig(self, tags);
    }

    private static List<Entity> Updated(List<Entity> entities) => updates.Busy(entities, true);
    private static List<Entity> DrawnMost(List<Entity> entities) => renders.Busy(entities, true);
    private static List<Entity> DrawnFew(List<Entity> entities, int tags) => renders.Few(entities, tags);

    private struct Seen { public Entity? Entity; public int Tags; public bool Idle; }

    private sealed class Loop(int shift, string verb, string method, string[] loops, HashSet<string> known) {
        private readonly Dictionary<Type, bool> entityTypes = [], componentTypes = [];
        // Kept in the entity, as the list changes in every update in some rooms: its depth is enough.
        private readonly byte known1 = (byte) (1 << shift), idle1 = (byte) (2 << shift);
        // A loop inside another one must not change the list that the outer one goes through.
        private readonly List<Entity>[] lists = [[], [], [], []];
        private readonly HashSet<MethodBase> bodies = [], empty = [];
        private readonly List<ILHook> hooks = [];
        private List<Entity>? source, busy;
        // The list as it was the last time, and what was found then
        private Seen[] seen = [], other = [];
        private int seenCount;
        // The tags of the busy ones, and those with some tag as they were asked for
        private int[] tags = [];
        private readonly Dictionary<int, List<Entity>> withTags = [];
        // Something changed in these: look at them again, and not at all the others.
        private readonly List<Entity> touched = [];
        private const int Many = 32, Checked = 8;
        private int sourceVersion, next, uses, sorts, total, left, check;
        private bool enabled, changed;
        public Action<List<Entity>, bool>? ReadAhead;

        public bool Find() {
            bodies.Clear(); empty.Clear();
            foreach (MethodInfo? body in loops.Select(name => typeof(EntityList).GetMethod(name, Any)))
                if (body == null) return false; else bodies.Add(body);
            foreach (Type type in new[] { typeof(Entity), typeof(Component), typeof(ComponentList) })
                if (type.GetMethod(method, Any, []) is { } found) empty.Add(found); else return false;
            return true;
        }

        public void Start() {
            Look();
            foreach (MethodBase body in bodies) hooks.Add(new ILHook(body, Replace));
        }

        public void Stop() {
            foreach (ILHook hook in hooks) hook.Dispose();
            hooks.Clear(); Forget();
        }

        public void Forget() {
            if (uses > 1000) Logger.Info("CelesteNX", $"{total - left} of {total} entities had nothing to {verb}, sorted {sorts} times for {uses} uses");
            source = busy = null; uses = sorts = 0;
            foreach (List<Entity> list in lists) list.Clear();
            seen = []; other = []; seenCount = 0; tags = []; withTags.Clear(); touched.Clear();
        }

        public void Touch(Entity? entity) {
            if (entity == null) return;
            ref byte marks = ref Marks(entity);
            // A busy one stays busy, and one which was never seen will be.
            if ((marks & idle1) == 0) return;
            marks &= (byte) ~(known1 | idle1);
            Again(entity);
        }

        public void TouchTags(Entity entity) { if ((Marks(entity) & known1) != 0) Again(entity); }

        private void Again(Entity entity) {
            if (changed || touched.Count > 0 && touched[^1] == entity) return;
            if (touched.Count == Many) { changed = true; touched.Clear(); } else touched.Add(entity);
        }

        public void Changed(MethodBase hooked) { if (bodies.Contains(hooked) || empty.Contains(hooked)) Look(); }

        private void Look() {
            SortedSet<string> unknown = [];
            foreach (MethodBase one in bodies.Concat(empty)) {
                MethodDetourInfo info = DetourManager.GetDetourInfo(one);
                // A hook around the whole loop does not see the entities.
                if (empty.Contains(one)) foreach (DetourInfo detour in info.Detours) Judge(detour.Entry, one);
                foreach (ILHookInfo change in info.ILHooks) Judge(change.ManipulatorMethod, one);
            }
            if (!enabled || unknown.Count > 0)
                Logger.Info("CelesteNX", unknown.Count == 0 ? $"Entities with nothing to {verb} are skipped" : $"Entities with nothing to {verb} are not skipped: {string.Join(", ", unknown)}");
            enabled = unknown.Count == 0; changed = true;

            void Judge(MethodBase hook, MethodBase hooked) {
                string name = hook.Module.Assembly.GetName().Name ?? "?";
                if (!known.Contains(name) && hook.Module.Assembly != typeof(BusyEntities).Assembly) unknown.Add($"{name} changes {hooked.DeclaringType?.Name}.{hooked.Name}");
            }
        }

        private void Replace(ILContext il) {
            var c = new ILCursor(il);
            // The read-ahead is for the shorter list, once it is known.
            bool most = verb == "update";
            if (c.TryGotoNext(i => i.MatchCall(out Mono.Cecil.MethodReference? call) && call.Name is "_NearbyMost" or "_NearbyFew")) {
                most = ((Mono.Cecil.MethodReference) c.Next!.Operand).Name == "_NearbyMost";
                c.Next.OpCode = OpCodes.Pop; c.Next.Operand = null;
            }
            if (!c.TryGotoNext(MoveType.After, i => i.MatchLdfld<EntityList>("entities")) || !c.Next!.MatchCallvirt<List<Entity>>("GetEnumerator")) {
                Logger.Warn("CelesteNX", $"No loop found to {verb} the entities, left as it is");
                return;
            }
            if (verb != "update" && !most) c.Emit(OpCodes.Ldarg_1);
            c.Emit(OpCodes.Call, il.Import(typeof(BusyEntities).GetMethod(verb == "update" ? nameof(Updated) : most ? nameof(DrawnMost) : nameof(DrawnFew), Any)!));
        }

        public List<Entity> Busy(List<Entity> entities, bool most) {
            if (Ready(entities)) entities = busy!;
            ReadAhead?.Invoke(entities, most);
            return entities;
        }

        /// <summary>Those which may have one of these tags: the loop still looks at each of them.</summary>
        public List<Entity> Few(List<Entity> entities, int wanted) {
            if (wanted == 0 || !Ready(entities)) return Busy(entities, false);
            // A mod could write the field itself: look at a few of them each time, so that it is seen soon.
            Span<Entity> all = CollectionsMarshal.AsSpan(busy!);
            for (int i = 0; i < Checked && all.Length > 0; i++) {
                if (++check >= all.Length) check = 0;
                if (all[check] is { } one && one.Tag != tags[check]) { tags[check] = one.Tag; withTags.Clear(); Again(one); }
            }
            if (!withTags.TryGetValue(wanted, out List<Entity>? few)) {
                // A new one each time: somebody may be going through the last one.
                few = [];
                for (int i = 0; i < all.Length; i++) if ((tags[i] & wanted) != 0) few.Add(all[i]);
                if (withTags.Count > Many) withTags.Clear();
                withTags[wanted] = few;
            }
            ReadAhead?.Invoke(few, true);
            return few;
        }

        private bool Ready(List<Entity> entities) {
            if (!enabled || entities.Count < 200) return false;
            uses++;
            if (changed || source != entities) { seenCount = 0; touched.Clear(); Sort(entities); }
            else if (touched.Count > 0 && LookAgain() || sourceVersion != Version(entities)) Sort(entities);
            return true;
        }

        private bool LookAgain() {
            bool different = false;
            Span<Seen> all = seen.AsSpan(0, seenCount);
            foreach (Entity entity in touched)
                for (int i = 0; i < all.Length; i++) {
                    if (!ReferenceEquals(all[i].Entity, entity)) continue;
                    Seen now = Look(entity);
                    different |= now.Idle != all[i].Idle || now.Tags != all[i].Tags;
                    all[i] = now;
                    break;
                }
            touched.Clear();
            return different;
        }

        private Seen Look(Entity? entity) {
            // A missing entity stays where it is, for the usual error.
            if (entity == null) return new Seen { Tags = -1 };
            ref byte marks = ref Marks(entity);
            if ((marks & known1) == 0) marks |= Idle(entity) ? (byte) (known1 | idle1) : known1;
            return new Seen { Entity = entity, Tags = entity.Tag, Idle = (marks & idle1) != 0 };
        }

        private void Sort(List<Entity> entities) {
            sorts++;
            busy = lists[next++ & 3];
            // Straight into its memory: List.Add would check the type of each of them.
            CollectionsMarshal.SetCount(busy, entities.Count);
            Span<Entity> kept = CollectionsMarshal.AsSpan(busy), all = CollectionsMarshal.AsSpan(entities);
            if (other.Length < all.Length) other = new Seen[all.Length * 2];
            if (tags.Length < all.Length) tags = new int[all.Length * 2];
            // Most of the list is what it was, a few places further: those need no look at the entity itself.
            ReadOnlySpan<Seen> old = seen.AsSpan(0, seenCount);
            Span<Seen> now = other.AsSpan(0, all.Length);
            int count = 0, from = 0, missed = 0;
            for (int i = 0; i < all.Length; i++) {
                Entity entity = all[i];
                // After several new ones in a row, look for the place further away, less and less often.
                int same = from, end = Math.Min(missed >= 8 && (missed & (missed - 1)) == 0 ? old.Length : from + 8, old.Length);
                while (same < end && !ReferenceEquals(old[same].Entity, entity)) same++;
                if (same < end && entity != null) { now[i] = old[same]; from = same + 1; missed = 0; }
                else { now[i] = Look(entity); missed++; }
                if (!now[i].Idle) { tags[count] = now[i].Tags; kept[count++] = entity!; }
            }
            CollectionsMarshal.SetCount(busy, count);
            // Do not keep those which are gone.
            seen.AsSpan(0, seenCount).Clear();
            (seen, other, seenCount) = (other, seen, all.Length);
            withTags.Clear();
            source = entities; sourceVersion = Version(entities); changed = false;
            total = entities.Count; left = busy.Count;
        }

        private bool Idle(Entity entity) {
            if (Overrides(entityTypes, entity.GetType(), typeof(Entity))) return false;
            foreach (Component component in Rooms.All(entity.Components))
                if (component == null || Overrides(componentTypes, component.GetType(), typeof(Component))) return false;
            return verb != "update" || PreUpdate(entity) == null && PostUpdate(entity) == null;
        }

        private bool Overrides(Dictionary<Type, bool> seen, Type type, Type root) {
            if (seen.TryGetValue(type, out bool overrides)) return overrides;
            try { overrides = type.GetMethod(method, Any & ~BindingFlags.Static, [])?.DeclaringType != root; }
            catch (AmbiguousMatchException) { overrides = true; }
            return seen[type] = overrides;
        }
    }
}
