using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>Localhost HTTP dev bridge enabled only via --live-bridge[=port].
/// Allows interactive teleporting, fast viewport captures, live GLSL shader
/// hot-reload and uniform tuning, runtime .glb/.gltf asset swapping, terrain
/// texture reloads, PlacementTuning adjustments with fast local chunk rebuilds,
/// and live prop staging with exact terrain-relative transform readback.</summary>
public sealed class LiveDevBridge : IDisposable
{
    private sealed class PendingRequest
    {
        public TcpClient Client = null!;
        public string Method = "GET";
        public string Path = "/";
        public string Query = "";
        public string Body = "";
    }

    private sealed class PendingShot
    {
        public TcpClient Client = null!;
        public string OutputPath = "";
        public int RemainingFrames;
        public Stopwatch Timer = new Stopwatch();
    }

    private sealed class StagedProp
    {
        public string Id = "";
        public string Source = "";
        public Node3D Root = null!;
        public double WorldX;
        public double WorldZ;
        public float YOffsetM;
        public Vector3 RotationDeg;
        public Vector3 Scale;
    }

    private readonly Main _main;
    private readonly int _port;
    private readonly TcpListener _listener;
    private readonly Thread _acceptThread;
    private readonly ConcurrentQueue<PendingRequest> _queue = new ConcurrentQueue<PendingRequest>();
    private readonly List<PendingShot> _pendingShots = new List<PendingShot>();
    private readonly Dictionary<string, StagedProp> _stagedProps = new Dictionary<string, StagedProp>(StringComparer.Ordinal);
    private volatile bool _running;
    private bool _disposed;
    private int _nextPropIndex = 1;

    public int Port => _port;

    public LiveDevBridge(Main main, int port)
    {
        _main = main;
        _port = port;
        _listener = new TcpListener(IPAddress.Loopback, _port);
        _listener.Start();
        _running = true;

        _acceptThread = new Thread(AcceptLoop)
        {
            IsBackground = true,
            Name = $"LiveDevBridge-{_port}",
        };
        _acceptThread.Start();
        GD.Print($"[LiveDevBridge] Listening on http://127.0.0.1:{_port}/");
    }

    private void AcceptLoop()
    {
        while (_running)
        {
            TcpClient client;
            try
            {
                client = _listener.AcceptTcpClient();
            }
            catch (SocketException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (_running)
                    GD.PrintErr($"[LiveDevBridge] Accept error: {ex.Message}");
                continue;
            }

            try
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
                NetworkStream stream = client.GetStream();
                string rawHeaders = ReadHeaders(stream, out byte[] leftover, out int leftoverLen);
                if (rawHeaders.Length == 0)
                {
                    client.Close();
                    continue;
                }

                string[] lines = rawHeaders.Split("\r\n", StringSplitOptions.None);
                string[] reqLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                string method = reqLine.Length > 0 ? reqLine[0] : "GET";
                string target = reqLine.Length > 1 ? reqLine[1] : "/";
                int qIdx = target.IndexOf('?');
                string path = (qIdx >= 0 ? target[..qIdx] : target).TrimEnd('/');
                string query = qIdx >= 0 ? target[qIdx..] : "";

                int contentLength = 0;
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon <= 0) continue;
                    string hName = lines[i][..colon].Trim();
                    if (hName.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                        int.TryParse(lines[i][(colon + 1)..].Trim(), out contentLength);
                }

                string body = "";
                if (contentLength > 0)
                {
                    byte[] bodyBytes = new byte[contentLength];
                    int copied = Math.Min(leftoverLen, contentLength);
                    if (copied > 0)
                        Buffer.BlockCopy(leftover, 0, bodyBytes, 0, copied);
                    int offset = copied;
                    while (offset < contentLength)
                    {
                        int n = stream.Read(bodyBytes, offset, contentLength - offset);
                        if (n <= 0) break;
                        offset += n;
                    }
                    body = Encoding.UTF8.GetString(bodyBytes, 0, offset);
                }

                _queue.Enqueue(new PendingRequest
                {
                    Client = client,
                    Method = method,
                    Path = path,
                    Query = query,
                    Body = body,
                });
            }
            catch (Exception ex)
            {
                SendJson(client, 400, new { ok = false, error = $"Failed to read request: {ex.Message}" });
            }
        }
    }

    private static string ReadHeaders(NetworkStream stream, out byte[] leftover, out int leftoverLen)
    {
        var ms = new MemoryStream(1024);
        byte[] buf = new byte[1024];
        leftover = Array.Empty<byte>();
        leftoverLen = 0;

        while (ms.Length < 65536)
        {
            int n = stream.Read(buf, 0, buf.Length);
            if (n <= 0) break;
            ms.Write(buf, 0, n);
            byte[] data = ms.GetBuffer();
            int len = (int)ms.Length;
            for (int i = 0; i <= len - 4; i++)
            {
                if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                {
                    int bodyStart = i + 4;
                    leftoverLen = len - bodyStart;
                    if (leftoverLen > 0)
                    {
                        leftover = new byte[leftoverLen];
                        Buffer.BlockCopy(data, bodyStart, leftover, 0, leftoverLen);
                    }
                    return Encoding.ASCII.GetString(data, 0, i);
                }
            }
        }
        return "";
    }

    /// <summary>Drains queued HTTP commands and ticks pending frame captures on Godot's main thread.</summary>
    public void DrainOnMainThread()
    {
        if (_disposed) return;

        // Refresh staged prop positions in case the floating origin rebased.
        foreach (StagedProp prop in _stagedProps.Values)
        {
            if (!GodotObject.IsInstanceValid(prop.Root)) continue;
            float groundY = _main.BridgeSampleTerrainY(prop.WorldX, prop.WorldZ);
            prop.Root.Position = _main.BridgeWorldToLocal(prop.WorldX, groundY + prop.YOffsetM, prop.WorldZ);
        }

        while (_queue.TryDequeue(out PendingRequest req))
        {
            try
            {
                HandleRequest(req);
            }
            catch (Exception ex)
            {
                SendJson(req.Client, 500, new { ok = false, error = ex.Message });
            }
        }

        if (_pendingShots.Count > 0)
        {
            for (int i = _pendingShots.Count - 1; i >= 0; i--)
            {
                PendingShot shot = _pendingShots[i];
                if (--shot.RemainingFrames <= 0)
                {
                    _pendingShots.RemoveAt(i);
                    CaptureShotNowAsync(shot);
                }
            }
        }
    }

    private async void CaptureShotNowAsync(PendingShot shot)
    {
        try
        {
            string err = await _main.BridgeCaptureShotAsync(shot.OutputPath);
            shot.Timer.Stop();
            if (err.Length > 0)
            {
                SendJson(shot.Client, 500, new { ok = false, error = err });
            }
            else
            {
                SendJson(shot.Client, 200, new
                {
                    ok = true,
                    path = shot.OutputPath,
                    elapsed_ms = shot.Timer.ElapsedMilliseconds,
                });
            }
        }
        catch (Exception ex)
        {
            SendJson(shot.Client, 500, new { ok = false, error = ex.Message });
        }
    }

    private void HandleRequest(PendingRequest req)
    {
        TcpClient ctx = req.Client;
        string path = req.Path.Length == 0 ? "/" : req.Path.ToLowerInvariant();
        if (path == "/" || path == "/status")
        {
            SendJson(ctx, 200, _main.BridgeGetStatus(_stagedProps.Count));
            return;
        }

        if (path == "/tuning" && req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase))
        {
            SendJson(ctx, 200, new { ok = true, tuning = _main.BridgeGetTuning() });
            return;
        }

        if (path == "/prop/list")
        {
            var list = new List<object>(_stagedProps.Count);
            foreach (StagedProp p in _stagedProps.Values)
            {
                float groundY = _main.BridgeSampleTerrainY(p.WorldX, p.WorldZ);
                list.Add(new
                {
                    id = p.Id,
                    source = p.Source,
                    world_x = p.WorldX,
                    world_z = p.WorldZ,
                    terrain_y = groundY,
                    y_offset_m = p.YOffsetM,
                    world_y = groundY + p.YOffsetM,
                    rotation_deg = new[] { p.RotationDeg.X, p.RotationDeg.Y, p.RotationDeg.Z },
                    scale = new[] { p.Scale.X, p.Scale.Y, p.Scale.Z },
                });
            }
            SendJson(ctx, 200, new { ok = true, count = list.Count, props = list });
            return;
        }

        if (path == "/shader/code" && req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase))
        {
            string target = ReadQueryParam(req.Query, "target");
            Shader shader = _main.BridgeAssets.GetShaderByName(target);
            if (shader == null)
            {
                SendJson(ctx, 404, new { ok = false, error = $"Unknown shader target '{target}'." });
                return;
            }
            SendJson(ctx, 200, new { ok = true, target, code = shader.Code });
            return;
        }

        using JsonDocument doc = string.IsNullOrWhiteSpace(req.Body)
            ? JsonDocument.Parse("{}")
            : JsonDocument.Parse(req.Body);
        JsonElement root = doc.RootElement;

        switch (path)
        {
            case "/teleport":
                HandleTeleport(ctx, root);
                break;
            case "/screenshot":
                HandleScreenshot(ctx, root);
                break;
            case "/shader/code":
                HandleShaderCode(ctx, root);
                break;
            case "/shader/set":
                HandleShaderSet(ctx, root);
                break;
            case "/asset/swap":
                HandleAssetSwap(ctx, root);
                break;
            case "/asset/material":
                HandleAssetMaterial(ctx, root);
                break;
            case "/terrain/texture":
                HandleTerrainTexture(ctx, root);
                break;
            case "/tuning":
            case "/tuning/set":
                HandleTuningSet(ctx, root);
                break;
            case "/prop/spawn":
                HandlePropSpawn(ctx, root);
                break;
            case "/prop/move":
                HandlePropMove(ctx, root);
                break;
            case "/prop/clear":
                HandlePropClear(ctx, root);
                break;
            case "/rebuild_chunks":
                HandleRebuildChunks(ctx, root);
                break;
            case "/quit":
                SendJson(ctx, 200, new { ok = true, quitting = true });
                _main.BridgeQuit();
                break;
            default:
                SendJson(ctx, 404, new { ok = false, error = $"Unknown endpoint '{path}'." });
                break;
        }
    }

    private void HandleTeleport(TcpClient ctx, JsonElement root)
    {
        var sw = Stopwatch.StartNew();
        bool hasX = TryGetDouble(root, "x", out double x);
        bool hasZ = TryGetDouble(root, "z", out double z);
        bool hasYaw = TryGetDouble(root, "yaw", out double yawDeg);
        bool hasPitch = TryGetDouble(root, "pitch", out double pitchDeg);
        bool hasHour = TryGetDouble(root, "hour", out double hour);
        bool hasHideAvatar = TryGetBool(root, "hide_avatar", out bool hideAvatar);
        bool hasHideHud = TryGetBool(root, "hide_hud", out bool hideHud);
        bool rebuildAll = TryGetBool(root, "rebuild_all", out bool ra) && ra;

        if (hasHideAvatar || hasHideHud)
            _main.BridgeSetVisibility(hasHideAvatar, hideAvatar, hasHideHud, hideHud);
        if (hasHour)
            _main.BridgeSetHour(hour);
        _main.BridgeTeleport(hasX, x, hasZ, z, hasYaw, (float)yawDeg, hasPitch, (float)pitchDeg, rebuildAll);

        sw.Stop();
        SendJson(ctx, 200, new
        {
            ok = true,
            elapsed_ms = sw.ElapsedMilliseconds,
            status = _main.BridgeGetStatus(_stagedProps.Count),
        });
    }

    private void HandleScreenshot(TcpClient ctx, JsonElement root)
    {
        string outPath = GetString(root, "path", "");
        if (string.IsNullOrWhiteSpace(outPath))
        {
            SendJson(ctx, 400, new { ok = false, error = "Missing 'path' in screenshot request." });
            return;
        }
        int frames = Math.Clamp(GetInt(root, "frames", 12), 1, 240);
        string dir = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var shot = new PendingShot
        {
            Client = ctx,
            OutputPath = outPath,
            RemainingFrames = frames,
        };
        shot.Timer.Start();
        _pendingShots.Add(shot);
    }

    private void HandleShaderCode(TcpClient ctx, JsonElement root)
    {
        string target = GetString(root, "target", "");
        Shader shader = _main.BridgeAssets.GetShaderByName(target);
        if (shader == null)
        {
            SendJson(ctx, 404, new { ok = false, error = $"Unknown shader target '{target}'." });
            return;
        }
        string code = GetString(root, "code", "");
        string filePath = GetString(root, "path", "");
        if (code.Length == 0 && filePath.Length > 0)
        {
            if (!File.Exists(filePath))
            {
                SendJson(ctx, 404, new { ok = false, error = $"Shader file not found: {filePath}" });
                return;
            }
            code = File.ReadAllText(filePath);
        }
        if (code.Length == 0)
        {
            SendJson(ctx, 400, new { ok = false, error = "Provide 'code' or 'path'." });
            return;
        }
        shader.Code = code;
        SendJson(ctx, 200, new { ok = true, target, chars = code.Length });
    }

    private void HandleShaderSet(TcpClient ctx, JsonElement root)
    {
        string target = GetString(root, "target", "");
        string param = GetString(root, "param", "");
        if (string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(param) || !root.TryGetProperty("value", out JsonElement valEl))
        {
            SendJson(ctx, 400, new { ok = false, error = "Provide 'target', 'param', and 'value'." });
            return;
        }
        Variant value = JsonToVariant(valEl);
        int updated = _main.BridgeAssets.SetShaderParam(target, param, value);
        SendJson(ctx, 200, new { ok = true, target, param, updated });
    }

    private void HandleAssetSwap(TcpClient ctx, JsonElement root)
    {
        var sw = Stopwatch.StartNew();
        string slot = GetString(root, "slot", "");
        int index = GetInt(root, "index", -1);
        int rebuildRadius = GetInt(root, "rebuild_radius", 2);
        var paths = new List<string>();
        if (root.TryGetProperty("paths", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in arr.EnumerateArray())
            {
                string p = item.GetString() ?? "";
                if (p.Length > 0) paths.Add(p);
            }
        }
        else
        {
            string single = GetString(root, "path", "");
            if (single.Length > 0) paths.Add(single);
        }

        if (string.IsNullOrWhiteSpace(slot) || paths.Count == 0)
        {
            SendJson(ctx, 400, new { ok = false, error = "Provide 'slot' and 'path' or 'paths'." });
            return;
        }

        string msg = _main.BridgeAssets.SwapSlotAssets(slot, paths.ToArray(), index);
        int rebuilt = 0;
        if (rebuildRadius >= 0)
            rebuilt = _main.BridgeRebuildChunks(rebuildRadius, includeFar: false);
        sw.Stop();
        SendJson(ctx, 200, new { ok = true, message = msg, chunks_rebuilt = rebuilt, elapsed_ms = sw.ElapsedMilliseconds });
    }

    private void HandleAssetMaterial(TcpClient ctx, JsonElement root)
    {
        string slot = GetString(root, "slot", "");
        if (string.IsNullOrWhiteSpace(slot))
        {
            SendJson(ctx, 400, new { ok = false, error = "Missing 'slot'." });
            return;
        }

        bool hasAlbedo = TryGetColor(root, "albedo_color", out Color albedo);
        bool hasRough = TryGetDouble(root, "roughness", out double rough);
        bool hasSpec = TryGetDouble(root, "specular", out double spec);
        bool hasBacklight = TryGetColor(root, "backlight", out Color backlight);
        bool hasAlpha = TryGetDouble(root, "alpha_scissor", out double alphaScissor);

        Dictionary<string, Variant> shaderParams = null!;
        if (root.TryGetProperty("shader_params", out JsonElement spEl) && spEl.ValueKind == JsonValueKind.Object)
        {
            shaderParams = new Dictionary<string, Variant>(StringComparer.Ordinal);
            foreach (JsonProperty prop in spEl.EnumerateObject())
                shaderParams[prop.Name] = JsonToVariant(prop.Value);
        }

        int updated = _main.BridgeAssets.ApplyMaterialOverrides(
            slot,
            hasAlbedo, albedo,
            hasRough, (float)rough,
            hasSpec, (float)spec,
            hasBacklight, backlight,
            hasAlpha, (float)alphaScissor,
            shaderParams);

        SendJson(ctx, 200, new { ok = true, slot, surfaces_updated = updated });
    }

    private void HandleTerrainTexture(TcpClient ctx, JsonElement root)
    {
        int layer = GetInt(root, "layer", -1);
        string albedoPath = GetString(root, "albedo_path", "");
        string normalPath = GetString(root, "normal_path", "");
        if (layer < 0 || (albedoPath.Length == 0 && normalPath.Length == 0))
        {
            SendJson(ctx, 400, new { ok = false, error = "Provide 'layer' (0..10) and 'albedo_path' and/or 'normal_path'." });
            return;
        }
        string msg = _main.BridgeAssets.ReloadTerrainLayer(layer, albedoPath, normalPath);
        SendJson(ctx, 200, new { ok = true, message = msg });
    }

    private void HandleTuningSet(TcpClient ctx, JsonElement root)
    {
        var sw = Stopwatch.StartNew();
        TerrainStreamer3D.PlacementTuning t = _main.BridgeGetTuning();
        if (TryGetBool(root, "aspen_roots_enabled", out bool ar)) t.AspenRootsEnabled = ar;
        if (TryGetDouble(root, "conifer_root_min_height_m", out double crmh)) t.ConiferRootMinHeightM = (float)crmh;
        if (TryGetDouble(root, "root_scale_mult", out double rsm)) t.RootScaleMult = (float)rsm;
        if (TryGetDouble(root, "root_start_y_offset_m", out double rsy)) t.RootStartYOffsetM = (float)rsy;
        if (TryGetDouble(root, "root_tip_y_offset_m", out double rty)) t.RootTipYOffsetM = (float)rty;
        if (TryGetDouble(root, "grass_spread_mult", out double gsm)) t.GrassSpreadMult = (float)gsm;
        if (TryGetDouble(root, "grass_height_mult", out double ghm)) t.GrassHeightMult = (float)ghm;
        if (TryGetDouble(root, "shrub_spread_mult", out double ssm)) t.ShrubSpreadMult = (float)ssm;
        if (TryGetDouble(root, "shrub_height_mult", out double shm)) t.ShrubHeightMult = (float)shm;
        if (TryGetDouble(root, "rock_sink_frac_offset", out double rsf)) t.RockSinkFracOffset = (float)rsf;
        if (TryGetDouble(root, "water_level_offset_m", out double wlo)) t.WaterLevelOffsetM = (float)wlo;
        if (TryGetDouble(root, "water_rim_radius_mult", out double wrm)) t.WaterRimRadiusMult = (float)wrm;
        if (TryGetDouble(root, "water_scale_mult", out double wsm)) t.WaterScaleMult = (float)wsm;

        int rebuildRadius = GetInt(root, "rebuild_radius", 2);
        bool includeFar = TryGetBool(root, "include_far", out bool inf) && inf;
        int rebuilt = rebuildRadius >= 0 ? _main.BridgeRebuildChunks(rebuildRadius, includeFar) : 0;
        sw.Stop();
        SendJson(ctx, 200, new { ok = true, tuning = t, chunks_rebuilt = rebuilt, elapsed_ms = sw.ElapsedMilliseconds });
    }

    private void HandlePropSpawn(TcpClient ctx, JsonElement root)
    {
        string id = GetString(root, "id", "");
        if (id.Length == 0)
            id = $"prop_{_nextPropIndex++}";

        if (_stagedProps.TryGetValue(id, out StagedProp existing))
        {
            if (GodotObject.IsInstanceValid(existing.Root))
                existing.Root.QueueFree();
            _stagedProps.Remove(id);
        }

        string path = GetString(root, "path", "");
        string slot = GetString(root, "slot", "");
        int variant = GetInt(root, "variant", 0);
        WildernessAssets.MeshAsset asset = null!;
        string source = "";

        if (path.Length > 0)
        {
            asset = _main.BridgeAssets.LoadRuntimeAsset(path, slot);
            source = path;
        }
        else if (slot.Length > 0)
        {
            WildernessAssets.MeshAsset[] pool = _main.BridgeAssets.GetSlotAssets(slot);
            if (pool.Length == 0)
            {
                SendJson(ctx, 404, new { ok = false, error = $"Slot '{slot}' has no loaded assets." });
                return;
            }
            asset = pool[Math.Clamp(variant, 0, pool.Length - 1)];
            source = $"{slot}[{Math.Clamp(variant, 0, pool.Length - 1)}]";
        }
        else
        {
            SendJson(ctx, 400, new { ok = false, error = "Provide 'path' or 'slot'." });
            return;
        }

        if (asset == null)
        {
            SendJson(ctx, 500, new { ok = false, error = $"Failed to load asset '{source}'." });
            return;
        }

        _main.BridgeGetPlayerWorldXZ(out double px, out double pz);
        Vector3 fwd = _main.BridgeLookForward();
        Vector3 fwdFlat = new Vector3(fwd.X, 0f, fwd.Z);
        if (fwdFlat.LengthSquared() < 1e-6f) fwdFlat = Vector3.Forward;
        fwdFlat = fwdFlat.Normalized();
        Vector3 rightFlat = new Vector3(-fwdFlat.Z, 0f, fwdFlat.X);

        double wx;
        double wz;
        if (TryGetDouble(root, "x", out double reqX) && TryGetDouble(root, "z", out double reqZ))
        {
            wx = reqX;
            wz = reqZ;
        }
        else
        {
            double fwdM = TryGetDouble(root, "forward_m", out double fm) ? fm : 3.5;
            double rightM = TryGetDouble(root, "right_m", out double rm) ? rm : 0.0;
            wx = px + fwdFlat.X * fwdM + rightFlat.X * rightM;
            wz = pz + fwdFlat.Z * fwdM + rightFlat.Z * rightM;
        }

        float yOff = TryGetDouble(root, "y_offset_m", out double yo) ? (float)yo : 0.0f;
        float yawDeg = TryGetDouble(root, "yaw_deg", out double yd) ? (float)yd : 0.0f;
        float pitchDeg = TryGetDouble(root, "pitch_deg", out double pd) ? (float)pd : 0.0f;
        float rollDeg = TryGetDouble(root, "roll_deg", out double rd) ? (float)rd : 0.0f;
        Vector3 scale = Vector3.One;
        if (TryGetVec3(root, "scale_xyz", out Vector3 sxyz))
            scale = sxyz;
        else if (TryGetDouble(root, "scale", out double su))
            scale = new Vector3((float)su, (float)su, (float)su);

        var holder = new Node3D { Name = $"StagedProp_{id}" };
        foreach ((Mesh mesh, Transform3D local) in asset.Parts)
        {
            var mi = new MeshInstance3D { Mesh = mesh, Transform = local };
            holder.AddChild(mi);
        }

        float groundY = _main.BridgeSampleTerrainY(wx, wz);
        holder.Position = _main.BridgeWorldToLocal(wx, groundY + yOff, wz);
        holder.RotationDegrees = new Vector3(pitchDeg, yawDeg, rollDeg);
        holder.Scale = scale;
        _main.AddChild(holder);

        var staged = new StagedProp
        {
            Id = id,
            Source = source,
            Root = holder,
            WorldX = wx,
            WorldZ = wz,
            YOffsetM = yOff,
            RotationDeg = new Vector3(pitchDeg, yawDeg, rollDeg),
            Scale = scale,
        };
        _stagedProps[id] = staged;

        SendJson(ctx, 200, new
        {
            ok = true,
            id,
            source,
            world_x = wx,
            world_z = wz,
            terrain_y = groundY,
            y_offset_m = yOff,
            native_height_m = asset.NativeHeightM,
            native_span_m = asset.NativeSpanM,
        });
    }

    private void HandlePropMove(TcpClient ctx, JsonElement root)
    {
        string id = GetString(root, "id", "");
        if (!_stagedProps.TryGetValue(id, out StagedProp p) || !GodotObject.IsInstanceValid(p.Root))
        {
            SendJson(ctx, 404, new { ok = false, error = $"Unknown staged prop '{id}'." });
            return;
        }
        if (TryGetDouble(root, "x", out double x)) p.WorldX = x;
        if (TryGetDouble(root, "z", out double z)) p.WorldZ = z;
        if (TryGetDouble(root, "dx", out double dx)) p.WorldX += dx;
        if (TryGetDouble(root, "dz", out double dz)) p.WorldZ += dz;
        if (TryGetDouble(root, "y_offset_m", out double yo)) p.YOffsetM = (float)yo;
        if (TryGetDouble(root, "dy", out double dy)) p.YOffsetM += (float)dy;
        if (TryGetDouble(root, "pitch_deg", out double pd)) p.RotationDeg.X = (float)pd;
        if (TryGetDouble(root, "yaw_deg", out double yd)) p.RotationDeg.Y = (float)yd;
        if (TryGetDouble(root, "roll_deg", out double rd)) p.RotationDeg.Z = (float)rd;
        if (TryGetVec3(root, "scale_xyz", out Vector3 sxyz)) p.Scale = sxyz;
        else if (TryGetDouble(root, "scale", out double su)) p.Scale = new Vector3((float)su, (float)su, (float)su);

        float groundY = _main.BridgeSampleTerrainY(p.WorldX, p.WorldZ);
        p.Root.Position = _main.BridgeWorldToLocal(p.WorldX, groundY + p.YOffsetM, p.WorldZ);
        p.Root.RotationDegrees = p.RotationDeg;
        p.Root.Scale = p.Scale;

        SendJson(ctx, 200, new
        {
            ok = true,
            id,
            world_x = p.WorldX,
            world_z = p.WorldZ,
            terrain_y = groundY,
            y_offset_m = p.YOffsetM,
            rotation_deg = new[] { p.RotationDeg.X, p.RotationDeg.Y, p.RotationDeg.Z },
            scale = new[] { p.Scale.X, p.Scale.Y, p.Scale.Z },
        });
    }

    private void HandlePropClear(TcpClient ctx, JsonElement root)
    {
        string id = GetString(root, "id", "");
        int removed = 0;
        if (id.Length > 0)
        {
            if (_stagedProps.TryGetValue(id, out StagedProp p))
            {
                if (GodotObject.IsInstanceValid(p.Root))
                    p.Root.QueueFree();
                _stagedProps.Remove(id);
                removed = 1;
            }
        }
        else
        {
            foreach (StagedProp p in _stagedProps.Values)
            {
                if (GodotObject.IsInstanceValid(p.Root))
                    p.Root.QueueFree();
                removed++;
            }
            _stagedProps.Clear();
        }
        SendJson(ctx, 200, new { ok = true, removed });
    }

    private void HandleRebuildChunks(TcpClient ctx, JsonElement root)
    {
        var sw = Stopwatch.StartNew();
        int radius = GetInt(root, "radius_chunks", 2);
        bool includeFar = TryGetBool(root, "include_far", out bool inf) && inf;
        int rebuilt = _main.BridgeRebuildChunks(radius, includeFar);
        sw.Stop();
        SendJson(ctx, 200, new { ok = true, chunks_rebuilt = rebuilt, elapsed_ms = sw.ElapsedMilliseconds });
    }

    private static Variant JsonToVariant(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Number)
            return (float)el.GetDouble();
        if (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False)
            return el.GetBoolean();
        if (el.ValueKind == JsonValueKind.Array)
        {
            int len = el.GetArrayLength();
            if (len == 2) return new Vector2((float)el[0].GetDouble(), (float)el[1].GetDouble());
            if (len == 3) return new Vector3((float)el[0].GetDouble(), (float)el[1].GetDouble(), (float)el[2].GetDouble());
            if (len == 4) return new Color((float)el[0].GetDouble(), (float)el[1].GetDouble(), (float)el[2].GetDouble(), (float)el[3].GetDouble());
        }
        return el.ToString();
    }

    private static string ReadQueryParam(string query, string key)
    {
        if (string.IsNullOrEmpty(query)) return "";
        string trimmed = query.TrimStart('?');
        foreach (string part in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            string k = Uri.UnescapeDataString(part[..eq]);
            if (k.Equals(key, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(part[(eq + 1)..]);
        }
        return "";
    }

    private static string GetString(JsonElement root, string name, string fallback)
        => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String
            ? (el.GetString() ?? fallback)
            : fallback;

    private static int GetInt(JsonElement root, string name, int fallback)
    {
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number)
            return el.GetInt32();
        return fallback;
    }

    private static bool TryGetDouble(JsonElement root, string name, out double value)
    {
        value = 0.0;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number)
        {
            value = el.GetDouble();
            return true;
        }
        return false;
    }

    private static bool TryGetBool(JsonElement root, string name, out bool value)
    {
        value = false;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out JsonElement el)
            && (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False))
        {
            value = el.GetBoolean();
            return true;
        }
        return false;
    }

    private static bool TryGetColor(JsonElement root, string name, out Color color)
    {
        color = Colors.White;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out JsonElement el) || el.ValueKind != JsonValueKind.Array)
            return false;
        int len = el.GetArrayLength();
        if (len < 3) return false;
        float r = (float)el[0].GetDouble();
        float g = (float)el[1].GetDouble();
        float b = (float)el[2].GetDouble();
        float a = len >= 4 ? (float)el[3].GetDouble() : 1.0f;
        color = new Color(r, g, b, a);
        return true;
    }

    private static bool TryGetVec3(JsonElement root, string name, out Vector3 vec)
    {
        vec = Vector3.One;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out JsonElement el)
            || el.ValueKind != JsonValueKind.Array || el.GetArrayLength() < 3)
            return false;
        vec = new Vector3((float)el[0].GetDouble(), (float)el[1].GetDouble(), (float)el[2].GetDouble());
        return true;
    }

    private static void SendJson(TcpClient client, int statusCode, object payload)
    {
        try
        {
            string reason = statusCode switch
            {
                200 => "OK",
                400 => "Bad Request",
                404 => "Not Found",
                _ => "Internal Server Error",
            };
            string json = JsonSerializer.Serialize(payload);
            byte[] bodyBytes = Encoding.UTF8.GetBytes(json);
            string header =
                $"HTTP/1.1 {statusCode} {reason}\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                $"Content-Length: {bodyBytes.Length}\r\n" +
                "Connection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(header);
            NetworkStream stream = client.GetStream();
            stream.Write(headerBytes, 0, headerBytes.Length);
            stream.Write(bodyBytes, 0, bodyBytes.Length);
            stream.Flush();
        }
        catch
        {
            // Client already disconnected.
        }
        finally
        {
            try { client.Close(); } catch { }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _running = false;
        try { _listener.Stop(); } catch { }
    }
}
