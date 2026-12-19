#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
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
        public Stopwatch Timer = new();
    }

    private sealed class PendingMouseDrag
    {
        public TcpClient Client = null!;
        public Vector2 Start;
        public Vector2 End;
        public int TotalSteps;
        public int CurrentStep;
        public double MaxFrameMs;
        public Stopwatch Timer = new();
    }

    private sealed class StagedProp
    {
        public string Id = "";
        public string Source = "";
        public Node3D Root = null!;
        public double WorldXMeters;
        public double WorldZMeters;
        public float GroundYMeters;
        public float YOffsetMeters;
        public Vector3 RotationDegrees;
        public Vector3 Scale;
    }

    private const int MaxHttpHeaderBytes = 65536;
    private const int MaxHttpContentLengthBytes = 4 * 1024 * 1024;
    private const int MaxConcurrentReaders = 8;
    private const int MaxConcurrentWriters = 16;
    private const int MaxPendingRequests = 64;
    private const int MaxPendingShots = 64;
    private const int MaxPendingDrags = 64;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(3);
    private static readonly string[] ShaderExtensions = { ".gdshader", ".gdshaderinc" };
    private static readonly string[] ScreenshotExtensions = { ".png", ".jpg", ".jpeg" };
    private static readonly string[] AssetMeshExtensions = { ".glb", ".gltf" };
    private static readonly string[] TerrainTextureExtensions = { ".png", ".jpg", ".jpeg", ".webp", ".exr" };

    private readonly Main _main;
    private readonly int _port;
    private readonly string? _authToken;
    private readonly string _resRoot;
    private readonly List<string> _allowedRoots = new();
    private readonly TcpListener _listener;
    private readonly Thread _acceptThread;
    private readonly SemaphoreSlim _readGate = new(MaxConcurrentReaders, MaxConcurrentReaders);
    private readonly SemaphoreSlim _writeGate = new(MaxConcurrentWriters, MaxConcurrentWriters);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _ioLifecycleLock = new();
    private readonly ConcurrentQueue<PendingRequest> _queue = new();
    private readonly ConcurrentDictionary<Task, byte> _activeIoTasks = new();
    private readonly List<PendingShot> _pendingShots = new();
    private readonly List<PendingMouseDrag> _pendingDrags = new();
    private readonly Dictionary<string, StagedProp> _stagedProps = new(StringComparer.Ordinal);
    private int _queuedCount;
    private int _captureInFlight;
    private volatile bool _running;
    private volatile bool _disposed;
    private int _nextPropIndex = 1;
    private double _lastOriginXMeters = double.NaN;
    private double _lastOriginZMeters = double.NaN;

    public LiveDevBridge(
        Main main,
        int port,
        string? authToken = null,
        string? profileCacheDir = null,
        IReadOnlyList<string>? extraAllowDirs = null)
    {
        _main = main;
        _port = port;
        _authToken = string.IsNullOrEmpty(authToken) ? null : authToken;
        string rawResRoot = ProjectSettings.GlobalizePath("res://");
        _resRoot = (!string.IsNullOrWhiteSpace(rawResRoot)
            && !rawResRoot.StartsWith("res://", StringComparison.OrdinalIgnoreCase))
            ? rawResRoot
            : "";
        BuildAllowedRoots(profileCacheDir, extraAllowDirs);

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

    private void BuildAllowedRoots(string? profileCacheDir, IReadOnlyList<string>? extraAllowDirs)
    {
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        void AddRoot(string rawDir)
        {
            string full = LiveDevBridgeSecurity.NormalizeAllowedRoot(rawDir);
            if (full.Length > 0 && seen.Add(full))
                _allowedRoots.Add(full);
        }

        // 1. Repo root (parent of godot/ / res://)
        if (_resRoot.Length > 0)
        {
            string resClean = Path.GetFullPath(_resRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string repoRoot = Directory.GetParent(resClean)?.FullName ?? resClean;
            AddRoot(repoRoot);
        }

        // 2. System temp directory
        AddRoot(Path.GetTempPath());

        // 3. --profile-cache-dir AND its parent directory (for sibling round directories),
        //    excluding broad system/user roots for both cache dir itself and its parent.
        if (!string.IsNullOrWhiteSpace(profileCacheDir))
        {
            try
            {
                string cacheClean = Path.GetFullPath(profileCacheDir.Trim())
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!LiveDevBridgeSecurity.IsBroadSystemOrUserRoot(cacheClean))
                {
                    AddRoot(cacheClean);
                    string? parentDir = Path.GetDirectoryName(cacheClean);
                    if (!string.IsNullOrEmpty(parentDir) && !LiveDevBridgeSecurity.IsBroadSystemOrUserRoot(parentDir))
                        AddRoot(parentDir);
                }
            }
            catch
            {
                // Ignore invalid profile cache dir.
            }
        }

        // 4. %USERPROFILE%\.gemini\antigravity\brain (if it exists)
        string? userProfile = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(userProfile))
            userProfile = System.Environment.GetEnvironmentVariable("USERPROFILE");
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            string brainDir = Path.Combine(userProfile, ".gemini", "antigravity", "brain");
            if (Directory.Exists(brainDir))
                AddRoot(brainDir);
        }

        // 5. Extra directories passed via repeatable --live-bridge-allow-dir
        if (extraAllowDirs != null)
        {
            for (int i = 0; i < extraAllowDirs.Count; i++)
                AddRoot(extraAllowDirs[i]);
        }
    }

    private bool TryValidateSandboxedPath(
        string rawPath,
        out string fullPath,
        out string error,
        IReadOnlyList<string>? allowedExtensions = null)
        => LiveDevBridgeSecurity.TryValidateSandboxedPath(rawPath, _resRoot, _allowedRoots, out fullPath, out error, allowedExtensions);

    /// <summary>Drains queued HTTP commands and ticks pending frame captures on Godot's main thread.</summary>
    public void DrainOnMainThread(bool startupLoadingOnly = false)
    {
        if (!startupLoadingOnly)
        {
            ExpireVisualLease();
            PumpVisualFreeze();
        }
        if (_disposed) return;

        if (!startupLoadingOnly && _stagedProps.Count > 0)
            RebaseStagedPropsIfOriginChanged();

        while (!_disposed && _queue.TryDequeue(out PendingRequest? req))
        {
            Interlocked.Decrement(ref _queuedCount);
            try
            {
                HandleRequest(req, startupLoadingOnly);
            }
            catch (JsonException ex)
            {
                SendJson(req.Client, 400, new { ok = false, error = $"Invalid JSON request body: {ex.Message}" });
            }
            catch (ArgumentException ex)
            {
                SendJson(req.Client, 400, new { ok = false, error = ex.Message });
            }
            catch (FormatException ex)
            {
                SendJson(req.Client, 400, new { ok = false, error = ex.Message });
            }
            catch (Exception ex)
            {
                SendJson(req.Client, 500, new { ok = false, error = ex.Message });
            }
        }

        if (_disposed || startupLoadingOnly || _main.BridgeSeasonJumpBusy) return;

        // Strictly FIFO: step only the head drag until completion so concurrent requests cannot interleave.
        if (_pendingDrags.Count > 0 && StepMouseDrag(_pendingDrags[0]))
            _pendingDrags.RemoveAt(0);

        if (_pendingShots.Count > 0)
        {
            for (int i = _pendingShots.Count - 1; i >= 0; i--)
            {
                PendingShot shot = _pendingShots[i];
                if (--shot.RemainingFrames <= 0)
                {
                    _pendingShots.RemoveAt(i);
                    Interlocked.Increment(ref _captureInFlight);
                    CaptureShotNowAsync(shot);
                }
            }
        }
    }

    private void HandleRequest(PendingRequest req, bool startupLoadingOnly)
    {
        TcpClient client = req.Client;
        string method = req.Method;
        string path = LiveDevBridgeSecurity.NormalizeRoutePath(req.Path);

        if (method == "GET")
        {
            if (!LiveDevBridgeSecurity.IsReadOnlyRoute(path, req.Query))
            {
                if (LiveDevBridgeSecurity.IsKnownMutatingRoute(path))
                {
                    SendJson(client, 405, new { ok = false, error = $"GET not allowed for '{path}'. Use POST." }, "Allow: POST\r\n");
                    return;
                }
                SendJson(client, 404, new { ok = false, error = $"Unknown endpoint '{path}'." });
                return;
            }
        }
        else if (method == "POST")
        {
            if (!LiveDevBridgeSecurity.IsKnownMutatingRoute(path))
            {
                if (LiveDevBridgeSecurity.IsReadOnlyRoute(path, req.Query))
                {
                    SendJson(client, 405, new { ok = false, error = $"POST not allowed for '{path}'. Use GET." }, "Allow: GET\r\n");
                    return;
                }
                SendJson(client, 404, new { ok = false, error = $"Unknown endpoint '{path}'." });
                return;
            }
        }
        else
        {
            bool readOnly = LiveDevBridgeSecurity.IsReadOnlyRoute(path, req.Query);
            bool mutating = LiveDevBridgeSecurity.IsKnownMutatingRoute(path);
            if (readOnly || mutating)
            {
                string allowHeader = readOnly && mutating
                    ? "Allow: GET, POST\r\n"
                    : (mutating ? "Allow: POST\r\n" : "Allow: GET\r\n");
                SendJson(client, 405, new { ok = false, error = $"Method {method} not allowed for '{path}'." }, allowHeader);
                return;
            }
            SendJson(client, 404, new { ok = false, error = $"Unknown endpoint '{path}'." });
            return;
        }

        if (startupLoadingOnly)
        {
            bool allowedDuringStartup = (method == "GET" && (path == "/" || path == "/status"))
                || (method == "POST" && path == "/quit");
            if (!allowedDuringStartup)
            {
                SendJson(client, 503, new { ok = false, error = "World startup is still in progress. Only GET /status and POST /quit are available." });
                return;
            }
        }

        if (_main.BridgeSeasonJumpBusy && method == "POST" && path != "/quit")
        {
            SendJson(client, 409, new { ok = false, error = "Season jump is in progress. Retry once complete." });
            return;
        }

        // Parse POST JSON once for both visual-lease inspection and endpoint handlers.
        using JsonDocument? bodyDoc = method == "POST"
            ? (string.IsNullOrWhiteSpace(req.Body) ? JsonDocument.Parse("{}") : JsonDocument.Parse(req.Body))
            : null;
        JsonElement? parsedBody = null;
        if (bodyDoc != null)
        {
            if (bodyDoc.RootElement.ValueKind != JsonValueKind.Object)
            {
                SendJson(client, 400, new { ok = false, error = "JSON request body must be an object." });
                return;
            }
            parsedBody = bodyDoc.RootElement;
        }

        if (TryHandleVisualLeaseRequest(req, method, path, parsedBody))
            return;

        if (method == "GET")
        {
            HandleGetRequest(client, path, req.Query);
            return;
        }

        HandlePostRequest(client, path, parsedBody!.Value);
    }

    private void HandleGetRequest(TcpClient client, string path, string query)
    {
        switch (path)
        {
            case "/":
            case "/status":
                SendJson(client, 200, _main.BridgeGetStatus(_stagedProps.Count));
                return;

            case "/tuning":
                if (_main.BridgeIsSnowBench)
                {
                    SendJson(client, 400, new { ok = false, error = "/tuning is not available in --snow-bench mode." });
                    return;
                }
                SendJson(client, 200, new { ok = true, tuning = _main.BridgeGetTuning() });
                return;

            case "/env/sliders":
                SendJson(client, 200, new { ok = true, env = _main.BridgeGetEnvSliders() });
                return;

            case "/prop/list":
            {
                var list = new List<object>(_stagedProps.Count);
                foreach (StagedProp prop in _stagedProps.Values)
                    list.Add(SerializePropEntry(prop, prop.GroundYMeters));
                SendJson(client, 200, new { ok = true, count = list.Count, props = list });
                return;
            }

            case "/shader/code":
            {
                string target = LiveDevBridgeSecurity.ReadQueryParam(query, "target");
                if (string.IsNullOrWhiteSpace(target))
                {
                    SendJson(client, 400, new { ok = false, error = "Missing required 'target' query parameter." });
                    return;
                }
                Shader? shader = _main.BridgeAssets.GetShaderByName(target);
                if (shader == null)
                {
                    SendJson(client, 404, new { ok = false, error = $"Unknown shader target '{target}'." });
                    return;
                }
                SendJson(client, 200, new { ok = true, target, code = shader.Code });
                return;
            }

            case "/snow_tracks/tune":
            {
                SnowTrackVisualTuning tuning = _main.BridgeGetSnowTrackTuning();
                SendJson(client, 200, new { ok = true, tuning = SerializeSnowTrackTuning(tuning) });
                return;
            }

            case "/bench/env":
                if (!_main.BridgeIsSnowBench || _main.BridgeSnowBench == null)
                {
                    SendJson(client, 400, new { ok = false, error = "/bench/env is only available in --snow-bench mode." });
                    return;
                }
                SendJson(client, 200, new { ok = true, env = _main.BridgeSnowBench.GetEnvState() });
                return;

            default:
                SendJson(client, 404, new { ok = false, error = $"Unknown endpoint '{path}'." });
                return;
        }
    }

    private void HandlePostRequest(TcpClient client, string path, JsonElement root)
    {
        switch (path)
        {
            case "/teleport":
                HandleTeleport(client, root);
                break;
            case "/screenshot":
                HandleScreenshot(client, root);
                break;
            case "/shader/code":
                HandleShaderCode(client, root);
                break;
            case "/shader/set":
                HandleShaderSet(client, root);
                break;
            case "/asset/swap":
                HandleAssetSwap(client, root);
                break;
            case "/asset/material":
                HandleAssetMaterial(client, root);
                break;
            case "/terrain/texture":
                HandleTerrainTexture(client, root);
                break;
            case "/tuning":
            case "/tuning/set":
                HandleTuningSet(client, root);
                break;
            case "/snow_tracks/tune":
                HandleSnowTracksTune(client, root);
                break;
            case "/bench/env":
                HandleBenchEnv(client, root);
                break;
            case "/bench/routing-gap":
                if (root.TryGetProperty("seconds", out JsonElement gap) && gap.ValueKind == JsonValueKind.Number
                    && gap.TryGetInt32(out int gapSeconds) && _main.BridgeProfileRoutingGap(gapSeconds))
                    SendJson(client, 200, new { ok = true, seconds = gapSeconds });
                else
                    SendJson(client, 400, new { ok = false, error = "A loaded --profile-watershed world and an integer from 0 to 120 are required." });
                break;
            case "/bench/render":
                string omit = BridgeJson.GetString(root, "omit", "none");
                if (_main.BridgeProfileRender(omit))
                    SendJson(client, 200, new { ok = true, omit });
                else
                    SendJson(client, 400, new { ok = false, error = "A loaded --profile-watershed world and known render group are required." });
                break;
            case "/bench/mesh-lod":
                if (root.TryGetProperty("pixels", out JsonElement px) && px.ValueKind == JsonValueKind.Number
                    && px.TryGetSingle(out float errorPixels) && _main.BridgeProfileMeshLod(errorPixels))
                    SendJson(client, 200, new { ok = true, pixels = errorPixels });
                else
                    SendJson(client, 400, new { ok = false, error = "Positive pixels and --profile-watershed required." });
                break;
            case "/bench/restamp":
                HandleBenchRestamp(client, root);
                break;
            case "/prop/spawn":
                HandlePropSpawn(client, root);
                break;
            case "/prop/move":
                HandlePropMove(client, root);
                break;
            case "/prop/clear":
                HandlePropClear(client, root);
                break;
            case "/rebuild_cells":
                HandleRebuildCells(client, root);
                break;
            case "/lightning":
                HandleLightning(client, root);
                break;
            case "/input/mouse_drag":
                HandleMouseDrag(client, root);
                break;
            case "/input/mouse_lock":
                HandleMouseLock(client, root);
                break;
            case "/quit":
                SendJsonSync(client, 200, new { ok = true, quitting = true });
                _main.BridgeQuit();
                break;
            default:
                SendJson(client, 404, new { ok = false, error = $"Unknown endpoint '{path}'." });
                break;
        }
    }

    public void Dispose()
    {
        lock (_ioLifecycleLock)
        {
            if (_disposed) return;
            _disposed = true;
            _running = false;
        }
        try { _disposeCts.Cancel(); } catch (ObjectDisposedException) { }
        try { _listener.Stop(); } catch (ObjectDisposedException) { }
        try { ReleaseVisualLease(); }
        catch (Exception ex) { GD.PrintErr($"[LiveDevBridge] ReleaseVisualLease during dispose failed: {ex.Message}"); }
        if (_freezing != null)
        {
            CloseClientQuietly(_freezing.Client);
            _freezing = null;
        }
        try { _acceptThread?.Join(1000); } catch { }
        while (_queue.TryDequeue(out PendingRequest? req))
        {
            Interlocked.Decrement(ref _queuedCount);
            CloseClientQuietly(req.Client);
        }
        for (int i = 0; i < _pendingShots.Count; i++)
            CloseClientQuietly(_pendingShots[i].Client);
        _pendingShots.Clear();
        for (int i = 0; i < _pendingDrags.Count; i++)
            CloseClientQuietly(_pendingDrags[i].Client);
        _pendingDrags.Clear();

        foreach (StagedProp prop in _stagedProps.Values)
        {
            if (GodotObject.IsInstanceValid(prop.Root))
                prop.Root.QueueFree();
        }
        _stagedProps.Clear();

        bool allIoFinished;
        try
        {
            allIoFinished = _activeIoTasks.IsEmpty || Task.WhenAll(_activeIoTasks.Keys).Wait(1500);
        }
        catch
        {
            allIoFinished = _activeIoTasks.IsEmpty;
        }

        if (allIoFinished)
        {
            try { _readGate.Dispose(); } catch (ObjectDisposedException) { }
            try { _writeGate.Dispose(); } catch (ObjectDisposedException) { }
            try { _disposeCts.Dispose(); } catch (ObjectDisposedException) { }
        }
    }
}
