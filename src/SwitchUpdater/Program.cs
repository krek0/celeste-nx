using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace SwitchUpdater;

internal static class Program {
    [DllImport("__Internal")]
    private static extern void CelesteLoadingStep(string? key, string? stage, string? detail);

    [DllImport("__Internal")]
    private static extern void CelesteLoadingDone();

    [DllImport("__Internal")]
    private static extern void CelesteLoadingWaitConfirm();

    [DllImport("__Internal")]
    private static extern int HostCanAutoRestart();

    [DllImport("__Internal")]
    private static extern void HostUpdaterExit();

    private static void Step(string key, string stage, string detail) {
        Console.WriteLine($"UPDATER [{key}] {stage}: {detail}");
        try { CelesteLoadingStep(key, stage, detail); } catch { }
    }

    public static int Main(string[] args) {
        string baseDir = AppContext.BaseDirectory.TrimEnd('/', '\\');
        string sysDir = Path.Combine(baseDir, "system");
        Directory.CreateDirectory(sysDir);
        string flagPath = Path.Combine(sysDir, "update-everest.flag");
        string legacyFlagPath = Path.Combine(baseDir, "update-everest.flag");
        string origExe = Path.Combine(sysDir, "orig", "Celeste.exe");
        if (!File.Exists(origExe)) origExe = Path.Combine(baseDir, "orig", "Celeste.exe");
        string installerDir = Path.Combine(sysDir, "update-installer");
        string crossgenDir = Path.Combine(sysDir, "crossgen2");
        string workDir = Path.Combine(sysDir, "tmp", "everest-update");
        string backupDir = Path.Combine(sysDir, "backup");
        string resultPath = Path.Combine(sysDir, "update-result.txt");

        var sw = Stopwatch.StartNew();
        try {
            bool aotOnly = (File.Exists(flagPath) && File.ReadAllText(flagPath).Trim().Equals("aot", StringComparison.OrdinalIgnoreCase)) ||
                           (File.Exists(legacyFlagPath) && File.ReadAllText(legacyFlagPath).Trim().Equals("aot", StringComparison.OrdinalIgnoreCase));
            string patchedCeleste;
            string patchedHook = "";
            if (Directory.Exists(workDir)) Directory.Delete(workDir, true);
            Directory.CreateDirectory(workDir);
            if (aotOnly) {
                patchedCeleste = Path.Combine(workDir, "Celeste.dll");
                File.Copy(Path.Combine(baseDir, "Celeste.dll"), patchedCeleste, true);
            } else {
                Step("init", "Updating Everest", "Checking files...");
                if (!File.Exists(origExe))
                    throw new FileNotFoundException("Missing system/orig/Celeste.exe (reinstall with PC app once to enable autonomous Everest updates).");
                if (!Directory.Exists(installerDir) || !File.Exists(Path.Combine(installerDir, "MiniInstaller.dll")))
                    throw new DirectoryNotFoundException("Missing system/update-installer/MiniInstaller.dll.");

                CopyDir(installerDir, workDir);
                File.Copy(origExe, Path.Combine(workDir, "Celeste.exe"), true);
                string fnaSrc = Path.Combine(installerDir, "everest-lib", "FNA.dll");
                if (!File.Exists(fnaSrc)) fnaSrc = Path.Combine(sysDir, "FNA.dll");
                if (!File.Exists(fnaSrc)) fnaSrc = Path.Combine(baseDir, "FNA.dll");
                if (File.Exists(fnaSrc)) File.Copy(fnaSrc, Path.Combine(workDir, "FNA.dll"), true);
                Directory.CreateDirectory(Path.Combine(workDir, "Content"));

                // 1. Run MiniInstaller in-process
                Step("patch", "Updating Everest", "Patching Celeste.exe with MiniInstaller...");
                int miniExit = RunMiniInstaller(workDir);
                patchedCeleste = Path.Combine(workDir, "Celeste.dll");
                patchedHook = Path.Combine(workDir, "MMHOOK_Celeste.dll");
                if (miniExit != 0 || !File.Exists(patchedCeleste) || !File.Exists(patchedHook))
                    throw new InvalidOperationException($"MiniInstaller failed (exit={miniExit}).");

                Console.WriteLine($"UPDATER MiniInstaller done in {sw.Elapsed.TotalSeconds:F1}s");
            }

            // 2. Run crossgen2 AOT on Celeste.dll only
            string finalCeleste = patchedCeleste;
            string r2rOut = Path.Combine(workDir, "Celeste.r2r.dll");
            string cgDll = Path.Combine(crossgenDir, "crossgen2.dll");
            if (File.Exists(cgDll)) {
                Step("aot", "Updating Everest", "Compiling Celeste.dll (AOT ARM64)...");
                var cgSw = Stopwatch.StartNew();
                int cgExit = RunCrossgen2(crossgenDir, patchedCeleste, r2rOut, sysDir, workDir);
                if (cgExit == 0 && File.Exists(r2rOut)) {
                    Mark(r2rOut);
                    finalCeleste = r2rOut;
                    Console.WriteLine($"UPDATER crossgen2 AOT succeeded in {cgSw.Elapsed.TotalSeconds:F1}s");
                } else {
                    Console.WriteLine($"UPDATER crossgen2 exited {cgExit} after {cgSw.Elapsed.TotalSeconds:F1}s; falling back to IL Celeste.dll");
                }
            } else {
                Console.WriteLine("UPDATER crossgen2/crossgen2.dll not found; using IL Celeste.dll");
            }

            // 3. Install patched binaries
            Step("install", "Updating Everest", "Installing updated binaries...");
            File.Copy(finalCeleste, Path.Combine(baseDir, "Celeste.dll"), true);
            if (!string.IsNullOrEmpty(patchedHook) && File.Exists(patchedHook))
                File.Copy(patchedHook, Path.Combine(sysDir, "MMHOOK_Celeste.dll"), true);

            // Clean up
            TryDeleteFile(flagPath);
            TryDeleteFile(legacyFlagPath);
            TryDeleteDir(workDir);
            TryDeleteDir(installerDir);

            string summary = $"OK ({sw.Elapsed.TotalSeconds:F1}s, AOT={finalCeleste == r2rOut})";
            File.WriteAllText(resultPath, summary + "\n");
            try { CelesteLoadingDone(); } catch { }
            bool autoRestart = false;
            try { autoRestart = HostCanAutoRestart() != 0; } catch { }
            if (autoRestart) {
                Step("done", "Everest Updated!", $"Done in {sw.Elapsed.TotalSeconds:F1}s. Restarting Celeste NX...");
                Thread.Sleep(1500);
            } else {
                Step("done", "Everest Updated!", $"Done in {sw.Elapsed.TotalSeconds:F1}s. Press A to exit, then relaunch Celeste NX.");
                try { CelesteLoadingWaitConfirm(); } catch { Thread.Sleep(3000); }
            }
            try { HostUpdaterExit(); } catch { }
            return 0;
        } catch (Exception ex) {
            Console.WriteLine($"UPDATER ERROR: {ex}");
            Step("err", "Everest Update Failed", "Restoring backup...");
            RestoreBackup(backupDir, baseDir, sysDir);
            TryDeleteFile(flagPath);
            TryDeleteFile(legacyFlagPath);
            TryDeleteDir(workDir);
            try { File.WriteAllText(resultPath, $"ERROR: {ex.Message}\n"); } catch { }
            Step("err", "Everest Update Failed", "Backup restored. Press A to exit.");
            try { CelesteLoadingWaitConfirm(); } catch { Thread.Sleep(3000); }
            try { HostUpdaterExit(); } catch { }
            return 1;
        }
    }

    private static int RunMiniInstaller(string workDir) {
        string prevCwd = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(workDir);
        Environment.SetEnvironmentVariable("MINIINSTALLER_PLATFORM", "Linux");
        Environment.SetEnvironmentVariable("MINIINSTALLER_SKIP_FNA", "1");
        ResolveEventHandler resolver = (_, e) => {
            string file = Path.Combine(workDir, new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        AppDomain.CurrentDomain.AssemblyResolve += resolver;
        try {
            Assembly asm = Assembly.LoadFrom(Path.Combine(workDir, "MiniInstaller.dll"));
            MethodInfo? entry = asm.EntryPoint;
            if (entry == null) return -1;
            object? res = entry.GetParameters().Length == 0
                ? entry.Invoke(null, null)
                : entry.Invoke(null, [Array.Empty<string>()]);
            return res is int code ? code : 0;
        } finally {
            AppDomain.CurrentDomain.AssemblyResolve -= resolver;
            Directory.SetCurrentDirectory(prevCwd);
        }
    }

    private static int RunCrossgen2(string crossgenDir, string inputDll, string outputDll, string baseDir, string workDir) {
        var alc = new FolderLoadContext(crossgenDir);
        try {
            Assembly asm = alc.LoadFromAssemblyPath(Path.Combine(crossgenDir, "crossgen2.dll"));
            MethodInfo? entry = asm.EntryPoint;
            if (entry == null) return -1;
            string[] cgArgs = [
                inputDll,
                "-o", outputDll,
                "--targetos", "linux",
                "--targetarch", "arm64",
                "-O",
                "--parallelism", "3",
                "--resilient",
                "--codegenopt", "JitNoInline=1",
                "-r", Path.Combine(baseDir, "*.dll"),
                "-r", Path.Combine(workDir, "*.dll")
            ];
            object? res = entry.Invoke(null, [cgArgs]);
            return res is int code ? code : 0;
        } finally {
            alc.Unload();
        }
    }

    // Matches app/Precompiler.cs: change PE machine from 0xd11d (Linux ARM64) to 0xaa64 (plain ARM64).
    private static void Mark(string path) {
        using FileStream file = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        Span<byte> four = stackalloc byte[4];
        file.Position = 60;
        file.ReadExactly(four);
        int at = BinaryPrimitives.ReadInt32LittleEndian(four) + 4;
        file.Position = at;
        file.ReadExactly(four[..2]);
        if (BinaryPrimitives.ReadUInt16LittleEndian(four) != 0xd11d)
            throw new InvalidDataException($"Unexpected PE machine in {path}");
        BinaryPrimitives.WriteUInt16LittleEndian(four, 0xaa64);
        file.Position = at;
        file.Write(four[..2]);
    }

    private static void RestoreBackup(string backupDir, string baseDir, string sysDir) {
        if (!Directory.Exists(backupDir)) return;
        foreach (string rel in new[] { "Celeste.dll", "celeste-nx.nro" }) {
            string src = Path.Combine(backupDir, rel);
            if (File.Exists(src)) {
                try { File.Copy(src, Path.Combine(baseDir, rel), true); } catch { }
            }
        }
        foreach (string rel in new[] { "MMHOOK_Celeste.dll", "FNA.dll", "000-CelesteNX.zip" }) {
            string src = Path.Combine(backupDir, rel);
            if (File.Exists(src)) {
                try { File.Copy(src, Path.Combine(sysDir, rel), true); } catch { }
            }
        }
    }

    private static void CopyDir(string src, string dst) {
        Directory.CreateDirectory(dst);
        foreach (string dir in Directory.EnumerateDirectories(src, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(dst, Path.GetRelativePath(src, dir)));
        foreach (string file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(dst, Path.GetRelativePath(src, file)), true);
    }

    private static void TryDeleteFile(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
    private static void TryDeleteDir(string path) { try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { } }

    private sealed class FolderLoadContext(string folder) : AssemblyLoadContext(isCollectible: true) {
        protected override Assembly? Load(AssemblyName assemblyName) {
            string candidate = Path.Combine(folder, assemblyName.Name + ".dll");
            return File.Exists(candidate) ? LoadFromAssemblyPath(candidate) : null;
        }
    }
}
