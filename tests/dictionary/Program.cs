// Compares dictionaries that share their table with ordinary ones, over random changes, through every way to change them.
// Then the first object of a type in a list, with a plain loop, and small and capital letters, one by one.
using System.Diagnostics; using System.Reflection; using System.Runtime.CompilerServices; using System.Runtime.InteropServices;
Console.WriteLine($"runtime {Environment.Version}, corelib {typeof(object).Assembly.Location}");
int faults = 0; long steps = 0;
Test<string, object>(r => "k" + r.Next(24), r => r.Next(5) == 0 ? "v" + r.Next(9) : (object) r.Next(9), StringComparer.Ordinal, 8000);
Test<string, object>(r => "k" + r.Next(24), r => r.Next(9), null, 8000);
Test<string, object>(r => (r.Next(2) == 0 ? "k" : "K") + r.Next(24), r => r.Next(9), StringComparer.OrdinalIgnoreCase, 6000);
Test<int, int>(r => r.Next(24), r => r.Next(9), null, 8000);
Test<long, string>(r => r.Next(24), r => "v" + r.Next(9), null, 4000);
Span();
Threads();
Types();
Letters();
Console.WriteLine(faults == 0 ? $"ALL GOOD, {steps} changements" : $"{faults} FAUTES");
return faults == 0 ? 0 : 1;

void Test<K, V>(Func<Random, K> key, Func<Random, V> value, IEqualityComparer<K>? comparer, int rounds) where K : notnull {
    var share = typeof(Dictionary<K, V>).GetMethod("ShareEntries", BindingFlags.Static | BindingFlags.NonPublic)!.CreateDelegate<Func<Dictionary<K, V>, Dictionary<K, V>>>();
    var entries = typeof(Dictionary<K, V>).GetField("_entries", BindingFlags.Instance | BindingFlags.NonPublic)!;
    var random = new Random(1);
    for (int round = 0; round < rounds; round++) {
        var source = new Dictionary<K, V>(random.Next(12), comparer); var model = new Dictionary<K, V>(comparer);
        for (int i = random.Next(14); i > 0; i--) { K k = key(random); V v = value(random); source[k] = v; model[k] = v; }
        if (random.Next(6) == 0 && source.Count > 0) { K k = source.Keys.First(); source.Remove(k); model.Remove(k); }
        var all = new List<(Dictionary<K, V> Real, Dictionary<K, V> Model)> { (source, new(model, comparer)) };
        for (int i = 0; i < 3; i++) all.Add((share(all[random.Next(all.Count)].Real), new(model, comparer)));
        if (source.Count > 0 && source.Count == model.Count && entries.GetValue(all[1].Real) == null) faults++;
        for (int i = 0; i < 12; i++) {
            var (real, copy) = all[random.Next(all.Count)]; K k = key(random); V v = value(random); steps++;
            switch (random.Next(15)) {
                case 0: real[k] = v; copy[k] = v; break;
                case 1: Check(real.TryAdd(k, v) == copy.TryAdd(k, v)); break;
                case 2: Check(real.Remove(k) == copy.Remove(k)); break;
                case 3: bool a = real.Remove(k, out V? x), b = copy.Remove(k, out V? y); Check(a == b && Equals(x, y)); break;
                case 4: if (random.Next(4) == 0) { real.Clear(); copy.Clear(); } break;
                case 5: { ref V r = ref CollectionsMarshal.GetValueRefOrNullRef(real, k); ref V m = ref CollectionsMarshal.GetValueRefOrNullRef(copy, k); Check(Unsafe.IsNullRef(ref r) == Unsafe.IsNullRef(ref m)); if (!Unsafe.IsNullRef(ref r)) { r = v; m = v; } break; }
                case 6: CollectionsMarshal.GetValueRefOrAddDefault(real, k, out _) = v; CollectionsMarshal.GetValueRefOrAddDefault(copy, k, out _) = v; break;
                case 7: { int more = random.Next(40); real.EnsureCapacity(more); copy.EnsureCapacity(more); break; }
                case 8: real.TrimExcess(); copy.TrimExcess(); break;
                case 9: { bool threw = false, mustThrow = copy.ContainsKey(k); try { real.Add(k, v); } catch (ArgumentException) { threw = true; } if (!mustThrow) copy.Add(k, v); Check(threw == mustThrow); break; }
                case 10: foreach (K each in real.Keys.ToArray()) { if (random.Next(2) == 0) { real[each] = v; copy[each] = v; } } break;
                case 11: { foreach (var (each, _) in real) if (random.Next(4) == 0) { real.Remove(each); copy.Remove(each); } break; }
                case 12: ((ICollection<KeyValuePair<K, V>>) real).Remove(new(k, v)); ((ICollection<KeyValuePair<K, V>>) copy).Remove(new(k, v)); break;
                case 13: all.Add((share(real), new(copy, comparer))); break;
                case 14: ((System.Collections.IDictionary) real)[k] = v; ((System.Collections.IDictionary) copy)[k] = v; break;
            }
            foreach (var (one, other) in all) {
                Check(one.Count == other.Count);
                foreach (var (each, content) in other) Check(one.TryGetValue(each, out V? found) && Equals(found, content));
                foreach (var (each, content) in one) Check(other.TryGetValue(each, out V? found) && Equals(found, content));
            }
        }
    }
    void Check(bool right, [CallerLineNumber] int line = 0) { if (!right && faults++ < 10) Console.WriteLine($"faux ligne {line}, {typeof(K).Name}"); }
}

// Keys looked up by spans, with their own copies of these methods in .NET.
void Span() {
    var share = typeof(Dictionary<string, object>).GetMethod("ShareEntries", BindingFlags.Static | BindingFlags.NonPublic)!.CreateDelegate<Func<Dictionary<string, object>, Dictionary<string, object>>>();
    for (int way = 0; way < 5; way++) {
        var source = new Dictionary<string, object> { ["a"] = 1, ["b"] = 2, ["c"] = 3 }; var copy = share(source); var look = copy.GetAlternateLookup<ReadOnlySpan<char>>();
        if (way == 0) look["b"] = 9; if (way == 1) look.Remove("b"); if (way == 2) look.TryAdd("d", 4); if (way == 3) CollectionsMarshal.GetValueRefOrNullRef(look, "b") = 9; if (way == 4) CollectionsMarshal.GetValueRefOrAddDefault(look, "b", out _) = 9;
        steps++;
        if (string.Join(",", source) != "[a, 1],[b, 2],[c, 3]" || string.Join(",", copy) == string.Join(",", source)) { faults++; Console.WriteLine($"faux, cle par morceau {way}: {string.Join(",", copy)}"); }
    }
}

// Others read the same table while each thread changes its own dictionary.
void Threads() {
    var share = typeof(Dictionary<string, object>).GetMethod("ShareEntries", BindingFlags.Static | BindingFlags.NonPublic)!.CreateDelegate<Func<Dictionary<string, object>, Dictionary<string, object>>>();
    var source = Enumerable.Range(0, 9).ToDictionary(i => "k" + i, i => (object) i);
    Parallel.For(0, 4, t => {
        for (int i = 0; i < 100000; i++) {
            Dictionary<string, object> mine = share(source); mine["k3"] = t; mine.Remove("k4"); mine["n" + t] = i;
            if ((int) source["k3"] != 3 || (int) source["k4"] != 4 || source.Count != 9 || (int) mine["k3"] != t || mine.Count != 9) Interlocked.Increment(ref faults);
            Interlocked.Increment(ref steps);
        }
    });
}

void Types() {
    var random = new Random(2);
    object?[] kinds = [null, "text", "", 5, 5L, 2.5f, new Animal(), new Dog(), new Puppy(), new Cat(), new Dog[1], new object(), new List<int>(), DayOfWeek.Friday, (int?) 7, new Several(1), new Several(2)];
    for (int round = 0; round < 60000; round++) {
        // Often the same type many times, as in a room.
        var objects = new List<object?>(); int size = random.Next(14);
        while (objects.Count < size) { object? one = kinds[random.Next(kinds.Length)]; for (int i = random.Next(4); i >= 0; i--) objects.Add(one); }
        var animals = objects.OfType2<Animal>(); var numbers = objects.OfType2<int>();
        foreach (System.Collections.IEnumerable source in new System.Collections.IEnumerable[] { objects, objects.ToArray(), new Queue<object?>(objects), new System.Collections.ArrayList(objects), objects.Select(o => o), new Own(objects), animals, animals.ToArray(), new List<Animal?>(animals) { null }, numbers, numbers.ToArray(), objects.OfType2<string>() }) {
            Same<Animal>(source); Same<Dog>(source); Same<Puppy>(source); Same<Cat>(source); Same<IPet>(source); Same<object>(source); Same<string>(source); Same<int>(source); Same<int?>(source); Same<long>(source); Same<DayOfWeek>(source); Same<Array>(source); Same<ValueType>(source); Same<Several>(source); Same<IComparable>(source);
        }
        steps++;
    }
    void Same<T>(System.Collections.IEnumerable source) {
        // .NET itself takes an array of int for one of any enumeration, before it looks at the objects.
        if (typeof(T).IsEnum && source is int[]) return;
        bool found = false; T? first = default;
        foreach (object? o in source) if (o is T t) { found = true; first = t; break; }
        T? got = source.OfType<T>().FirstOrDefault(); bool threw = false;
        try { got = source.OfType<T>().First(); } catch (InvalidOperationException) { threw = true; }
        if (threw == found || !(first is ValueType ? Equals(first, got) : ReferenceEquals(first, got)) || source.OfType<T>().Any() != found) { if (faults++ < 10) Console.WriteLine($"faux, premier {typeof(T).Name} de {source.GetType().Name}"); }
    }
    // As a mod does for each object of a lobby: it must not take long.
    var room = new List<Animal>(); for (int i = 0; i < 3000; i++) room.Add(i % 7 == 0 ? new Dog() : new Puppy());
    var clock = Stopwatch.StartNew(); int cats = 0;
    for (int i = 0; i < 3000; i++) if (room.OfType<Cat>().FirstOrDefault() != null) cats++;
    Console.WriteLine($"recherche par type: {clock.ElapsedMilliseconds} ms pour 9 millions d'objets, {cats} trouves");
}

// As on the console, .NET runs without the rules of each language.
void Letters() {
    var random = new Random(3); string[] parts = ["a", "z", "A", "Z", "@", "[", "`", "{", "7", "/", "\u007f", "\u0080", "\u0130", "\u0131", "\u212a", "\u017f", "\u00df", "\u00e9", "\u00c9", "\u01c5", "\U00010400", "\U00010428", "\ud801", "\udc00", "i", "I", "decals/", "Forest"];
    for (int round = 0; round < 300000; round++) {
        string text = string.Concat(Enumerable.Range(0, random.Next(9)).Select(_ => parts[random.Next(round % 2 == 0 ? parts.Length : 11)]));
        string small = "", big = "";
        for (int i = 0; i < text.Length; i++) {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { var rune = new System.Text.Rune(text[i], text[++i]); small += System.Text.Rune.ToLowerInvariant(rune); big += System.Text.Rune.ToUpperInvariant(rune); }
            else { small += char.ToLowerInvariant(text[i]); big += char.ToUpperInvariant(text[i]); }
        }
        Span<char> other = new char[text.Length]; text.AsSpan().ToLowerInvariant(other); bool right = other.SequenceEqual(small); text.AsSpan().ToUpperInvariant(other); right &= other.SequenceEqual(big);
        if (!right || text.ToLowerInvariant() != small || text.ToUpperInvariant() != big || text.ToLower() != small || text.ToUpper() != big) { if (faults++ < 10) Console.WriteLine($"faux, lettres de {string.Join(" ", text.Select(c => ((int) c).ToString("x")))}"); }
        string?[] list = [small, null, big, text, ""]; string? wanted = random.Next(5) switch { 0 => null, 1 => new string(big), 2 => "nothing", 3 => "", _ => new string(text) };
        int first = -1; for (int i = 0; i < list.Length && first < 0; i++) if (string.CompareOrdinal(list[i], wanted) == 0) first = i;
        if (list.AsSpan().IndexOf(wanted, StringComparer.Ordinal) != first || list.Contains(wanted, StringComparer.Ordinal) != (first >= 0)) { if (faults++ < 10) Console.WriteLine("faux, place d'un nom"); }
        steps++;
    }
    // In this mode no language can even be named. Otherwise nothing was checked.
    try { System.Globalization.CultureInfo.GetCultureInfo("tr-TR"); faults++; Console.WriteLine("faux, les regles d'une langue sont actives : rien n'est controle"); } catch (System.Globalization.CultureNotFoundException) { }
}

interface IPet; class Animal; class Dog : Animal, IPet; class Puppy : Dog; class Cat : Animal, IPet; record struct Several(int Number);
class Own(List<object?> list) : System.Collections.IEnumerable { public System.Collections.IEnumerator GetEnumerator() => list.GetEnumerator(); }
static class Plain { public static List<T> OfType2<T>(this List<object?> list) { var result = new List<T>(); foreach (object? o in list) if (o is T t) result.Add(t); return result; } }
