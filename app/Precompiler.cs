using System.Buffers.Binary;
using System.Diagnostics;

namespace CelesteNX.App;

/// <summary>
/// Compiles the C# files ahead of time for the console, so that it does not have to at each start. The original code stays in
/// each file: mods can change everything as usual. Mods themselves are never touched, on the PC or on the console.
/// </summary>
internal sealed class Precompiler(string compiler) {
    // The game and FNA are compiled without inlining: a hook added later must also be seen by the callers compiled before it.
    private static readonly HashSet<string> hookable = ["Celeste", "FNA"];
    // A list of hooks where little is used, and a list of patches that never runs.
    private static readonly HashSet<string> skipped = ["MMHOOK_Celeste", "Celeste.Mod.mm"];

    // This compiler only exists for Linux. Elsewhere the console compiles the game itself: everything works, the start is longer.
    public bool Works => OperatingSystem.IsLinux() && File.Exists(Path.Combine(compiler, "crossgen2"));

    public async Task Folder(string from, string to, Steps progress, CancellationToken stop) {
        Directory.CreateDirectory(to);
        string[] files = Directory.GetFiles(from, "*.dll");
        int done = 0;
        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1), CancellationToken = stop }, async (file, _) => {
            await One(file, Path.Combine(to, Path.GetFileName(file)), [from], stop);
            progress.Say((double) Interlocked.Increment(ref done) / files.Length, Path.GetFileName(file));
        });
    }

    public async Task One(string source, string target, string[] references, CancellationToken stop) {
        string name = Path.GetFileNameWithoutExtension(source);
        File.Delete(target);
        if (skipped.Contains(name) || !Works) { File.Copy(source, target); return; }
        var start = new ProcessStartInfo(Path.Combine(compiler, "crossgen2")) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string argument in new[] { source, "-o", target, "--jitpath", Path.Combine(compiler, "libclrjit_universal_arm64_x64.so"), "--targetos", "linux", "--targetarch", "arm64", "-O", "--parallelism", "1", "--resilient" })
            start.ArgumentList.Add(argument);
        foreach (string folder in references) { start.ArgumentList.Add("-r"); start.ArgumentList.Add(Path.Combine(folder, "*.dll")); }
        if (hookable.Contains(name)) { start.ArgumentList.Add("--codegenopt"); start.ArgumentList.Add("JitNoInline=1"); }
        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync(CancellationToken.None), errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try { await process.WaitForExitAsync(stop); }
        catch (OperationCanceledException) { process.Kill(); throw; }
        string log = await output + await errors;
        if (process.ExitCode == 0 && File.Exists(target)) { Mark(target); return; }
        // Some files hold no code, or code for another system: the console then uses the original.
        Console.WriteLine($"{name} stays as it is: {log.Trim().Split('\n')[0]}");
        File.Delete(target);
        File.Copy(source, target);
    }

    // The compiler writes "ARM64, Linux" in the header. The console's runtime expects plain ARM64.
    private static void Mark(string path) {
        using FileStream file = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        Span<byte> four = stackalloc byte[4];
        file.Position = 60; file.ReadExactly(four);
        int at = BinaryPrimitives.ReadInt32LittleEndian(four) + 4;
        file.Position = at; file.ReadExactly(four[..2]);
        if (BinaryPrimitives.ReadUInt16LittleEndian(four) != 0xd11d) throw new InvalidDataException($"Unexpected kind of file: {path}");
        BinaryPrimitives.WriteUInt16LittleEndian(four, 0xaa64);
        file.Position = at; file.Write(four[..2]);
    }
}
