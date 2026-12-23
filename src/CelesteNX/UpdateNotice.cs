using System.Net.Http;
using System.Text.Json;
using Celeste;
using Celeste.Mod;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;

namespace CelesteNX;

/// <summary>Checks GitHub Releases in the background and shows a subtle notice on the title/main menu when an update is available.</summary>
internal sealed class UpdateNotice {
    private const string DefaultRepo = "krek0/celeste-nx";
    private volatile string? availableTag;

    public void Load() => On.Monocle.Engine.RenderCore += RenderCore;
    public void Unload() => On.Monocle.Engine.RenderCore -= RenderCore;

    public void Initialize() {
        _ = Task.Run(CheckAsync);
    }

    private async Task CheckAsync() {
        try {
            string baseDir = Everest.PathEverest;
            string sysDir = Path.Combine(baseDir, "system");
            string installed = ReadTrimmed(Path.Combine(sysDir, "version.txt")) ?? ReadTrimmed(Path.Combine(baseDir, "version.txt")) ?? "";
            string repo = ReadTrimmed(Path.Combine(sysDir, "update-repo.txt")) ?? ReadTrimmed(Path.Combine(baseDir, "update-repo.txt")) ?? DefaultRepo;
            if (string.IsNullOrWhiteSpace(repo)) repo = DefaultRepo;

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("CelesteNX/1.0");
            using var resp = await http.GetAsync($"https://api.github.com/repos/{repo}/releases/latest").ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return;

            string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("tag_name", out var tagEl)) return;
            string? tag = tagEl.GetString()?.Trim();
            if (string.IsNullOrEmpty(tag)) return;

            string normInstalled = installed.TrimStart('v', 'V');
            string normLatest = tag.TrimStart('v', 'V');
            if (!string.Equals(normInstalled, normLatest, StringComparison.OrdinalIgnoreCase))
                availableTag = tag;
        } catch {
            // Offline / airplane mode / DNS error / no release yet: stay silent.
        }
    }

    private static string? ReadTrimmed(string path) {
        try {
            if (!File.Exists(path)) return null;
            string text = File.ReadAllText(path).Trim();
            return text.Length > 0 ? text : null;
        } catch {
            return null;
        }
    }

    private void RenderCore(On.Monocle.Engine.orig_RenderCore orig, Engine self) {
        orig(self);
        string? tag = availableTag;
        if (tag == null || Dialog.Language == null) return;
        if (Engine.Scene is not Overworld ow || ow.Current is not (OuiTitleScreen or OuiMainMenu)) return;
        if (Fonts.Get(Dialog.Language.FontFace) is not { Sizes.Count: > 0 }) return;

        string msg = $"Celeste NX {tag} available (open Manager to update)";
        const float scale = 0.52f;
        Vector2 size = ActiveFont.Measure(msg) * scale;
        Vector2 pos = new(1920f - size.X - 36f, 1080f - size.Y - 26f);

        Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp,
            DepthStencilState.None, RasterizerState.CullNone, null, Engine.ScreenMatrix);
        ActiveFont.DrawOutline(msg, pos, Vector2.Zero, Vector2.One * scale, new Color(255, 214, 120), 2f, Color.Black);
        Draw.SpriteBatch.End();
    }
}
