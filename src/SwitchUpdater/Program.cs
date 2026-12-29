using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;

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
    private static extern void HostUpdaterExit(int restart);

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
        string origDir = Path.Combine(sysDir, "orig");
        string origExe = Path.Combine(origDir, "Celeste.exe");
        if (!File.Exists(origExe)) origExe = Path.Combine(baseDir, "orig", "Celeste.exe");
        string coreCachePath = Path.Combine(origDir, "Celeste.core.dll");
        string coreHashPath = Path.Combine(origDir, "Celeste.core.sha256");
        string mmhookSigPath = Path.Combine(sysDir, "mmhook-sig.txt");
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
            string? newMmhookSig = null;
            bool reusedMmhook = false;

            if (Directory.Exists(workDir)) Directory.Delete(workDir, true);
            Directory.CreateDirectory(workDir);

            string cgDll = Path.Combine(crossgenDir, "crossgen2.dll");
            string r2rOut = Path.Combine(workDir, "Celeste.r2r.dll");
            string finalCeleste;

            if (aotOnly) {
                patchedCeleste = Path.Combine(workDir, "Celeste.dll");
                File.Copy(Path.Combine(baseDir, "Celeste.dll"), patchedCeleste, true);
                finalCeleste = RunCrossgen2Checked(cgDll, crossgenDir, patchedCeleste, r2rOut, sysDir, 3);
            } else {
                Step("pct:0.05", "Updating Everest", "Checking files...");
                if (!File.Exists(origExe))
                    throw new FileNotFoundException("Missing system/orig/Celeste.exe (reinstall with PC app once to enable autonomous Everest updates).");
                if (!Directory.Exists(installerDir) || !File.Exists(Path.Combine(installerDir, "MiniInstaller.dll")))
                    throw new DirectoryNotFoundException("Missing system/update-installer/MiniInstaller.dll.");

                var copySw = Stopwatch.StartNew();
                CopyDir(installerDir, workDir);
                string workOrig = Path.Combine(workDir, "orig");
                Directory.CreateDirectory(workOrig);
                File.Copy(origExe, Path.Combine(workOrig, "Celeste.exe"), true);
                File.Copy(origExe, Path.Combine(workDir, "Celeste.exe"), true);
                string fnaSrc = Path.Combine(installerDir, "everest-lib", "FNA.dll");
                if (!File.Exists(fnaSrc)) fnaSrc = Path.Combine(sysDir, "FNA.dll");
                if (!File.Exists(fnaSrc)) fnaSrc = Path.Combine(baseDir, "FNA.dll");
                if (File.Exists(fnaSrc)) File.Copy(fnaSrc, Path.Combine(workDir, "FNA.dll"), true);
                string steamSrc = Path.Combine(installerDir, "everest-lib", "lib64-linux", "Steamworks.NET.dll");
                if (!File.Exists(steamSrc)) steamSrc = Path.Combine(sysDir, "Steamworks.NET.dll");
                if (File.Exists(steamSrc)) File.Copy(steamSrc, Path.Combine(workDir, "Steamworks.NET.dll"), true);
                Directory.CreateDirectory(Path.Combine(workDir, "Content"));
                Directory.CreateDirectory(Path.Combine(workDir, "Mods"));

                // Reuse cached .NET Core converted Celeste.exe when orig/Celeste.exe hash matches.
                string origSha = Sha256File(origExe);
                string workCoreCache = Path.Combine(workDir, "Celeste.CoreGameCache.dll");
                bool hadCoreCache = File.Exists(coreCachePath) && File.Exists(coreHashPath) &&
                                    File.ReadAllText(coreHashPath).Trim().Equals(origSha, StringComparison.OrdinalIgnoreCase);
                if (hadCoreCache) {
                    File.Copy(coreCachePath, workCoreCache, true);
                    Console.WriteLine("UPDATER reused cached Celeste.core.dll");
                }
                Console.WriteLine($"UPDATER stage files done in {copySw.Elapsed.TotalSeconds:F1}s");

                // 1. Patch Celeste.exe -> Celeste.dll using MiniInstaller --fastmode maingame
                Step("pct:0.15", "Updating Everest", "Patching Celeste.exe with Everest...");
                var mainSw = Stopwatch.StartNew();
                int mainExit = RunMiniInstaller(workDir, sysDir, ["--fastmode", "maingame"]);
                patchedCeleste = Path.Combine(workDir, "Celeste.dll");
                if (mainExit != 0 || !File.Exists(patchedCeleste)) {
                    Console.WriteLine($"UPDATER FastMode maingame failed (exit={mainExit}), falling back to StandardMode");
                    mainExit = RunMiniInstaller(workDir, sysDir, Array.Empty<string>());
                    patchedHook = Path.Combine(workDir, "MMHOOK_Celeste.dll");
                    if (mainExit != 0 || !File.Exists(patchedCeleste) || !File.Exists(patchedHook))
                        throw new InvalidOperationException($"MiniInstaller failed (exit={mainExit}).");
                    Console.WriteLine($"UPDATER StandardMode MiniInstaller done in {mainSw.Elapsed.TotalSeconds:F1}s");
                    Step("pct:0.65", "Updating Everest", "Compiling Celeste.dll (AOT ARM64)...");
                    finalCeleste = RunCrossgen2Checked(cgDll, crossgenDir, patchedCeleste, r2rOut, sysDir, 3);
                } else {
                    Console.WriteLine($"UPDATER maingame patch done in {mainSw.Elapsed.TotalSeconds:F1}s");
                    if (!hadCoreCache && File.Exists(workCoreCache)) {
                        try {
                            Directory.CreateDirectory(origDir);
                            File.Copy(workCoreCache, coreCachePath, true);
                            File.WriteAllText(coreHashPath, origSha + "\n");
                        } catch { }
                    }

                    // 2. Check if MMHOOK_Celeste.dll API signature is unchanged
                    string existingMmhook = Path.Combine(sysDir, "MMHOOK_Celeste.dll");
                    var sigSw = Stopwatch.StartNew();
                    newMmhookSig = ComputeMmhookSignature(patchedCeleste, sysDir);
                    string oldMmhookSig = File.Exists(mmhookSigPath) ? File.ReadAllText(mmhookSigPath).Trim() : "";
                    bool mmhookValid = File.Exists(existingMmhook) && new FileInfo(existingMmhook).Length > 1_000_000;
                    reusedMmhook = mmhookValid && !string.IsNullOrEmpty(newMmhookSig) &&
                                   newMmhookSig.Equals(oldMmhookSig, StringComparison.OrdinalIgnoreCase);
                    Console.WriteLine($"UPDATER MMHOOK signature ({sigSw.ElapsedMilliseconds}ms): {(reusedMmhook ? "UNCHANGED (skipping HookGen)" : "CHANGED (running HookGen)")}");

                    if (reusedMmhook) {
                        Step("pct:0.60", "Updating Everest", "Compiling Celeste.dll (AOT ARM64)...");
                        finalCeleste = RunCrossgen2Checked(cgDll, crossgenDir, patchedCeleste, r2rOut, sysDir, 3);
                    } else {
                        // Run HookGen + MonoMod(MMHOOK) in parallel with crossgen2 AOT across the 3 Switch cores.
                        Step("pct:0.55", "Updating Everest", "Building hooks & compiling AOT...");
                        string aotInput = Path.Combine(workDir, "Celeste.aot-in.dll");
                        File.Copy(patchedCeleste, aotInput, true);

                        var parSw = Stopwatch.StartNew();
                        Task<int> hookTask = Task.Run(() => {
                            var hSw = Stopwatch.StartNew();
                            int exit = RunMiniInstaller(workDir, sysDir, ["--fastmode", "hookgen"]);
                            Console.WriteLine($"UPDATER hookgen done in {hSw.Elapsed.TotalSeconds:F1}s (exit={exit})");
                            return exit;
                        });
                        Task<string> aotTask = Task.Run(() =>
                            RunCrossgen2Checked(cgDll, crossgenDir, aotInput, r2rOut, sysDir, 2));

                        Task.WaitAll(hookTask, aotTask);
                        int hookExit = hookTask.Result;
                        patchedHook = Path.Combine(workDir, "MMHOOK_Celeste.dll");
                        if (hookExit != 0 || !File.Exists(patchedHook))
                            throw new InvalidOperationException($"MiniInstaller hookgen failed (exit={hookExit}).");
                        finalCeleste = aotTask.Result;
                        Console.WriteLine($"UPDATER parallel hookgen + AOT done in {parSw.Elapsed.TotalSeconds:F1}s");
                    }
                }
            }

            // 3. Install patched binaries
            Step("pct:0.95", "Updating Everest", "Installing updated binaries...");
            File.Copy(finalCeleste, Path.Combine(baseDir, "Celeste.dll"), true);
            if (!string.IsNullOrEmpty(patchedHook) && File.Exists(patchedHook))
                File.Copy(patchedHook, Path.Combine(sysDir, "MMHOOK_Celeste.dll"), true);
            if (!string.IsNullOrEmpty(newMmhookSig))
                try { File.WriteAllText(mmhookSigPath, newMmhookSig + "\n"); } catch { }

            // Clean up
            TryDeleteFile(flagPath);
            TryDeleteFile(legacyFlagPath);
            TryDeleteDir(workDir);
            TryDeleteDir(installerDir);

            string summary = $"OK ({sw.Elapsed.TotalSeconds:F1}s, AOT={finalCeleste == r2rOut}, MMHOOK={(reusedMmhook ? "cached" : "rebuilt")})";
            File.WriteAllText(resultPath, summary + "\n");
            try { CelesteLoadingDone(); } catch { }
            bool autoRestart = false;
            try { autoRestart = HostCanAutoRestart() != 0; } catch { }
            if (autoRestart) {
                Step("done", "Everest Updated!", $"Done in {sw.Elapsed.TotalSeconds:F1}s. Restarting Celeste NX...");
                Thread.Sleep(1200);
            } else {
                Step("done", "Everest Updated!", $"Done in {sw.Elapsed.TotalSeconds:F1}s. Press any button to continue.");
                try { CelesteLoadingWaitConfirm(); } catch { Thread.Sleep(3000); }
            }
            try { HostUpdaterExit(1); } catch { }
            return 0;
        } catch (Exception ex) {
            Console.WriteLine($"UPDATER ERROR: {ex}");
            Step("err", "Everest Update Failed", "Restoring backup...");
            RestoreBackup(backupDir, baseDir, sysDir);
            TryDeleteFile(flagPath);
            TryDeleteFile(legacyFlagPath);
            TryDeleteDir(workDir);
            try { File.WriteAllText(resultPath, $"ERROR: {ex.Message}\n"); } catch { }
            Step("err", "Everest Update Failed", "Backup restored. Press any button to exit.");
            try { CelesteLoadingWaitConfirm(); } catch { Thread.Sleep(3000); }
            try { HostUpdaterExit(0); } catch { }
            return 1;
        }
    }

    private static string RunCrossgen2Checked(string cgDll, string crossgenDir, string inputDll, string r2rOut, string sysDir, int parallelism) {
        if (!File.Exists(cgDll)) {
            Console.WriteLine("UPDATER crossgen2/crossgen2.dll not found; using IL Celeste.dll");
            return inputDll;
        }
        var cgSw = Stopwatch.StartNew();
        int cgExit = RunCrossgen2(crossgenDir, inputDll, r2rOut, sysDir, parallelism);
        if (cgExit == 0 && File.Exists(r2rOut)) {
            Mark(r2rOut);
            Console.WriteLine($"UPDATER crossgen2 AOT succeeded in {cgSw.Elapsed.TotalSeconds:F1}s (p={parallelism})");
            return r2rOut;
        }
        Console.WriteLine($"UPDATER crossgen2 exited {cgExit} after {cgSw.Elapsed.TotalSeconds:F1}s; falling back to IL Celeste.dll");
        return inputDll;
    }

    private static readonly object MiniLock = new();
    private static Assembly? _miniAsm;

    private static int RunMiniInstaller(string workDir, string sysDir, string[] miniArgs) {
        lock (MiniLock) {
            string prevCwd = Directory.GetCurrentDirectory();
            Directory.SetCurrentDirectory(workDir);
            Environment.SetEnvironmentVariable("MINIINSTALLER_PLATFORM", "Linux");
            Environment.SetEnvironmentVariable("MINIINSTALLER_SKIP_FNA", "1");
            ResolveEventHandler resolver = (_, e) => {
                string name = new AssemblyName(e.Name).Name + ".dll";
                string sysFile = Path.Combine(sysDir, name);
                if (File.Exists(sysFile)) return Assembly.LoadFrom(sysFile);
                string workFile = Path.Combine(workDir, name);
                return File.Exists(workFile) ? Assembly.LoadFrom(workFile) : null;
            };
            AppDomain.CurrentDomain.AssemblyResolve += resolver;
            try {
                _miniAsm ??= Assembly.LoadFrom(Path.Combine(workDir, "MiniInstaller.dll"));
                MethodInfo? entry = _miniAsm.EntryPoint;
                if (entry == null) return -1;
                object? res = entry.GetParameters().Length == 0
                    ? entry.Invoke(null, null)
                    : entry.Invoke(null, [miniArgs]);
                return res is int code ? code : 0;
            } finally {
                AppDomain.CurrentDomain.AssemblyResolve -= resolver;
                Directory.SetCurrentDirectory(prevCwd);
            }
        }
    }

    private static int RunCrossgen2(string crossgenDir, string inputDll, string outputDll, string sysDir, int parallelism) {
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
                "--parallelism", parallelism.ToString(),
                "--resilient",
                "--codegenopt", "JitNoInline=1",
                "-r", Path.Combine(sysDir, "*.dll")
            ];
            object? res = entry.Invoke(null, [cgArgs]);
            return res is int code ? code : 0;
        } finally {
            alc.Unload();
        }
    }

    // Hashes all ECMA-335 type/method/parameter signatures in Celeste.dll plus HookGen/RuntimeDetour versions.
    // Any change to type visibility, method signature, return type, parameter type/name, or MonoMod version
    // changes the hash and triggers full MMHOOK_Celeste.dll regeneration.
    private static string ComputeMmhookSignature(string celesteDll, string sysDir) {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Feed(string s) {
            byte[] b = Encoding.UTF8.GetBytes(s);
            hash.AppendData(b);
            hash.AppendData([(byte)0]);
        }
        void FeedInt(int v) {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(b, v);
            hash.AppendData(b);
        }

        Feed("mmhook-sig-v1");
        foreach (string dll in new[] { "MonoMod.RuntimeDetour.dll", "MonoMod.RuntimeDetour.HookGen.dll", "FNA.dll" }) {
            string p = Path.Combine(sysDir, dll);
            if (File.Exists(p)) {
                var fi = new FileInfo(p);
                Feed(dll);
                FeedInt((int)fi.Length);
            }
        }

        using var ms = new MemoryStream(File.ReadAllBytes(celesteDll), writable: false);
        using var pe = new PEReader(ms);
        MetadataReader mr = pe.GetMetadataReader();

        foreach (TypeDefinitionHandle th in mr.TypeDefinitions) {
            TypeDefinition td = mr.GetTypeDefinition(th);
            FeedInt((int)td.Attributes);
            Feed(mr.GetString(td.Namespace));
            Feed(mr.GetString(td.Name));
            foreach (GenericParameterHandle gph in td.GetGenericParameters()) {
                GenericParameter gp = mr.GetGenericParameter(gph);
                FeedInt((int)gp.Attributes);
                Feed(mr.GetString(gp.Name));
            }
            foreach (MethodDefinitionHandle mh in td.GetMethods()) {
                MethodDefinition md = mr.GetMethodDefinition(mh);
                FeedInt((int)md.Attributes);
                FeedInt((int)md.ImplAttributes);
                Feed(mr.GetString(md.Name));
                byte[] sig = mr.GetBlobBytes(md.Signature);
                FeedInt(sig.Length);
                hash.AppendData(sig);
                foreach (ParameterHandle ph in md.GetParameters()) {
                    Parameter param = mr.GetParameter(ph);
                    FeedInt(param.SequenceNumber);
                    FeedInt((int)param.Attributes);
                    Feed(mr.GetString(param.Name));
                }
            }
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string Sha256File(string path) {
        using FileStream fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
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
        foreach (string dir in Directory.EnumerateDirectories(src, "*", SearchOption.AllDirectories)) {
            string rel = Path.GetRelativePath(src, dir);
            if (rel.StartsWith("piton-apphosts", StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.Combine(dst, rel));
        }
        foreach (string file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories)) {
            string rel = Path.GetRelativePath(src, file);
            if (rel.StartsWith("piton-apphosts", StringComparison.OrdinalIgnoreCase)) continue;
            string name = Path.GetFileName(file);
            if (name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Celeste-icon.png", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("MonoMod.Patcher", StringComparison.Ordinal) ||
                name.Equals("MonoMod.RuntimeDetour.HookGen", StringComparison.Ordinal))
                continue;
            File.Copy(file, Path.Combine(dst, rel), true);
        }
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
