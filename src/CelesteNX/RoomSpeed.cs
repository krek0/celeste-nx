using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Celeste;
using Celeste.Mod;
using Microsoft.Xna.Framework;
using Monocle;

namespace CelesteNX;

/// <summary>
/// A faster console, only in the rooms that do not reach 60 frames per second without it, and only as much as they need.
/// SpeedChooser says how much for the processor, ChipChooser for the graphics chip. It remembers what each room needed, so that the next visit starts right.
/// The speeds are Nintendo's own (host/clocks.c). Works for every map, without knowing any.
/// </summary>
internal static class RoomSpeed {
    private const int Processor = 0, Chip = 1, Memory = 2;
    [DllImport("__Internal")] private static extern uint CelesteSetSpeed(int part, uint mhz);
    [DllImport("__Internal")] private static extern uint CelesteSpeed(int part);
    [DllImport("__Internal")] private static extern int CelesteHandheld();
    [DllImport("__Internal")] private static extern int CelesteChipLoad();

    private const int Pictures = 12;

    /// <summary>For the measurements.</summary>
    public static int Step => chooser.Step;
    public static double Share => chooser.Share;
    public static int ChipStep => chip.Step;
    /// <summary>What one picture asked of the graphics chip lately, in milliseconds. 0 when unknown.</summary>
    public static double ChipWork { get; private set; }
    public static int Changes { get; private set; }
    public static bool Held { get; set; }

    /// <summary>What the console really runs at now, in MHz. Null if it does not say.</summary>
    public static (uint Processor, uint Memory, uint Chip)? Now => !missing && CelesteSpeed(Processor) is > 0 and var processor && CelesteSpeed(Memory) is > 0 and var memory ? (processor, memory, CelesteSpeed(Chip)) : null;

    private static readonly SpeedChooser chooser = new();
    private static readonly ChipChooser chip = new();
    private static readonly Dictionary<string, (int Step, double Share, int Chip)> known = new(StringComparer.Ordinal);
    private static string room = "";
    private static LevelData? lastLevelData;
    private static long updateTicks, drawTicks, start, last, longest, longestWork, pictureWork;
    private static int updates, draws, look, loads, load;
    private static bool missing, learned, longReload;
    private static uint processorNow, chipNow;
    private static string Name(int step) => $"{SpeedChooser.Steps[step].Processor}/{SpeedChooser.Steps[step].Memory}";
    private static string FilePath => Path.Combine(Everest.Loader.PathCache, "CelesteNX", "speeds.txt");

    public static void Load() {
        try { CelesteHandheld(); CelesteSetSpeed(Processor, 0); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { missing = true; return; }
        try {
            if (File.Exists(FilePath))
                foreach (string line in File.ReadAllLines(FilePath))
                    if (line.Split('\t') is [var name, var speed, var share, .. var rest] && Array.FindIndex(SpeedChooser.Steps, s => $"{s.Processor}/{s.Memory}" == speed) is >= 0 and int step
                        && double.TryParse(share, CultureInfo.InvariantCulture, out double value))
                        known[name] = (step, value, rest is [var chips] ? Math.Max(0, Array.FindIndex(ChipChooser.Steps, s => $"{s.Chip}/{s.Memory}" == chips)) : 0);
        } catch (Exception e) { Logger.Warn("CelesteNX", $"Speeds of the rooms unknown: {e.Message}"); }
        On.Monocle.Engine.Update += Update;
        On.Monocle.Engine.RenderCore += Draw;
        On.Celeste.Level.Reload += Reload;
        On.Celeste.Celeste.OnSceneTransition += SceneTransition;
    }

    public static void Unload() {
        if (missing) return;
        On.Monocle.Engine.Update -= Update;
        On.Monocle.Engine.RenderCore -= Draw;
        On.Celeste.Level.Reload -= Reload;
        On.Celeste.Celeste.OnSceneTransition -= SceneTransition;
        Usual();
    }

    // How long this thread really ran since it started, without what it waited for: another thread, the graphics chip, a cleaning of the memory.
    [DllImport("__Internal")] private static extern long CelesteRunningTime();
    private static bool waits = true;
    private static long Running() {
        if (waits) {
            try { if (CelesteRunningTime() is > 0 and var time) return (long) (time * (Stopwatch.Frequency / 1e9)); } catch (EntryPointNotFoundException) { }
            waits = false;
        }
        return Stopwatch.GetTimestamp();
    }

    private static void Update(On.Monocle.Engine.orig_Update orig, Engine self, GameTime time) {
        long before = Running();
        orig(self, time);
        before = Running() - before;
        updateTicks += before; pictureWork += before; updates++;
    }

    private static void Draw(On.Monocle.Engine.orig_RenderCore orig, Engine self) {
        if (Engine.Scene is Level current && !ReferenceEquals(current.Session.LevelData, lastLevelData))
            EnterRoom(current, Stopwatch.GetTimestamp());
        long before = Running();
        orig(self);
        before = Running() - before;
        long end = Stopwatch.GetTimestamp();
        drawTicks += before; pictureWork += before;
        // One long picture is not a heavy room: a new object, a method compiled. It is left aside.
        if (last != 0 && end - last > longest) (longest, longestWork) = (end - last, pictureWork);
        last = end; pictureWork = 0;
        // How busy the graphics chip was during the last 1/60 s, in thousandths. Asking takes 0.1 ms: one picture in three, as a fog is
        // drawn every second, fourth or eighth one.
        if (draws % 3 == 0 && Engine.Scene is Level && CelesteChipLoad() is >= 0 and var busy) { load += Math.Min(busy, 1000); loads++; }
        if (++draws >= Pictures && updates > 0) { Decide(end); Forget(end); }
    }

    private static void Forget(long now) { start = last = now; updateTicks = drawTicks = longest = longestWork = pictureWork = 0; updates = draws = loads = load = 0; }

    private static void Decide(long now) {
        if (start == 0) return;
        double ms = 1000.0 / Stopwatch.Frequency, picture = (now - start - longest) * ms / (draws - 1);
        ChipWork = loads > 0 ? load / 1000.0 / loads * picture : 0;
        if (Held) return;
        if (!NxModule.Options.FasterInHeavyRooms || Engine.Scene is not Level level) { Usual(); return; }
        // In the dock the memory is at 1600 already, and the chip at 768.
        bool handheld = CelesteHandheld() != 0;
        chip.Highest = handheld ? ChipChooser.Steps.Length - 1 : 0;
        chooser.Lowest = !handheld || ChipChooser.Steps[chip.Step].Memory != 0 ? 1 : 0;
        string here = level.Session.Area.SID + "/" + level.Session.Level;
        if (here != room) { EnterRoom(level, now); return; }
        double seconds = (now - start) / (double) Stopwatch.Frequency;
        // One update and one drawing. The longest picture goes with the updates that it holds.
        double rest = 1 - longestWork / (double) Math.Max(1, updateTicks + drawTicks), kept = (draws - 1) / (double) draws;
        bool changed = loads > 0 && chip.Look(seconds, ChipWork, SpeedChooser.Steps[Step].Memory);
        // When even the best speed of the chip gives 50 pictures, the processor only has to be ready for 50.
        double work = (updateTicks * ms / updates + drawTicks * ms / draws / chip.Pace) * Math.Min(1, rest / kept);
        picture /= chip.Pace;
        // Sleep, the dock and the HOME menu can bring the usual speeds back without a word.
        if ((Step > chooser.Lowest || ChipStep > 0) && ++look >= 10) {
            look = 0;
            if (processorNow != 0 && CelesteSpeed(Processor) != processorNow || chipNow != 0 && CelesteSpeed(Chip) != chipNow || CelesteSpeed(Memory) < WantedMemory) Ask();
        }
        if (chooser.Look(seconds, work, picture) | changed) { Changes++; Ask(); }
    }

    private static void EnterRoom(Level level, long now) {
        lastLevelData = level.Session.LevelData;
        if (Held || !NxModule.Options.FasterInHeavyRooms) return;
        string here = level.Session.Area.SID + "/" + level.Session.Level;
        if (here == room) return;
        bool handheld = CelesteHandheld() != 0;
        chip.Highest = handheld ? ChipChooser.Steps.Length - 1 : 0;
        Leave();
        room = here; longReload = false;
        (int step, double share, int chips) = known.GetValueOrDefault(here);
        (int, int) from = (Step, ChipStep);
        chip.Enter(chips);
        chooser.Lowest = !handheld || ChipChooser.Steps[chip.Step].Memory != 0 ? 1 : 0;
        chooser.Enter(step, share);
        if ((Step, ChipStep) != from) Ask();
        Forget(now);
    }

    private static void Leave() {
        if (room == "") return;
        // The faster memory alone is not worth a line when the chip asked for it.
        int most = chooser.Most > chooser.Lowest ? chooser.Most : 0;
        var before = known.GetValueOrDefault(room);
        // The dock says nothing about the chip in the hands.
        int chips = chip.Highest == 0 ? before.Chip : chip.Most;
        if (before.Step == most && before.Chip == chips) return;
        if (most > 0 || chips > 0) known[room] = (most, Share, chips); else known.Remove(room);
        learned = true;
    }

    private static void Usual() {
        if (Step == 0 && ChipStep == 0) return;
        chooser.Leave(); chip.Enter(0); Ask();
    }

    // A room that starts again is a stop, on a black screen. In most rooms it takes 40 ms and nobody sees it. In the largest ones it takes
    // a second or two: everything the processor has, during that time only, takes a third of it away.
    private static void Reload(On.Celeste.Level.orig_Reload orig, Level self) {
        bool faster = (longReload || RoomRestart.Expected > 0.2) && !Held && NxModule.Options.FasterInHeavyRooms;
        long begin = Stopwatch.GetTimestamp();
        if (faster) Ask(1785, 1600);
        try { orig(self); }
        finally {
            if (faster) Ask();
            longReload = Stopwatch.GetElapsedTime(begin).TotalSeconds > (faster ? 0.12 : 0.2);
            Forget(Stopwatch.GetTimestamp());
        }
    }

    // Before the loading mode of the console, which sets its own speeds.
    private static void SceneTransition(On.Celeste.Celeste.orig_OnSceneTransition orig, Celeste.Celeste self, Scene from, Scene to) {
        if (from is Level) {
            Leave();
            room = "";
            lastLevelData = null;
            Usual();
            if (learned) {
                learned = false;
                string[] lines = known.Select(k => FormattableString.Invariant($"{k.Key}\t{Name(k.Value.Step)}\t{k.Value.Share:0.00}\t{ChipChooser.Steps[k.Value.Chip].Chip}/{ChipChooser.Steps[k.Value.Chip].Memory}")).ToArray();
                Task.Run(() => {
                    try { File.WriteAllLines(FilePath, lines); }
                    catch (Exception e) { Logger.Warn("CelesteNX", $"Speeds of the rooms not saved: {e.Message}"); }
                });
            }
        }
        orig(self, from, to);
        Forget(Stopwatch.GetTimestamp());
    }

    private static uint WantedMemory => Math.Max(SpeedChooser.Steps[Step].Memory, ChipChooser.Steps[ChipStep].Memory);
    private static void Ask() {
        Ask(SpeedChooser.Steps[Step].Processor, WantedMemory);
        chipNow = CelesteSetSpeed(Chip, ChipChooser.Steps[ChipStep].Chip);
    }
    private static void Ask(uint processor, uint memory) {
        CelesteSetSpeed(Memory, memory); processorNow = CelesteSetSpeed(Processor, processor); look = 0;
    }
}
