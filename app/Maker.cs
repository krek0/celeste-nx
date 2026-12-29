namespace CelesteNX.App;

/// <summary>Everything between the game (which the player gives) and the folder for the SD card.</summary>
internal sealed class Maker(Engine engine, string gamePath, string? fmodPath, string output, string? iconPath, Steps progress, bool importSaves = false) {
    /// <summary>The same place on every console. Saves and mods of an earlier installation stay.</summary>
    public string Target { get; } = Path.Combine(output, "switch", "celeste-nx");

    public async Task Run(CancellationToken stop) {
        progress.Say(0, "Checking your files");
        Game game = await Task.Run(() => new Game(gamePath), stop);
        if (fmodPath != null) await Task.Run(() => Fmod.Check(fmodPath), stop);
        else if (engine.HasBundledFmod) await Task.Run(() => Fmod.CheckBundled(engine.Fmod), stop);
        else throw new Problem("FMOD libraries are not bundled in this engine. Pass --fmod with fmodstudioapi11014android.tar.gz.");
        Directory.CreateDirectory(Target);
        // Not the usual temporary folder: on Linux that one is often in memory, and this takes a gigabyte.
        string temporary = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "celeste-nx", "work-" + Environment.ProcessId);
        Directory.CreateDirectory(temporary);
        using var failure = CancellationTokenSource.CreateLinkedTokenSource(stop);
        Task music = Music(game, Path.Combine(temporary, "music"), failure.Token);
        try {
            progress.Say(0.03, "Adding Everest to the game");
            string patched = Path.Combine(temporary, "game");
            await Everest.Patch(engine, game, patched, stop);

            progress.Say(0.12, "Preparing the game for the console");
            var compiler = new Precompiler(engine.Compiler);
            string[] files = ["Celeste.dll", "FNA.dll", "MMHOOK_Celeste.dll"];
            // The runtime and the libraries are the ones of the console; only the game itself comes from the patched folder.
            await Task.WhenAll(files.Select(f => Task.Run(() => compiler.One(Path.Combine(patched, f), Path.Combine(temporary, f), [engine.Managed, patched], stop), stop)));

            progress.Say(0.45, "Copying the program");
            await Task.Run(() => {
                string sysDir = Path.Combine(Target, "system");
                Directory.CreateDirectory(sysDir);
                Directory.CreateDirectory(Path.Combine(Target, "Mods"));
                Files.CopyFolder(engine.Managed, sysDir);
                File.Copy(Path.Combine(temporary, "Celeste.dll"), Path.Combine(Target, "Celeste.dll"), true);
                File.Copy(Path.Combine(temporary, "FNA.dll"), Path.Combine(sysDir, "FNA.dll"), true);
                File.Copy(Path.Combine(temporary, "MMHOOK_Celeste.dll"), Path.Combine(sysDir, "MMHOOK_Celeste.dll"), true);
                Files.CopyFolder(engine.Mods, sysDir);
                if (fmodPath != null) Fmod.Extract(fmodPath, Path.Combine(sysDir, "lib"));
                else Fmod.CopyBundled(engine.Fmod, Path.Combine(sysDir, "lib"));
                var pictures = new LoadingScreen(game);
                byte[] icon = iconPath != null ? File.ReadAllBytes(iconPath) : Nro.Jpeg(pictures.Icon());
                File.WriteAllBytes(Path.Combine(Target, "celeste-nx.nro"), Nro.Finish(File.ReadAllBytes(engine.Program), File.ReadAllBytes(engine.Title), icon));
                File.WriteAllBytes(Path.Combine(sysDir, "loading.bin"), pictures.Make());
                string origDir = Path.Combine(sysDir, "orig");
                Directory.CreateDirectory(origDir);
                File.WriteAllBytes(Path.Combine(origDir, "Celeste.exe"), game.Read("Celeste.exe"));
                if (Directory.Exists(engine.Crossgen2))
                    Files.CopyFolder(engine.Crossgen2, Path.Combine(sysDir, "crossgen2"));
                if (File.Exists(engine.EverestVersion))
                    File.Copy(engine.EverestVersion, Path.Combine(sysDir, "everest-version.txt"), true);
                if (importSaves && game.SavesFolder != null)
                    game.CopySaves(Path.Combine(Target, "Saves"));
                if (File.Exists(engine.ManagerProgram) && File.Exists(engine.ManagerTitle)) {
                    string managerTarget = Path.Combine(output, "switch", "celeste-nx-manager");
                    Directory.CreateDirectory(managerTarget);
                    byte[] managerIcon = Nro.ManagerIcon(icon);
                    File.WriteAllBytes(Path.Combine(managerTarget, "celeste-nx-manager.nro"),
                        Nro.Finish(File.ReadAllBytes(engine.ManagerProgram), File.ReadAllBytes(engine.ManagerTitle), managerIcon));
                }
            }, stop);

            progress.Say(0.55, "Copying the images, the sounds and the maps");
            await Task.Run(() => game.Content(Path.Combine(Target, "Content"), done => progress.Say(0.55 + 0.35 * done, "Copying the images, the sounds and the maps"), stop), stop);

            progress.Say(0.92, "Recording the music of the loading screen");
            await music;
            progress.Say(1, "Done");
        } catch { failure.Cancel(); throw; }
        finally {
            try { await music; } catch (OperationCanceledException) { }
            try { Directory.Delete(temporary, true); } catch (IOException) { }
        }
    }

    // It takes a minute and a half, at the same time as the rest. The loading screen works without it.
    private Task Music(Game game, string folder, CancellationToken stop) => Task.Factory.StartNew(() => {
        string sysDir = Path.Combine(Target, "system");
        Directory.CreateDirectory(sysDir);
        string target = Path.Combine(sysDir, "loading-music.raw");
        if (File.Exists(target) || !LoadingMusic.Works(game)) return;
        try { LoadingMusic.Make(game, folder, target, stop); }
        catch (Exception e) when (e is not OperationCanceledException) { Console.WriteLine($"No music on the loading screen: {e.Message}"); }
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}
