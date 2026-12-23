namespace CelesteNX;

/// <summary>
/// The lowest speed of the graphics chip at which it draws every picture in time. As SpeedChooser, which is about the processor: only the reasoning.
/// The console says how busy the chip is, so its work for one picture is known: a processor that is late does not look like a chip that is late.
/// Measured in Ghajestis and Brutal_Orchestra (Crossover Collab) at 307, 384 and 460 MHz and both speeds of the memory: about 60 % of this work
/// follows the chip and 40 % the memory. So one look is enough to compute what the other speeds would give.
/// </summary>
internal sealed class ChipChooser {
    /// <summary>MHz of the chip and of the memory, 0 for the usual 307 and 1331. The memory comes last: it costs more than it gives here.</summary>
    public static readonly (uint Chip, uint Memory)[] Steps = [(0, 0), (384, 0), (460, 0), (460, 1600)];

    // Milliseconds. A picture lasts 16.7.
    private const double Late = 16.2, Enough = 15.6, Patience = 6, Follows = 0.6;

    public int Step { get; private set; }
    /// <summary>The highest step there is: 0 in the dock, where the chip has its best speed already.</summary>
    public int Highest { get; set; } = Steps.Length - 1;
    /// <summary>The highest speed that this visit of the room needed.</summary>
    public int Most { get; private set; }
    /// <summary>How much longer than 1/60 s a picture takes at the best speed of the chip, 1 when it does not. More processor than this needs is lost.</summary>
    public double Pace { get; private set; } = 1;

    private double calm, late, heaviest, patience, sinceDown;
    private int settling;

    public ChipChooser() => Enter(0);
    public void Enter(int step) {
        Step = Math.Min(step, Highest); Most = 0; Pace = 1;
        calm = late = heaviest = 0; patience = Patience; sinceDown = 100; settling = 0;
    }

    private static double Of(int step, uint memory) {
        var (chip, own) = Steps[step];
        return Follows * 307 / (chip == 0 ? 307 : chip) + (1 - Follows) * 1331 / (Math.Max(own, memory) == 0 ? 1331 : Math.Max(own, memory));
    }

    /// <summary>After a few pictures: how long they took in all, in seconds, the work of the chip for one, in milliseconds, and the speed of the memory
    /// that the processor asked for. True when the speed changes.</summary>
    public bool Look(double seconds, double work, uint memory) {
        sinceDown += seconds;
        // These pictures hold some of the other speed.
        if (settling > 0) { settling--; return false; }
        double usual = work / Of(Step, memory), best = usual * Of(Highest, memory);
        Pace = (Pace + (best > Late ? Math.Min(best / Enough, 4) : 1)) / 2;
        if (Pace < 1.02) Pace = 1;
        if (work > Late) {
            calm = heaviest = 0; late += seconds;
            // Not for one explosion.
            if (Step >= Highest || late < 0.5) return false;
            if (sinceDown < 15) patience = Math.Min(patience * 2, 120);
            return Go(Needed(Step + 1, usual, memory));
        }
        late = 0;
        if (Step == 0) return false;
        if (usual * Of(Step - 1, memory) > Enough) { Most = Math.Max(Most, Step); calm = heaviest = 0; return false; }
        calm += seconds; heaviest = Math.Max(heaviest, usual);
        if (calm < patience) return false;
        sinceDown = 0;
        return Go(Math.Min(Needed(0, heaviest, memory), Step - 1));
    }

    private int Needed(int from, double usual, uint memory) {
        while (from < Highest && usual * Of(from, memory) > Enough) from++;
        return from;
    }

    private bool Go(int step) {
        calm = late = heaviest = 0; settling = 2;
        if (step > Step) Most = Math.Max(Most, step);
        Step = step;
        return true;
    }
}
