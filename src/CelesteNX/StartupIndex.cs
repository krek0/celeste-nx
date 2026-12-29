using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime;
using Celeste.Mod;
using Celeste;
using Celeste.Mod.Core;
using Celeste.Mod.Helpers;
using Monocle;
using MonoMod.RuntimeDetour;

namespace CelesteNX;

/// <summary>
/// Shortens startup without changing what is loaded:
/// remembers archive hashes, remembers PNG sizes, and parses maps from memory.
/// Everything unknown or unexpected goes through the original code.
/// </summary>
internal sealed class StartupIndex {
    private delegate byte[] orig_GetChecksum(string path);
    private delegate bool orig_Preload(VirtualTexture self, bool force);
    private delegate BinaryPacker.Element orig_FromBinary(string filename);
    private delegate void orig_Loader(LevelLoader self, Session session, Microsoft.Xna.Framework.Vector2? start);
    private delegate void orig_Open(ZipModAsset self, out Stream stream, out bool isSection);
    private delegate void hook_Open(orig_Open orig, ZipModAsset self, out Stream stream, out bool isSection);

    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private readonly List<Hook> hooks = new();
    private readonly ConcurrentDictionary<string, ZipIndex?> indexes = new(StringComparer.Ordinal);
    private Action<VirtualTexture, int> setWidth = null!, setHeight = null!;
    private Func<VirtualTexture, bool> shouldForceLazyLoad = null!, getForceLazyLoad = null!;
    private Action<VirtualTexture, bool> setForceLazyLoad = null!;
    private Func<VirtualTexture, ModAsset?> getMetadata = null!;
    [ThreadStatic]
    private static string? lastArchivePath;
    [ThreadStatic]
    private static ZipIndex? lastArchiveIndex;
    private readonly MapReader reader = new();
    private readonly List<string> used = new();
    private int hashHits, hashMisses, sizeHits, sizeMisses, maps;
    private long hashTicks;
    private Func<string, string> modize = null!;
    private bool readAhead, reading;
    private GCLatencyMode latency = GCLatencyMode.Interactive;
    private static string OrderPath => Path.Combine(Folder, "maps.txt");
    private static string Folder => Path.Combine(Everest.Loader.PathCache, "CelesteNX");

    public void Load() {
        LoadBoost.Load();
        try { LoadGroup.LoadInner(); }
        catch (Exception e) { Logger.Warn("CelesteNX", $"Hooks added while levels load stay separate: {e}"); }
        // Nearly everything allocated while loading stays: look through all of it in the background. (LowLatency would collect every 256 KB.)
        latency = GCSettings.LatencyMode;
        try { GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency; }
        catch (InvalidOperationException e) { Logger.Warn("CelesteNX", $"Collections not reduced while loading: {e.Message}"); }
        Directory.CreateDirectory(Folder);
        Try("checksums", () => new Hook(typeof(Everest).GetMethod(nameof(Everest.GetChecksum), new[] { typeof(string) })!,
            (Func<orig_GetChecksum, string, byte[]>) GetChecksum));
        Try("image sizes", () => {
            Type texture = typeof(VirtualTexture);
            setWidth = texture.GetProperty("Width", Any)!.GetSetMethod(true)!.CreateDelegate<Action<VirtualTexture, int>>();
            setHeight = texture.GetProperty("Height", Any)!.GetSetMethod(true)!.CreateDelegate<Action<VirtualTexture, int>>();
            FieldInfo forceField = texture.GetField("_Texture_ForceLazyLoad", Any) ?? throw new MissingFieldException("_Texture_ForceLazyLoad");
            FieldInfo metaField = texture.GetField("Metadata", Any) ?? throw new MissingFieldException("Metadata");
            getForceLazyLoad = MakeGetter<VirtualTexture, bool>(forceField);
            setForceLazyLoad = MakeSetter<VirtualTexture, bool>(forceField);
            getMetadata = MakeGetter<VirtualTexture, ModAsset?>(metaField);
            shouldForceLazyLoad = typeof(Everest.Events.VirtualTexture).GetMethod("OnShouldForceLazyLoad", Any)!
                .CreateDelegate<Func<VirtualTexture, bool>>();
            return new Hook(texture.GetMethod("Preload", Any, new[] { typeof(bool) })!,
                (Func<orig_Preload, VirtualTexture, bool, bool>) Preload);
        });
        try { ReadContentSizes(); }
        catch (Exception e) { Logger.Warn("CelesteNX", $"Sizes of the game's images unknown: {e.Message}"); }
        Try("maps", () => new Hook(typeof(ZipModAsset).GetMethod("Open", Any)!, (hook_Open) Open));
        Try("reading maps ahead", () => {
            modize = typeof(FileProxy).GetMethod("_Modize", Any)!.CreateDelegate<Func<string, string>>();
            readAhead = true;
            return new Hook(typeof(BinaryPacker).GetMethod(nameof(BinaryPacker.FromBinary))!, (Func<orig_FromBinary, string, BinaryPacker.Element>) FromBinary);
        });
        // Before the hooks of every other mod, so that images they load at this point are already on their way.
        Try("images of maps", () => new Hook(typeof(LevelLoader).GetConstructor(Any, new[] { typeof(Session), typeof(Microsoft.Xna.Framework.Vector2?) })!,
            (Action<orig_Loader, LevelLoader, Session, Microsoft.Xna.Framework.Vector2?>) ((orig, self, session, start) => { SwitchTextures.Begin(session); orig(self, session, start); }),
            new DetourConfig("CelesteNX", int.MaxValue)));
        On.Celeste.Celeste.LoadContent += LoadContent;
        Everest.Events.GameLoader.OnLoadThread += Save;
    }

    public void Initialize() {
        try { GroupedHooks.Load(); }
        catch (Exception e) { Logger.Warn("CelesteNX", $"Hooks of Extended Variant Mode stay separate: {e}"); }
        try { LoadGroup.LoadOuter(); }
        catch (Exception e) { Logger.Warn("CelesteNX", $"Hooks added while levels load stay separate: {e}"); }
        HotMethods.Load(Folder);
        StartReading();
    }

    private void LoadContent(On.Celeste.Celeste.orig_LoadContent orig, Celeste.Celeste self) {
        StartReading();
        orig(self);
    }

    // Every mod is loaded and the game still has its images and sounds to open: start on the maps.
    private void StartReading() {
        if (!readAhead || reading) return;
        reading = true;
        try {
            // In the order the game used them last time.
            string[] known = File.Exists(OrderPath) ? File.ReadAllLines(OrderPath) : [];
            var rank = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < known.Length; i++) rank.TryAdd(known[i], i);
            ModAsset[] maps;
            lock (Everest.Content.Map)
                maps = Everest.Content.Map.Values.Where(a => a.Type == typeof(AssetTypeMap) && (known.Length == 0 || rank.ContainsKey(a.PathVirtual))).Distinct().ToArray();
            // The game opens its own maps first, unless a mod replaces them.
            string own = Path.Combine(Engine.ContentDirectory, "Maps");
            IEnumerable<object> first = Directory.Exists(own) ? Directory.GetFiles(own, "*.bin").Order(StringComparer.Ordinal) : [];
            reader.Start(first.Where(f => !Everest.Content.TryGet(modize((string) f), out _)).Concat(maps.OrderBy(a => rank.GetValueOrDefault(a.PathVirtual))));
        } catch (Exception e) { Logger.Warn("CelesteNX", $"Maps not read ahead: {e}"); }
    }

    private BinaryPacker.Element FromBinary(orig_FromBinary orig, string filename) {
        if (readAhead) {
            BinaryPacker.Element? root;
            if (Everest.Content.TryGet(modize(filename), out ModAsset asset)) {
                lock (used) used.Add(asset.PathVirtual);
                root = reader.Take(asset);
            } else root = reader.Take(filename);
            if (root != null) return root;
        }
        return orig(filename);
    }

    public void Unload() {
        Everest.Events.GameLoader.OnLoadThread -= Save;
        On.Celeste.Celeste.LoadContent -= LoadContent;
        LoadBoost.Unload();
        HotMethods.Unload();
        GroupedHooks.Unload();
        LoadGroup.Unload();
        foreach (Hook hook in hooks) hook.Dispose();
        hooks.Clear();
    }

    private void Try(string what, Func<Hook> install) {
        try { hooks.Add(install()); }
        catch (Exception e) { Logger.Warn("CelesteNX", $"No shortcut for {what}, original code kept: {e}"); }
    }

    private static string IndexPath(string archive) => Path.Combine(Folder, Path.GetFileName(archive) + ".idx");

    private static Func<TTarget, TValue> MakeGetter<TTarget, TValue>(FieldInfo field) {
        var dm = new DynamicMethod("get_" + field.Name, typeof(TValue), [typeof(TTarget)], typeof(TTarget), true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, field);
        il.Emit(OpCodes.Ret);
        return dm.CreateDelegate<Func<TTarget, TValue>>();
    }

    private static Action<TTarget, TValue> MakeSetter<TTarget, TValue>(FieldInfo field) {
        var dm = new DynamicMethod("set_" + field.Name, typeof(void), [typeof(TTarget), typeof(TValue)], typeof(TTarget), true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Stfld, field);
        il.Emit(OpCodes.Ret);
        return dm.CreateDelegate<Action<TTarget, TValue>>();
    }

    private ZipIndex? Get(string archive) {
        if (ReferenceEquals(lastArchivePath, archive) || lastArchivePath == archive)
            return lastArchiveIndex;
        ZipIndex? result = indexes.GetOrAdd(archive, static path => {
            try {
                using var hasher = XXHash64.Create();
                ZipIndex? index = ZipIndex.Identify(path, hasher);
                if (index == null) return null;
                try { index.Read(IndexPath(path)); }
                catch (Exception e) { Logger.Warn("CelesteNX", $"Unreadable index for {path}, rebuilding it: {e.Message}"); }
                return index;
            } catch (Exception e) {
                Logger.Warn("CelesteNX", $"Cannot index {path}: {e.Message}");
                return null;
            }
        });
        lastArchivePath = archive;
        lastArchiveIndex = result;
        return result;
    }

    private byte[] GetChecksum(orig_GetChecksum orig, string path) {
        // Only installed archives: a file that was just downloaded must really be read.
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
            Path.GetDirectoryName(Path.GetFullPath(path)) != Path.GetFullPath(Everest.Loader.PathMods)) return orig(path);
        long start = Stopwatch.GetTimestamp();
        try {
            ZipIndex? index = Get(path);
            if (index?.Hash is { } known) { hashHits++; return (byte[]) known.Clone(); }
            hashMisses++;
            byte[] hash = orig(path);
            if (index != null) { index.Hash = (byte[]) hash.Clone(); index.Changed = true; }
            return hash;
        } finally { Interlocked.Add(ref hashTicks, Stopwatch.GetTimestamp() - start); }
    }

    // Sizes of the game's own images, by path in Content.
    private readonly ConcurrentDictionary<string, (int Width, int Height)> contentSizes = new(StringComparer.Ordinal);
    private bool contentChanged;
    private static string ContentPath => Path.Combine(Folder, "content.txt");

    private void ReadContentSizes() {
        if (!File.Exists(ContentPath)) return;
        foreach (string line in File.ReadAllLines(ContentPath)) {
            string[] parts = line.Split('\t');
            if (parts.Length == 3 && int.TryParse(parts[1], out int width) && int.TryParse(parts[2], out int height))
                contentSizes[parts[0]] = (width, height);
        }
    }

    private bool PreloadContent(orig_Preload orig, VirtualTexture self, bool force) {
        if (!contentSizes.TryGetValue(self.Path, out var size)) {
            bool loaded = orig(self, force);
            if (loaded && self.Width > 0 && self.Height > 0) { contentSizes[self.Path] = (self.Width, self.Height); contentChanged = true; }
            return loaded;
        }
        return Known(self, force, size);
    }

    private bool Preload(orig_Preload orig, VirtualTexture self, bool force) {
        if (self.Path is { } path && (path.EndsWith(".data", StringComparison.Ordinal) || path.EndsWith(".png", StringComparison.Ordinal)))
            return PreloadContent(orig, self, force);
        if (getMetadata(self) is not ZipModAsset { Format: "png" } asset || !string.IsNullOrEmpty(self.Path) ||
            Get(asset.Source.Path) is not { } index) return orig(self, force);
        if (!index.Sizes.TryGetValue(asset.Path, out var size)) {
            bool loaded = orig(self, force);
            if (loaded && self.Width > 0 && self.Height > 0) {
                Interlocked.Increment(ref sizeMisses);
                index.Sizes[asset.Path] = (self.Width, self.Height);
                index.Changed = true;
            }
            return loaded;
        }
        return Known(self, force, size);
    }

    // Same decisions as Everest's Preload, minus opening the image.
    private bool Known(VirtualTexture self, bool force, (int Width, int Height) size) {
        bool lazy = false;
        if (!force) setForceLazyLoad(self, lazy = shouldForceLazyLoad(self));
        else lazy = getForceLazyLoad(self);
        if (!CoreModule.Settings.LazyLoading && !lazy && !force) return false;
        setWidth(self, size.Width);
        setHeight(self, size.Height);
        Interlocked.Increment(ref sizeHits);
        return true;
    }

    private void Open(orig_Open orig, ZipModAsset self, out Stream stream, out bool isSection) {
        orig(self, out stream, out isSection);
        if (!self.Path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) || stream.Length > 64 << 20) return;
        // Maps are parsed a few bytes at a time: do that from memory instead of through the archive.
        var content = new byte[(int) stream.Length];
        using (stream) stream.ReadExactly(content);
        stream = new MemoryStream(content, 0, content.Length, false, true);
        Interlocked.Increment(ref maps);
    }

    private void Save() {
        GCSettings.LatencyMode = latency;
        long start = Stopwatch.GetTimestamp();
        foreach (var (archive, index) in indexes) {
            if (index is not { Changed: true }) continue;
            try { index.Write(IndexPath(archive)); }
            catch (Exception e) { Logger.Warn("CelesteNX", $"Cannot save the index of {archive}: {e.Message}"); }
        }
        if (contentChanged) {
            try { File.WriteAllLines(ContentPath, contentSizes.Select(s => $"{s.Key}\t{s.Value.Width}\t{s.Value.Height}")); contentChanged = false; }
            catch (Exception e) { Logger.Warn("CelesteNX", $"Cannot save the sizes of the game's images: {e.Message}"); }
        }
        if (readAhead) {
            // Later calls are reloads: the file may have changed, so they go through the game.
            readAhead = false; reader.Stop();
            try { File.WriteAllLines(OrderPath, used.Distinct()); }
            catch (Exception e) { Logger.Warn("CelesteNX", $"Cannot save the order of maps: {e.Message}"); }
            Logger.Info("CelesteNX", $"maps read ahead {reader.Hits}, by the game {reader.Misses}; reading {reader.ReadTicks * 1000 / Stopwatch.Frequency} ms on other cores, waited {reader.WaitTicks * 1000 / Stopwatch.Frequency} ms");
        }
        Logger.Info("CelesteNX", $"hashes {hashHits} known, {hashMisses} read, {hashTicks * 1000 / Stopwatch.Frequency} ms; " +
            $"image sizes {sizeHits} known, {sizeMisses} read; maps {maps}; saved in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:0} ms");
    }
}
