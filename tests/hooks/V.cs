using System.Reflection; using System.Runtime.CompilerServices; using System.Runtime.Loader;
// Puts the hooks of the built-in mod on the real game, on the PC, and compiles the methods they change.
const BindingFlags all = BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
string dir = args[0];
AssemblyLoadContext.Default.Resolving += (c, n) => { string p = Path.Combine(dir, n.Name + ".dll"); return File.Exists(p) ? c.LoadFromAssemblyPath(p) : null; };
int bad = 0;
void Step(string what, Action a) { try { a(); Console.WriteLine("ok      " + what); } catch (Exception e) { bad++; while (e is TargetInvocationException && e.InnerException != null) e = e.InnerException; Console.WriteLine("FAILED   " + what + " : " + e.ToString().Split('\n').Take(9).Aggregate((x, y) => x + "\n" + y)); } }
Assembly Load(string n) => AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(dir, n + ".dll"));
Assembly game = Load("Celeste"), turbo = Load("CelesteNX"), index = turbo;
foreach (string t in new[] { "EntityRemoval", "TriggerCheck", "BusyEntities", "Untouched", "RoomRestart", "DecalNames" })
    Step(t + ".Load", () => turbo.GetType("CelesteNX." + t, true)!.GetMethod("Load", all)!.Invoke(null, null));
foreach (string m in new[] { "LoadInner", "LoadOuter" }) Step("LoadGroup." + m, () => index.GetType("CelesteNX.LoadGroup", true)!.GetMethod(m, all)!.Invoke(null, null));
foreach (var (t, m) in new[] { ("Celeste.Player", "orig_Update"), ("Celeste.CassetteBlock", "UpdateVisualState"), ("Monocle.EntityList", "Update"), ("Monocle.EntityList", "UpdateLists"), ("Monocle.EntityList", "Add"), ("Celeste.Decal", "orig_ctor") })
    Step("compile " + t + "." + m, () => {
        MethodBase method = game.GetType(t, true)!.GetMethods(all).First(one => one.Name == m && (m != "Add" || one.GetParameters()[0].ParameterType.Name == "Entity"));
        Type manager = Load("MonoMod.RuntimeDetour").GetType("MonoMod.RuntimeDetour.DetourManager", true)!;
        object info = manager.GetMethod("GetDetourInfo", all, [typeof(MethodBase)])!.Invoke(null, [method])!;
        int n = ((System.Collections.IEnumerable) info.GetType().GetProperty("ILHooks")!.GetValue(info)!).Cast<object>().Count();
        Console.WriteLine($"        {n} change(s)");
        RuntimeHelpers.PrepareMethod(method.MethodHandle);
    });
Step("skipped collisions against the game's own", () => Compare.Run(turbo));
Step("first contact in a long list", () => Lists.Run());
Step("entities found by their type", () => Kinds.Run());
Step("entities with nothing to do, left out", () => Idle.Run(turbo));
Step("lights touched by a moving block", () => Lights.Run());
Step("cassette blocks with and without the shortcut", () => Cassettes.Run(game));
Step("hooks added and removed, grouped or not", () => Chains.Run());
Step("the same hooks that come and go with the maps", () => Returns.Run());
Step("repeated atlas frames", () => AtlasCache.Run());
Console.WriteLine(bad == 0 ? "ALL GOOD" : $"{bad} FAILURE(S)");
return bad;

// IL hooks added and removed at random, grouped (DeferUpdates) or not: the method must always give what the hooks that are left give, in their order.
static class Chains {
    [MethodImpl(MethodImplOptions.NoInlining)] static int Target(int x) { if (x > 1000) return x - 7; return x + 1; }
    sealed record One(MonoMod.RuntimeDetour.ILHook Hook, int Add, bool First, int Priority, int Sub);
    static int runs, last;
    static MonoMod.Cil.ILContext.Manipulator Edit(int add, bool first, int fault) => il => {
        runs++; if (fault == 1) throw new NotSupportedException("voulu");
        var c = new MonoMod.Cil.ILCursor(il);
        while (c.TryGotoNext(MonoMod.Cil.MoveType.AfterLabel, i => i.OpCode == Mono.Cecil.Cil.OpCodes.Ret)) {
            if (fault == 2) c.Emit(Mono.Cecil.Cil.OpCodes.Pop);
            if (add % 3 == 0) c.EmitDelegate<Func<int, int>>(v => unchecked(v * 3 + add));
            else { c.Emit(Mono.Cecil.Cil.OpCodes.Ldc_I4, 3); c.Emit(Mono.Cecil.Cil.OpCodes.Mul); c.Emit(Mono.Cecil.Cil.OpCodes.Ldc_I4, add); c.Emit(Mono.Cecil.Cil.OpCodes.Add); }
            c.Index++;
        }
    };
    public static void Run() {
        MonoMod.RuntimeDetour.DetourManager.KeepBodies = true; // As once the mods are loaded
        var method = typeof(Chains).GetMethod(nameof(Target), BindingFlags.Static|BindingFlags.NonPublic)!; var random = new Random(5); var live = new List<One>(); int checks = 0, wrong = 0, refused = 0, left = 0, most = 0, groups = 0, kept = 0;
        void Check(string when) { foreach (int x in new[] { 5, 2000 }) {
            int want = x > 1000 ? x - 7 : x + 1; foreach (var o in live.Where(o => o.First).OrderByDescending(o => o.Priority).ThenByDescending(o => o.Sub).Concat(live.Where(o => !o.First))) want = unchecked(want * 3 + o.Add);
            checks++; int got = Target(x); if (got != want && wrong++ < 5) Console.WriteLine($"        wrong {when} : {got} instead of {want}, {live.Count} accroches"); } }
        void Change(bool grouped) {
            if (live.Count > 0 && random.Next(100) < (live.Count > 14 ? 70 : 42)) { int i = random.Next(live.Count); live[i].Hook.Dispose(); live.RemoveAt(i); return; }
            int add = random.Next(1, 100000); bool first = random.Next(2) == 0; int fault = random.Next(12) switch { 0 => 1, 1 => 2, _ => 0 }, priority = random.Next(3) == 0 ? random.Next(-3, 3) : -1, sub = random.Next(4) == 0 ? random.Next() : --last;
            var config = first ? new MonoMod.RuntimeDetour.DetourConfig("verif" + add, priority, null, null, sub) : null;
            try { var hook = config == null ? new MonoMod.RuntimeDetour.ILHook(method, Edit(add, first, fault), true) : new MonoMod.RuntimeDetour.ILHook(method, Edit(add, first, fault), config, true);
                if (fault == 0) live.Add(new(hook, add, first, priority, sub)); else left++; } catch (Exception) when (fault != 0) { refused++; }
        }
        for (int round = 0; round < 500; round++) {
            if (random.Next(2) == 0) { Change(false); Check("seule"); }
            else { groups++; MonoMod.RuntimeDetour.DetourManager.DeferUpdates(m => m == method); int n = random.Next(1, 9); for (int i = 0; i < n; i++) {
                    Change(true);
                    // Another group ends while this method goes on waiting, or a hook goes to the end of its line.
                    if (random.Next(3) == 0) { MonoMod.RuntimeDetour.DetourManager.ApplyDeferredUpdates(3, out int now, m => m == method); kept++; if (now != 0) throw new Exception("it did not wait"); if (random.Next(2) == 0) MonoMod.RuntimeDetour.DetourManager.DeferUpdates(m => m == method); }
                    if (random.Next(6) == 0 && live.FindLastIndex(o => !o.First) is >= 0 and int at) { var one = live[at]; one.Hook.Undo(); one.Hook.Apply(); live.RemoveAt(at); live.Add(one); }
                }
                MonoMod.RuntimeDetour.DetourManager.ApplyDeferredUpdates(3, out _); Check("en groupe de " + n); }
            most = Math.Max(most, live.Count);
        }
        foreach (var o in live) o.Hook.Dispose(); live.Clear(); Check("tout retire");
        Console.WriteLine($"        {checks} calls, {groups} groups that waited {kept} times more, up to {most} hooks, {refused} refused, {left} left out by the group, {runs} changes made, {wrong} wrong");
        if (wrong > 0 || refused == 0 || left == 0) throw new Exception("different results");
    }
}

// The same hooks come and go with the maps: what was compiled before is used again, and only when nothing changed in it.
static class Returns {
    sealed class Mod {
        public int Kind, Number; public double Real = 1; public string Text = "a"; public System.Runtime.CompilerServices.StrongBox<double> Box = new(2); public Func<double, double> Held = null!;
        public double Ask(double v) => v * 2 + Number;
        public MonoMod.Cil.ILContext.Manipulator Edit = null!;
    }
    sealed class Other(double add) { public double Give(double v) => v + add; }
    static double Sign(double v, double of) => v + Math.CopySign(1, of);
    [MethodImpl(MethodImplOptions.NoInlining)] static double Target(int x, string s) {
        double sum = 0;
        try { for (int i = 0; i < x; i++) sum += i % 3 == 0 ? s.Length : i; if (x == 77) throw new InvalidOperationException(s); } catch (InvalidOperationException e) { sum = -e.Message.Length; } finally { sum += 0.5; }
        return sum;
    }
    static double Plain(int x, string s) { double sum = 0; for (int i = 0; i < x; i++) sum += i % 3 == 0 ? s.Length : i; return (x == 77 ? -s.Length : sum) + 0.5; }
    static void Change(Mod m, MonoMod.Cil.ILContext il) {
        var c = new MonoMod.Cil.ILCursor(il);
        while (c.TryGotoNext(MonoMod.Cil.MoveType.AfterLabel, i => i.OpCode == Mono.Cecil.Cil.OpCodes.Ret)) {
            switch (m.Kind) {
                case 0: c.Emit(Mono.Cecil.Cil.OpCodes.Ldc_R8, m.Real); c.Emit(Mono.Cecil.Cil.OpCodes.Call, typeof(Returns).GetMethod(nameof(Sign), BindingFlags.Static|BindingFlags.NonPublic)!); break;
                case 1: c.EmitDelegate<Func<double, double>>(m.Ask); break;
                case 2: c.Emit(Mono.Cecil.Cil.OpCodes.Ldstr, m.Text); c.Emit(Mono.Cecil.Cil.OpCodes.Callvirt, typeof(string).GetProperty("Length")!.GetMethod!); c.Emit(Mono.Cecil.Cil.OpCodes.Conv_R8); c.Emit(Mono.Cecil.Cil.OpCodes.Add); break;
                case 3: c.EmitReference(m.Box); c.Emit(Mono.Cecil.Cil.OpCodes.Ldfld, typeof(System.Runtime.CompilerServices.StrongBox<double>).GetField("Value")!); c.Emit(Mono.Cecil.Cil.OpCodes.Add); break;
                case 4: c.EmitDelegate(m.Held); break;
                default: var local = new Mono.Cecil.Cil.VariableDefinition(il.Import(typeof(double))); il.Body.Variables.Add(local); var end = c.DefineLabel(); // at most "Number"
                    c.Emit(Mono.Cecil.Cil.OpCodes.Stloc, local); c.Emit(Mono.Cecil.Cil.OpCodes.Ldloc, local); c.Emit(Mono.Cecil.Cil.OpCodes.Ldc_R8, (double) m.Number); c.Emit(Mono.Cecil.Cil.OpCodes.Ble, end);
                    c.Emit(Mono.Cecil.Cil.OpCodes.Ldc_R8, (double) m.Number); c.Emit(Mono.Cecil.Cil.OpCodes.Stloc, local); c.MarkLabel(end); c.Emit(Mono.Cecil.Cil.OpCodes.Ldloc, local); break;
            }
            c.Index++;
        }
    }
    static double After(Mod m, double v) => m.Kind switch { 0 => Sign(v, m.Real), 1 => m.Ask(v), 2 => v + m.Text.Length, 3 => v + m.Box.Value, 4 => m.Held(v), _ => v > m.Number ? m.Number : v };
    public static void Run() {
        var method = typeof(Returns).GetMethod(nameof(Target), BindingFlags.Static|BindingFlags.NonPublic)!; var random = new Random(9); int before = MonoMod.RuntimeDetour.DetourManager.BodiesReused, checks = 0, wrong = 0, changes = 0;
        var mods = Enumerable.Range(0, 12).Select(i => new Mod { Kind = i % 6, Number = 20 + i, Held = new Other(i).Give }).ToArray(); foreach (var m in mods) m.Edit = il => Change(m, il);
        var maps = Enumerable.Range(0, 5).Select(i => mods.OrderBy(m => random.Next()).Take(1 + i).ToArray()).ToArray();
        void Check(Mod[] on, string when) { foreach (int x in new[] { 5, 77, 40 }) { double want = Plain(x, "text"); foreach (var m in on) want = After(m, want); checks++; double got = Target(x, "text"); if (got != want && wrong++ < 5) Console.WriteLine($"        wrong {when}: {got} instead of {want}"); } }
        WeakReference Gone() { var old = new Other(1); mods[4].Held = old.Give; return new(old); }
        for (int round = 0; round < 400; round++) {
            if (random.Next(4) == 0) { changes++; var m = mods[random.Next(mods.Length)]; switch (random.Next(5)) { case 0: m.Real = m.Real == 0 ? 1 : BitConverter.DoubleToInt64Bits(m.Real) < 0 ? 0.0 : -0.0; break; case 1: m.Number++; break; case 2: m.Text += "b"; break; case 3: m.Box = new(random.Next(9)); break; default: m.Held = new Other(random.Next(99)).Give; break; } }
            var map = maps[random.Next(maps.Length)]; bool grouped = random.Next(4) != 0;
            if (grouped) MonoMod.RuntimeDetour.DetourManager.DeferUpdates(m => m == method);
            var hooks = map.Select(m => new MonoMod.RuntimeDetour.ILHook(method, m.Edit, true)).ToArray();
            if (grouped) MonoMod.RuntimeDetour.DetourManager.ApplyDeferredUpdates(3, out _);
            if (round % 20 == 0) { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
            Check(map, "with hooks");
            if (grouped) MonoMod.RuntimeDetour.DetourManager.DeferUpdates(m => m == method);
            foreach (var h in hooks) h.Dispose();
            if (grouped) MonoMod.RuntimeDetour.DetourManager.ApplyDeferredUpdates(3, out _);
            Check([], "without");
        }
        // What a hook of an old map held is let go once the next one is there.
        [MethodImpl(MethodImplOptions.NoInlining)] void Enter() { using var hook = new MonoMod.RuntimeDetour.ILHook(method, mods[4].Edit, true); Check([mods[4]], "on another object"); }
        var gone = Gone(); Enter(); mods[4].Held = new Other(2).Give; Enter(); Enter(); for (int i = 0; i < 4; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        if (gone.IsAlive) throw new Exception("the object of an old map is still in memory");
        int reused = MonoMod.RuntimeDetour.DetourManager.BodiesReused - before; bool direct = (bool) typeof(MonoMod.RuntimeDetour.DetourManager).GetField("DirectLinks", BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
        Console.WriteLine($"        {checks} calls, {changes} times something changed in a hook, {reused} methods used again, direct links: {direct}, {wrong} wrong");
        if (wrong > 0 || direct != reused > 100) throw new Exception("different results");
    }
}

// EntityList.FindFirst and FindAll on a list that changes all the time, against a plain search.
static class Kinds {
    static long Time(Action a) { var watch = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 400; i++) a(); return watch.ElapsedTicks * 1000000 / System.Diagnostics.Stopwatch.Frequency / 400; }
    public static void Run() {
        const BindingFlags all = BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        var game = typeof(Monocle.EntityList).Assembly; if (game.GetType("Celeste.Mod.Helpers.EntityKinds") == null) throw new Exception("the shortcut is not in this Celeste.dll");
        var random = new Random(9); var types = game.GetTypes().Where(t => t.IsSubclassOf(typeof(Monocle.Entity)) && !t.IsAbstract && !t.ContainsGenericParameters).OrderBy(t => t.FullName, StringComparer.Ordinal).ToArray();
        // Classes that others come from too, and the class of all of them
        var asked = types.Where(t => types.Any(o => o.BaseType == t)).Concat(types.Take(12)).Append(typeof(Monocle.Entity)).Distinct().ToArray();
        var list = (Monocle.EntityList) RuntimeHelpers.GetUninitializedObject(typeof(Monocle.EntityList)); var entities = new List<Monocle.Entity>(); typeof(Monocle.EntityList).GetField("entities", all)!.SetValue(list, entities);
        var searches = asked.Select(t => (t, typeof(Monocle.EntityList).GetMethod("FindFirst")!.MakeGenericMethod(t), typeof(Monocle.EntityList).GetMethod("FindAll")!.MakeGenericMethod(t))).ToArray(); int tests = 0, wrong = 0, none = 0, found = 0;
        for (int round = 0; round < 60; round++) {
            entities.Clear(); int many = random.Next(4) == 0 ? types.Length : random.Next(1, 40), size = random.Next(3) == 0 ? random.Next(30) : random.Next(3000); var some = Enumerable.Range(0, many).Select(_ => types[random.Next(types.Length)]).ToArray(); if (many == types.Length) some = types;
            Monocle.Entity One() => (Monocle.Entity) RuntimeHelpers.GetUninitializedObject(some[random.Next(some.Length)]);
            for (int i = 0; i < size; i++) entities.Add(One());
            for (int change = 0; change < 6; change++) {
                switch (random.Next(6)) { case 0: entities.Add(One()); break; case 1: if (entities.Count > 0) entities.RemoveAt(random.Next(entities.Count)); break; case 2: entities.Reverse(); break; case 3: if (entities.Count > 0) entities[random.Next(entities.Count)] = One(); break; case 4: entities.Insert(0, One()); break; }
                foreach (var (type, first, every) in searches) {
                    var right = entities.Where(type.IsInstanceOfType).ToList(); tests++; if (right.Count == 0) none++; else found++;
                    if (first.Invoke(list, null) != (object?) right.FirstOrDefault() || !((System.Collections.IEnumerable) every.Invoke(list, null)!).Cast<object>().SequenceEqual(right)) wrong++;
                }
            }
        }
        entities.Clear(); for (int i = 0; i < 2346; i++) entities.Add((Monocle.Entity) RuntimeHelpers.GetUninitializedObject(types[i * 7 % 50])); long quick = Time(() => list.FindFirst<Celeste.Player>()), plain = Time(() => { foreach (var e in entities) if (e is Celeste.Player) break; });
        Console.WriteLine($"        {tests} searches, {none} for nothing, {wrong} wrong; in 2346 entities: {quick} us instead of {plain}");
        if (wrong > 0 || none < 100 || found < 100) throw new Exception("different results");
    }
}

// The shorter list of BusyEntities, kept from one picture to the next, against the rule itself for each entity.
static class Idle {
    public static void Run(Assembly turbo) {
        const BindingFlags all = BindingFlags.Instance|BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
        var random = new Random(4); var game = typeof(Monocle.Entity).Assembly; var field = typeof(Monocle.Entity).GetField("<Components>k__BackingField", all)!; var create = typeof(Monocle.ComponentList).GetConstructors(all)[0];
        var types = game.GetTypes().Where(t => t.IsSubclassOf(typeof(Monocle.Entity)) && !t.IsAbstract && !t.ContainsGenericParameters).OrderBy(t => t.FullName, StringComparer.Ordinal).Append(typeof(Monocle.Entity)).ToArray(); int tests = 0, wrong = 0, kept = 0, left = 0, passes = 0, wrongTags = 0;
        foreach (var (name, method) in new[] { ("updates", "Update"), ("renders", "Render") }) {
            object loop = turbo.GetType("CelesteNX.BusyEntities", true)!.GetField(name, all)!.GetValue(null)!; var busy = loop.GetType().GetMethod("Busy")!;
            // Without the reading ahead, which is for real entities
            loop.GetType().GetField("ReadAhead")!.SetValue(loop, null); if (!(bool) loop.GetType().GetField("enabled", all)!.GetValue(loop)!) throw new Exception("turned off");
            bool Own(Type type, Type root) { try { return type.GetMethod(method, BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic, [])!.DeclaringType != root; } catch (AmbiguousMatchException) { return true; } }
            Monocle.Entity One() { var e = (Monocle.Entity) RuntimeHelpers.GetUninitializedObject(random.Next(3) == 0 ? typeof(Monocle.Entity) : types[random.Next(types.Length)]); field.SetValue(e, create.Invoke([e])); return e; }
            for (int round = 0; round < 40; round++) {
                var list = new List<Monocle.Entity>(); int size = random.Next(200, 900); for (int i = 0; i < size; i++) list.Add(One());
                for (int change = 0; change < 25; change++) {
                    for (int many = random.Next(4); many > 0; many--) switch (random.Next(7)) {
                        case 0: list.Add(One()); break; case 1: list.RemoveRange(random.Next(list.Count - 20), random.Next(1, 15)); break; case 2: list.Insert(random.Next(list.Count), One()); break;
                        case 3: if (random.Next(5) == 0) list.Reverse(); break; case 4: { int from = random.Next(list.Count); var e = list[from]; list.RemoveAt(from); list.Insert(random.Next(list.Count), e); break; }
                        case 5: if (random.Next(6) == 0) list.Add(null!); break;
                        case 6: { var e = list[random.Next(list.Count)]; e?.Components.Add(random.Next(2) == 0 ? new Monocle.Component(true, true) : new Monocle.Image(null)); break; }
                    }
                    var right = list.Where(e => e == null || Own(e.GetType(), typeof(Monocle.Entity)) || e.Components.Any(c => Own(c.GetType(), typeof(Monocle.Component)))).ToList(); if (list.Count < 200) right = list.ToList();
                    if (method == "Render") for (int many = random.Next(4); many > 0; many--) if (list[random.Next(list.Count)] is { } e) e.Tag = random.Next(4) == 0 ? 0 : 1 << random.Next(5) | 1 << random.Next(5);
                    if (method == "Render") for (int many = 0; many < 3; many++) {
                        int tags = many == 2 ? 6 : 1 << random.Next(5); var few = ((List<Monocle.Entity>) loop.GetType().GetMethod("Few")!.Invoke(loop, [list, tags])!).Where(e => e == null || e.TagCheck(tags)); passes++;
                        if (!few.SequenceEqual(right.Where(e => e == null || e.TagCheck(tags)))) wrongTags++;
                    }
                    var found = (List<Monocle.Entity>) busy.Invoke(loop, [list, true])!; tests++; kept += found.Count; left += list.Count - found.Count; if (!found.SequenceEqual(right)) wrong++;
                }
            }
        }
        Console.WriteLine($"        {tests} lists, {kept} entities kept and {left} left out, {wrong} wrong; {passes} lists by tag, {wrongTags} wrong"); if (wrong + wrongTags > 0 || left < 1000) throw new Exception("different results");
    }
}

// LightOcclude.MakeLightsDirty against the computations of the game (Center, EndRadius, Intersects).
static class Lights {
    public static void Run() {
        const BindingFlags all = BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        void Set(object o, string n, object v) { for (Type? t = o.GetType(); t != null; t = t.BaseType) if (t.GetField(n, all|BindingFlags.DeclaredOnly) is { } f) { f.SetValue(o, v); return; } throw new Exception("field " + n); }
        var random = new Random(3); float F(float a, float b) => a + (b - a) * random.NextSingle();
        var level = (Celeste.Level) System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Celeste.Level)); var tracker = (Monocle.Tracker) System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Monocle.Tracker)); Set(tracker, "<Components>k__BackingField", new Dictionary<Type, List<Monocle.Component>>());
        foreach (var f in typeof(Monocle.Scene).GetFields(all)) if (f.FieldType == typeof(Monocle.Tracker)) f.SetValue(level, tracker);
        var method = typeof(Celeste.LightOcclude).GetMethod("MakeLightsDirty", all)!; int touched = 0, wrong = 0, tests = 0;
        for (int round = 0; round < 300; round++) {
            var lights = new List<Monocle.Component>();
            for (int i = 0; i < 120; i++) {
                var light = new Celeste.VertexLight(new(F(-20, 20), F(-20, 20)), Microsoft.Xna.Framework.Color.White, 1f, 8, random.Next(4, 90)); light.EndRadius = F(2, 90);
                new Monocle.Entity(new(F(-900, 900), F(-900, 900))).Add(light); lights.Add(light);
            }
            tracker.Components[typeof(Celeste.VertexLight)] = lights;
            for (int t = 0; t < 20; t++) {
                var block = new Monocle.Entity(new(F(-900, 900), F(-900, 900))) { Collider = new Monocle.Hitbox(random.Next(8, 200), random.Next(8, 200), F(-9, 9), F(-9, 9)) };
                var one = random.Next(2) == 0 ? new Celeste.LightOcclude() : new Celeste.LightOcclude(new Microsoft.Xna.Framework.Rectangle(random.Next(-9, 9), random.Next(-9, 9), random.Next(1, 99), random.Next(1, 99)));
                block.Add(one); Set(block, "<Scene>k__BackingField", level);
                var last = random.Next(3) == 0 ? default : new Microsoft.Xna.Framework.Rectangle(random.Next(-900, 900), random.Next(-900, 900), random.Next(1, 99), random.Next(1, 99)); Set(one, "lastSize", last);
                var now = new Microsoft.Xna.Framework.Rectangle(one.Left, one.Top, one.Width, one.Height); var expected = new bool[lights.Count];
                for (int i = 0; i < lights.Count; i++) {
                    var l = (Celeste.VertexLight) lights[i]; l.Dirty = random.Next(5) == 0;
                    var r = new Microsoft.Xna.Framework.Rectangle((int) (l.Center.X - l.EndRadius), (int) (l.Center.Y - l.EndRadius), (int) l.EndRadius * 2, (int) l.EndRadius * 2);
                    expected[i] = l.Dirty || now.Intersects(r) || last.Intersects(r); if (expected[i] && !l.Dirty) touched++;
                }
                method.Invoke(one, null);
                for (int i = 0; i < lights.Count; i++, tests++) if (((Celeste.VertexLight) lights[i]).Dirty != expected[i]) wrong++;
            }
        }
        bool fast = typeof(Celeste.VertexLight).GetMethod("_Touches", all) != null; Console.WriteLine($"        {tests} lights, {touched} touched, {wrong} wrong; new computation: {fast}"); if (!fast) throw new Exception("the new computation is not in this Celeste.dll");
        if (wrong > 0 || touched < 1000) throw new Exception("different results");
    }
}

// Collide.First and All on long lists, with and without the shortcuts: same answers.
static class Lists {
    public static void Run() {
        Console.WriteLine("        native prefetch : " + typeof(Monocle.Entity).Assembly.GetType("Celeste.Mod.Helpers.Nearby")!.GetField("Native", BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public)?.GetValue(null));
        const BindingFlags all = BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
        FieldInfo far = typeof(Monocle.Collide).GetField("SkipFar", all)!, round = typeof(Monocle.Collide).GetField("SkipFarRound", all)!;
        var first = typeof(Monocle.Collide).GetMethod("First", all, [typeof(Monocle.Entity), typeof(IEnumerable<Monocle.Entity>)])!.CreateDelegate<Func<Monocle.Entity, IEnumerable<Monocle.Entity>, Monocle.Entity?>>();
        if (far.GetValue(null) is not true) throw new Exception("shortcut off");
        var random = new Random(11);
        float F(float a, float b) => random.Next(3) == 0 ? MathF.Round(a + (b - a) * random.NextSingle()) : a + (b - a) * random.NextSingle();
        Monocle.Collider One() => random.Next(3) switch { 0 => new Monocle.Circle(F(0, 20), F(-20, 20), F(-20, 20)), _ => new Monocle.Hitbox(F(0, 60), F(0, 60), F(-30, 30), F(-30, 30)) };
        Monocle.Collider Any() => random.Next(4) == 0 ? new Monocle.ColliderList(One(), One(), One()) : One();
        int found = 0, none = 0, wrong = 0; double[] time = new double[2];
        for (int l = 0; l < 400; l++) {
            var list = new List<Monocle.Entity>(); int n = random.Next(20, 1500); float wide = random.Next(3) == 0 ? 150 : 4000;
            for (int i = 0; i < n; i++) {
                var entity = new Monocle.Entity(new(F(-wide, wide), F(-wide, wide))) { Collidable = random.Next(6) != 0 };
                if (random.Next(8) != 0) entity.Collider = Any();
                list.Add(entity);
            }
            IEnumerable<Monocle.Entity> source = random.Next(4) == 0 ? list.ToArray() : list;
            for (int t = 0; t < 60; t++) {
                var self = new Monocle.Entity(new(F(-wide, wide), F(-wide, wide))) { Collidable = random.Next(9) != 0 };
                if (random.Next(15) != 0) self.Collider = random.Next(5) == 0 ? Any() : new Monocle.Hitbox(8, F(6, 11), -4, -11);
                far.SetValue(null, false); round.SetValue(null, false); long at = System.Diagnostics.Stopwatch.GetTimestamp();
                object? usual = null, quick = null;
                try { usual = first(self, source); } catch (Exception e) { usual = e.GetType(); }
                time[0] += System.Diagnostics.Stopwatch.GetElapsedTime(at).TotalMilliseconds;
                far.SetValue(null, true); round.SetValue(null, true); at = System.Diagnostics.Stopwatch.GetTimestamp();
                try { quick = first(self, source); } catch (Exception e) { quick = e.GetType(); }
                time[1] += System.Diagnostics.Stopwatch.GetElapsedTime(at).TotalMilliseconds;
                if (!Equals(usual, quick)) wrong++; if (usual == null) none++; else found++;
            }
        }
        Console.WriteLine($"        {found} contacts, {none} sans contact, {wrong} wrong ; {time[1]:F0} ms instead of {time[0]:F0}");
        if (wrong > 0 || found < 1000 || none < 1000) throw new Exception("different results");
    }
}

static class Compare {
    public static void Run(Assembly turbo) {
        const BindingFlags all = BindingFlags.Static|BindingFlags.NonPublic;
        Type check = turbo.GetType("CelesteNX.TriggerCheck", true)!;
        check.GetMethod("Colliders", all)!.Invoke(null, [new List<Monocle.Component>()]);
        var colliders = check.GetMethod("Colliders", all)!.CreateDelegate<Func<List<Monocle.Component>, List<Monocle.Component>>>(); var many = new List<Monocle.Component>();
        var misses = check.GetMethod("Misses", all)!.CreateDelegate<Func<Celeste.PlayerCollider, Celeste.Player, bool>>();
        var random = new Random(7);
        var player = (Celeste.Player) RuntimeHelpers.GetUninitializedObject(typeof(Celeste.Player));
        player.Collidable = true;
        float F(float a, float b) => random.Next(3) == 0 ? MathF.Round(a + (b - a) * random.NextSingle()) : a + (b - a) * random.NextSingle();
        Monocle.Collider One() => random.Next(3) switch { 0 => new Monocle.Circle(F(0, 20), F(-20, 20), F(-20, 20)), _ => new Monocle.Hitbox(F(0, 60), F(0, 60), F(-30, 30), F(-30, 30)) };
        Monocle.Collider Any() => random.Next(4) == 0 ? new Monocle.ColliderList(One(), One(), One()) : One();
        int hits = 0, skipped = 0, off = 0, wrong = 0; const int N = 3000000;
        for (int i = 0; i < N; i++) {
            player.Position = new(F(-100, 100), F(-100, 100));
            player.Collider = new Monocle.Hitbox(8, F(6, 11), -4, -11);
            var entity = new Monocle.Entity(new(F(-100, 100), F(-100, 100))) { Collidable = random.Next(6) != 0 };
            if (random.Next(8) != 0) entity.Collider = Any();
            bool called = false;
            var one = new Celeste.PlayerCollider(_ => called = true, random.Next(3) == 0 ? Any() : null);
            entity.Add(one); if (i % 7 == 0) many.Add(one); if (many.Count > 700) many.Clear(); if (i % 500 == 0) colliders(many);
            Monocle.Collider before = entity.Collider;
            bool far = misses(one, player), hit = one.Check(player);
            if (hit) hits++; if (far) skipped++; if (!entity.Collidable) off++;
            if (far && (hit || called) || entity.Collider != before) wrong++;
        }
        Console.WriteLine($"        {N} tests, {hits} contacts, {skipped} ecartes dont {off} desactives, {wrong} wrong");
        if (wrong > 0 || hits < N / 100) throw new Exception("different results");
    }
}

// The same blocks, updated with the shortcut (the real game) and without (_MaySettle false): everything must be the same near the screen in each picture, and everywhere one update after the end of a bounce.
static class Cassettes {
    const BindingFlags all = BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    static FieldInfo F(Type t, string n) { for (Type? x = t; x != null; x = x.BaseType) if (x.GetField(n, all|BindingFlags.DeclaredOnly) is { } f) return f; throw new Exception("field " + n); }
    static void Set(object o, string n, object? v) => F(o.GetType(), n).SetValue(o, v);
    static T New<T>() => (T) RuntimeHelpers.GetUninitializedObject(typeof(T));
    static Monocle.Image Img() { var i = New<Monocle.Image>(); i.Visible = true; i.Scale = Microsoft.Xna.Framework.Vector2.One; return i; }
    sealed class World { public List<Celeste.CassetteBlock> Blocks = []; public List<Monocle.Wiggler> Wigglers = []; public List<List<Monocle.Image>> Images = []; public List<Monocle.Entity> Extra = []; public Celeste.Level Level = null!; public Monocle.Tracker Tracker = new(); public Celeste.Player Player = New<Celeste.Player>(); }
    static World Make(int seed, int blocks) {
        var r = new Random(seed); var w = new World { Level = new Celeste.Level() };
        w.Level.Camera = new Monocle.Camera(320, 180);
        foreach (var f in typeof(Monocle.Scene).GetFields(all)) if (f.FieldType == typeof(Monocle.Tracker)) f.SetValue(w.Level, w.Tracker);
        w.Player.Collider = new Monocle.Hitbox(8, 11, -4, -11); w.Tracker.Entities[typeof(Celeste.Player)] = [w.Player];
        for (int i = 0; i < blocks;) {
            int n = 1 + r.Next(6); var group = new List<Celeste.CassetteBlock>(); Monocle.Wiggler? wiggler = null;
            float x = r.Next(-1500, 1500), y = r.Next(-900, 900);
            for (int k = 0; k < n; k++, i++) {
                var b = new Celeste.CassetteBlock(new(x + 24 * k, y), new Celeste.EntityID("a", i), 24, 24, 0, 1f);
                wiggler ??= Monocle.Wiggler.Create(0.3f, 3f);
                Type side = typeof(Celeste.CassetteBlock).GetNestedType("BoxSide", all)!;
                var s = (Monocle.Entity) RuntimeHelpers.GetUninitializedObject(side); Set(b, "side", s); w.Extra.Add(s);
                List<Monocle.Image> solid = [Img(), Img()], pressed = [Img(), Img()], every = [.. solid, .. pressed];
                Set(b, "solid", solid); Set(b, "pressed", pressed); Set(b, "all", every); Set(b, "group", group); Set(b, "wiggler", wiggler);
                Set(b, "wigglerScaler", new Microsoft.Xna.Framework.Vector2(.8f, .6f)); Set(b, "groupLeader", k == 0); Set(b, "blockHeight", 2);
                if (F(b.GetType(), "occluder").GetValue(b) == null) Set(b, "occluder", New<Celeste.LightOcclude>());
                var movers = (List<Celeste.StaticMover>) F(b.GetType(), "staticMovers").GetValue(b)!;
                for (int m = r.Next(3); m > 0; m--) {
                    var spikes = New<Celeste.Spikes>(); var list = (Monocle.ComponentList) Activator.CreateInstance(typeof(Monocle.ComponentList), all, null, [spikes], null)!; Set(spikes, "<Components>k__BackingField", list);
                    var image = Img(); ((List<Monocle.Component>) F(typeof(Monocle.ComponentList), "components").GetValue(list)!).Add(image); every = [.. every, image];
                    var mover = new Celeste.StaticMover(); Set(mover, "<Entity>k__BackingField", spikes); movers.Add(mover); w.Extra.Add(spikes);
                }
                foreach (var f in typeof(Monocle.Entity).GetFields(all)) if (f.FieldType == typeof(Monocle.Scene)) f.SetValue(b, w.Level);
                b.Collidable = false; group.Add(b); w.Blocks.Add(b); w.Images.Add(every); w.Wigglers.Add(wiggler);
            }
        }
        return w;
    }
    public static void Run(Assembly game) {
        typeof(Monocle.Tracker).GetMethod("Initialize", all, [])!.Invoke(null, null);
        F(typeof(Monocle.Engine), "<DeltaTime>k__BackingField").SetValue(null, 1f / 60);
        FieldInfo may = F(typeof(Celeste.CassetteBlock), "_MaySettle"); FieldInfo frame = F(typeof(Monocle.Engine), "<FrameCounter>k__BackingField");
        var update = typeof(Celeste.CassetteBlock).GetMethod("UpdateVisualState", all)!.CreateDelegate<Action<Celeste.CassetteBlock>>();
        World fast = Make(3, 270), slow = Make(3, 270); var r = new Random(5); int compared = 0, bouncing = 0, wrong = 0; double[] time = new double[2];
        int[] still = new int[fast.Blocks.Count];
        for (int t = 0; t < 4000; t++) {
            frame.SetValue(null, (ulong) t);
            var camera = new Microsoft.Xna.Framework.Vector2((float) Math.Sin(t / 90.0) * 1200, (float) Math.Cos(t / 130.0) * 700);
            int beat = t % 15 == 0 ? r.Next(4) : -1; int w = 0;
            foreach (World one in new[] { fast, slow }) {
                one.Level.Camera.Position = camera; one.Player.Position = camera + new Microsoft.Xna.Framework.Vector2(160, 90); may.SetValue(null, one == fast);
                for (int i = 0; i < one.Blocks.Count; i++) {
                    var b = one.Blocks[i]; bool leader = ((List<Celeste.CassetteBlock>) F(b.GetType(), "group").GetValue(b)!)[0] == b;
                    if (beat >= 0 && one.Wigglers[i] != null) { int g = i / 9 % 4; bool on = g == beat; if (on && !b.Collidable && leader) one.Wigglers[i].Start(); b.Collidable = on; }
                    if (leader && one.Wigglers[i].Active) one.Wigglers[i].Update();
                }
                long at = System.Diagnostics.Stopwatch.GetTimestamp();
                foreach (var b in one.Blocks) update(b);
                time[w++] += System.Diagnostics.Stopwatch.GetElapsedTime(at).TotalMilliseconds;
            }
            for (int i = 0; i < fast.Blocks.Count; i++) {
                var a = fast.Blocks[i]; var b = slow.Blocks[i]; bool active = slow.Wigglers[i].Active; if (active) bouncing++;
                still[i] = active ? 0 : still[i] + 1;
                bool near = a.Right > camera.X - 48 && a.Left < camera.X + 368 && a.Bottom > camera.Y - 48 && a.Top < camera.Y + 228;
                if (a.Depth != b.Depth) wrong++;
                for (int k = 0; k < fast.Images[i].Count; k++) {
                    if (fast.Images[i][k].Visible != slow.Images[i][k].Visible) wrong++;
                    if ((near || still[i] >= 2) && fast.Images[i][k].Scale != slow.Images[i][k].Scale) wrong++;
                    compared++;
                }
            }
            for (int i = 0; i < fast.Extra.Count; i++) if (fast.Extra[i].Depth != slow.Extra[i].Depth || fast.Extra[i].Visible != slow.Extra[i].Visible) wrong++;
        }
        may.SetValue(null, true);
        Console.WriteLine($"        {compared} images comparees, {bouncing} blocs en rebond, {wrong} wrong ; {time[0] / 4000:F3} ms par image instead of {time[1] / 4000:F3}");
        if (wrong > 0 || bouncing == 0) throw new Exception("different results");
    }
}

static class AtlasCache {
    const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    public static void Run() {
        var atlas = new Monocle.Atlas();
        var textures = (Dictionary<string, Monocle.MTexture>) typeof(Monocle.Atlas).GetField("textures", all)!.GetValue(atlas)!;
        var expected = new Monocle.MTexture[10];
        for (int i = 0; i < 10; i++) {
            expected[i] = new Monocle.MTexture();
            textures[$"anim/frame0{i}"] = expected[i];
        }
        int wrong = 0;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int i = 0; i < 500_000; i++) {
            if (!ReferenceEquals(atlas.GetAtlasSubtexturesAt("anim/frame", 9), expected[9])) wrong++;
        }
        for (int i = 0; i < 50_000; i++) {
            int idx = i & 7;
            if (!ReferenceEquals(atlas.GetAtlasSubtexturesAt("anim/frame", idx), expected[idx])) wrong++;
        }
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        // Missing frame must stay null when no fallback is set
        if (atlas.GetAtlasSubtexturesAt("anim/frame", 99) != null) wrong++;
        // Replacement after ResetCaches must return the new texture
        var replacement = new Monocle.MTexture();
        textures["anim/frame09"] = replacement;
        atlas.ResetCaches();
        if (!ReferenceEquals(atlas.GetAtlasSubtexturesAt("anim/frame", 9), replacement)) wrong++;
        // Adding a texture must invalidate stale miss/count
        var extra = new Monocle.MTexture();
        textures["anim/frame10"] = extra;
        if (!ReferenceEquals(atlas.GetAtlasSubtexturesAt("anim/frame", 10), extra)) wrong++;
        Console.WriteLine($"        550000 lookups in {ms:F1} ms, {wrong} wrong");
        if (wrong > 0) throw new Exception("atlas subtexture cache mismatch");
    }
}
