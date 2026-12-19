#nullable enable
using System;
using System.Net.Sockets;
using System.Text.Json;
using Godot;

namespace MikeSurvival.Godot;

public sealed partial class LiveDevBridge
{
    private void RebaseStagedPropsIfOriginChanged()
    {
        _main.BridgeGetOriginXZ(out double originXMeters, out double originZMeters);
        bool originChanged = double.IsNaN(_lastOriginXMeters)
            || Math.Abs(originXMeters - _lastOriginXMeters) > 1e-4
            || Math.Abs(originZMeters - _lastOriginZMeters) > 1e-4;
        if (!originChanged)
            return;

        _lastOriginXMeters = originXMeters;
        _lastOriginZMeters = originZMeters;
        foreach (StagedProp prop in _stagedProps.Values)
        {
            if (GodotObject.IsInstanceValid(prop.Root))
                ApplyPropGroundTransform(prop, applyRotAndScale: false, resampleGround: false);
        }
    }

    private void HandlePropSpawn(TcpClient client, JsonElement root)
    {
        string id = BridgeJson.GetString(root, "id", "");
        if (id.Length == 0)
            id = $"prop_{_nextPropIndex++}";

        // Load and validate the replacement asset BEFORE freeing any existing prop with the same ID.
        string path = BridgeJson.GetString(root, "path", "");
        string slot = BridgeJson.GetString(root, "slot", "");
        int variant = BridgeJson.GetInt(root, "variant", 0);
        WildernessAssets.MeshAsset? asset;
        string source;

        if (path.Length > 0)
        {
            if (!TryValidateSandboxedPath(path, out string safePath, out string pathErr, AssetMeshExtensions))
            {
                SendJson(client, 403, new { ok = false, error = pathErr });
                return;
            }
            asset = _main.BridgeAssets.LoadRuntimeAsset(safePath, slot);
            source = safePath;
        }
        else if (slot.Length > 0)
        {
            WildernessAssets.MeshAsset[] pool = _main.BridgeAssets.GetSlotAssets(slot);
            if (pool.Length == 0)
            {
                SendJson(client, 404, new { ok = false, error = $"Slot '{slot}' has no loaded assets." });
                return;
            }
            int clampedVariant = Math.Clamp(variant, 0, pool.Length - 1);
            asset = pool[clampedVariant];
            source = $"{slot}[{clampedVariant}]";
        }
        else
        {
            SendJson(client, 400, new { ok = false, error = "Provide 'path' or 'slot'." });
            return;
        }

        if (asset == null)
        {
            SendJson(client, 500, new { ok = false, error = $"Failed to load asset '{source}'." });
            return;
        }

        if (_stagedProps.Count > 0)
            RebaseStagedPropsIfOriginChanged();
        else
            _main.BridgeGetOriginXZ(out _lastOriginXMeters, out _lastOriginZMeters);

        _main.BridgeGetPlayerWorldXZ(out double playerXMeters, out double playerZMeters);
        Vector3 fwd = _main.BridgeLookForward();
        Vector3 fwdFlat = new Vector3(fwd.X, 0f, fwd.Z);
        if (fwdFlat.LengthSquared() < 1e-6f) fwdFlat = Vector3.Forward;
        fwdFlat = fwdFlat.Normalized();
        Vector3 rightFlat = new Vector3(-fwdFlat.Z, 0f, fwdFlat.X);

        double worldXMeters;
        double worldZMeters;
        if (BridgeJson.TryGetDouble(root, "x", out double reqX) && BridgeJson.TryGetDouble(root, "z", out double reqZ))
        {
            worldXMeters = reqX;
            worldZMeters = reqZ;
        }
        else
        {
            double fwdMeters = BridgeJson.TryGetDouble(root, "forward_m", out double fm) ? fm : 3.5;
            double rightMeters = BridgeJson.TryGetDouble(root, "right_m", out double rm) ? rm : 0.0;
            worldXMeters = playerXMeters + fwdFlat.X * fwdMeters + rightFlat.X * rightMeters;
            worldZMeters = playerZMeters + fwdFlat.Z * fwdMeters + rightFlat.Z * rightMeters;
        }

        float yOffsetMeters = BridgeJson.TryGetFloat(root, "y_offset_m", out float yo) ? yo : 0.0f;
        float yawDegrees = BridgeJson.TryGetFloat(root, "yaw_deg", out float yd) ? yd : 0.0f;
        float pitchDegrees = BridgeJson.TryGetFloat(root, "pitch_deg", out float pd) ? pd : 0.0f;
        float rollDegrees = BridgeJson.TryGetFloat(root, "roll_deg", out float rd) ? rd : 0.0f;
        Vector3 scale = ParsePropScale(root, Vector3.One);

        var holder = new Node3D { Name = $"StagedProp_{id}" };
        foreach ((Mesh mesh, Transform3D local) in asset.Parts)
        {
            var mi = new MeshInstance3D { Mesh = mesh, Transform = local };
            holder.AddChild(mi);
        }

        if (_stagedProps.TryGetValue(id, out StagedProp? existing))
        {
            if (GodotObject.IsInstanceValid(existing.Root))
                existing.Root.QueueFree();
            _stagedProps.Remove(id);
        }

        _main.AddChild(holder);

        var staged = new StagedProp
        {
            Id = id,
            Source = source,
            Root = holder,
            WorldXMeters = worldXMeters,
            WorldZMeters = worldZMeters,
            YOffsetMeters = yOffsetMeters,
            RotationDegrees = new Vector3(pitchDegrees, yawDegrees, rollDegrees),
            Scale = scale,
        };
        float groundYMeters = ApplyPropGroundTransform(staged, applyRotAndScale: true, resampleGround: true);
        _stagedProps[id] = staged;

        SendJson(client, 200, new
        {
            ok = true,
            id,
            source,
            world_x = worldXMeters,
            world_z = worldZMeters,
            terrain_y = groundYMeters,
            y_offset_m = yOffsetMeters,
            native_height_m = asset.NativeHeightM,
            native_span_m = asset.NativeSpanM,
        });
    }

    private void HandlePropMove(TcpClient client, JsonElement root)
    {
        string id = BridgeJson.GetString(root, "id", "");
        if (!_stagedProps.TryGetValue(id, out StagedProp? prop) || !GodotObject.IsInstanceValid(prop.Root))
        {
            SendJson(client, 404, new { ok = false, error = $"Unknown staged prop '{id}'." });
            return;
        }
        RebaseStagedPropsIfOriginChanged();
        BridgeJson.ApplyDouble(root, "x", v => prop.WorldXMeters = v);
        BridgeJson.ApplyDouble(root, "z", v => prop.WorldZMeters = v);
        BridgeJson.ApplyDouble(root, "dx", v => prop.WorldXMeters += v);
        BridgeJson.ApplyDouble(root, "dz", v => prop.WorldZMeters += v);
        BridgeJson.ApplyFloat(root, "y_offset_m", v => prop.YOffsetMeters = v);
        BridgeJson.ApplyFloat(root, "dy", v => prop.YOffsetMeters += v);
        BridgeJson.ApplyFloat(root, "pitch_deg", v => prop.RotationDegrees.X = v);
        BridgeJson.ApplyFloat(root, "yaw_deg", v => prop.RotationDegrees.Y = v);
        BridgeJson.ApplyFloat(root, "roll_deg", v => prop.RotationDegrees.Z = v);
        prop.Scale = ParsePropScale(root, prop.Scale);

        float groundYMeters = ApplyPropGroundTransform(prop, applyRotAndScale: true, resampleGround: true);

        SendJson(client, 200, new
        {
            ok = true,
            id,
            world_x = prop.WorldXMeters,
            world_z = prop.WorldZMeters,
            terrain_y = groundYMeters,
            y_offset_m = prop.YOffsetMeters,
            rotation_deg = Vec3Array(prop.RotationDegrees),
            scale = Vec3Array(prop.Scale),
        });
    }

    private void HandlePropClear(TcpClient client, JsonElement root)
    {
        string id = BridgeJson.GetString(root, "id", "");
        int removed = 0;
        if (id.Length > 0)
        {
            if (_stagedProps.TryGetValue(id, out StagedProp? prop))
            {
                if (GodotObject.IsInstanceValid(prop.Root))
                    prop.Root.QueueFree();
                _stagedProps.Remove(id);
                removed = 1;
            }
        }
        else
        {
            foreach (StagedProp prop in _stagedProps.Values)
            {
                if (GodotObject.IsInstanceValid(prop.Root))
                    prop.Root.QueueFree();
                removed++;
            }
            _stagedProps.Clear();
        }
        SendJson(client, 200, new { ok = true, removed });
    }

    private float ApplyPropGroundTransform(StagedProp prop, bool applyRotAndScale, bool resampleGround)
    {
        if (resampleGround)
            prop.GroundYMeters = _main.BridgeSampleTerrainYMeters(prop.WorldXMeters, prop.WorldZMeters);
        prop.Root.Position = _main.BridgeWorldToLocal(prop.WorldXMeters, prop.GroundYMeters + prop.YOffsetMeters, prop.WorldZMeters);
        if (applyRotAndScale)
        {
            prop.Root.RotationDegrees = prop.RotationDegrees;
            prop.Root.Scale = prop.Scale;
        }
        return prop.GroundYMeters;
    }

    private static Vector3 ParsePropScale(JsonElement root, Vector3 fallback)
    {
        if (BridgeJson.TryGetVec3(root, "scale_xyz", out Vector3 sxyz))
            return sxyz;
        if (BridgeJson.TryGetFloat(root, "scale", out float uniform))
            return new Vector3(uniform, uniform, uniform);
        return fallback;
    }

    private static float[] Vec3Array(Vector3 v) => new[] { v.X, v.Y, v.Z };

    private static object SerializePropEntry(StagedProp prop, float groundYMeters) => new
    {
        id = prop.Id,
        source = prop.Source,
        world_x = prop.WorldXMeters,
        world_z = prop.WorldZMeters,
        terrain_y = groundYMeters,
        y_offset_m = prop.YOffsetMeters,
        world_y = groundYMeters + prop.YOffsetMeters,
        rotation_deg = Vec3Array(prop.RotationDegrees),
        scale = Vec3Array(prop.Scale),
    };
}
