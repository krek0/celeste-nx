using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace CelesteNX;

/// <summary>
/// What is worth remembering about one mod archive: its full hash and the size of its PNGs.
/// The archive is identified by its length and by the hash of its central directory, which
/// holds the CRC32 of every entry: any change of content changes the identity.
/// </summary>
public sealed class ZipIndex {
    public const string Magic = "SWIX1";
    public readonly long Length;
    public readonly byte[] Directory;
    public byte[]? Hash;
    public readonly ConcurrentDictionary<string, (int Width, int Height)> Sizes = new(StringComparer.Ordinal);
    public volatile bool Changed;

    private ZipIndex(long length, byte[] directory) { Length = length; Directory = directory; }

    /// <summary>Reads the identity of an archive. Null when it is not a plain (non zip64) archive.</summary>
    public static ZipIndex? Identify(string path, HashAlgorithm hasher) {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        long length = file.Length;
        var tail = new byte[(int) Math.Min(length, 65557)];
        file.Position = length - tail.Length;
        file.ReadExactly(tail);
        for (int i = tail.Length - 22; i >= 0; i--) {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i)) != 0x06054b50) continue;
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 12));
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 16));
            if (offset == uint.MaxValue || size == uint.MaxValue || offset + (long) size > length) return null;
            long count = length - offset;
            if (count > 64 << 20) return null;
            var directory = new byte[(int) count];
            file.Position = offset;
            file.ReadExactly(directory);
            return new ZipIndex(length, hasher.ComputeHash(directory));
        }
        return null;
    }

    /// <summary>Fills this index from a saved one if it describes the same archive.</summary>
    public bool Read(string path) {
        if (!File.Exists(path)) return false;
        using var reader = new BinaryReader(new MemoryStream(File.ReadAllBytes(path)));
        if (reader.ReadString() != Magic || reader.ReadInt64() != Length ||
            !reader.ReadBytes(8).AsSpan().SequenceEqual(Directory)) return false;
        byte[] hash = reader.ReadBytes(8);
        if (hash.Length != 8) return false;
        int count = reader.ReadInt32();
        var sizes = new (string, int, int)[count];
        for (int i = 0; i < count; i++) sizes[i] = (reader.ReadString(), reader.ReadInt32(), reader.ReadInt32());
        foreach (var (name, width, height) in sizes) Sizes[name] = (width, height);
        Hash = hash;
        return true;
    }

    public void Write(string path) {
        if (Hash == null) return;
        var memory = new MemoryStream();
        using (var writer = new BinaryWriter(memory, System.Text.Encoding.UTF8, true)) {
            var sizes = Sizes.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray();
            writer.Write(Magic); writer.Write(Length); writer.Write(Directory); writer.Write(Hash); writer.Write(sizes.Length);
            foreach (var (name, size) in sizes) { writer.Write(name); writer.Write(size.Width); writer.Write(size.Height); }
        }
        // A truncated index must never look valid: write aside, then rename.
        File.WriteAllBytes(path + ".tmp", memory.ToArray());
        File.Delete(path);
        File.Move(path + ".tmp", path);
        Changed = false;
    }
}
