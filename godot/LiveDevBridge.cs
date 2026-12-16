using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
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
/// texture reloads, PlacementTuning adjustments with fast local cell rebuilds,
/// and live prop staging with exact terrain-relative transform readback.</summary>
public sealed partial class LiveDevBridge : IDisposable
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

    private sealed class PendingMouseDrag
    {
        public TcpClient Client = null!;
        public Vector2 Start;
        public Vector2 End;
        public int TotalSteps;
        public int CurrentStep;
        public double MaxFrameMs;
        public Stopwatch Timer = new Stopwatch();
    }

    private sealed class StagedProp
    {
        public string Id = "";
        public string Source = "";
        public Node3D Root = null!;
        public double WorldX;
        public double WorldZ;
        public float GroundY;
        public float YOffsetM;
        public Vector3 RotationDeg;
        public Vector3 Scale;
    }

    private const int MaxHttpContentLengthBytes = 4 * 1024 * 1024; // 4 MB safety cap

    private readonly Main _main;
    private readonly int _port;
    private readonly TcpListener _listener;
    private readonly Thread _acceptThread;
    private readonly ConcurrentQueue<PendingRequest> _queue = new ConcurrentQueue<PendingRequest>();
    private readonly List<PendingShot> _pendingShots = new List<PendingShot>();
    private readonly List<PendingMouseDrag> _pendingDrags = new List<PendingMouseDrag>();
    private readonly Dictionary<string, StagedProp> _stagedProps = new Dictionary<string, StagedProp>(StringComparer.Ordinal);
    private volatile bool _running;
    private bool _disposed;
    private int _nextPropIndex = 1;
    private double _lastOriginX = double.NaN;
    private double _lastOriginZ = double.NaN;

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

                if (contentLength < 0 || contentLength > MaxHttpContentLengthBytes)
                {
                    SendJson(client, 413, new { ok = false, error = $"Content-Length {contentLength} exceeds {MaxHttpContentLengthBytes} byte limit." });
                    continue;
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
        ExpireVisualLease();
        PumpVisualFreeze();
        if (_disposed) return;

        // Refresh staged prop local positions ONLY when the floating origin rebases (using cached GroundY, zero main-thread terrain solves!).
        if (_stagedProps.Count > 0)
        {
            _main.BridgeGetOriginXZ(out double originX, out double originZ);
            bool originChanged = double.IsNaN(_lastOriginX)
                || Math.Abs(originX - _lastOriginX) > 1e-4
                || Math.Abs(originZ - _lastOriginZ) > 1e-4;
            if (originChanged)
            {
                _lastOriginX = originX;
                _lastOriginZ = originZ;
                foreach (StagedProp prop in _stagedProps.Values)
                {
                    if (GodotObject.IsInstanceValid(prop.Root))
                        ApplyPropGroundTransform(prop, applyRotAndScale: false, resampleGround: false);
                }
            }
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

        if (_pendingDrags.Count > 0)
        {
            for (int i = _pendingDrags.Count - 1; i >= 0; i--)
            {
                PendingMouseDrag drag = _pendingDrags[i];
                if (StepMouseDrag(drag))
                    _pendingDrags.RemoveAt(i);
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
        if (HandleVisualRequest(req, path))
            return;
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

        if (path == "/snow_tracks/tune" && req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase))
        {
            SendJson(ctx, 200, new { ok = true, tuning = SerializeSnowTrackTuning(_main.BridgeGetSnowTrackTuning()) });
            return;
        }

        if (path == "/bench/env" && req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase))
        {
            if (!_main.BridgeIsSnowBench || _main.BridgeSnowBench == null)
            {
                SendJson(ctx, 400, new { ok = false, error = "/bench/env is only available in --snow-bench mode." });
                return;
            }
            SendJson(ctx, 200, new { ok = true, env = _main.BridgeSnowBench.GetEnvState() });
            return;
        }

        if (path == "/prop/list")
        {
            var list = new List<object>(_stagedProps.Count);
            foreach (StagedProp p in _stagedProps.Values)
            {
                list.Add(SerializePropEntry(p, p.GroundY));
            }
            SendJson(ctx, 200, new { ok = true, count = list.Count, props = list });
            return;
        }

        if (path == "/env/sliders")
        {
            SendJson(ctx, 200, new { ok = true, env = _main.BridgeGetEnvSliders() });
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
            case "/snow_tracks/tune":
                HandleSnowTracksTune(ctx, root);
                break;
            case "/bench/env":
                HandleBenchEnv(ctx, root);
                break;
            case "/bench/routing-gap":
                if (root.TryGetProperty("seconds", out var gap) && gap.ValueKind == JsonValueKind.Number
                    && gap.TryGetInt32(out int gapSeconds) && _main.BridgeProfileRoutingGap(gapSeconds))
                    SendJson(ctx, 200, new { ok = true, seconds = gapSeconds });
                else
                    SendJson(ctx, 400, new { ok = false, error = "A loaded --profile-watershed world and an integer from 0 to 120 are required." });
                break;
            case "/bench/render":
                string omit = GetString(root, "omit", "none");
                if (_main.BridgeProfileRender(omit))
                    SendJson(ctx, 200, new { ok = true, omit });
                else
                    SendJson(ctx, 400, new { ok = false, error = "A loaded --profile-watershed world and known render group are required." });
                break;
            case "/bench/mesh-lod":
                if (root.TryGetProperty("pixels", out var px) && px.ValueKind == JsonValueKind.Number
                    && px.TryGetSingle(out float errorPixels) && _main.BridgeProfileMeshLod(errorPixels))
                    SendJson(ctx, 200, new { ok = true, pixels = errorPixels });
                else
                    SendJson(ctx, 400, new { ok = false, error = "Positive pixels and --profile-watershed required." });
                break;
            case "/bench/restamp":
                HandleBenchRestamp(ctx, root);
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
            case "/rebuild_cells":
                HandleRebuildCells(ctx, root);
                break;
            case "/lightning":
                HandleLightning(ctx, root);
                break;
            case "/input/mouse_drag":
                HandleMouseDrag(ctx, root);
                break;
            case "/input/mouse_lock":
                HandleMouseLock(ctx, root);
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
        bool hasDoy = TryGetDouble(root, "doy", out double doy);
        bool hasHour = TryGetDouble(root, "hour", out double hour);
        bool hasHideAvatar = TryGetBool(root, "hide_avatar", out bool hideAvatar);
        bool hasHideHud = TryGetBool(root, "hide_hud", out bool hideHud);
        bool rebuildAll = TryGetBool(root, "rebuild_all", out bool ra) && ra;
        string weatherName = GetString(root, "weather", "");

        if (hasHideAvatar || hasHideHud)
            _main.BridgeSetVisibility(hasHideAvatar, hideAvatar, hasHideHud, hideHud);
        _main.BridgeTeleport(hasX, x, hasZ, z, hasYaw, (float)yawDeg, hasPitch, (float)pitchDeg, rebuildAll);
        if (!string.IsNullOrWhiteSpace(weatherName))
            _main.BridgeSetWeather(weatherName);
        if (hasDoy)
            _main.BridgeSetDayOfYear(doy, hasHour, hour);
        else if (hasHour)
            _main.BridgeSetHour(hour);

        sw.Stop();
        SendJson(ctx, 200, new
        {
            ok = true,
            elapsed_ms = sw.ElapsedMilliseconds,
            status = _main.BridgeGetStatus(_stagedProps.Count),
        });
    }

    private void HandleLightning(TcpClient ctx, JsonElement root)
    {
        bool hasX = TryGetDouble(root, "x", out double x);
        bool hasZ = TryGetDouble(root, "z", out double z);
        bool hasPeakKa = TryGetDouble(root, "peak_ka", out double peakKa);
        float holdSec = TryGetDouble(root, "hold_sec", out double hs) ? (float)Math.Clamp(hs, 0.0, 5.0) : 0.0f;
        object result = _main.BridgeTriggerLightning(hasX, x, hasZ, z, hasPeakKa, peakKa, holdSec);
        SendJson(ctx, 200, result);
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
        bool reloadFromDisk = TryGetBool(root, "reload_from_disk", out bool rfd) && rfd;
        if (code.Length == 0 && filePath.Length == 0 && reloadFromDisk && !string.IsNullOrWhiteSpace(shader.ResourcePath))
            filePath = shader.ResourcePath;

        string sourceDiskPath = null!;
        if (code.Length == 0 && filePath.Length > 0)
        {
            sourceDiskPath = ResolveShaderDiskPath(filePath, null);
            if (sourceDiskPath == null || !File.Exists(sourceDiskPath))
            {
                SendJson(ctx, 404, new { ok = false, error = $"Shader file not found: {filePath}" });
                return;
            }
            code = File.ReadAllText(sourceDiskPath);
        }
        if (code.Length == 0)
        {
            SendJson(ctx, 400, new { ok = false, error = "Provide 'code', 'path', or 'reload_from_disk': true." });
            return;
        }

        string baseDir = !string.IsNullOrEmpty(sourceDiskPath)
            ? Path.GetDirectoryName(sourceDiskPath)
            : ProjectSettings.GlobalizePath("res://Shaders");
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(sourceDiskPath))
            visited.Add(Path.GetFullPath(sourceDiskPath));
        code = InlineShaderIncludes(code, baseDir, visited, depth: 0);

        shader.Code = code;
        SendJson(ctx, 200, new { ok = true, target, chars = code.Length });
    }

    private static string ResolveShaderDiskPath(string rawPath, string baseDir)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return null!;
        string p = rawPath.Trim();
        if (p.StartsWith("res://", StringComparison.OrdinalIgnoreCase))
            return ProjectSettings.GlobalizePath(p);
        if (Path.IsPathRooted(p))
            return p;
        if (!string.IsNullOrEmpty(baseDir))
        {
            string rel = Path.Combine(baseDir, p);
            if (File.Exists(rel))
                return rel;
        }
        if (File.Exists(p))
            return Path.GetFullPath(p);
        return ProjectSettings.GlobalizePath("res://" + p.TrimStart('/', '\\'));
    }

    private static string InlineShaderIncludes(string code, string baseDir, HashSet<string> visited, int depth)
    {
        if (depth >= 8 || !code.Contains("#include", StringComparison.Ordinal))
            return code;

        var sb = new StringBuilder(code.Length + 1024);
        using var reader = new StringReader(code);
        string line;
        while ((line = reader.ReadLine()) != null)
        {
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("#include", StringComparison.Ordinal))
            {
                int q1 = trimmed.IndexOf('"');
                int q2 = q1 >= 0 ? trimmed.IndexOf('"', q1 + 1) : -1;
                if (q1 >= 0 && q2 > q1 + 1)
                {
                    string incRaw = trimmed.Substring(q1 + 1, q2 - q1 - 1);
                    string incDisk = ResolveShaderDiskPath(incRaw, baseDir);
                    if (incDisk != null && File.Exists(incDisk))
                    {
                        string fullInc = Path.GetFullPath(incDisk);
                        if (!visited.Add(fullInc))
                            continue;
                        string incCode = InlineShaderIncludes(
                            File.ReadAllText(fullInc),
                            Path.GetDirectoryName(fullInc),
                            visited,
                            depth + 1);
                        sb.AppendLine(incCode);
                        continue;
                    }
                }
            }
            sb.AppendLine(line);
        }
        return sb.ToString();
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
            rebuilt = _main.BridgeRebuildCells(rebuildRadius, includeFar: false);
        sw.Stop();
        SendJson(ctx, 200, new { ok = true, message = msg, cells_rebuilt = rebuilt, elapsed_ms = sw.ElapsedMilliseconds });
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
        if (TryGetDouble(root, "conifer_root_min_height_m", out double crmh)) t.ConiferRootMinHeightM = (float)crmh;
        if (TryGetDouble(root, "root_scale_mult", out double rsm)) t.RootScaleMult = (float)rsm;
        if (TryGetDouble(root, "root_start_y_offset_m", out double rsy)) t.RootStartYOffsetM = (float)rsy;
        if (TryGetDouble(root, "root_tip_y_offset_m", out double rty)) t.RootTipYOffsetM = (float)rty;
        if (TryGetDouble(root, "grass_spread_mult", out double gsm)) t.GrassSpreadMult = (float)gsm;
        if (TryGetDouble(root, "grass_height_mult", out double ghm)) t.GrassHeightMult = (float)ghm;
        if (TryGetDouble(root, "shrub_spread_mult", out double ssm)) t.ShrubSpreadMult = (float)ssm;
        if (TryGetDouble(root, "shrub_height_mult", out double shm)) t.ShrubHeightMult = (float)shm;
        if (TryGetDouble(root, "water_level_offset_m", out double wlo)) t.WaterLevelOffsetM = (float)wlo;
        if (TryGetDouble(root, "water_rim_radius_mult", out double wrm)) t.WaterRimRadiusMult = (float)wrm;
        if (TryGetDouble(root, "water_scale_mult", out double wsm)) t.WaterScaleMult = (float)wsm;

        int rebuildRadius = GetInt(root, "rebuild_radius", 2);
        bool includeFar = TryGetBool(root, "include_far", out bool inf) && inf;
        int rebuilt = rebuildRadius >= 0 ? _main.BridgeRebuildCells(rebuildRadius, includeFar) : 0;
        sw.Stop();
        SendJson(ctx, 200, new { ok = true, tuning = t, cells_rebuilt = rebuilt, elapsed_ms = sw.ElapsedMilliseconds });
    }

    private void HandleSnowTracksTune(TcpClient ctx, JsonElement root)
    {
        var sw = Stopwatch.StartNew();
        SnowTrackVisualTuning t = _main.BridgeGetSnowTrackTuning();
        ApplySnowTrackTuningJson(t, root);

        _main.BridgeRefreshSnowTracks();
        sw.Stop();
        SendJson(ctx, 200, new
        {
            ok = true,
            elapsed_ms = sw.ElapsedMilliseconds,
            tuning = SerializeSnowTrackTuning(t),
        });
    }

    private void HandleBenchEnv(TcpClient ctx, JsonElement root)
    {
        if (!_main.BridgeIsSnowBench || _main.BridgeSnowBench == null)
        {
            SendJson(ctx, 400, new { ok = false, error = "/bench/env is only available in --snow-bench mode." });
            return;
        }
        var sw = Stopwatch.StartNew();
        object env = _main.BridgeSnowBench.ApplyEnvOverrides(root);
        sw.Stop();
        SendJson(ctx, 200, new
        {
            ok = true,
            elapsed_ms = sw.ElapsedMilliseconds,
            env,
        });
    }

    private void HandleBenchRestamp(TcpClient ctx, JsonElement root)
    {
        if (!_main.BridgeIsSnowBench || _main.BridgeSnowBench == null)
        {
            SendJson(ctx, 400, new { ok = false, error = "/bench/restamp is only available in --snow-bench mode." });
            return;
        }

        var sw = Stopwatch.StartNew();
        SnowBenchMode bench = _main.BridgeSnowBench;
        SnowTrackVisualTuning trk = bench.Tracks3D.Tuning;
        SnowClodTuning chk = bench.Clods3D.Tuning;
        BenchTrailConfig cfg = bench.TrailConfig;

        ApplySnowTrackTuningJson(trk, root);
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("tracks", out JsonElement tracksObj) && tracksObj.ValueKind == JsonValueKind.Object)
            ApplySnowTrackTuningJson(trk, tracksObj);

        ApplySnowClodTuningJson(chk, bench.Clods3D, root, allowBareNames: true);
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("clods", out JsonElement clodsObj) && clodsObj.ValueKind == JsonValueKind.Object)
            ApplySnowClodTuningJson(chk, bench.Clods3D, clodsObj, allowBareNames: true);

        if (TryGetDouble(root, "fluffy_stride", out double fStride)) cfg.FluffyStride = fStride;
        if (TryGetDouble(root, "fluffy_stance", out double fStance)) cfg.FluffyStance = fStance;
        if (TryGetDouble(root, "fluffy_min_depth", out double fMinD)) cfg.FluffyMinDepth = fMinD;
        if (TryGetDouble(root, "fluffy_max_depth", out double fMaxD)) cfg.FluffyMaxDepth = fMaxD;
        if (TryGetDouble(root, "cohesive_stride", out double cStride)) cfg.CohesiveStride = cStride;
        if (TryGetDouble(root, "cohesive_stance", out double cStance)) cfg.CohesiveStance = cStance;
        if (TryGetDouble(root, "cohesive_min_depth", out double cMinD)) cfg.CohesiveMinDepth = cMinD;
        if (TryGetDouble(root, "cohesive_max_depth", out double cMaxD)) cfg.CohesiveMaxDepth = cMaxD;
        if (TryGetDouble(root, "bench_stride", out double bStride)) cfg.BenchStride = bStride;
        if (TryGetDouble(root, "bench_min_depth", out double bMinD)) cfg.BenchMinDepth = bMinD;
        if (TryGetDouble(root, "bench_max_depth", out double bMaxD)) cfg.BenchMaxDepth = bMaxD;
        if (TryGetBool(root, "bench_double_stamp", out bool bDouble)) cfg.BenchDoubleStamp = bDouble;
        if (TryGetDouble(root, "seed_offset", out double seedOff)) cfg.SeedOffset = seedOff;

        bench.RestampTrails();
        sw.Stop();
        SendJson(ctx, 200, new
        {
            ok = true,
            elapsed_ms = sw.ElapsedMilliseconds,
            active_tracks = bench.Tracks.ActiveTrackCount,
            visible_clods = bench.Clods3D.VisibleClodCount,
            tracks_tuning = SerializeSnowTrackTuning(trk),
            clods_tuning = SerializeSnowClodTuning(chk),
            trail_config = SerializeBenchTrailConfig(cfg),
        });
    }

    private static void ApplySnowTrackTuningJson(SnowTrackVisualTuning t, JsonElement root)
    {
        if (TryGetDouble(root, "warp_amp", out double wa)) t.WarpAmp = (float)wa;
        if (TryGetDouble(root, "drag_len_scale", out double dls)) t.DragLenScale = (float)dls;
        if (TryGetDouble(root, "drag_depth_scale", out double dds)) t.DragDepthScale = (float)dds;
        if (TryGetDouble(root, "clod_count_scale", out double ccs)) t.ClodCountScale = (float)ccs;
        if (TryGetDouble(root, "clod_height_scale", out double chs)) t.ClodHeightScale = (float)chs;
        if (TryGetDouble(root, "clod_radius_scale", out double crs)) t.ClodRadiusScale = (float)crs;
        if (TryGetDouble(root, "fluffy_width_scale", out double fws)) t.FluffyWidthScale = (float)fws;
        if (TryGetDouble(root, "fluffy_radius_m", out double frm)) t.FluffyRadiusM = (float)frm;
        if (TryGetDouble(root, "fluffy_wall_inner", out double fwi)) t.FluffyWallInner = (float)fwi;
        if (TryGetDouble(root, "fluffy_berm_height_m", out double fbhm)) t.FluffyBermHeightM = (float)fbhm;
        if (TryGetDouble(root, "fluffy_berm_width_scale", out double fbws)) t.FluffyBermWidthScale = (float)fbws;
        if (TryGetInt(root, "fluffy_blur_passes", out int fbp)) t.FluffyBlurPasses = fbp;
        if (TryGetDouble(root, "fluffy_edge_warp_m", out double few)) t.FluffyEdgeWarpM = (float)few;
        if (TryGetDouble(root, "fluffy_pocket_depth_m", out double fpd)) t.FluffyPocketDepthM = (float)fpd;
        if (TryGetDouble(root, "cohesive_width_scale", out double cws)) t.CohesiveWidthScale = (float)cws;
        if (TryGetDouble(root, "cohesive_length_scale", out double cls)) t.CohesiveLengthScale = (float)cls;
        if (TryGetDouble(root, "cohesive_wall_inner", out double cwi)) t.CohesiveWallInner = (float)cwi;
        if (TryGetDouble(root, "cohesive_rim_height_scale", out double crhs)) t.CohesiveRimHeightScale = (float)crhs;
        if (TryGetInt(root, "cohesive_blur_passes", out int cbp)) t.CohesiveBlurPasses = cbp;
        if (TryGetDouble(root, "cohesive_edge_noise", out double cen)) t.CohesiveEdgeNoise = (float)cen;
        if (TryGetDouble(root, "cohesive_drag_scale", out double cds)) t.CohesiveDragScale = (float)cds;
        if (TryGetDouble(root, "bench_wall_inner", out double bwi)) t.BenchWallInner = (float)bwi;
        if (TryGetInt(root, "bench_blur_passes", out int bbp)) t.BenchBlurPasses = bbp;
        if (TryGetDouble(root, "bench_pocket_depth_m", out double bpd)) t.BenchPocketDepthM = (float)bpd;
        if (TryGetDouble(root, "bench_edge_warp_m", out double bew)) t.BenchEdgeWarpM = (float)bew;
        if (TryGetDouble(root, "bench_lip_height_scale", out double blhs)) t.BenchLipHeightScale = (float)blhs;
        if (TryGetDouble(root, "sideslope_cut_scale", out double scs)) t.SideSlopeCutScale = (float)scs;
        if (TryGetDouble(root, "sideslope_open_scale", out double sos)) t.SideSlopeOpenScale = (float)sos;
        if (TryGetDouble(root, "sideslope_spill_scale", out double sss)) t.SideSlopeSpillScale = (float)sss;
        if (TryGetDouble(root, "snow_freshness", out double sf)) t.SnowFreshness = (float)sf;
    }

    private static void ApplySnowClodTuningJson(SnowClodTuning c, SnowClods3D clods3D, JsonElement root, bool allowBareNames)
    {
        if (TryGetBool(root, "clods_enabled", out bool ce)) clods3D.SetEnabled(ce);
        if (allowBareNames && TryGetBool(root, "enabled", out bool en)) clods3D.SetEnabled(en);
        if (TryGetDouble(root, "clod_count_scale", out double ccs)) c.CountScale = (float)ccs;
        if (allowBareNames && TryGetDouble(root, "count_scale", out double cs)) c.CountScale = (float)cs;
        if (TryGetDouble(root, "clod_size_scale", out double css)) c.SizeScale = (float)css;
        if (allowBareNames && TryGetDouble(root, "size_scale", out double ss)) c.SizeScale = (float)ss;
        if (TryGetDouble(root, "clod_spread_scale", out double csps)) c.SpreadScale = (float)csps;
        if (allowBareNames && TryGetDouble(root, "spread_scale", out double sps)) c.SpreadScale = (float)sps;
        if (TryGetDouble(root, "clod_downslope_spread_scale", out double cdss)) c.DownslopeSpreadScale = (float)cdss;
        if (allowBareNames && TryGetDouble(root, "downslope_spread_scale", out double dss)) c.DownslopeSpreadScale = (float)dss;
        if (TryGetDouble(root, "clod_slab_chance", out double csc)) c.SlabChance = (float)csc;
        if (allowBareNames && TryGetDouble(root, "slab_chance", out double sc)) c.SlabChance = (float)sc;
        if (TryGetDouble(root, "clod_embed_frac", out double cef)) c.EmbedFrac = (float)cef;
        if (allowBareNames && TryGetDouble(root, "embed_frac", out double ef)) c.EmbedFrac = (float)ef;
        if (TryGetDouble(root, "fluffy_clod_scale", out double fcs)) c.FluffyClodScale = (float)fcs;
        if (TryGetDouble(root, "clod_fluffy_scale", out double cfs)) c.FluffyClodScale = (float)cfs;
    }

    private static object SerializeSnowTrackTuning(SnowTrackVisualTuning t) => new
    {
        warp_amp = t.WarpAmp,
        drag_len_scale = t.DragLenScale,
        drag_depth_scale = t.DragDepthScale,
        clod_count_scale = t.ClodCountScale,
        clod_height_scale = t.ClodHeightScale,
        clod_radius_scale = t.ClodRadiusScale,
        fluffy_width_scale = t.FluffyWidthScale,
        fluffy_radius_m = t.FluffyRadiusM,
        fluffy_wall_inner = t.FluffyWallInner,
        fluffy_berm_height_m = t.FluffyBermHeightM,
        fluffy_berm_width_scale = t.FluffyBermWidthScale,
        fluffy_blur_passes = t.FluffyBlurPasses,
        fluffy_edge_warp_m = t.FluffyEdgeWarpM,
        fluffy_pocket_depth_m = t.FluffyPocketDepthM,
        cohesive_width_scale = t.CohesiveWidthScale,
        cohesive_length_scale = t.CohesiveLengthScale,
        cohesive_wall_inner = t.CohesiveWallInner,
        cohesive_rim_height_scale = t.CohesiveRimHeightScale,
        cohesive_blur_passes = t.CohesiveBlurPasses,
        cohesive_edge_noise = t.CohesiveEdgeNoise,
        cohesive_drag_scale = t.CohesiveDragScale,
        bench_wall_inner = t.BenchWallInner,
        bench_blur_passes = t.BenchBlurPasses,
        bench_pocket_depth_m = t.BenchPocketDepthM,
        bench_edge_warp_m = t.BenchEdgeWarpM,
        bench_lip_height_scale = t.BenchLipHeightScale,
        sideslope_cut_scale = t.SideSlopeCutScale,
        sideslope_open_scale = t.SideSlopeOpenScale,
        sideslope_spill_scale = t.SideSlopeSpillScale,
        snow_freshness = t.SnowFreshness,
    };

    private static object SerializeSnowClodTuning(SnowClodTuning c) => new
    {
        enabled = c.Enabled,
        count_scale = c.CountScale,
        size_scale = c.SizeScale,
        spread_scale = c.SpreadScale,
        downslope_spread_scale = c.DownslopeSpreadScale,
        slab_chance = c.SlabChance,
        embed_frac = c.EmbedFrac,
        fluffy_clod_scale = c.FluffyClodScale,
    };

    private static object SerializeBenchTrailConfig(BenchTrailConfig cfg) => new
    {
        fluffy_stride = cfg.FluffyStride,
        fluffy_stance = cfg.FluffyStance,
        fluffy_min_depth = cfg.FluffyMinDepth,
        fluffy_max_depth = cfg.FluffyMaxDepth,
        cohesive_stride = cfg.CohesiveStride,
        cohesive_stance = cfg.CohesiveStance,
        cohesive_min_depth = cfg.CohesiveMinDepth,
        cohesive_max_depth = cfg.CohesiveMaxDepth,
        bench_stride = cfg.BenchStride,
        bench_min_depth = cfg.BenchMinDepth,
        bench_max_depth = cfg.BenchMaxDepth,
        bench_double_stamp = cfg.BenchDoubleStamp,
        seed_offset = cfg.SeedOffset,
    };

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
        WildernessAssets.MeshAsset asset;
        string source;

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
        Vector3 scale = ParsePropScale(root, Vector3.One);

        var holder = new Node3D { Name = $"StagedProp_{id}" };
        foreach ((Mesh mesh, Transform3D local) in asset.Parts)
        {
            var mi = new MeshInstance3D { Mesh = mesh, Transform = local };
            holder.AddChild(mi);
        }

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
        float groundY = ApplyPropGroundTransform(staged, applyRotAndScale: true, resampleGround: true);
        _main.BridgeGetOriginXZ(out _lastOriginX, out _lastOriginZ);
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
        p.Scale = ParsePropScale(root, p.Scale);

        float groundY = ApplyPropGroundTransform(p, applyRotAndScale: true, resampleGround: true);

        SendJson(ctx, 200, new
        {
            ok = true,
            id,
            world_x = p.WorldX,
            world_z = p.WorldZ,
            terrain_y = groundY,
            y_offset_m = p.YOffsetM,
            rotation_deg = Vec3Array(p.RotationDeg),
            scale = Vec3Array(p.Scale),
        });
    }

    private float ApplyPropGroundTransform(StagedProp prop, bool applyRotAndScale, bool resampleGround)
    {
        if (resampleGround)
            prop.GroundY = _main.BridgeSampleTerrainY(prop.WorldX, prop.WorldZ);
        prop.Root.Position = _main.BridgeWorldToLocal(prop.WorldX, prop.GroundY + prop.YOffsetM, prop.WorldZ);
        if (applyRotAndScale)
        {
            prop.Root.RotationDegrees = prop.RotationDeg;
            prop.Root.Scale = prop.Scale;
        }
        return prop.GroundY;
    }

    private static Vector3 ParsePropScale(JsonElement root, Vector3 fallback)
    {
        if (TryGetVec3(root, "scale_xyz", out Vector3 sxyz))
            return sxyz;
        if (TryGetDouble(root, "scale", out double su))
            return new Vector3((float)su, (float)su, (float)su);
        return fallback;
    }

    private static float[] Vec3Array(Vector3 v) => new[] { v.X, v.Y, v.Z };

    private static object SerializePropEntry(StagedProp p, float groundY) => new
    {
        id = p.Id,
        source = p.Source,
        world_x = p.WorldX,
        world_z = p.WorldZ,
        terrain_y = groundY,
        y_offset_m = p.YOffsetM,
        world_y = groundY + p.YOffsetM,
        rotation_deg = Vec3Array(p.RotationDeg),
        scale = Vec3Array(p.Scale),
    };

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

    private void HandleMouseLock(TcpClient ctx, JsonElement root)
    {
        bool locked = TryGetBool(root, "locked", out bool l) && l;
        _main.BridgeSetMouseLocked(locked);
        SendJson(ctx, 200, new { ok = true, env = _main.BridgeGetEnvSliders() });
    }

    private void HandleMouseDrag(TcpClient ctx, JsonElement root)
    {
        float x0 = (float)(TryGetDouble(root, "x0", out double dx0) ? dx0 : 0.0);
        float y0 = (float)(TryGetDouble(root, "y0", out double dy0) ? dy0 : 0.0);
        float x1 = (float)(TryGetDouble(root, "x1", out double dx1) ? dx1 : x0);
        float y1 = (float)(TryGetDouble(root, "y1", out double dy1) ? dy1 : y0);
        int steps = Math.Clamp(GetInt(root, "steps", 10), 1, 60);
        if (TryGetBool(root, "unlock_mouse", out bool unlock) && unlock)
            _main.BridgeSetMouseLocked(false);

        var drag = new PendingMouseDrag
        {
            Client = ctx,
            Start = new Vector2(x0, y0),
            End = new Vector2(x1, y1),
            TotalSteps = steps,
            CurrentStep = 0,
        };
        drag.Timer.Start();
        _pendingDrags.Add(drag);
    }

    private bool StepMouseDrag(PendingMouseDrag drag)
    {
        double dtMs = Math.Max(0.0, _main.GetProcessDeltaTime() * 1000.0);
        if (dtMs > drag.MaxFrameMs)
            drag.MaxFrameMs = dtMs;

        if (drag.CurrentStep == 0)
        {
            Input.WarpMouse(drag.Start);
            var press = new InputEventMouseButton
            {
                ButtonIndex = MouseButton.Left,
                Pressed = true,
                Position = drag.Start,
                GlobalPosition = drag.Start,
            };
            Input.ParseInputEvent(press);
            drag.CurrentStep++;
            return false;
        }

        if (drag.CurrentStep <= drag.TotalSteps)
        {
            float prevT = (float)(drag.CurrentStep - 1) / drag.TotalSteps;
            float t = (float)drag.CurrentStep / drag.TotalSteps;
            Vector2 prevPos = drag.Start.Lerp(drag.End, prevT);
            Vector2 pos = drag.Start.Lerp(drag.End, t);
            Input.WarpMouse(pos);
            var motion = new InputEventMouseMotion
            {
                Position = pos,
                GlobalPosition = pos,
                Relative = pos - prevPos,
                ButtonMask = MouseButtonMask.Left,
            };
            Input.ParseInputEvent(motion);
            drag.CurrentStep++;
            return false;
        }

        if (drag.CurrentStep == drag.TotalSteps + 1)
        {
            Input.WarpMouse(drag.End);
            var release = new InputEventMouseButton
            {
                ButtonIndex = MouseButton.Left,
                Pressed = false,
                Position = drag.End,
                GlobalPosition = drag.End,
            };
            Input.ParseInputEvent(release);
            drag.CurrentStep++;
            return false;
        }

        drag.Timer.Stop();
        SendJson(drag.Client, 200, new
        {
            ok = true,
            elapsed_ms = drag.Timer.ElapsedMilliseconds,
            max_frame_ms = drag.MaxFrameMs,
            env = _main.BridgeGetEnvSliders(),
        });
        return true;
    }

    private void HandleRebuildCells(TcpClient ctx, JsonElement root)
    {
        var sw = Stopwatch.StartNew();
        int radius = GetInt(root, "radius_cells", 2);
        bool includeFar = TryGetBool(root, "include_far", out bool inf) && inf;
        int rebuilt = _main.BridgeRebuildCells(radius, includeFar);
        sw.Stop();
        SendJson(ctx, 200, new { ok = true, cells_rebuilt = rebuilt, elapsed_ms = sw.ElapsedMilliseconds });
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

    private static bool TryGetInt(JsonElement root, string name, out int value)
    {
        value = 0;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number)
        {
            value = el.TryGetInt32(out int iv) ? iv : (int)Math.Round(el.GetDouble());
            return true;
        }
        return false;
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
        ReleaseVisualLease();
        _disposed = true;
        _running = false;
        try { _listener.Stop(); } catch { }
    }
}
