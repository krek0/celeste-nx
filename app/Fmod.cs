using System.Formats.Tar;
using System.IO.Compression;

namespace CelesteNX.App;

/// <summary>The sound library of the game, for Android: the console can run that one. Each player gets it from fmod.com.</summary>
internal static class Fmod {
    private const string Known = "e374d9d4e189281d3a24b6459614df48a24b9816c829fded449ec14b7b0baccb";

    public static void Check(string archive) {
        if (!File.Exists(archive)) throw new Problem($"No such file: {archive}");
        if (Files.Hash(archive) != Known) throw new Problem("This is not the right FMOD file. It must be fmodstudioapi11014android.tar.gz: FMOD Studio API 1.10.14 for Android. Other versions do not work with Celeste.");
    }

    public static void Extract(string archive, string to) {
        Directory.CreateDirectory(to);
        int found = 0;
        using var reader = new TarReader(new GZipStream(File.OpenRead(archive), CompressionMode.Decompress));
        while (reader.GetNextEntry() is { } entry) {
            string name = Path.GetFileName(entry.Name);
            if (!entry.Name.Contains("/arm64-v8a/") || name is not ("libfmod.so" or "libfmodstudio.so") || entry.DataStream == null) continue;
            entry.ExtractToFile(Path.Combine(to, name), true);
            found++;
        }
        if (found != 2) throw new Problem("The FMOD file is damaged.");
    }
}
