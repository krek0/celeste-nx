using CelesteNX;

// ChipChooser with SpeedChooser, as RoomSpeed uses them. For one picture at the usual speeds, in ms: the work of the graphics chip and the part of it that
// follows the chip, then one update and one drawing of the processor.
static class Chip {
    public static bool Try() {
        (string Name, double Time, double Follows, double Update, double Draw, Func<double, double> Load, int Processor)[] rooms = [
            ("chip: light", 7, 0.6, 5, 5, _ => 1, 0),
            ("chip: nearly", 15, 0.6, 5, 5, _ => 1, 0),
            ("chip: 17.2", 17.2, 0.6, 6, 5, _ => 1, 0),
            ("chip: 18.5", 18.5, 0.6, 6, 5, _ => 1, 0),
            ("chip: 20", 20, 0.7, 6, 5, _ => 1, 0),
            ("chip: Ghajestis a00", 25, 0.59, 6, 5.6, _ => 1, 0),
            ("chip: Brutal intro00", 27, 0.6, 5.7, 5, _ => 1, 0),
            ("chip: 55", 55, 0.6, 5.7, 5, _ => 1, 0),
            ("chip: mostly memory", 19, 0.3, 6, 5, _ => 1, 0),
            ("chip: after 20 s", 19, 0.6, 6, 5, t => t < 20 ? 0.4 : 1, 0),
            ("chip: until 20 s", 19, 0.6, 6, 5, t => t < 20 ? 1 : 0.4, 0),
            ("chip: explosions", 14, 0.6, 6, 5, t => t % 4 < 0.2 ? 2 : 1, 0),
            // The processor matters too. With a chip that needs 40 ms for a picture, a faster processor gives nothing.
            ("processor only", 8, 0.6, 10, 8.5, _ => 1, 4),
            ("both, 60 possible", 19, 0.6, 10, 8.5, _ => 1, 4),
            ("both, chip hopeless", 55, 0.6, 10, 8.5, _ => 1, 1),   // 1 is the faster memory, which the chip has asked for already.
        ];
        bool bad = false;
        foreach (var room in rooms) {
            int most = 0, processor = 0; double worst = 0; string ends = ""; var last = ChipChooser.Steps.Length - 1;
            double Factor(int step, uint own) { var (c, m) = ChipChooser.Steps[step]; m = Math.Max(m, own); return room.Follows * 307 / (c == 0 ? 307 : c) + (1 - room.Follows) * 1331 / (m == 0 ? 1331 : m); }
            double Slower(int step, uint own) { var (p, m) = SpeedChooser.Steps[step]; return (0.5 + 0.5 * 1020 / (p == 0 ? 1020 : p)) / (Math.Max(m, own) == 0 ? 1 : 1.05); }
            for (int seed = 0; seed < 200; seed++) {
                Random random = new(seed); ChipChooser chip = new(); SpeedChooser chooser = new(); chooser.Enter(0, 0); int changes = 0; double time = 0, late = 0;
                while (time < 60) {
                    double looked = 0, busy = 0, work = 0; uint own = SpeedChooser.Steps[chooser.Step].Memory, chips = ChipChooser.Steps[chip.Step].Memory;
                    for (int i = 0; i < 12; i++) {
                        double noise = room.Load(time + looked) * (1 + 0.03 * (random.NextDouble() + random.NextDouble() - 1)), needs = room.Time * noise * Factor(chip.Step, own), slower = Slower(chooser.Step, chips);
                        double length = Math.Max(Math.Max(needs, room.Draw * slower / Math.Max(0.1, 1 - room.Update * slower / 16.67)), 16.67);
                        // The console gives it in thousandths, never above 1000.
                        busy += Math.Round(Math.Min(1, needs / length), 3) / 12; work += (room.Update + room.Draw / chip.Pace) * slower / 12; looked += length / 1000;
                    }
                    time += looked; double picture = looked / 12 * 1000; if (picture > 17.2) late += looked;
                    if (chip.Look(looked, busy * picture, own)) changes++;
                    chooser.Lowest = ChipChooser.Steps[chip.Step].Memory == 0 ? 0 : 1;
                    if (chooser.Look(looked, work, picture / chip.Pace)) changes++;
                }
                most = Math.Max(most, changes); worst = Math.Max(worst, late); processor = Math.Max(processor, chooser.Step); if (!ends.Contains($" {chip.Step}")) ends += $" {chip.Step}";
            }
            uint fast = SpeedChooser.Steps[processor].Memory; double at = room.Time * room.Load(59); int right = 0; while (right < last && at * Factor(right, fast) > 16.2) right++;
            bool good = most <= 8 && processor <= room.Processor && (room.Processor == 0 || processor > 0) && ends.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(e => int.Parse(e) - right is 0 or 1)
                && (worst < 4 || at * Factor(last, fast) > 16.2 || room.Name.Contains("explosions"));
            bad |= !good;
            Console.WriteLine($"{(good ? "good" : "BAD ")} {room.Name,-22} needs chip step {right}, ends at{ends}, processor step {processor}, at most {most} changes, {worst:0.0} s of missed pictures");
        }
        return bad;
    }
}
