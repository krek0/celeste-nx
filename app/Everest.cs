using System.Diagnostics;
using System.Reflection;

namespace CelesteNX.App;

/// <summary>Runs Everest's own installer on the game, in a separate process, as it is.</summary>
internal static class Everest {
    public const string Verb = "everest-installer";

    /// <summary>Puts the patched game in a folder: Celeste.dll, FNA.dll, MMHOOK_Celeste.dll and the libraries they use.</summary>
    public static async Task Patch(Engine engine, Game game, string folder, CancellationToken stop) {
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Files.CopyFolder(engine.Installer, folder);
        foreach (string name in new[] { "Celeste.exe", "FNA.dll", "Celeste.exe.config", "FNA.dll.config" })
            if (game.Has(name)) File.WriteAllBytes(Path.Combine(folder, name), game.Read(name));
        Directory.CreateDirectory(Path.Combine(folder, "Content"));
        var start = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(Verb);
        start.ArgumentList.Add(folder);
        start.Environment["MINIINSTALLER_PLATFORM"] = "Linux";
        using Process process = Process.Start(start)!;
        process.StandardInput.Close();
        Task<string> output = process.StandardOutput.ReadToEndAsync(CancellationToken.None), errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try { await process.WaitForExitAsync(stop); }
        catch (OperationCanceledException) { process.Kill(true); throw; }
        string log = await output + await errors;
        string[] made = [.. new[] { "Celeste.dll", "FNA.dll", "MMHOOK_Celeste.dll" }.Select(n => Path.Combine(folder, n))];
        if (process.ExitCode != 0 || !made.All(File.Exists)) throw new Problem("Everest could not be added to the game.\n\n" + log[Math.Max(0, log.Length - 3000)..]);
        foreach (string file in made) Stable.Make(file);
    }

    /// <summary>In the separate process.</summary>
    public static int Inside(string[] args) {
        string folder = args[0];
        Directory.SetCurrentDirectory(folder);
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) => {
            string file = Path.Combine(folder, new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        return Assembly.LoadFrom(Path.Combine(folder, "MiniInstaller.dll")).EntryPoint!.Invoke(null, [Array.Empty<string>()]) as int? ?? 0;
    }
}
