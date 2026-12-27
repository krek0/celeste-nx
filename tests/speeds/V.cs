using CelesteNX;

// Rooms as measured on the console: one update and one drawing at the usual speeds, in ms, and the part that follows the processor.
// "Load" is how heavy it is at that time. "Waits" is what is not work: the time goes to the graphics chip, and a faster processor changes nothing.
(string Name, double Update, double Draw, double Share, Func<double, double> Load, double Waits)[] rooms = [
    ("light room", 2.5, 2.8, 0.5, _ => 1, 0),
    ("xlibiza", 9.8, 6.8, 0.73, _ => 1, 0),
    ("expert lobby", 9.97, 8.5, 0.52, _ => 1, 0),
    ("Hydro", 9.75, 9.9, 0.355, _ => 1, 0),
    ("advanced lobby", 8.35, 8.15, 0.5, _ => 1, 0),
    ("all processor", 10, 9, 0.95, _ => 1, 0),
    ("all memory", 9, 8, 0.15, _ => 1, 0),
    ("heavy after 20 s", 9.97, 8.5, 0.52, t => t < 20 ? 0.4 : 1, 0),
    ("light after 20 s", 9.97, 8.5, 0.52, t => t < 20 ? 1 : 0.4, 0),
    ("not the processor", 4, 5, 0.5, _ => 1, 12),
    // Two seconds still, three seconds running, in a place that gets heavier: what a player does. Standing there, the usual speed is enough.
    ("somebody runs", 8.4, 7.4, 0.52, t => t % 5 < 2 ? 0.85 : 0.95 + 0.25 * (t % 5 - 2) / 3, 0),
    ("runs, rests 10 s", 8.4, 7.4, 0.52, t => t % 20 < 10 ? 0.8 : 0.95 + 0.25 * (t % 20 - 10) / 10, 0),
];
bool bad = false;
foreach (var room in rooms) {
    int worstChanges = 0; double worstMissed = 0; string ends = "";
    int first = 0, right = Right(room.Load(60));
    for (int seed = 0; seed < 200; seed++) {
        Random random = new(seed);
        SpeedChooser chooser = new(); chooser.Enter(0, 0);
        int changes = 0; double time = 0, missed = 0, settled = 0;
        while (time < 60) {
            double looked = 0, work = 0, picture = 0;
            for (int i = 0; i < 12; i++) {
                double noise = room.Load(time) * (1 + 0.03 * (random.NextDouble() + random.NextDouble() - 1));
                double factor = Factor(chooser.Step) * noise, update = room.Update * factor, draw = room.Draw * factor;
                // A late picture makes the next one do more updates.
                double length = update + draw + room.Waits + 0.3 <= 16.67 ? 16.67 : (draw + room.Waits + 0.3) / (1 - update / 16.67);
                work += (update + draw) / 12; picture += length / 12; looked += length / 1000;
            }
            time += looked;
            if (picture > 17.2) { missed += looked; settled = time; }
            if (chooser.Look(looked, work, picture)) changes++;
        }
        worstChanges = Math.Max(worstChanges, changes); worstMissed = Math.Max(worstMissed, missed);
        if (!ends.Contains($" {chooser.Step}")) ends += $" {chooser.Step}";
        if (chooser.Step != right) first++;
    }
    // One step more than needed is allowed: the noise decides when a step is just enough. Somebody who runs may miss a few pictures at first.
    bool good = room.Name.Contains("run") ? worstMissed < 3 && worstChanges <= 12 : room.Waits > 0 ? worstChanges == 0
        : ends.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(e => int.Parse(e) - right is 0 or 1) && worstChanges <= 8 && (worstMissed < 3 || right == SpeedChooser.Steps.Length - 1);
    bad |= !good;
    Console.WriteLine($"{(good ? "good" : "BAD ")} {room.Name,-18} needs step {right}, ends at{ends} ({first} of 200 differ), at most {worstChanges} changes, {worstMissed:0.0} s of missed pictures");

    double Factor(int step) {
        var (processor, memory) = SpeedChooser.Steps[step];
        return (1 - room.Share + room.Share * 1020 / (processor == 0 ? 1020 : processor)) / (memory == 0 ? 1 : 1.05);
    }
    int Right(double load) { int step = 0; while (step < SpeedChooser.Steps.Length - 1 && (room.Update + room.Draw) * load * Factor(step) > 16.2) step++; return step; }   // As "Tight" in SpeedChooser: below, no picture is missed.
}
bad |= Chip.Try();
return bad ? 1 : 0;
