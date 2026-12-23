namespace CelesteNX;

/// <summary>
/// The lowest speed at which a room keeps 60 frames per second. Only the reasoning: RoomSpeed measures and asks the console, tests/speeds tries it on a PC.
/// The work of a picture has a part that follows the processor and one that does not (it waits for the memory). How much of each changes a lot
/// from a room to another: 35 % follows in Hydro, 73 % in xlibiza. Two speeds in the same room are enough to know, and then the time at any other
/// speed can be computed instead of tried. (Lo, Song and Suh, "Prediction-Guided Performance-Energy Trade-off for Interactive Applications", 2015.)
/// The work only counts the time when the processor really runs: when it is long, a faster one helps, whatever the picture before was.
/// Comparing before and after is not a proof: somebody who runs is already in a heavier place, and the speed that he needs looked useless.
/// </summary>
internal sealed class SpeedChooser {
    /// <summary>MHz of the processor and of the memory, 0 for the usual 1020 and 1331. The memory comes first: it gives as much as 200 MHz of processor.</summary>
    public static readonly (uint Processor, uint Memory)[] Steps = [(0, 0), (0, 1600), (1122, 1600), (1224, 1600), (1326, 1600), (1428, 1600), (1581, 1600)];

    // Milliseconds. A picture lasts 16.7: one missed out of twelve is 18 on average. The work is one update and one drawing.
    private const double Late = 17.2, Busy = 15, Enough = 16, Tight = 16.2;
    // The faster memory takes 4 to 6 % of the work away, whatever the room.
    private const double Memory = 1.05;
    public const double UnknownShare = 0.5;

    public int Step { get; private set; }
    /// <summary>The part of the work that follows the processor, at 1020 MHz.</summary>
    public double Share { get; private set; } = UnknownShare;
    /// <summary>In the dock the memory is at 1600 already: the first step is the usual speed there.</summary>
    public int Lowest { get; set; }
    /// <summary>The highest speed that this visit of the room needed.</summary>
    public int Most { get; private set; }

    // Somebody who stops for a moment starts again soon.
    private const double Patience = 6;
    private double calm, tight, heaviest, patience = Patience, sinceDown = 100, recent, workBefore, workAfter;
    private int settling, stepBefore;
    private bool shareMeasured;

    public void Enter(int step, double share) {
        calm = tight = heaviest = recent = 0; patience = Patience; sinceDown = 100; settling = 0;
        shareMeasured = share > 0; Share = shareMeasured ? share : UnknownShare;
        Step = Math.Max(step, Lowest); Most = Lowest;
    }

    public void Leave() { Step = 0; settling = 0; }

    private static double Slower(int step) => Steps[step].Processor == 0 ? 1 : 1020.0 / Steps[step].Processor;
    private static double Of(int step, double share) => (1 - share + share * Slower(step)) / (Steps[step].Memory == 0 ? 1 : Memory);
    private double At(int step, double work) => work * Of(step, Share) / Of(Step, Share);
    private int Needed(int from, double work) {
        while (from < Steps.Length - 1 && At(from, work) > Enough) from++;
        return from;
    }

    /// <summary>After a few pictures, without the longest one: how long they took in all, the work of one, and the time from one to the next, in
    /// milliseconds. True when the speed changes.</summary>
    public bool Look(double seconds, double work, double picture) {
        sinceDown += seconds;
        bool missed = picture > Late && work > Busy;
        if (settling > 0) {
            // The first look holds pictures of both speeds.
            if (settling < Settling) workAfter += work / (Settling - 1);
            if (--settling > 0) return false;
            Learn();
            recent = workAfter;
        }
        recent = recent == 0 || missed ? work : (recent + work) / 2;
        if (missed) {
            calm = heaviest = 0;
            if (Step == Steps.Length - 1) return false;
            if (sinceDown < 15) patience = Math.Min(patience * 2, 120);
            return Go(Needed(Math.Max(Step, Lowest) + 1, recent), true);
        }
        // No picture is missed yet, or one from time to time, but there is no room left for anything: 60 frames per second hang by a thread.
        tight = recent > Tight ? tight + seconds : 0;
        if (tight >= 2 && Step < Steps.Length - 1) return Go(Needed(Math.Max(Step, Lowest) + 1, recent), true);
        if (Step > Lowest && At(Step - 1, work) >= Enough) Most = Math.Max(Most, Step);
        if (Step <= Lowest || At(Step - 1, work) >= Enough) { calm = heaviest = 0; return false; }
        calm += seconds; heaviest = Math.Max(heaviest, work);
        if (calm < patience) return false;
        sinceDown = 0;
        return Go(shareMeasured ? Math.Min(Needed(Lowest, heaviest), Step - 1) : Step - 1, true);
    }

    private const int Settling = 3;

    private bool Go(int step, bool learn) {
        stepBefore = Step; workBefore = recent;
        calm = tight = heaviest = workAfter = recent = 0; settling = learn ? Settling : 0;
        if (step == Step) return false;
        Step = step;
        return true;
    }

    private void Learn() {
        double before = Slower(stepBefore), after = Slower(Step);
        // Two close speeds, or the same: the noise would be larger than the difference.
        if (Math.Abs(before - after) < 0.12) return;
        double ratio = workAfter * (Steps[Step].Memory == 0 ? 1 : Memory) / (workBefore * (Steps[stepBefore].Memory == 0 ? 1 : Memory));
        double share = (1 - ratio) / (1 - after - ratio * (1 - before));
        // Somebody moved in the meantime: this says something about the place, not about the speed.
        if (share is < 0.1 or > 1 or double.NaN) return;
        share = Math.Clamp(share, 0.15, 0.95);
        Share = shareMeasured ? (Share + share) / 2 : share;
        shareMeasured = true;
    }
}
