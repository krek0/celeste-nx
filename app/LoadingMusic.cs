using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace CelesteNX.App;

/// <summary>
/// loading-music.raw: a piece of the game's music, played by the FMOD library of the player's own copy, for the loading screen.
/// FMOD reads parts of it on its own threads: it plays at normal speed here too, or it would miss some.
/// </summary>
internal static unsafe class LoadingMusic {
    private const string Piece = "event:/music/lvl1/main";
    private const int Rate = 48000, Seconds = 95, Block = 1024;

    /// <summary>Whether this copy has a library that this computer can run.</summary>
    public static bool Works(Game game) => OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.X64 && game.Has("lib64/libfmodstudio.so.10");

    public static void Make(Game game, string temporary, string target, CancellationToken stop) {
        Directory.CreateDirectory(temporary);
        foreach (string name in new[] { "libfmod.so.10", "libfmodstudio.so.10" }) File.WriteAllBytes(Path.Combine(temporary, name), NoExecutableStack(game.Read("lib64/" + name)));
        string[] banks = ["Master Bank.bank", "Master Bank.strings.bank", "music.bank"];
        foreach (string name in banks) File.WriteAllBytes(Path.Combine(temporary, name), game.Read("Content/FMOD/Desktop/" + name));
        // The second library finds the first one because it is already loaded.
        nint low = NativeLibrary.Load(Path.Combine(temporary, "libfmod.so.10")), studio = NativeLibrary.Load(Path.Combine(temporary, "libfmodstudio.so.10"));
        nint F(nint library, string name) => NativeLibrary.GetExport(library, name);
        static void Check(int result, string what) { if (result != 0) throw new InvalidOperationException($"FMOD error {result}, {what}"); }
        static byte[] Text(string text) => Encoding.UTF8.GetBytes(text + '\0');

        string sound = Path.Combine(temporary, "music.wav");
        nint system, core, description, instance, bank;
        Check(((delegate* unmanaged<nint*, uint, int>) F(studio, "FMOD_Studio_System_Create"))(&system, 0x00011014), "create");
        try {
            Check(((delegate* unmanaged<nint, nint*, int>) F(studio, "FMOD_Studio_System_GetLowLevelSystem"))(system, &core), "system");
            Check(((delegate* unmanaged<nint, int, int>) F(low, "FMOD_System_SetOutput"))(core, 5), "output"); // WAVWRITER_NRT
            Check(((delegate* unmanaged<nint, int, int, int, int>) F(low, "FMOD_System_SetSoftwareFormat"))(core, Rate, 3, 0), "format"); // stereo
            fixed (byte* path = Text(sound)) // SYNCHRONOUS_UPDATE and LOAD_FROM_UPDATE, STREAM_FROM_UPDATE
                Check(((delegate* unmanaged<nint, int, uint, uint, byte*, int>) F(studio, "FMOD_Studio_System_Initialize"))(system, 256, 4 | 16, 1, path), "start");
            foreach (string name in banks) fixed (byte* path = Text(Path.Combine(temporary, name)))
                Check(((delegate* unmanaged<nint, byte*, uint, nint*, int>) F(studio, "FMOD_Studio_System_LoadBankFile"))(system, path, 0, &bank), name);
            fixed (byte* path = Text(Piece)) Check(((delegate* unmanaged<nint, byte*, nint*, int>) F(studio, "FMOD_Studio_System_GetEvent"))(system, path, &description), Piece);
            Check(((delegate* unmanaged<nint, int>) F(studio, "FMOD_Studio_EventDescription_LoadSampleData"))(description), "samples");
            Check(((delegate* unmanaged<nint, nint*, int>) F(studio, "FMOD_Studio_EventDescription_CreateInstance"))(description, &instance), "instance");
            Check(((delegate* unmanaged<nint, int>) F(studio, "FMOD_Studio_EventInstance_Start"))(instance), "play");
            var update = (delegate* unmanaged<nint, int>) F(studio, "FMOD_Studio_System_Update");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (long block = 1; block <= (long) Seconds * Rate / Block; block++) {
                stop.ThrowIfCancellationRequested();
                Check(update(system), "update");
                double early = (double) block * Block / Rate - clock.Elapsed.TotalSeconds;
                if (early > 0) Thread.Sleep(TimeSpan.FromSeconds(early));
            }
        } finally { ((delegate* unmanaged<nint, int>) F(studio, "FMOD_Studio_System_Release"))(system); }
        File.WriteAllBytes(target, Trim(File.ReadAllBytes(sound)));
    }

    // Without the first tenth of a second, which is silent, a little louder, and with a soft end.
    private static byte[] Trim(byte[] wave) {
        int data = wave.AsSpan().IndexOf("data"u8) + 8, first = data + Rate / 10 * 4, length = Math.Min(wave.Length - first, (int) (93.9 * Rate) * 4);
        var sound = wave.AsSpan(first, length / 4 * 4).ToArray();
        int frames = sound.Length / 4, fade = 3 * Rate;
        double louder = Math.Pow(10, 3 / 20.0);
        Span<short> samples = MemoryMarshal.Cast<byte, short>(sound.AsSpan());
        foreach (ref short value in samples) value = (short) Math.Clamp(value * louder, short.MinValue, short.MaxValue);
        for (int i = Math.Max(0, frames - fade); i < frames; i++) for (int k = 0; k < 2; k++) samples[i * 2 + k] = (short) (samples[i * 2 + k] * (double) (frames - i) / fade);
        return sound;
    }

    // This old library asks for a stack that can hold code. It does not need it, and recent systems refuse.
    private static byte[] NoExecutableStack(byte[] library) {
        int at = (int) BinaryPrimitives.ReadInt64LittleEndian(library.AsSpan(32));
        int size = BinaryPrimitives.ReadUInt16LittleEndian(library.AsSpan(54)), count = BinaryPrimitives.ReadUInt16LittleEndian(library.AsSpan(56));
        for (int i = 0; i < count; i++, at += size) if (BinaryPrimitives.ReadUInt32LittleEndian(library.AsSpan(at)) == 0x6474e551) library[at + 4] &= 0xfe;
        return library;
    }
}
