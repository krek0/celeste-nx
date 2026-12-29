using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.InteropServices;
using Celeste;
using Celeste.Mod;
using Monocle;

namespace CelesteNX;

/// <summary>
/// .NET compiles the methods used the most a second time, better, while the game is played: several thousand in the first map,
/// for about ten seconds, and the game is slow meanwhile. They are nearly the same ones each time.
/// Remember them, and ask for them in the menus of the next launch, when a core has nothing to do.
/// Methods called for the first time wait for a quick compilation too: a first death needs several hundred of them at once, a map
/// even more. They are in a second list, prepared before the other one. What the mods added to the game is prepared without having been
/// called before (HookedMethods).
/// </summary>
internal static class HotMethods {
    private const string Header = "2";
    private const int Most = 12000, Group = 24;
    private unsafe delegate int Source(nint* methods, int start, int max);

    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe int CelesteHotMethods(nint* methods, int start, int max);
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe int CelesteOptimizeEarly(nint* methods, int count);
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CelesteBetterCompilations();
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CelesteRefusedCompilations();
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe int CelesteFirstMethods(nint* methods, int start, int max);
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe int CelestePrepareMethods(nint* methods, int count);

    private readonly record struct Place(Guid Module, int Token);

    private static volatile bool stop;
    private static bool loaded;
    // Only used by the thread below.
    private static Known hot = null!, first = null!;

    public static unsafe void Load(string folder) {
        if (loaded) return;
        loaded = true;
        hot = new Known(Path.Combine(folder, "hot-methods.txt"), CelesteHotMethods);
        first = new Known(Path.Combine(folder, "first-methods.txt"), CelesteFirstMethods);
        new Thread(Run) { IsBackground = true, Name = "Hot methods", Priority = ThreadPriority.Lowest }.Start();
    }

    public static void Unload() => stop = true;

    // Playing or loading a map: leave the processor and JIT lock to the game.
    private static bool Playing => Engine.Scene is Level;
    private static bool Busy => Engine.Scene is Level or LevelLoader;

    private static void Run() {
        try {
            while (Engine.Scene is not (Overworld or LevelLoader or Level)) { if (stop) return; Thread.Sleep(100); }
            List<Place> hotBefore = hot.Read(), firstBefore = first.Read();
            first.Look();
            Prepare(firstBefore, hotBefore);
            Ask(hotBefore);
            // Last, and not at the same time: two cores busy make the list of saves half a second late. At the first launch there is nothing before it.
            // On its own thread, because it waits while somebody plays, and what is played has to be noted.
            new Thread(PrepareHooked) { IsBackground = true, Name = "Hooked methods", Priority = ThreadPriority.Lowest }.Start();
            // Those of this session first, then the ones that were not asked for.
            hot.Look();
            hot.Add(hotBefore);
            first.Look();
            first.Add(firstBefore);
            // At the end of each map, and a few times in each of them. Not while loading: the card is busy.
            bool pendingSave = false;
            for (int time = 0; !stop; ) {
                Thread.Sleep(500);
                bool playing = Playing, loading = Engine.Scene is LevelLoader;
                if (!playing && time > 0) pendingSave = true;
                time = playing ? time + 1 : 0;
                if (loading) continue;
                bool periodic = time == 30 || time == 120 || (time > 0 && time % 600 == 0);
                if (!pendingSave && !periodic) continue;
                pendingSave = false;
                hot.Look();
                hot.Write();
                first.Look();
                first.Write();
            }
        } catch (EntryPointNotFoundException) {
            Logger.Info("CelesteNX", "This launcher cannot compile methods ahead");
        } catch (Exception e) {
            Logger.Warn("CelesteNX", $"Methods are not compiled ahead: {e}");
        }
    }

    // The game and FNA keep the same version id each time they are patched, although the methods get other numbers.
    // The start of the metadata has the sizes of all its tables: a method more or less changes it.
    private static readonly Dictionary<Module, Guid> identities = new();
    private static unsafe Guid Identity(Module module) {
        if (identities.TryGetValue(module, out Guid id)) return id;
        id = module.ModuleVersionId;
        if (module.Assembly.TryGetRawMetadata(out byte* blob, out int length)) {
            var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            hash.AppendData(id.ToByteArray());
            hash.AppendData(BitConverter.GetBytes(length));
            hash.AppendData(new ReadOnlySpan<byte>(blob, Math.Min(length, 1024)));
            id = new Guid(hash.GetHashAndReset().AsSpan(0, 16));
        }
        return identities[module] = id;
    }

    private static Dictionary<Guid, Module> Modules() {
        var modules = new Dictionary<Guid, Module>();
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            if (!assembly.IsDynamic) modules.TryAdd(Identity(assembly.ManifestModule), assembly.ManifestModule);
        return modules;
    }

    // The method, or 0 if it is no longer there.
    private static nint Find(Dictionary<Guid, Module> modules, Place place) {
        if (!modules.TryGetValue(place.Module, out Module? module)) return 0;
        try {
            // The compiler of .NET cannot do anything with a method whose types are not chosen yet, and stops the game.
            return module.ResolveMethod(place.Token) is { ContainsGenericParameters: false, IsAbstract: false } method ? method.MethodHandle.Value : 0;
        } catch (Exception e) when (e is ArgumentException or NotSupportedException or TypeLoadException or FileNotFoundException or BadImageFormatException) { return 0; }
    }

    // On this thread. Those of the other list get better code at once.
    private static unsafe void Prepare(List<Place> wanted, List<Place> others) {
        if (wanted.Count == 0) return;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        Dictionary<Guid, Module> modules = Modules();
        var better = new HashSet<Place>(others);
        int prepared = 0, gone = 0, left = 0;
        foreach (Place place in wanted) {
            while (Busy && !stop) Thread.Sleep(250);
            if (stop) return;
            if (better.Contains(place)) { left++; continue; }
            nint method = Find(modules, place);
            if (method == 0) gone++;
            else prepared += CelestePrepareMethods(&method, 1);
        }
        Logger.Info("CelesteNX", $"Methods prepared: {prepared} of {wanted.Count}, {left} in the other list, {gone} no longer there, in {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalSeconds:F1} s");
    }

    // What the mods added to the game. Those that were prepared above, or called, take no time.
    private static unsafe void PrepareHooked() {
        try {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            int prepared = 0, all = 0;
            foreach (MethodBase hooked in HookedMethods.List()) {
                while (Busy && !stop) Thread.Sleep(250);
                if (stop) return;
                nint method = hooked.MethodHandle.Value;
                all++; prepared += CelestePrepareMethods(&method, 1);
            }
            Logger.Info("CelesteNX", $"Methods of the hooks prepared: {prepared} of {all}, in {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalSeconds:F1} s");
        } catch (Exception e) {
            Logger.Warn("CelesteNX", $"Methods of the hooks not prepared: {e}");
        }
    }

    private static unsafe void Ask(List<Place> wanted) {
        if (wanted.Count == 0) return;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        Dictionary<Guid, Module> modules = Modules();
        nint* methods = stackalloc nint[Group], before = stackalloc nint[Group];
        int asked = 0, gone = 0, count = 0, countBefore = 0, simple = 0;
        for (int i = 0; i < wanted.Count && !stop; i++) {
            if ((methods[count] = Find(modules, wanted[i])) != 0) count++;
            else gone++;
            if (count < Group && i < wanted.Count - 1) continue;
            while (Busy && !stop) Thread.Sleep(250);
            // A few at a time: what the game itself asks for does not wait long behind them.
            int done = CelesteBetterCompilations(), queued = CelesteOptimizeEarly(methods, count);
            asked += queued;
            for (int wait = 0; wait < 400 && CelesteBetterCompilations() - done < queued - 4; wait++) Thread.Sleep(5);
            // .NET refuses some of them, when a class they use did not start yet: these need the quick compilation, or the game would wait for it.
            // One group later, once the answer is known.
            simple += CelestePrepareMethods(before, countBefore);
            (countBefore, count) = (count, 0);
            for (int k = 0; k < countBefore; k++) before[k] = methods[k];
        }
        Thread.Sleep(50);
        simple += CelestePrepareMethods(before, countBefore);
        Logger.Info("CelesteNX", $"Methods compiled ahead: {asked} of {wanted.Count}, {CelesteRefusedCompilations()} too early, {simple} ready for a first call, {gone} no longer there, in {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalSeconds:F1} s");
    }

    /// <summary>What was compiled in the last games, in order, and the file it is kept in.</summary>
    private sealed class Known(string path, Source source) {
        private readonly List<Place> places = new();
        private readonly HashSet<Place> known = new();
        private int seen, saved;

        private void Add(Place place) { if (places.Count < Most && known.Add(place)) places.Add(place); }
        public void Add(List<Place> more) { foreach (Place place in more) Add(place); }

        public unsafe void Look() {
            nint* methods = stackalloc nint[256];
            for (int count; (count = source(methods, seen, 256)) > 0; seen += count)
                for (int i = 0; i < count; i++) {
                    try {
                        if (MethodBase.GetMethodFromHandle(RuntimeMethodHandle.FromIntPtr(methods[i])) is { } method && !method.Module.Assembly.IsDynamic)
                            Add(new Place(Identity(method.Module), method.MetadataToken));
                    } catch (Exception e) when (e is ArgumentException or NotSupportedException or TypeLoadException or FileNotFoundException) { }
                }
        }

        public List<Place> Read() {
            var list = new List<Place>();
            if (!File.Exists(path)) return list;
            var modules = new List<Guid>();
            using var reader = new StreamReader(path);
            if (reader.ReadLine() != Header) return list;
            while (reader.ReadLine() is { } line) {
                int space = line.IndexOf(' ');
                if (space < 0) { if (!Guid.TryParse(line, out Guid module)) return list; modules.Add(module); continue; }
                if (!int.TryParse(line.AsSpan(0, space), out int index) || (uint) index >= modules.Count
                    || !int.TryParse(line.AsSpan(space + 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int token)) return list;
                list.Add(new Place(modules[index], token));
            }
            return list;
        }

        public void Write() {
            if (places.Count < saved + 50) return;
            saved = places.Count;
            try {
                var indexes = new Dictionary<Guid, int>();
                var text = new System.Text.StringBuilder(Header).Append('\n');
                foreach (Place place in places) {
                    if (!indexes.TryGetValue(place.Module, out int index)) {
                        indexes.Add(place.Module, index = indexes.Count);
                        text.Append(place.Module.ToString("D")).Append('\n');
                    }
                    text.Append(index).Append(' ').Append(place.Token.ToString("x", CultureInfo.InvariantCulture)).Append('\n');
                }
                File.WriteAllText(path + ".new", text.ToString());
                File.Move(path + ".new", path, true);
            } catch (IOException e) { Logger.Warn("CelesteNX", $"Known methods not saved: {e.Message}"); }
        }
    }
}
