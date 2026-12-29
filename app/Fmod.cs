using System.Formats.Tar;
using System.IO.Compression;

namespace CelesteNX.App;

/// <summary>The sound library of the game, for Android: the console can run that one. Bundled in releases with permission from Firelight Technologies, or supplied via --fmod.</summary>
internal static class Fmod {
    private const string Known = "e374d9d4e189281d3a24b6459614df48a24b9816c829fded449ec14b7b0baccb";
    private const string KnownLibFmod = "2b51208d5138136ce452b353a1844427f5eb60eb6d6b19d83e3eb03ffec14041";
    private const string KnownLibFmodStudio = "3b5f54616b5b62d0e38bc6862d952da99e3c5437506ae0df425b5c1f20eec5ab";

    public static bool HasBundled(string folder) =>
        File.Exists(Path.Combine(folder, "libfmod.so")) && File.Exists(Path.Combine(folder, "libfmodstudio.so"));

    public static void CheckBundled(string folder) {
        string a = Path.Combine(folder, "libfmod.so"), b = Path.Combine(folder, "libfmodstudio.so");
        if (!File.Exists(a) || !File.Exists(b))
            throw new Problem("Bundled FMOD runtime libraries are missing from the engine.");
        if (Files.Hash(a) != KnownLibFmod || Files.Hash(b) != KnownLibFmodStudio)
            throw new Problem("Bundled FMOD runtime libraries are damaged or do not match FMOD 1.10.14.");
    }

    public static void CopyBundled(string folder, string to) {
        Directory.CreateDirectory(to);
        File.Copy(Path.Combine(folder, "libfmod.so"), Path.Combine(to, "libfmod.so"), true);
        File.Copy(Path.Combine(folder, "libfmodstudio.so"), Path.Combine(to, "libfmodstudio.so"), true);
    }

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
