using System.IO.Compression;
using System.Security.Cryptography;

namespace CelesteNX.App;

/// <summary>What build.py makes and this program comes with. It holds nothing of the game.</summary>
internal sealed class Engine {
    private static string? extracted;

    /// <summary>Checks whether the companion or embedded engine bundles FMOD runtime libraries without extracting engine.zip.</summary>
    public static bool HasBundledFmodBeside() {
        string local = Path.Combine(AppContext.BaseDirectory, "engine");
        if (Directory.Exists(local)) return CelesteNX.App.Fmod.HasBundled(Path.Combine(local, "fmod"));
        if (extracted != null && Directory.Exists(extracted)) return CelesteNX.App.Fmod.HasBundled(Path.Combine(extracted, "fmod"));
        using Stream? embedded = typeof(Engine).Assembly.GetManifestResourceStream("engine.zip");
        if (embedded == null) return false;
        using var zip = new ZipArchive(embedded, ZipArchiveMode.Read);
        return zip.GetEntry("fmod/libfmod.so") != null && zip.GetEntry("fmod/libfmodstudio.so") != null;
    }

    public static string Beside {
        get {
            string local = Path.Combine(AppContext.BaseDirectory, "engine");
            if (Directory.Exists(local)) return local;
            if (extracted != null && Directory.Exists(extracted)) return extracted;
            using Stream? embedded = typeof(Engine).Assembly.GetManifestResourceStream("engine.zip");
            if (embedded == null) return local;
            string hash = Files.Hash(embedded)[..12];
            embedded.Position = 0;
            string target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "celeste-nx", "engine-" + hash);
            string marker = Path.Combine(target, ".ready");
            if (!File.Exists(marker)) {
                string staging = target + ".tmp-" + Environment.ProcessId;
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
                ZipFile.ExtractToDirectory(embedded, staging, overwriteFiles: true);
                File.WriteAllText(Path.Combine(staging, ".ready"), hash);
                if (Directory.Exists(target)) Directory.Delete(target, true);
                Directory.Move(staging, target);
            }
            return extracted = target;
        }
    }
    private readonly string folder;

    public Engine(string folder) {
        this.folder = folder;
        if (!Directory.Exists(Installer)) throw new Problem($"The engine is missing: {folder}");
    }

    /// <summary>Everest and its installer.</summary>
    public string Installer => Path.Combine(folder, "installer");
    /// <summary>The runtime and the libraries of Everest, ready for the console.</summary>
    public string Managed => Path.Combine(folder, "managed");
    public string Compiler => Path.Combine(folder, "compiler");
    public string Mods => Path.Combine(folder, "Mods");
    public string Program => Path.Combine(folder, "celeste-nx.nro");
    public string Title => Path.Combine(folder, "celeste-nx.nacp");
    public string ManagerProgram => Path.Combine(folder, "celeste-nx-manager.nro");
    public string ManagerTitle => Path.Combine(folder, "celeste-nx-manager.nacp");
    public string Crossgen2 => Path.Combine(folder, "crossgen2");
    public string EverestVersion => Path.Combine(folder, "everest-version.txt");
    public string Fmod => Path.Combine(folder, "fmod");
    public bool HasBundledFmod => CelesteNX.App.Fmod.HasBundled(Fmod);
}

internal static class Files {
    public static string Hash(Stream stream) => Convert.ToHexStringLower(SHA256.HashData(stream));
    public static string Hash(string path) { using var stream = File.OpenRead(path); return Hash(stream); }

    public static void CopyFolder(string from, string to) {
        foreach (string folder in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder)));
        Directory.CreateDirectory(to);
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories)) File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), true);
    }
}
