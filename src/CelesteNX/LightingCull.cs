using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Celeste;
using Celeste.Mod;
using Microsoft.Xna.Framework;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Monocle;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;

namespace CelesteNX;

/// <summary>
/// Filters off-screen LightOcclude, EffectCutout, and BloomPoint components before LightingRenderer.DrawLightOccluders
/// and BloomRenderer.Apply loop over all of them (which is O(dirtyLights * occluders) in large rooms).
/// </summary>
internal static class LightingCull {
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static ILHook? occludersHook, bloomHook;
    private static readonly List<Component> filteredOccluders = [];
    private static readonly List<Component> filteredCutouts = [];
    private static readonly List<Component> filteredBloom = [];
    private static readonly List<Component> empty = [];
    private static bool hasDirtyBounds;
    private static int dirtyMinX, dirtyMinY, dirtyMaxX, dirtyMaxY;
    private static long occChecked, occCulled, bloomChecked, bloomCulled;

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lights")]
    private static extern ref VertexLight[] Lights(LightingRenderer renderer);

    public static void Load() {
        if (occludersHook != null) return;
        if (typeof(LightingRenderer).GetMethod("DrawLightOccluders", Any) is { } drawOcc)
            occludersHook = new ILHook(drawOcc, PatchOccluders);
        if (typeof(BloomRenderer).GetMethod(nameof(BloomRenderer.Apply), Any) is { } applyBloom)
            bloomHook = new ILHook(applyBloom, PatchBloom);
    }

    public static void Unload() {
        occludersHook?.Dispose(); occludersHook = null;
        bloomHook?.Dispose(); bloomHook = null;
        filteredOccluders.Clear(); filteredCutouts.Clear(); filteredBloom.Clear();
    }

    public static void LogAndReset() {
        if (occChecked > 1000 || bloomChecked > 1000)
            Logger.Info("CelesteNX", $"Lighting/bloom cull: occluders {occCulled}/{occChecked}, bloom {bloomCulled}/{bloomChecked}");
        occChecked = occCulled = bloomChecked = bloomCulled = 0;
    }

    private static void PatchOccluders(ILContext il) {
        var c = new ILCursor(il);
        MethodReference filterOcc = il.Import(typeof(LightingCull).GetMethod(nameof(FilterOccluders), Any)!);
        MethodReference filterCut = il.Import(typeof(LightingCull).GetMethod(nameof(FilterCutouts), Any)!);
        int patched = 0;
        if (c.TryGotoNext(MoveType.After, i => i.MatchCallvirt<Tracker>("GetComponents")
            && i.Operand is GenericInstanceMethod g && g.GenericArguments[0].FullName == typeof(LightOcclude).FullName)) {
            c.Emit(OpCodes.Ldarg_0);
            c.Emit(OpCodes.Call, filterOcc);
            patched++;
        }
        if (c.TryGotoNext(MoveType.After, i => i.MatchCallvirt<Tracker>("GetComponents")
            && i.Operand is GenericInstanceMethod g && g.GenericArguments[0].FullName == typeof(EffectCutout).FullName)) {
            c.Emit(OpCodes.Call, filterCut);
            patched++;
        }
        if (patched > 0) Logger.Info("CelesteNX", "Light occluders and cutouts are filtered to dirty lights");
    }

    private static void PatchBloom(ILContext il) {
        var c = new ILCursor(il);
        MethodReference filterBloom = il.Import(typeof(LightingCull).GetMethod(nameof(FilterBloom), Any)!);
        if (c.TryGotoNext(MoveType.After, i => i.MatchCallvirt<Tracker>("GetComponents")
            && i.Operand is GenericInstanceMethod g && g.GenericArguments[0].FullName == typeof(BloomPoint).FullName)) {
            c.Emit(OpCodes.Ldarg_2);
            c.Emit(OpCodes.Call, filterBloom);
            Logger.Info("CelesteNX", "Off-screen bloom points are skipped");
        }
    }

    private static List<Component> FilterOccluders(List<Component> all, LightingRenderer renderer) {
        if (!Rooms.Cull) { hasDirtyBounds = false; return all; }
        VertexLight[] lights = Lights(renderer);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        bool any = false;
        for (int i = 0; i < lights.Length; i++) {
            VertexLight? light = lights[i];
            if (light == null || !light.Dirty) continue;
            Vector2 center = light.InSolid ? light.LastNonSolidPosition : light.Center;
            int r = (int) MathF.Ceiling(light.EndRadius) + 4;
            int lx = (int) center.X - r, ly = (int) center.Y - r;
            int rx = (int) center.X + r, ry = (int) center.Y + r;
            if (lx < minX) minX = lx;
            if (ly < minY) minY = ly;
            if (rx > maxX) maxX = rx;
            if (ry > maxY) maxY = ry;
            any = true;
        }
        hasDirtyBounds = any;
        dirtyMinX = minX; dirtyMinY = minY; dirtyMaxX = maxX; dirtyMaxY = maxY;
        if (!any) {
            occChecked += all.Count; occCulled += all.Count;
            return empty;
        }
        if (all.Count < 16) return all;
        filteredOccluders.Clear();
        ReadOnlySpan<Component> span = CollectionsMarshal.AsSpan(all);
        occChecked += span.Length;
        for (int i = 0; i < span.Length; i++) {
            Component comp = span[i];
            if (comp is not LightOcclude occ || !occ.Visible || occ.Entity is not { Visible: true } entity) {
                occCulled++;
                continue;
            }
            if (occ.GetType() != typeof(LightOcclude)) {
                filteredOccluders.Add(comp);
                continue;
            }
            int l, t, r, b;
            Rectangle? bounds = Rooms.Bounds(occ);
            if (bounds.HasValue) {
                Rectangle rect = bounds.GetValueOrDefault();
                l = (int) entity.X + rect.X;
                t = (int) entity.Y + rect.Y;
                r = l + rect.Width;
                b = t + rect.Height;
            } else {
                l = occ.Left; t = occ.Top; r = l + occ.Width; b = t + occ.Height;
            }
            if (r <= minX || l >= maxX || b <= minY || t >= maxY) {
                occCulled++;
                continue;
            }
            filteredOccluders.Add(comp);
        }
        return filteredOccluders;
    }

    private static List<Component> FilterCutouts(List<Component> all) {
        if (!Rooms.Cull) return all;
        if (!hasDirtyBounds) return empty;
        if (all.Count < 8) return all;
        filteredCutouts.Clear();
        ReadOnlySpan<Component> span = CollectionsMarshal.AsSpan(all);
        int minX = dirtyMinX, minY = dirtyMinY, maxX = dirtyMaxX, maxY = dirtyMaxY;
        for (int i = 0; i < span.Length; i++) {
            Component comp = span[i];
            if (comp is not EffectCutout cut || !cut.Visible || cut.Entity is not { Visible: true }) continue;
            Rectangle b = cut.Bounds;
            if (b.Right <= minX || b.Left >= maxX || b.Bottom <= minY || b.Top >= maxY) continue;
            filteredCutouts.Add(comp);
        }
        return filteredCutouts;
    }

    private static List<Component> FilterBloom(List<Component> all, Scene scene) {
        if (!Rooms.Cull || all.Count < 16 || scene is not Level level) return all;
        Camera cam = level.Camera;
        if (cam == null || cam.Angle != 0f || cam.Zoom < 0.25f) return all;
        float pad = 32f / cam.Zoom;
        float minX = cam.Left - pad, minY = cam.Top - pad, maxX = cam.Right + pad, maxY = cam.Bottom + pad;
        filteredBloom.Clear();
        ReadOnlySpan<Component> span = CollectionsMarshal.AsSpan(all);
        bloomChecked += span.Length;
        for (int i = 0; i < span.Length; i++) {
            Component comp = span[i];
            if (comp is not BloomPoint bp || !bp.Visible || bp.Radius <= 0f || bp.Alpha <= 0f) {
                bloomCulled++;
                continue;
            }
            if (bp.Entity is not { } entity) {
                filteredBloom.Add(comp);
                continue;
            }
            float x = entity.Position.X + bp.Position.X, y = entity.Position.Y + bp.Position.Y, r = bp.Radius;
            if (x + r < minX || x - r > maxX || y + r < minY || y - r > maxY) {
                bloomCulled++;
                continue;
            }
            filteredBloom.Add(comp);
        }
        return filteredBloom;
    }
}
