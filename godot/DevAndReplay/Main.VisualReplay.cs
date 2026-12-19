#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class Main
{
    internal sealed class ReplaySnapshot
    {
        internal Transform3D Camera;
        internal float Fov;
        internal bool Paused, Hud, Avatar;
        internal double TimeScale;
        internal int MaxFps;
        internal readonly SortedDictionary<string, VisualTerrainPreview> Terrain = new(StringComparer.Ordinal);
        internal string TerrainKey = "", WaterKey = "", LightKey = "", SnowKey = "", TrackKey = "", Key = "";
    }

    internal bool AllowVisualReplay => _args.ContainsKey("--visual-replay")
        && TryGetArgValue("--profile-cache-dir", out string dir)
        && Path.IsPathFullyQualified(dir)
        && !_isSnowBench && _showcase == null;

    internal void RequireVisualReplay()
    {
        if (_world == null || _seasonJumpTask != null || _pauseMenuOpen || _noteDialogOpen
            || _noteCaptureInProgress || _envSyncGraceFrames > 0 || _watershedOverlay.IsIntroActive
            || _watershedOverlay.IsGameplayMapOpen || _hud.InspectorOpen || _waterBrushHeld || _cruise
            || _quitting || _camera == null || _mouseLook.IsDragLooking)
            throw new InvalidOperationException("Close active controls and allow terrain loading to finish.");
    }

    internal string ReplayBlocker()
    {
        BridgeGetPlayerWorldXZ(out double x, out double z);
        string need = _streamer.ReplayCoverage(x, z);
        if (need != "") return need;
        _streamer.DrainVisualWork = true;
        if (_pendingWaterProjection != null || !ReferenceEquals(_acceptedRoutingPage, _requestedRoutingPage))
            return "Watershed routing or water projection is pending.";
        if (_streamer.HasPendingDirtyBedCells || _lastDirtyBedCellCount != 0)
            return "Dirty terrain work is pending.";
        if (_dynamicWaterRenderer.HasPendingReplayWork)
            return "Water blocks are uploading.";
        return _streamer.ReplayBlocker();
    }

    internal ReplaySnapshot CaptureReplaySnapshot()
    {
        RequireVisualReplay();
        var saved = new ReplaySnapshot
        {
            Camera = _camera.Transform,
            Fov = _camera.Fov,
            Paused = _paused,
            TimeScale = Engine.TimeScale,
            MaxFps = Engine.MaxFps,
            Hud = _hud.Visible,
            Avatar = _survivor.Visible,
        };
        BridgeGetPlayerWorldXZ(out double x, out double z);
        _streamer.CaptureReplayTerrain(saved.Terrain, x, z);

        static string Key(object value) => VisualTerrainPreview.Digest(JsonSerializer.SerializeToUtf8Bytes(value));
        static string TextureKey(Texture2D? texture)
        {
            if (texture == null) return "unbound";
            using Image? image = texture.GetImage();
            if (image == null || image.IsEmpty()) throw new InvalidOperationException("Missing replay surface data.");
            return VisualTerrainPreview.Digest(image.GetData());
        }
        static string FormatFloat(Variant value)
            => value.AsSingle().ToString("R", CultureInfo.InvariantCulture);
        static string FormatVec2(Variant value)
        {
            Vector2 v = value.AsVector2();
            return string.Create(CultureInfo.InvariantCulture, $"{v.X:R},{v.Y:R}");
        }
        static string FormatVec4(Variant value)
        {
            Vector4 v = value.AsVector4();
            return string.Create(CultureInfo.InvariantCulture, $"{v.X:R},{v.Y:R},{v.Z:R},{v.W:R}");
        }

        saved.TerrainKey = Key(saved.Terrain.Values.Select(m => new { m.Id, m.OriginalHash }));
        saved.WaterKey = _dynamicWaterRenderer.CaptureReplayWater();

        ShaderMaterial terrain = _streamer.Assets.TerrainMaterial;
        string Map(string param) => TextureKey(terrain.GetShaderParameter(param).As<Texture2D>());
        bool deformActive = _snowDeformMesh3D?.IsPatchActive == true;

        saved.SnowKey = Key(new[]
        {
            Map("u_surf_hydro_tex"),
            FormatVec4(terrain.GetShaderParameter("u_surf_hydro_origin_span")),
            Map("u_snow_lut_tex"),
            Map("u_clod_shadow_tex"),
            FormatFloat(terrain.GetShaderParameter("u_snow_cover")),
            FormatFloat(terrain.GetShaderParameter("u_snow_freshness")),
            FormatFloat(terrain.GetShaderParameter("u_snow_melt")),
            deformActive
                ? TextureKey(_snowDeformMesh3D!.Material.GetShaderParameter("u_base_surf_tex").As<Texture2D>())
                : "inactive",
            deformActive
                ? FormatVec2(_snowDeformMesh3D!.Material.GetShaderParameter("u_patch_world_center_xz"))
                : "inactive",
        });

        saved.TrackKey = Key(new[]
        {
            Map("u_snow_track_tex"),
            Map("u_snow_track_far_tex"),
            deformActive
                ? TextureKey(_snowDeformMesh3D!.Material.GetShaderParameter("u_track_quarters").As<Texture2D>())
                : "inactive",
            FormatVec2(terrain.GetShaderParameter("u_snow_track_origin_xz")),
            FormatVec2(terrain.GetShaderParameter("u_snow_track_far_origin_xz")),
        });

        DirectionalLight3D sun = _sunLight;
        global::Godot.Environment fog = _worldEnv.Environment;
        Vector3 sunDir = sun.GlobalBasis.Z;
        Color sunCol = sun.LightColor;
        saved.LightKey = Key(new
        {
            direction = new[] { sunDir.X, sunDir.Y, sunDir.Z },
            color = new[] { sunCol.R, sunCol.G, sunCol.B, sunCol.A },
            sun.LightEnergy,
            sun.ShadowOpacity,
            fog.FogDensity,
            fog.AmbientLightEnergy,
            fog.TonemapExposure,
            regime = _world.Weather.CurrentRegime.ToString(),
            clouds = _world.Weather.CloudCoverFrac.ToDisplayDouble(),
        });
        saved.Key = Key(new
        {
            saved.TerrainKey,
            saved.WaterKey,
            saved.SnowKey,
            saved.TrackKey,
            saved.LightKey,
            _streamer.RealTreesLodMeters,
            x,
            z,
        });
        return saved;
    }

    internal void EndVisualDrain()
    {
        if (_streamer != null) _streamer.DrainVisualWork = false;
    }

    internal void HoldReplay()
    {
        _paused = true;
        _survivor.Visible = false;
        _hud.Visible = false;
        Engine.TimeScale = 0.0;
    }

    internal void RestoreReplay(ReplaySnapshot saved)
    {
        Engine.TimeScale = saved.TimeScale;
        Engine.MaxFps = saved.MaxFps;
        _paused = saved.Paused;
        if (GodotObject.IsInstanceValid(_survivor))
            _survivor.Visible = saved.Avatar;
        if (GodotObject.IsInstanceValid(_hud))
            _hud.Visible = saved.Hud;
        if (GodotObject.IsInstanceValid(_camera))
        {
            _camera.Transform = saved.Camera;
            _camera.Fov = saved.Fov;
        }
    }

    internal void SetReplayPose(double x, double y, double z, double yaw, double pitch, double fov)
    {
        BridgeGetPlayerWorldXZ(out double px, out double pz);
        if (!double.IsFinite(x + y + z + yaw + pitch + fov)
            || (px - x) * (px - x) + (pz - z) * (pz - z) > 32 * 32 || Math.Abs(y - _survivor.GlobalPosition.Y) > 32
            || Math.Abs(yaw) > 360 || Math.Abs(pitch) > 89 || fov < 15 || fov > 120)
            throw new ArgumentException("Camera pose falls outside the resident replay limits.");
        BridgeGetOriginXZ(out double ox, out double oz);
        _camera.GlobalTransform = new Transform3D(
            Basis.FromEuler(new Vector3(Mathf.DegToRad((float)pitch), Mathf.DegToRad((float)yaw), 0)),
            new Vector3((float)(x - ox), (float)y, (float)(z - oz)));
        _camera.Fov = (float)fov;
    }

    internal object ReadReplayState(ReplaySnapshot saved, bool held)
    {
        BridgeGetPlayerWorldXZ(out double x, out double z);
        BridgeGetOriginXZ(out double ox, out double oz);
        Transform3D transform = _camera.GlobalTransform;
        Vector3 c = transform.Origin;
        Basis b = transform.Basis;
        Vector3 rot = b.GetEuler();
        RenderingDevice? device = RenderingServer.GetRenderingDevice();
        Rid target = device != null
            ? RenderingServer.TextureGetRdTexture(GetViewport().GetTexture().GetRid())
            : default;
        using RDTextureFormat? size = device != null && target.IsValid ? device.TextureGetFormat(target) : null;
        if (size == null) throw new InvalidOperationException("Missing viewport allocation.");
        Vector4 water = _dynamicWaterRenderer.WaterMaterial.GetShaderParameter("u_water_motion").AsVector4();
        return new
        {
            held,
            paused = _paused,
            hud_visible = _hud.Visible,
            avatar_visible = _survivor.Visible,
            camera = new
            {
                x = ox + c.X,
                y = c.Y,
                z = oz + c.Z,
                yaw = Mathf.RadToDeg(rot.Y),
                pitch = Mathf.RadToDeg(rot.X),
                fov = _camera.Fov,
                basis = new[] { b.X.X, b.X.Y, b.X.Z, b.Y.X, b.Y.Y, b.Y.Z, b.Z.X, b.Z.Y, b.Z.Z },
            },
            anchor = new { x, z },
            origin = new { x = ox, z = oz },
            width = (int)size.Width,
            height = (int)size.Height,
            engine_time_scale = Engine.TimeScale,
            real_trees_m = _streamer.RealTreesLodMeters,
            elapsed_s = _world.ElapsedSeconds.Seconds().ToDisplayDouble(),
            pending_s = _world.PendingSeconds.Seconds().ToDisplayDouble(),
            doy = _world.Weather.DayOfYear.ToDisplayDouble(),
            hour = _world.HourOfDay.Hours().ToDisplayDouble(),
            water_revision = _world.Terrain.WaterStageRevision,
            water_motion = new[] { water.X, water.Y, water.Z, water.W },
            terrain_sha256 = saved.TerrainKey,
            water_sha256 = saved.WaterKey,
            snow_sha256 = saved.SnowKey,
            light_sha256 = saved.LightKey,
            footprint_sha256 = saved.TrackKey,
            inputs_sha256 = saved.Key,
        };
    }
}
