using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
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
        internal string TerrainKey, WaterKey, LightKey, SnowKey, TrackKey, Key;
    }

    internal bool AllowVisualReplay => _args.ContainsKey("--visual-replay")
        && _args.TryGetValue("--profile-cache-dir", out string dir) && !string.IsNullOrWhiteSpace(dir)
        && !_isSnowBench && _showcase == null;

    internal void RequireVisualReplay()
    {
        if (_world == null || _seasonJumpTask != null || _pauseMenuOpen || _noteDialogOpen
            || _noteCaptureInProgress || _envSyncGraceFrames > 0 || _watershedOverlay.IsIntroActive
            || _watershedOverlay.IsGameplayMapOpen || _hud.InspectorOpen || _waterBrushHeld || _cruise
            || _quitting || _camera == null || _dragLooking)
            throw new InvalidOperationException("Close active controls and allow terrain loading to finish.");
    }

    internal string ReplayBlocker()
    {
        BridgeGetPlayerWorldXZ(out double x, out double z);
        string need = _streamer.ReplayCoverage(x,z);
        if (need != "") return need;
        _streamer.DrainVisualWork = true;
        if (_streamer.HasPendingDirtyBedCells || _lastDirtyBedCellCount != 0)
            return "Dirty terrain work is pending.";
        if (_dynamicWaterRenderer.RebuiltBlocksLastFrame != 0)
            return "Water blocks are uploading.";
        return _streamer.ReplayBlocker();
    }

    internal ReplaySnapshot CaptureReplaySnapshot()
    {
        RequireVisualReplay();
        var saved = new ReplaySnapshot
        {
            Camera = _camera.Transform, Fov = _camera.Fov, Paused = _paused, TimeScale = Engine.TimeScale, MaxFps = Engine.MaxFps,
            Hud = _hud.Visible, Avatar = _survivor.Visible,
        };
        BridgeGetPlayerWorldXZ(out double x, out double z);
        _streamer.CaptureReplayTerrain(saved.Terrain, x, z);
        static string Key(object value) => VisualTerrainPreview.Digest(JsonSerializer.SerializeToUtf8Bytes(value));
        saved.TerrainKey = Key(saved.Terrain.Values.Select(m => new { m.Id, m.OriginalHash }));
        saved.WaterKey = _dynamicWaterRenderer.CaptureReplayWater();
        static string TextureKey(Texture2D texture)
        {
            if (texture == null) return "unbound";
            using var image = texture.GetImage();
            if (image == null || image.IsEmpty()) throw new InvalidOperationException("Missing replay surface data.");
            return VisualTerrainPreview.Digest(image.GetData());
        }
        var terrain = _streamer.Assets.TerrainMaterial;
        string Map(string param) => TextureKey(terrain.GetShaderParameter(param).As<Texture2D>());
        saved.SnowKey = Key(new[] { Map("u_surf_hydro_tex"), Map("u_snow_lut_tex"),
            _snowDeformMesh3D?.IsPatchActive == true ?
                TextureKey(_snowDeformMesh3D.Material.GetShaderParameter("u_base_surf_tex").As<Texture2D>()) : "inactive" });
        saved.TrackKey = Key(new[] { Map("u_snow_track_tex"), Map("u_snow_track_far_tex"),
            _snowDeformMesh3D?.IsPatchActive == true ?
                TextureKey(_snowDeformMesh3D.Material.GetShaderParameter("u_track_quarters").As<Texture2D>()) : "inactive",
            terrain.GetShaderParameter("u_snow_track_origin_xz").ToString(),
            terrain.GetShaderParameter("u_snow_track_far_origin_xz").ToString() });
        var sun = _sunLight;
        var fog = _worldEnv.Environment;
        saved.LightKey = Key(new { direction = sun.GlobalBasis.Z.ToString(), color = sun.LightColor.ToString(),
            sun.LightEnergy, sun.ShadowOpacity, fog.FogDensity, fog.AmbientLightEnergy,
            fog.TonemapExposure, regime = _world.Weather.CurrentRegime.ToString(),
            clouds = _world.Weather.CloudCoverFrac.ToDisplayDouble() });
        saved.Key = Key(new { saved.TerrainKey, saved.WaterKey, saved.SnowKey, saved.TrackKey, saved.LightKey,
            _streamer.RealTreesLodMeters, x, z });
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
        _survivor.Visible = saved.Avatar;
        _hud.Visible = saved.Hud;
        _camera.Transform = saved.Camera;
        _camera.Fov = saved.Fov;
    }

    internal void SetReplayPose(double x, double y, double z, double yaw, double pitch, double fov)
    {
        BridgeGetPlayerWorldXZ(out double px, out double pz);
        if (!double.IsFinite(x+y+z+yaw+pitch+fov)
            || (px-x)*(px-x) + (pz-z)*(pz-z) > 32*32 || Math.Abs(y - _survivor.GlobalPosition.Y) > 32
            || Math.Abs(yaw) > 360 || Math.Abs(pitch) > 89 || fov < 15 || fov > 120)
            throw new ArgumentException("Camera pose falls outside the resident replay limits.");
        BridgeGetOriginXZ(out double ox, out double oz);
        _camera.GlobalTransform = new Transform3D(
            Basis.FromEuler(new Vector3(Mathf.DegToRad((float)pitch), Mathf.DegToRad((float)yaw), 0)),
            new Vector3((float)(x-ox), (float)y, (float)(z-oz)));
        _camera.Fov = (float)fov;
    }

    internal object ReadReplayState(ReplaySnapshot saved, bool held)
    {
        BridgeGetPlayerWorldXZ(out double x, out double z);
        BridgeGetOriginXZ(out double ox, out double oz);
        var transform = _camera.GlobalTransform;
        var c = transform.Origin;
        var b = transform.Basis;
        var rot = b.GetEuler();
        var device = RenderingServer.GetRenderingDevice();
        var target = device != null
            ? RenderingServer.TextureGetRdTexture(GetViewport().GetTexture().GetRid()) : default;
        using var size = target.IsValid ? device.TextureGetFormat(target) : null;
        if (size == null) throw new InvalidOperationException("Missing viewport allocation.");
        var water = _dynamicWaterRenderer.WaterMaterial.GetShaderParameter("u_water_motion").AsVector4();
        return new
        {
            held, paused = _paused, hud_visible = _hud.Visible, avatar_visible = _survivor.Visible,
            camera = new { x = ox+c.X, y = c.Y, z = oz+c.Z, yaw = Mathf.RadToDeg(rot.Y),
                pitch = Mathf.RadToDeg(rot.X), fov = _camera.Fov,
                basis = new[] { b.X.X,b.X.Y,b.X.Z,b.Y.X,b.Y.Y,b.Y.Z,b.Z.X,b.Z.Y,b.Z.Z } },
            anchor = new { x,z }, origin = new { x=ox,z=oz }, width = (int)size.Width, height = (int)size.Height,
            engine_time_scale = Engine.TimeScale, real_trees_m = _streamer.RealTreesLodMeters,
            elapsed_s = _world.State.ElapsedSeconds.Seconds().ToDisplayDouble(),
            pending_s = _world.State.PendingSeconds.Seconds().ToDisplayDouble(),
            doy = _world.Weather.DayOfYear.ToDisplayDouble(), hour = _world.HourOfDay.Hours().ToDisplayDouble(),
            water_revision = _world.Terrain.WaterStageRevision, water_motion = new[] { water.X,water.Y,water.Z,water.W },
            terrain_sha256 = saved.TerrainKey, water_sha256 = saved.WaterKey, snow_sha256 = saved.SnowKey,
            light_sha256 = saved.LightKey, footprint_sha256 = saved.TrackKey, inputs_sha256 = saved.Key,
        };
    }
}

public partial class TerrainStreamer3D
{
    internal bool DrainVisualWork { get; set; }

    // Anchor +/- 32 m can intersect up to nine 54 m cells. Counting only
    // the loaded cells cannot detect an unloaded hole under a camera.
    internal string ReplayCoverage(double x, double z)
    {
        int minX = (int)Math.Floor((x-32+27)/54);
        int maxX = (int)Math.Floor((x+32+27)/54);
        int minZ = (int)Math.Floor((z-32+27)/54);
        int maxZ = (int)Math.Floor((z+32+27)/54);
        for (int j = minZ; j <= maxZ; j++)
        for (int i = minX; i <= maxX; i++)
        {
            if (!_loaded.TryGetValue(new CellCoord(i,j), out var cell)
                || cell.LodStepM != 1 || cell.TerrainMesh?.Mesh is not ArrayMesh
                || !ReferenceEquals(cell.FeatureWaterSource, _terrainRef.Unified2mHydrology)
                || cell.CellStageBReady && cell.WaterStageRevision != _terrainRef.Unified2mHydrologyRevision)
            {
                DrainVisualWork = false;
                return $"Terrain support for cell ({i},{j}) is pending.";
            }
        }
        return "";
    }

    internal string ReplayBlocker()
    {
        if (_farRingInFlight || _farRingDirty) return "Distant horizon is pending.";
        if (_readyPending.Count > 0 || !_readyQueue.IsEmpty || System.Threading.Volatile.Read(ref _inFlightCount) > 0 || !_readyFarRing.IsEmpty
            || !_stagedReadyQueue.IsEmpty || _pendingDynObstacleOps.Count != 0)
            return $"Pending uploads: ready {_readyPending.Count}, queued {_readyQueue.Count}, flight {_inFlight.Count}, far {_readyFarRing.Count}, staged {_stagedReadyQueue.Count}, obstacles {_pendingDynObstacleOps.Count}.";
        return "";
    }

    internal void CaptureReplayTerrain(IDictionary<string,VisualTerrainPreview> terrain, double x, double z)
    {
        foreach (var cell in _loaded.Values)
        {
            int west = (int)Math.Round(cell.MinXMeters), north = (int)Math.Round(cell.MinZMeters);
            if (x+32 < west || x-32 >= west+54 || z+32 < north || z-32 >= north+54) continue;
            if (cell.LodStepM != 1 || cell.TerrainMesh?.Mesh is not ArrayMesh)
                throw new InvalidOperationException("Replay requires resident high-resolution terrain.");
            var mesh = new VisualTerrainPreview(west,north,cell.TerrainMesh);
            terrain.Add(mesh.Id,mesh);
        }
        if (terrain.Count == 0) throw new InvalidOperationException("No resident terrain.");
    }
}

public sealed partial class DynamicWaterRenderer3D
{
    internal string CaptureReplayWater()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(_maskBytes);
        hash.AppendData(_surfBytes);
        foreach (var item in _blocks.Values.OrderBy(v => v.Bx).ThenBy(v => v.Bz))
        {
            if (item.HasWater && item.BuiltVersion != item.LatestVersion)
                throw new InvalidOperationException("Water controls still uploading.");
            hash.AppendData(Encoding.UTF8.GetBytes($"{item.Bx},{item.Bz},{item.HasWater};"));
            if (!item.HasWater) continue;
            hash.AppendData(item.BytesA);
            hash.AppendData(item.BytesB);
            hash.AppendData(item.BytesC);
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
}
