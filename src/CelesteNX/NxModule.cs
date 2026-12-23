using Celeste;
using Celeste.Mod;
using FMOD.Studio;

namespace CelesteNX;

public sealed class NxSettings : EverestModuleSettings {
    [SettingName("Show FPS")]
    public bool ShowFps { get; set; }

    [SettingName("Show CPU, RAM and GPU speed")]
    public bool ShowSpeeds { get; set; }

    [SettingName("Faster console in heavy rooms")]
    public bool FasterInHeavyRooms { get; set; } = true;
}

/// <summary>
/// The part of this port that lives in a mod: what startup remembers from one launch to the next (StartupIndex),
/// when the shortcuts built into this Everest and FNA are used (Rooms), a large room that starts again behind its curtain (RoomRestart),
/// a faster console where a room needs it (RoomSpeed), a word about the keyboard (KeyboardHint), and the frame counter.
/// It never prepares or changes a mod. The game works without it, only slower.
/// </summary>
public sealed class NxModule : EverestModule {
    private static NxModule instance = null!;
    internal static NxSettings Options => (NxSettings) instance._Settings;
    public override Type SettingsType => typeof(NxSettings);
    private readonly StartupIndex startup = new();
    private readonly FpsCounter fps = new();
    private readonly UpdateNotice updateNotice = new();
    internal static FpsCounter Fps => instance.fps;

    public NxModule() => instance = this;

    public override void Load() { startup.Load(); Rooms.Load(); RoomRestart.Load(); RoomSpeed.Load(); KeyboardHint.Load(); fps.Load(); updateNotice.Load(); }
    public override void Initialize() { startup.Initialize(); Rooms.Initialize(); updateNotice.Initialize(); }
    public override void Unload() { updateNotice.Unload(); fps.Unload(); KeyboardHint.Unload(); RoomSpeed.Unload(); RoomRestart.Unload(); Rooms.Unload(); startup.Unload(); }
}
