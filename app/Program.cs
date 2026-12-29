using System.Reflection;
using Avalonia;

namespace CelesteNX.App;

internal static class Program {
    private const string Help = """
        Celeste NX: makes the files of Celeste for a Switch that runs homebrew, from your own copy of the game.

          celeste-nx                                                the window
          celeste-nx build --game DIR --output DIR [--fmod FILE]    the same, without a window
              --game    the folder of Celeste, for Linux or for Windows
              --output  where the folder "switch" goes, for example the SD card itself
              --fmod    fmodstudioapi11014android.tar.gz (optional when bundled in engine)
              --icon          another icon: a JPEG of 256 by 256
              --engine        the engine, when it is not next to this program
              --import-saves  copy PC Saves/*.celeste into switch/celeste-nx/Saves

        Used to build the engine:
          celeste-nx patch --game DIR --engine DIR --output DIR
          celeste-nx precompile --compiler DIR --input DIR --output DIR
        """;

    [STAThread]
    public static int Main(string[] args) {
        if (args.Length == 0) return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        try { return Run(args[0], args[1..]); }
        catch (Problem e) { Console.Error.WriteLine(e.Message); return 1; }
    }

    // Also used by the designer of the editors.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont();

    private static int Run(string verb, string[] rest) {
        if (verb == Everest.Verb) return Everest.Inside(rest);
        var options = new Dictionary<string, string>();
        bool importSaves = false;
        for (int i = 0; i < rest.Length; i++) {
            if (rest[i] == "--import-saves") { importSaves = true; continue; }
            if (!rest[i].StartsWith("--") || i + 1 == rest.Length) throw new Problem(Help);
            options[rest[i][2..]] = Path.GetFullPath(rest[++i]);
        }
        string Need(string name) => options.TryGetValue(name, out string? value) ? value : throw new Problem($"--{name} is missing.\n\n{Help}");
        string last = "";
        var progress = new Steps(step => {
            string line = $"{step.Done * 100,3:0} %  {step.Text}";
            if (line != last) Console.WriteLine(last = line);
        });
        Engine FindEngine() => new(options.GetValueOrDefault("engine") ?? Engine.Beside);
        switch (verb) {
            case "build":
                new Maker(FindEngine(), Need("game"), options.GetValueOrDefault("fmod"), Need("output"), options.GetValueOrDefault("icon"), progress, importSaves).Run(CancellationToken.None).GetAwaiter().GetResult();
                return 0;
            case "patch":
                Everest.Patch(FindEngine(), new Game(Need("game")), Need("output"), CancellationToken.None).GetAwaiter().GetResult();
                return 0;
            case "precompile":
                new Precompiler(Need("compiler")).Folder(Need("input"), Need("output"), progress, CancellationToken.None).GetAwaiter().GetResult();
                return 0;
            default:
                throw new Problem(Help);
        }
    }

    public static string Version => typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
}

/// <summary>Something the player can fix. Its message is shown as it is.</summary>
internal sealed class Problem(string message) : Exception(message);

/// <summary>What is being done, and how much is done, from 0 to 1.</summary>
internal readonly record struct Step(double Done, string Text);

internal sealed class Steps(Action<Step> show) {
    private readonly Lock gate = new();
    private double done;
    public void Say(double at, string text) {
        lock (gate) { done = Math.Max(done, at); show(new Step(done, text)); }
    }
}
