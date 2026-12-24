using System.Text.RegularExpressions;
using Microsoft.Win32;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace CelesteNX.App;

/// <summary>
/// The player's own copy: the folder of the game, from any shop, for Linux or for Windows. The files of the game are the same, and Everest
/// makes the same kind of program of all of them: it turns the one made for Microsoft's XNA into one for FNA.
/// </summary>
internal sealed class Game {
    private static readonly Version needed = new(1, 4, 0, 0); // the one that Everest is made for
    private readonly string folder;

    public Game(string folder) {
        this.folder = folder;
        if (!Directory.Exists(folder)) throw new Problem($"No such folder: {folder}");
        foreach (string name in new[] { "Celeste.exe", "Content/Graphics/Atlases/Gui.meta" })
            if (!Has(name)) throw new Problem($"This folder does not hold Celeste: {name} is missing. Choose the one with Celeste.exe and Content in it.");
        Version? version = VersionOf(At("Celeste.exe"));
        if (version == null) throw new Problem("Celeste.exe is not the one of the game, or a mod changed it. Install the game again, or choose another copy.");
        if (version != needed) throw new Problem($"This is Celeste {version}. Everest needs version {needed}: update the game.");
    }

    // The game gives its version to its own window: new Version(1, 4, 0, 0). Null for anything else, and for a game that Everest already changed.
    private static Version? VersionOf(string program) {
        try {
            using ModuleDefinition module = ModuleDefinition.ReadModule(program);
            if (module.GetType("Celeste.Mod.Everest") != null) return null;
            foreach (MethodDefinition method in module.GetType("Celeste.Celeste")?.Methods.Where(m => m.IsConstructor && !m.IsStatic && m.HasBody) ?? [])
                foreach (Instruction made in method.Body.Instructions) {
                    if (made.OpCode != OpCodes.Newobj || made.Operand is not MethodReference { DeclaringType.FullName: "System.Version", Parameters.Count: 4 }) continue;
                    var numbers = new int[4];
                    Instruction? at = made;
                    for (int i = 3; i >= 0; i--) {
                        at = at?.Previous;
                        if (at == null || Number(at) is not { } number) return null;
                        numbers[i] = number;
                    }
                    return new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
                }
        } catch (BadImageFormatException) { }
        return null;
    }

    private static int? Number(Instruction one) => one.OpCode.Code switch {
        >= Code.Ldc_I4_0 and <= Code.Ldc_I4_8 => one.OpCode.Code - Code.Ldc_I4_0,
        Code.Ldc_I4_S => (sbyte) one.Operand,
        Code.Ldc_I4 => (int) one.Operand,
        _ => null
    };

    // Everest, when the player already has it on the computer, keeps the files of the game that it changes in "orig".
    private string At(string name) {
        string before = Path.Combine(folder, "orig", name);
        return File.Exists(before) ? before : Path.Combine(folder, name);
    }

    public bool Has(string name) => File.Exists(At(name));
    public byte[] Read(string name) => Has(name) ? File.ReadAllBytes(At(name)) : throw new Problem($"{name} is missing from the folder of the game.");

    public string? SavesFolder {
        get {
            string saves = Path.Combine(folder, "Saves");
            return Directory.Exists(saves) && Directory.EnumerateFiles(saves, "*.celeste").Any() ? saves : null;
        }
    }

    public void CopySaves(string to) {
        if (SavesFolder is not { } from) return;
        Directory.CreateDirectory(to);
        foreach (string file in Directory.EnumerateFiles(from, "*.celeste"))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
    }

    /// <summary>The images, the sounds and the maps. Files that are already there with the same content stay.</summary>
    public void Content(string to, Action<double> progress, CancellationToken stop) {
        string from = Path.Combine(folder, "Content");
        var files = new DirectoryInfo(from).GetFiles("*", SearchOption.AllDirectories);
        double total = files.Sum(f => (double) f.Length), done = 0;
        byte[] buffer = new byte[1 << 20], other = new byte[1 << 20];
        foreach (FileInfo file in files) {
            stop.ThrowIfCancellationRequested();
            string target = Path.Combine(to, Path.GetRelativePath(from, file.FullName));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!Same(file, target, buffer, other)) {
                using FileStream source = file.OpenRead(), copy = File.Create(target);
                for (int read; (read = source.Read(buffer)) > 0;) copy.Write(buffer, 0, read);
            }
            done += file.Length; progress(done / total);
        }
    }

    private static bool Same(FileInfo file, string target, byte[] one, byte[] two) {
        if (!File.Exists(target) || new FileInfo(target).Length != file.Length) return false;
        using FileStream a = file.OpenRead(), b = File.OpenRead(target);
        for (int read; (read = a.ReadAtLeast(one, one.Length, false)) > 0;)
            if (b.ReadAtLeast(two, two.Length, false) != read || !one.AsSpan(0, read).SequenceEqual(two.AsSpan(0, read))) return false;
        return true;
    }

    /// <summary>The first copy that works, where Steam and itch.io put it or where a player usually unpacks it. Without any, what is wrong with the one that is there.</summary>
    public static (string? Folder, string? Problem) Find() {
        string? problem = null;
        foreach (string place in Places()) {
            try { _ = new Game(place); return (place, null); }
            catch (Exception e) when (e is Problem or IOException or UnauthorizedAccessException) {
                if (File.Exists(Path.Combine(place, "Celeste.exe"))) problem ??= $"Celeste was found in {place}, but cannot be used. {e.Message}";
            }
        }
        return (null, problem);
    }

    private static IEnumerable<string> Places() {
        static string In(Environment.SpecialFolder folder, string path = "") => Path.Combine(Environment.GetFolderPath(folder), path);
        string home = In(Environment.SpecialFolder.UserProfile);
        string?[] steams = OperatingSystem.IsWindows()
            ? [Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string, In(Environment.SpecialFolder.ProgramFilesX86, "Steam")]
            // On Linux as a program, a Flatpak and a Snap, then on a Mac.
            : [.. new[] { ".local/share/Steam", ".steam/steam", ".var/app/com.valvesoftware.Steam/.local/share/Steam", "snap/steam/common/.local/share/Steam", "Library/Application Support/Steam" }.Select(p => Path.Combine(home, p))];
        foreach (string? steam in steams) {
            // It may keep its games on several disks, and lists them in a file.
            string list = Path.Combine(steam ?? "", "steamapps", "libraryfolders.vdf");
            if (steam != null && File.Exists(list)) foreach (Match library in Regex.Matches(File.ReadAllText(list), "\"path\"\\s+\"([^\"]+)\"")) {
                string game = Path.Combine(library.Groups[1].Value.Replace(@"\\", @"\"), "steamapps", "common", "Celeste");
                yield return OperatingSystem.IsMacOS() ? Path.Combine(game, "Celeste.app/Contents/Resources") : game;
            }
        }
        var any = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive };
        string[] parents = [In(Environment.SpecialFolder.ApplicationData, "itch/apps"), In(Environment.SpecialFolder.Desktop), home,
            .. new[] { "Games", "Downloads", "Desktop" }.SelectMany(p => Directory.EnumerateDirectories(home, p, any))];
        foreach (string parent in parents.Where(Directory.Exists))
            foreach (string place in Directory.EnumerateDirectories(parent, "*celeste*", any)) yield return place;
    }
}
