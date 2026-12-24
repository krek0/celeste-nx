using Mono.Cecil;

namespace CelesteNX.App;

/// <summary>
/// The same game and the same Everest give the same bytes, on any computer. Everest's tools leave the name of a temporary folder, the time
/// and a random number in the files, and Everest prepares every mod again as soon as Celeste.dll changes: minutes on the console.
/// </summary>
internal static class Stable {
    public static void Make(string path) {
        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(path));
        using ModuleDefinition module = ModuleDefinition.ReadModule(path, new ReaderParameters { InMemory = true, AssemblyResolver = resolver });
        module.Write(path, new WriterParameters { DeterministicMvid = true, Timestamp = 0 });
    }
}
