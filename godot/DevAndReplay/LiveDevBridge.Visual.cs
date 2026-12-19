#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Godot;

namespace MikeSurvival.Godot;

public sealed partial class LiveDevBridge
{
    private sealed class BridgeHttpException : Exception
    {
        public int StatusCode { get; }

        public BridgeHttpException(int statusCode, string message) : base(message)
            => StatusCode = statusCode;
    }

    private PendingRequest? _freezing;
    private ulong _settleDeadlineMs;
    private int _steadyFrames;
    internal bool VisualFreezePending => _freezing != null;
    private Main.ReplaySnapshot? _held;
    private readonly Dictionary<Shader, string> _originalShaders = new();
    private string? _leaseToken;
    private ulong _leaseDeadlineMs;
    private uint _leaseSeconds;
    private ulong _lastReplayRequestMs;
    private MemoryStream? _upload;
    private string? _uploadId;
    private string? _uploadHash;

    internal bool VisualLeaseActive => _held != null;

    private void ClearUpload()
    {
        _upload?.Dispose();
        _upload = null;
        _uploadId = null;
        _uploadHash = null;
    }

    private List<string> RestoreSurfaces(bool shaders)
    {
        var errors = new List<string>();
        ClearUpload();
        if (_held is not null)
        {
            foreach (VisualTerrainPreview preview in _held.Terrain.Values)
            {
                try
                {
                    preview.Restore();
                    if (!preview.IsRestored)
                        errors.Add($"Terrain cell '{preview.Id}' could not be restored to its original mesh.");
                }
                catch (Exception ex)
                {
                    errors.Add($"Failed to restore terrain cell '{preview.Id}': {ex.Message}");
                }
            }
        }
        if (!shaders)
            return errors;

        foreach ((Shader shader, string code) in _originalShaders)
        {
            if (!GodotObject.IsInstanceValid(shader))
            {
                errors.Add("A modified shader instance is no longer valid and could not be restored.");
                continue;
            }
            try
            {
                shader.Code = code;
                if (shader.Code != code)
                    errors.Add($"Shader '{shader.ResourcePath}' did not restore to its original text.");
            }
            catch (Exception ex)
            {
                errors.Add($"Failed to restore shader '{shader.ResourcePath}': {ex.Message}");
            }
        }
        _originalShaders.Clear();
        if (errors.Count > 0)
            GD.PrintErr($"[LiveDevBridge] RestoreSurfaces reported {errors.Count} error(s): {string.Join("; ", errors)}");
        return errors;
    }

    private List<string> ReleaseVisualLease()
    {
        if (_held == null)
            return new List<string>();
        List<string> errors = new();
        try
        {
            errors = RestoreSurfaces(shaders: true);
        }
        finally
        {
            Main.ReplaySnapshot prior = _held;
            _held = null;
            _leaseToken = null;
            _main.RestoreReplay(prior);
        }
        return errors;
    }

    private void PumpVisualFreeze()
    {
        if (_freezing == null) return;
        string blocker = _main.ReplayBlocker();
        if (blocker.Length > 0) _steadyFrames = 0;
        else _steadyFrames++;
        if (_steadyFrames < 3 && Time.GetTicksMsec() < _settleDeadlineMs) return;

        TcpClient client = _freezing.Client;
        _main.EndVisualDrain();
        _freezing = null;
        try
        {
            if (_steadyFrames < 3)
                throw new InvalidOperationException(blocker.Length > 0 ? blocker : "Scene is not stable yet.");
            Main.ReplaySnapshot saved = _main.CaptureReplaySnapshot();
            object original = _main.ReadReplayState(saved, held: false);
            _leaseToken = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            _lastReplayRequestMs = Time.GetTicksMsec();
            _leaseDeadlineMs = _lastReplayRequestMs + 1000UL * _leaseSeconds;
            _held = saved;
            _main.HoldReplay();
            SendJson(client, 200, new
            {
                ok = true,
                token = _leaseToken,
                original,
                state = _main.ReadReplayState(_held, held: true),
                meshes = _held.Terrain.Values.Select(m => m.Describe()),
            });
        }
        catch (Exception ex)
        {
            ReleaseVisualLease();
            SendJson(client, 400, new { ok = false, error = ex.Message });
        }
    }

    private void ExpireVisualLease()
    {
        if (_held == null) return;
        ulong nowMs = Time.GetTicksMsec();
        if (nowMs < _leaseDeadlineMs)
        {
            if (_pendingShots.Count == 0 && Volatile.Read(ref _captureInFlight) == 0 && nowMs > _lastReplayRequestMs + 1000UL
                && (Engine.MaxFps == 0 || Engine.MaxFps > 5))
                Engine.MaxFps = 5;
            return;
        }
        if (Volatile.Read(ref _captureInFlight) > 0)
            return;
        foreach (PendingShot shot in _pendingShots)
            SendJson(shot.Client, 409, new { ok = false, error = "Replay lease expired during capture." });
        _pendingShots.Clear();
        ReleaseVisualLease();
    }

    private static double PoseNumber(JsonElement root, string field)
        => BridgeJson.TryGetDouble(root, field, out double value)
            ? value
            : throw new BridgeHttpException(400, "Camera pose requires finite x, y, z, yaw, pitch and fov.");

    private bool TryHandleVisualLeaseRequest(PendingRequest req, string method, string path, JsonElement? parsedBody)
    {
        bool isVisualRoute = path.StartsWith("/visual/", StringComparison.Ordinal);
        if (_freezing != null)
        {
            SendJson(req.Client, 409, new { ok = false, error = "Waiting for the resident scene." });
            return true;
        }

        if (isVisualRoute && !_main.AllowVisualReplay)
        {
            SendJson(req.Client, 403, new { ok = false, error = "Visual replay endpoints require --visual-replay and an explicit disposable --profile-cache-dir." });
            return true;
        }

        if (!isVisualRoute && _held == null)
        {
            // A stale replay client carrying a lease token must never fall through to a persistent edit.
            if (string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase)
                && parsedBody is { ValueKind: JsonValueKind.Object } obj
                && obj.TryGetProperty("token", out _))
            {
                SendJson(req.Client, 409, new { ok = false, error = "No active visual lease." });
                return true;
            }
            return false;
        }

        if (!isVisualRoute && string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
        {
            SendJson(req.Client, 409, new { ok = false, error = "Only read-only GET inspection and reversible POST visual trials are available while held." });
            return true;
        }

        HandleVisualEndpoint(req, path, parsedBody!.Value);
        return true;
    }

    private void HandleVisualEndpoint(PendingRequest req, string path, JsonElement body)
    {
        TcpClient client = req.Client;
        try
        {
            string action = BridgeJson.GetString(body, "action", "");
            if (path == "/visual/session" && action == "begin")
            {
                if (_held != null || _pendingDrags.Count > 0 || _pendingShots.Count > 0 || Volatile.Read(ref _captureInFlight) > 0 || _stagedProps.Count > 0)
                    throw new BridgeHttpException(409, "A lease, drag, staged prop or capture is active.");
                int seconds = BridgeJson.GetInt(body, "ttl_s", 180);
                if (seconds < 15 || seconds > 600)
                    throw new BridgeHttpException(400, "ttl_s must be 15 through 600.");
                _main.RequireVisualReplay();
                _leaseSeconds = (uint)seconds;
                _settleDeadlineMs = Time.GetTicksMsec() + 75000UL;
                _steadyFrames = 0;
                _freezing = req;
                return;
            }

            if (_held == null)
                throw new BridgeHttpException(409, "No active visual lease.");

            string token = BridgeJson.GetString(body, "token", "");
            if (!IsValidLeaseToken(token))
                throw new BridgeHttpException(401, "A valid active visual lease token is required.");

            bool isPermittedHeldRoute = path switch
            {
                "/visual/session" => action is "end" or "reset",
                "/visual/mesh" => action is "restore" or "get" or "apply",
                "/visual/pose" => true,
                "/visual/state" => true,
                "/shader/code" => true,
                "/screenshot" => true,
                _ => false,
            };
            if (!isPermittedHeldRoute)
            {
                if (path == "/visual/mesh")
                    throw new BridgeHttpException(400, "Expected action 'get', 'apply', or 'restore'.");
                throw new BridgeHttpException(409, "Only non-mutating inspection and reversible visual trials are available while held.");
            }

            _lastReplayRequestMs = Time.GetTicksMsec();
            _leaseDeadlineMs = _lastReplayRequestMs + 1000UL * _leaseSeconds;
            if (Engine.MaxFps != _held.MaxFps)
                Engine.MaxFps = _held.MaxFps;

            bool isEndAction = path == "/visual/session" && action == "end";
            if (isEndAction)
            {
                if (Volatile.Read(ref _captureInFlight) > 0)
                    throw new BridgeHttpException(409, "Cannot end visual session while a screenshot capture is in flight.");
                foreach (PendingShot shot in _pendingShots)
                    SendJson(shot.Client, 409, new { ok = false, error = "Replay lease released during capture." });
                _pendingShots.Clear();
            }
            else if ((_pendingShots.Count > 0 || Volatile.Read(ref _captureInFlight) > 0) && path != "/visual/state")
            {
                throw new BridgeHttpException(409, "Capture still pending.");
            }

            switch (path)
            {
                case "/visual/session" when action is "end" or "reset":
                case "/visual/mesh" when action == "restore":
                {
                    Main.ReplaySnapshot held = _held;
                    List<string> errors = action == "end" ? ReleaseVisualLease() : RestoreSurfaces(action == "reset");
                    if (action == "end" && errors.Count == 0 && _main.CaptureReplaySnapshot().Key != held.Key)
                        errors.Add("Scene was released but original input hashes differ.");
                    if (errors.Count > 0)
                    {
                        SendJson(client, 500, new
                        {
                            ok = false,
                            restored = false,
                            error = errors[0],
                            errors,
                            state = _main.ReadReplayState(held, VisualLeaseActive),
                            meshes = held.Terrain.Values.Select(m => m.Describe()),
                        });
                        return;
                    }
                    SendJson(client, 200, new
                    {
                        ok = true,
                        restored = true,
                        state = _main.ReadReplayState(held, VisualLeaseActive),
                        meshes = held.Terrain.Values.Select(m => m.Describe()),
                    });
                    return;
                }

                case "/visual/pose":
                    _main.SetReplayPose(
                        PoseNumber(body, "x"),
                        PoseNumber(body, "y"),
                        PoseNumber(body, "z"),
                        PoseNumber(body, "yaw"),
                        PoseNumber(body, "pitch"),
                        PoseNumber(body, "fov"));
                    SendVisualState(client);
                    return;

                case "/visual/state":
                    SendVisualState(client);
                    return;

                case "/visual/mesh":
                    ServeReplayMesh(req, body, action);
                    return;

                case "/shader/code":
                {
                    string shaderCode = BridgeJson.GetString(body, "code", "");
                    if (shaderCode.Length == 0 || body.TryGetProperty("path", out _) || shaderCode.Contains("#include", StringComparison.Ordinal))
                        throw new BridgeHttpException(400, "Provide expanded shader code only during visual replay.");
                    Shader? shader = _main.BridgeAssets.GetShaderByName(BridgeJson.GetString(body, "target", ""));
                    if (shader == null)
                        throw new BridgeHttpException(404, "Unknown replay shader.");
                    _originalShaders.TryAdd(shader, shader.Code);
                    shader.Code = shaderCode;
                    SendJson(client, 200, new { ok = true, chars = shaderCode.Length });
                    return;
                }

                case "/screenshot":
                    HandleScreenshot(client, body);
                    return;

                default:
                    throw new BridgeHttpException(409, "Only non-mutating inspection and reversible visual trials are available while held.");
            }
        }
        catch (BridgeHttpException ex)
        {
            SendJson(client, ex.StatusCode, new { ok = false, error = ex.Message });
        }
        catch (ArgumentException ex)
        {
            SendJson(client, 400, new { ok = false, error = ex.Message });
        }
        catch (FormatException ex)
        {
            SendJson(client, 400, new { ok = false, error = ex.Message });
        }
        catch (Exception ex)
        {
            SendJson(client, 500, new { ok = false, error = ex.Message });
        }
    }

    private bool IsValidLeaseToken(string candidate)
    {
        if (string.IsNullOrEmpty(_leaseToken) || string.IsNullOrEmpty(candidate))
            return false;
        byte[] expectedBytes = Encoding.UTF8.GetBytes(_leaseToken);
        byte[] candidateBytes = Encoding.UTF8.GetBytes(candidate);
        return CryptographicOperations.FixedTimeEquals(candidateBytes, expectedBytes);
    }

    private void SendVisualState(TcpClient client)
    {
        if (_held is null)
            throw new BridgeHttpException(409, "No active visual lease.");
        SendJson(client, 200, new { ok = true, state = _main.ReadReplayState(_held, held: true) });
    }

    private void ServeReplayMesh(PendingRequest req, JsonElement body, string action)
    {
        if (_held is null)
            throw new BridgeHttpException(409, "No active visual lease.");
        string id = BridgeJson.GetString(body, "id", "");
        if (!_held.Terrain.TryGetValue(id, out VisualTerrainPreview? preview))
            throw new BridgeHttpException(404, "Use a retained cell from the visual inventory.");
        if (action == "get")
        {
            SendJson(req.Client, 200, new { ok = true, id, sha256 = preview.OriginalHash, data = preview.Bytes });
            return;
        }
        if (action != "apply")
            throw new BridgeHttpException(400, "Expected action 'get', 'apply', or 'restore'.");
        if (BridgeJson.GetString(body, "source_sha256", "") != preview.OriginalHash)
            throw new BridgeHttpException(409, "Expected apply against the retained source SHA-256.");

        try
        {
            string digest = BridgeJson.GetString(body, "sha256", "");
            byte[] bytes = Convert.FromBase64String(BridgeJson.GetString(body, "data", ""));
            if (bytes.Length > VisualTerrainPreview.MaximumChunk)
                throw new BridgeHttpException(413, "Preview chunk exceeds 2 MiB limit.");
            if (digest.Length != 64 || bytes.Length == 0 || !BridgeJson.TryGetBool(body, "final", out bool final))
                throw new BridgeHttpException(400, "Expected digest, nonempty chunk up to 2 MiB and final flag.");
            int offset = BridgeJson.GetInt(body, "offset", -1);
            if (offset == 0)
            {
                ClearUpload();
                _upload = new MemoryStream();
                _uploadId = id;
                _uploadHash = digest;
            }
            if (_upload == null || _upload.Length != offset || _uploadId != id || _uploadHash != digest)
                throw new BridgeHttpException(400, "Wrong preview offset, digest, or id.");
            if (_upload.Length + bytes.Length > VisualTerrainPreview.MaximumBytes)
                throw new BridgeHttpException(413, "Aggregate preview upload exceeds 16 MiB limit.");
            _upload.Write(bytes);
            int received = (int)_upload.Length;
            if (final)
            {
                preview.Apply(_upload.ToArray(), digest);
                ClearUpload();
            }
            SendJson(req.Client, 200, new { ok = true, id, received, applied = final, sha256 = digest });
        }
        catch
        {
            ClearUpload();
            throw;
        }
    }
}
