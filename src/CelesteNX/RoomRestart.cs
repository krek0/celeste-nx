using System.Diagnostics;
using System.Runtime.CompilerServices;
using Celeste;
using Celeste.Mod;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;

namespace CelesteNX;

/// <summary>
/// After a death the curtain closes for half a second, then the game throws the room away and makes it again, on a black screen. With thousands
/// of objects that takes longer than the curtain itself. In such a room the work starts while the curtain closes, just early enough to be ready
/// when it is closed: the curtain goes on over a still picture of the room. Between two objects, the next picture is shown when it is due.
/// If the room takes a little longer than the curtain, the curtain closes a little more slowly instead of waiting on a black screen.
/// Small rooms, and anything other than Level.Reload behind the curtain, stay as they are.
/// </summary>
internal static class RoomRestart {
    /// <summary>Below this, in seconds, the game does it on the black screen as usual.</summary>
    private const double Short = 0.07;
    private const double Picture = 1 / 60.0;
    /// <summary>The curtain never closes more slowly than this.</summary>
    private const double Slowest = 0.55;

    /// <summary>For the measurements.</summary>
    public static bool Enabled = true;
    public static Action? Drawn;
    public static int Pictures { get; private set; }
    public static double Black { get; private set; }
    public static double Longest { get; private set; }
    /// <summary>Seconds spent on the pictures.</summary>
    public static double Drawing { get; private set; }

    /// <summary>Seconds that the restart under way should take, 0 otherwise.</summary>
    public static double Expected { get; private set; }

    private enum Step { None, Waiting, Photograph, Ready }
    private static Step step;
    private static ScreenWipe? seen, curtain;
    // Only while it is needed: a level kept here would keep all its objects in memory.
    private static Level level = null!;
    private static RenderTarget2D? still;
    private static bool between, closed;
    private static int thread, calls;
    private static long due, shown;
    private static double pace;
    // What is left of the player goes on moving too.
    private static DeathEffect? burst;
    private static Vector2 burstAt, camera;
    private static Action? later;
    private static readonly Random random = new();
    private static readonly Dictionary<string, double> known = new(StringComparer.Ordinal);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "ending")] private static extern ref bool Ending(ScreenWipe wipe);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "beginCalled")] private static extern ref bool Begun(SpriteBatch batch);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "deathEffect")] private static extern ref DeathEffect? Burst(PlayerDeadBody body);
    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "set_DeltaTime")] private static extern void SetDeltaTime(Engine? engine, float time);

    public static void Load() {
        On.Celeste.ScreenWipe.Update += Update;
        // The first one here is the closest to the game: the photograph has nothing of what others draw over the screen.
        On.Monocle.Engine.RenderCore += Draw;
    }

    public static void Unload() {
        On.Celeste.ScreenWipe.Update -= Update;
        On.Monocle.Engine.RenderCore -= Draw;
        still?.Dispose();
        still = null;
    }

    private static string Name(Level level) => level.Session.Area.SID + "/" + level.Session.Level;

    private static void Update(On.Celeste.ScreenWipe.orig_Update orig, ScreenWipe self, Scene scene) {
        if (self != seen) {
            Forget();
            seen = self;
            if (Enabled && !self.WipeIn && scene is Level { Completed: false } here && self.OnComplete is { Target: Level } action && action.Target == here && action.Method.Name == nameof(Level.Reload)) {
                // Never seen before: from the number of objects. Too much only means a still picture for a little longer, once.
                double time = known.TryGetValue(Name(here), out double before) ? before : here.Entities.Count > 800 ? here.Entities.Count * 0.0003 : 0;
                if (time > Short) (step, level, Expected) = (Step.Waiting, here, time);
            }
        }
        if (step == Step.Waiting && (1 - self.Percent) * self.Duration <= Expected + 3 * Picture) step = Step.Photograph;
        else if (step == Step.Ready) { step = Step.None; Go(self); return; }
        else if (self.OnComplete is { Target: Level } last && Ends(self) && last.Method.Name == nameof(Level.Reload)) {
            // Learns how long a room takes when it is done the usual way.
            string name = Name((Level) last.Target!);
            long begin = Stopwatch.GetTimestamp();
            orig(self, scene);
            Learn(name, Stopwatch.GetElapsedTime(begin).TotalSeconds);
            return;
        }
        orig(self, scene);
    }

    private static void Forget() { step = Step.None; level = null!; seen = curtain = null; burst = null; Expected = 0; }
    private static bool Ends(ScreenWipe wipe) => wipe.Completed && !Ending(wipe);
    private static void Learn(string name, double time) {
        if (time > Short || known.ContainsKey(name)) known[name] = time;
    }

    private static void Draw(On.Monocle.Engine.orig_RenderCore orig, Engine self) {
        if (step != Step.Photograph || Engine.Scene != level || level.Wipe == null || level.Wipe != seen) {
            orig(self);
            if (step == Step.Photograph) Forget();
            return;
        }
        GraphicsDevice device = self.GraphicsDevice;
        PresentationParameters size = device.PresentationParameters;
        if (still == null || still.IsDisposed || still.Width != size.BackBufferWidth || still.Height != size.BackBufferHeight) {
            still?.Dispose();
            still = new RenderTarget2D(device, size.BackBufferWidth, size.BackBufferHeight, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        }
        ScreenWipe wipe = level.Wipe;
        PlayerDeadBody? body = level.Entities.FindFirst<PlayerDeadBody>();
        burst = null;
        if (body is { Visible: true } && Burst(body) is { Visible: true } effect && level.Zoom == 1 && level.ScreenPadding == 0 && !SaveData.Instance.Assists.MirrorMode
            && GameplayBuffers.TempA is { Width: 320, Height: 180 } && GameplayBuffers.Level is { Width: 320 }) {
            burst = effect; burstAt = body.Position + effect.Position; camera = (level.Camera.Position + level.ShakeVector).Floor();
            body.Visible = false;
        }
        level.Wipe = null;
        device.ScreenSubstitute = still;
        try { orig(self); }
        finally { device.ScreenSubstitute = null; level.Wipe = wipe; if (burst != null) body!.Visible = true; }
        Curtain(device, wipe);
        step = Step.Ready;
    }

    private static void Curtain(GraphicsDevice device, ScreenWipe wipe) {
        wipe.BeforeRender(level);
        bool moving = burst is { Percent: < 1 };
        if (moving) {
            // As the game does, small first: the same large pixels.
            device.SetRenderTarget(GameplayBuffers.TempA);
            device.Clear(Color.Transparent);
            Monocle.Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone, null, Matrix.CreateTranslation(-camera.X, -camera.Y, 0));
            DeathEffect.Draw(burstAt, burst!.Color, burst.Percent);
            Monocle.Draw.SpriteBatch.End();
        }
        device.SetRenderTarget(null);
        device.Viewport = new Viewport(0, 0, still!.Width, still.Height);
        Monocle.Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone);
        Monocle.Draw.SpriteBatch.Draw(still, Vector2.Zero, Color.White);
        Monocle.Draw.SpriteBatch.End();
        device.Viewport = Engine.Viewport;
        if (moving) {
            Monocle.Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone, null, Matrix.CreateScale(6) * Engine.ScreenMatrix);
            Monocle.Draw.SpriteBatch.Draw((RenderTarget2D) GameplayBuffers.TempA, Vector2.Zero, Color.White);
            Monocle.Draw.SpriteBatch.End();
        }
        wipe.Render(level);
    }

    // What ScreenWipe.Update does at the end of the curtain, earlier.
    private static void Go(ScreenWipe wipe) {
        string name = Name(level);
        curtain = wipe; closed = false; later = null; Pictures = 0; Black = Longest = Drawing = 0;
        pace = Math.Clamp((1 - wipe.Percent) * wipe.Duration / Expected, Slowest, 1);
        thread = Environment.CurrentManagedThreadId;
        // The time of the pictures that the game does not make itself.
        if (level.TimerStarted && !level.TimerStopped && !level.InCredits && level.Session.Area.ID != 8) {
            long ticks = TimeSpan.FromSeconds(Engine.RawDeltaTime).Ticks * (long) Math.Ceiling((1 - wipe.Percent) * wipe.Duration / Picture);
            SaveData.Instance.AddTime(level.Session.Area, ticks);
            level.Session.Time += ticks;
        }
        wipe.Completed = Ending(wipe) = true;
        level.Remove(wipe);
        if (level.Wipe == wipe) level.Wipe = null;
        long begin = shown = Stopwatch.GetTimestamp();
        due = begin; between = true;
        try {
            wipe.OnComplete();
            Learn(name, Stopwatch.GetElapsedTime(begin).TotalSeconds);
            // Ready too early: the curtain closes first.
            while (!closed && between) {
                if (Stopwatch.GetTimestamp() < due) Thread.Sleep(1);
                else Show();
            }
        } finally {
            // From the first black picture to the room, without what the game always takes.
            Black = closed ? Stopwatch.GetElapsedTime(shown).TotalSeconds : 0;
            between = false; Forget();
            Action? rest = later;
            later = null;
            rest?.Invoke();
        }
    }

    /// <summary>For something that would stop the curtain: done when it is closed. False: now is fine.</summary>
    public static bool Later(Action action) {
        if (!between || closed) return false;
        later = action;
        return true;
    }

    /// <summary>Called between two objects of a room. Looking at the clock more than ten thousand times took a tenth of the restart: one in eight is enough.</summary>
    public static void Between() {
        if (between && !closed && (++calls & 7) == 0 && Stopwatch.GetTimestamp() >= due) Show();
    }

    private static void Show() {
        long now = Stopwatch.GetTimestamp();
        // An object being made by another thread, or in the middle of its own drawing.
        if (Environment.CurrentManagedThreadId != thread || Begun(Monocle.Draw.SpriteBatch)) return;
        GraphicsDevice device = Engine.Instance.GraphicsDevice;
        RenderTargetBinding[] targets = device.GetRenderTargets();
        if (targets.Length > 0 && now - due < 3 * Picture * Stopwatch.Frequency) return;
        ScreenWipe wipe = curtain!;
        between = false;
        bool good = false;
        float delta = Engine.DeltaTime;
        long waited = 0;
        // The room has its own order of random numbers, always the same.
        Calc.PushRandom(random);
        try {
            double late = (now - shown) / (double) Stopwatch.Frequency;
            Longest = Math.Max(Longest, late);
            SetDeltaTime(null, (float) (delta * pace));
            for (int steps = Math.Clamp((int) Math.Round(late / Picture), 1, 30); steps > 0 && wipe.Percent < 1; steps--) {
                wipe.Percent = Calc.Approach(wipe.Percent, 1, (float) (Picture * pace / wipe.Duration));
                wipe.Update(level);
                if (burst != null) burst.Percent = Calc.Approach(burst.Percent, 1, (float) (Picture * pace / burst.Duration));
            }
            Viewport view = device.Viewport;
            Curtain(device, wipe);
            NxModule.Fps.Picture();
            Drawn?.Invoke();
            // This waits when the screen still has two pictures to show. The next one is made later by as much, not to wait again.
            waited = Stopwatch.GetTimestamp();
            device.Present();
            waited = Stopwatch.GetTimestamp() - waited;
            device.SetRenderTargets(targets.Length == 0 ? null : targets);
            device.Viewport = view;
            Audio.Update();
            Pictures++;
            closed = wipe.Percent >= 1;
            good = true;
        } catch (Exception e) {
            // A curtain that needs the room itself: the rest happens without pictures.
            Logger.Warn("CelesteNX", $"{wipe.GetType()} cannot go on while the room starts again: {e.Message}");
        } finally { Calc.PopRandom(); SetDeltaTime(null, delta); }
        shown = now;
        due = now + waited + (long) (Picture * Stopwatch.Frequency);
        Drawing += Stopwatch.GetElapsedTime(now).TotalSeconds;
        between = good;
        if (closed && later != null) { Action rest = later; later = null; rest(); }
    }
}
