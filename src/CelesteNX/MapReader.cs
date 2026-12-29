using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Celeste;
using Celeste.Mod;
using Celeste.Mod.Helpers;

namespace CelesteNX;

/// <summary>
/// Reads the maps of the installed mods on other cores, before the game asks for them.
/// The result is the same tree as BinaryPacker.FromBinary; a map that is not ready is read by the caller.
/// </summary>
internal sealed class MapReader {
    // Maps read but not used yet, in bytes of source: a parsed map takes several times that.
    // Trees which wait longer are copied by several collections.
    private const long Ahead = 12 << 20;
    private const int Threads = 2;
    private readonly ConcurrentDictionary<object, Job> jobs = new(); // By ModAsset, or by path for the maps of the game itself.
    private readonly SemaphoreSlim room = new(0);
    private Job[] order = [];
    private long waiting;
    private int next;
    private volatile bool stopped;
    public int Hits, Misses;
    public long WaitTicks, ReadTicks;

    private sealed class Job(object source) {
        public readonly object Source = source;
        public readonly ManualResetEventSlim Done = new();
        public int Taken;
        public long Size;
        public BinaryPacker.Element? Root;
    }

    public void Start(IEnumerable<object> maps) {
        order = maps.Select(m => new Job(m)).ToArray();
        foreach (Job job in order) jobs[job.Source] = job;
        for (int i = 0; i < Threads; i++)
            new Thread(Work, 4 << 20) { IsBackground = true, Name = "CelesteNX maps" }.Start();
    }

    public void Stop() { stopped = true; room.Release(Threads); jobs.Clear(); order = []; }

    private void Work() {
        Job[] all = order;
        while (!stopped) {
            int index = Interlocked.Increment(ref next) - 1;
            if (index >= all.Length) return;
            while (!stopped && Interlocked.Read(ref waiting) > Ahead) room.Wait(100);
            Job job = all[index];
            if (Interlocked.Exchange(ref job.Taken, 1) != 0) continue;
            long start = Stopwatch.GetTimestamp();
            try {
                byte[]? rented = null;
                try {
                    ReadOnlySpan<byte> span;
                    if (job.Source is ModAsset asset) {
                        using Stream s = asset.Stream;
                        if (s is MemoryStream ms && ms.TryGetBuffer(out ArraySegment<byte> seg)) {
                            span = seg.AsSpan();
                        } else if (s.CanSeek) {
                            int len = (int) s.Length;
                            rented = ArrayPool<byte>.Shared.Rent(len);
                            s.ReadExactly(rented, 0, len);
                            span = rented.AsSpan(0, len);
                        } else {
                            byte[] content = asset.Data;
                            span = content;
                        }
                    } else {
                        using FileStream fs = File.OpenRead((string) job.Source);
                        int len = (int) fs.Length;
                        rented = ArrayPool<byte>.Shared.Rent(len);
                        fs.ReadExactly(rented, 0, len);
                        span = rented.AsSpan(0, len);
                    }
                    job.Size = span.Length;
                    Interlocked.Add(ref waiting, job.Size);
                    job.Root = Read(span);
                } finally {
                    if (rented != null) ArrayPool<byte>.Shared.Return(rented);
                }
            } catch (Exception e) {
                // The game reads it again itself and reports the problem as usual.
                Logger.Verbose("CelesteNX", $"Map {(job.Source as ModAsset)?.PathVirtual ?? job.Source} left to the game: {e.Message}");
            }
            Interlocked.Add(ref ReadTicks, Stopwatch.GetTimestamp() - start);
            job.Done.Set();
        }
    }

    /// <summary>The parsed map, or null when the caller must read it. Each map is given once: the game modifies the tree.</summary>
    public BinaryPacker.Element? Take(object source) {
        if (!jobs.TryRemove(source, out Job? job) || Interlocked.Exchange(ref job.Taken, 1) == 0) { Interlocked.Increment(ref Misses); return null; }
        long start = Stopwatch.GetTimestamp();
        job.Done.Wait();
        Interlocked.Add(ref WaitTicks, Stopwatch.GetTimestamp() - start);
        BinaryPacker.Element? root = job.Root;
        job.Root = null;
        Interlocked.Add(ref waiting, -job.Size);
        room.Release();
        if (root == null) Interlocked.Increment(ref Misses); else Interlocked.Increment(ref Hits);
        return root;
    }

    public static BinaryPacker.Element Read(byte[] content) => Read(content.AsSpan());

    public static BinaryPacker.Element Read(ReadOnlySpan<byte> content) {
        var reader = new Cursor(content);
        reader.String();
        string package = reader.String();
        var names = new string[reader.Short()];
        for (int i = 0; i < names.Length; i++) names[i] = string.Intern(reader.String()); // Kept as keys by the game.
        var unshared = new bool[names.Length];
        for (int i = 0; i < names.Length; i++) unshared[i] = names[i] is "x" or "y" or "id" or "width" or "height";
        BinaryPacker.Element root = Element(ref reader, names, unshared, new Boxes());
        root.Package = package;
        return root;
    }

    /// <summary>The file, read in place. Going past its end throws, and the game then reads the map itself.</summary>
    private ref struct Cursor(ReadOnlySpan<byte> data) {
        private readonly ReadOnlySpan<byte> data = data;
        private int at;
        public byte Byte() => data[at++];
        public short Short() { short value = BinaryPrimitives.ReadInt16LittleEndian(data[at..]); at += 2; return value; }
        public int Int() { int value = BinaryPrimitives.ReadInt32LittleEndian(data[at..]); at += 4; return value; }
        public float Single() { float value = BinaryPrimitives.ReadSingleLittleEndian(data[at..]); at += 4; return value; }
        public ReadOnlySpan<byte> Bytes(int count) { ReadOnlySpan<byte> value = data.Slice(at, count); at += count; return value; }
        public string String() {
            int length = 0, shift = 0;
            byte part;
            do {
                if (shift == 35) throw new FormatException();
                part = Byte(); length |= (part & 127) << shift; shift += 7;
            } while (part > 127);
            return length == 0 ? "" : Encoding.UTF8.GetString(Bytes(length));
        }
    }

    // The shared boxes of InternHelper, remembered here to avoid its concurrent dictionary for each value.
    private sealed class Boxes {
        private const int Size = 1024;
        private readonly object?[] ints = new object?[Size], floats = new object?[Size];
        private readonly int[] intKeys = new int[Size], floatKeys = new int[Size];
        public object Get(int value) {
            int slot = value & (Size - 1);
            if (ints[slot] is { } known && intKeys[slot] == value) return known;
            intKeys[slot] = value;
            return ints[slot] = InternHelper.Intern(value);
        }
        public object Get(float value) {
            int bits = BitConverter.SingleToInt32Bits(value), slot = (int) ((uint) bits * 2654435769u >> 22);
            if (floats[slot] is { } known && floatKeys[slot] == bits) return known;
            floatKeys[slot] = bits;
            return floats[slot] = InternHelper.Intern(value);
        }
    }

    private static BinaryPacker.Element Element(ref Cursor reader, string[] names, bool[] unshared, Boxes boxes) {
        var element = new BinaryPacker.Element { Name = names[reader.Short()] };
        int count = reader.Byte();
        if (count > 0) {
            var attributes = element.Attributes = new(count);
            for (int i = 0; i < count; i++) {
                int key = reader.Short();
                object value;
                int number;
                switch (reader.Byte()) {
                    case 0: value = InternHelper.Intern(reader.Byte() != 0); break;
                    case 1: number = reader.Byte(); goto Number;
                    case 2: number = reader.Short(); goto Number;
                    case 3: number = reader.Int();
                    Number: value = unshared[key] ? number : boxes.Get(number); break;
                    case 4: float real = reader.Single(); value = unshared[key] ? real : boxes.Get(real); break;
                    case 5: value = names[reader.Short()]; break;
                    case 6: value = reader.String(); break;
                    case 7: value = Decode(reader.Bytes(reader.Short())); break;
                    default: value = null!; break;
                }
                attributes.Add(names[key], value);
            }
        }
        int children = reader.Short();
        if (children > 0) {
            var list = element.Children = new(children);
            for (int i = 0; i < children; i++) list.Add(Element(ref reader, names, unshared, boxes));
        }
        return element;
    }

    private static string Decode(ReadOnlySpan<byte> pairs) {
        int length = 0;
        for (int i = 0; i + 1 < pairs.Length; i += 2) length += pairs[i];
        return string.Create(length, pairs, static (text, source) => {
            for (int i = 0; i + 1 < source.Length; i += 2) { text[..source[i]].Fill((char) source[i + 1]); text = text[source[i]..]; }
        });
    }
}
