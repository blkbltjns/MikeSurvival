using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;

namespace MikeSurvival.Godot;

public sealed partial class LiveDevBridge
{
    private PendingRequest _freezing;
    private ulong _settleDeadline;
    private int _steadyFrames;
    internal bool VisualFreezePending => _freezing != null;
    private Main.ReplaySnapshot _held;
    private readonly Dictionary<Shader,string> _originalShaders = new();
    private string _leaseToken;
    private ulong _leaseDeadline;
    private uint _leaseSeconds;
    private ulong _lastReplayRequest;
    private MemoryStream _upload;
    private string _uploadId, _uploadHash;

    internal bool VisualLeaseActive => _held != null;

    private void ClearUpload()
    {
        _upload?.Dispose();
        _upload = null;
        _uploadId = null;
        _uploadHash = null;
    }

    private void RestoreSurfaces(bool shaders)
    {
        ClearUpload();
        foreach (var preview in _held.Terrain.Values)
            preview.Restore();
        if (!shaders) return;
        foreach (var (shader, code) in _originalShaders)
            shader.Code = code;
        bool restored = _originalShaders.All(pair => pair.Key.Code == pair.Value);
        _originalShaders.Clear();
        if (!restored) GD.PrintErr("[LiveDevBridge] A shader did not restore to its original text.");
    }

    private void ReleaseVisualLease()
    {
        if (_held == null) return;
        try { RestoreSurfaces(true); }
        finally
        {
            var prior = _held;
            _held = null;
            _leaseToken = null;
            _main.RestoreReplay(prior);
        }
    }

    private void PumpVisualFreeze()
    {
        if (_freezing == null) return;
        string blocker = _main.ReplayBlocker();
        if (blocker.Length > 0) _steadyFrames = 0;
        else _steadyFrames++;
        if (_steadyFrames < 3 && Time.GetTicksMsec() < _settleDeadline) return;
        var client = _freezing.Client;
        _main.EndVisualDrain();
        _freezing = null;
        try
        {
            if (_steadyFrames < 3) throw new InvalidOperationException(blocker.Length > 0 ? blocker : "Scene is not stable yet.");
            var saved = _main.CaptureReplaySnapshot();
            var original = _main.ReadReplayState(saved,false);
            _leaseToken = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            _lastReplayRequest = Time.GetTicksMsec();
            _leaseDeadline = _lastReplayRequest + 1000UL * _leaseSeconds;
            _held = saved;
            _main.HoldReplay();
            SendJson(client, 200, new { ok = true, token = _leaseToken, original,
                state = _main.ReadReplayState(_held,true), meshes = _held.Terrain.Values.Select(m => m.Describe()) });
        }
        catch (Exception ex)
        {
            ReleaseVisualLease();
            SendJson(client,400,new { ok = false, error = ex.Message });
        }
    }

    private void ExpireVisualLease()
    {
        if (_held == null) return;
        ulong now = Time.GetTicksMsec();
        if (now < _leaseDeadline)
        {
            if (_pendingShots.Count == 0 && now > _lastReplayRequest + 1000UL
                && (Engine.MaxFps == 0 || Engine.MaxFps > 5))
                Engine.MaxFps = 5;
            return;
        }
        foreach (var shot in _pendingShots)
            SendJson(shot.Client, 409, new { ok = false, error = "Replay lease expired during capture." });
        _pendingShots.Clear();
        ReleaseVisualLease();
    }

    private static double PoseNumber(JsonElement root, string field)
        => TryGetDouble(root, field, out double v) && double.IsFinite(v) ? v :
           throw new ArgumentException("Camera pose requires finite x, y, z, yaw, pitch and fov.");

    private bool HandleVisualRequest(PendingRequest req, string path)
    {
        bool visual = path.StartsWith("/visual/", StringComparison.Ordinal);
        if (_freezing != null)
        {
            SendJson(req.Client, 409, new { ok = false, error = "Waiting for the resident scene." });
            return true;
        }
        if (!visual && _held == null)
        {
            // A stale replay client must never fall through to a persistent edit.
            if (req.Method == "POST" && !string.IsNullOrWhiteSpace(req.Body))
            {
                using var payload = JsonDocument.Parse(req.Body);
                if (payload.RootElement.ValueKind == JsonValueKind.Object && payload.RootElement.TryGetProperty("token",out _))
                {
                    SendJson(req.Client,409,new { ok = false, error = "No active visual lease." });
                    return true;
                }
            }
            return false;
        }
        if (!visual && req.Method == "GET" && path is "/status" or "/env/sliders" or "/shader/code")
            return false;
        var client = req.Client;
        if (!_main.AllowVisualReplay || req.Method != "POST")
        {
            SendJson(client, 403, new { ok = false, error = "POST requires --visual-replay and an explicit disposable --profile-cache-dir." });
            return true;
        }
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(req.Body) ? "{}" : req.Body);
            JsonElement body = doc.RootElement;
            string action = GetString(body, "action", "");
            if (path == "/visual/session" && action == "begin")
            {
                if (_held != null || _pendingDrags.Count > 0 || _pendingShots.Count > 0 || _stagedProps.Count > 0)
                    throw new InvalidOperationException("A lease, drag, staged prop or capture is active.");
                int seconds = GetInt(body, "ttl_s", 180);
                if (seconds < 15 || seconds > 600) throw new ArgumentException("ttl_s must be 15 through 600.");
                _main.RequireVisualReplay();
                _leaseSeconds = (uint)seconds;
                _settleDeadline = Time.GetTicksMsec() + 75000UL;
                _steadyFrames = 0;
                _freezing = req;
                return true;
            }
            if (_held == null || GetString(body, "token", "") != _leaseToken)
                throw new InvalidOperationException("A valid active visual lease is required.");
            _lastReplayRequest = Time.GetTicksMsec();
            _leaseDeadline = _lastReplayRequest + 1000UL * _leaseSeconds;
            if (Engine.MaxFps != _held.MaxFps) Engine.MaxFps = _held.MaxFps;
            if (_pendingShots.Count > 0 && path != "/visual/state")
            {
                if (path != "/visual/session" || action != "end")
                    throw new InvalidOperationException("Capture still pending.");
                foreach (var shot in _pendingShots)
                    SendJson(shot.Client, 409, new { ok = false, error = "Replay lease released during capture." });
                _pendingShots.Clear();
            }
            switch (path)
            {
                case "/visual/session" when action is "end" or "reset":
                case "/visual/mesh" when action == "restore":
                    var held = _held;
                    if (action == "end") ReleaseVisualLease();
                    else RestoreSurfaces(action == "reset");
                    if (held.Terrain.Values.Any(m => !m.IsRestored))
                        throw new InvalidOperationException("The original terrain resource could not be restored.");
                    if (action == "end" && _main.CaptureReplaySnapshot().Key != held.Key)
                        throw new InvalidOperationException("Scene was released but original input hashes differ.");
                    SendJson(client, 200, new { ok = true, restored = true, state = _main.ReadReplayState(held,VisualLeaseActive),
                        meshes = held.Terrain.Values.Select(m => m.Describe()) });
                    return true;
                case "/visual/pose":
                    _main.SetReplayPose(PoseNumber(body,"x"), PoseNumber(body,"y"), PoseNumber(body,"z"),
                        PoseNumber(body,"yaw"), PoseNumber(body,"pitch"), PoseNumber(body,"fov"));
                    goto case "/visual/state";
                case "/visual/state":
                    SendJson(client, 200, new { ok = true, state = _main.ReadReplayState(_held,true) });
                    return true;
                case "/visual/mesh":
                    ServeReplayMesh(req,body,action);
                    return true;
                case "/shader/code":
                    string shaderCode = GetString(body,"code","");
                    if (shaderCode.Length == 0 || body.TryGetProperty("path", out _) || shaderCode.Contains("#include",StringComparison.Ordinal))
                        throw new ArgumentException("Provide expanded shader code only during visual replay.");
                    var shader = _main.BridgeAssets.GetShaderByName(GetString(body,"target",""));
                    if (shader == null) throw new ArgumentException("Unknown replay shader.");
                    _originalShaders.TryAdd(shader,shader.Code);
                    shader.Code = shaderCode;
                    SendJson(client, 200, new { ok = true, chars = shaderCode.Length });
                    return true;
                case "/screenshot":
                    return false;
                default:
                    throw new InvalidOperationException("Only non-mutating inspection and reversible visual trials are available while held.");
            }
        }
        catch (Exception ex)
        {
            if (path == "/visual/mesh") ClearUpload();
            SendJson(client, 400, new { ok = false, error = ex.Message });
            return true;
        }
    }

    private void ServeReplayMesh(PendingRequest req, JsonElement body, string action)
    {
        string id = GetString(body,"id","");
        if (!_held.Terrain.TryGetValue(id, out var preview))
            throw new ArgumentException("Use a retained cell from the visual inventory.");
        if (action == "get")
        {
            SendJson(req.Client,200,new { ok = true, id, sha256 = preview.OriginalHash, data = preview.Bytes });
            return;
        }
        if (action != "apply" || GetString(body,"source_sha256","") != preview.OriginalHash)
            throw new ArgumentException("Expected apply against the retained source SHA-256.");
        string digest = GetString(body,"sha256","");
        byte[] bytes = Convert.FromBase64String(GetString(body,"data",""));
        if (digest.Length != 64 || bytes.Length == 0 || bytes.Length > VisualTerrainPreview.MaximumChunk
            || !TryGetBool(body,"final",out bool final))
            throw new ArgumentException("Expected digest, nonempty chunk up to 2 MiB and final flag.");
        int offset = GetInt(body,"offset",-1);
        if (offset == 0)
        {
            ClearUpload();
            _upload = new MemoryStream();
            _uploadId = id;
            _uploadHash = digest;
        }
        if (_upload == null || _upload.Length != offset || _uploadId != id || _uploadHash != digest ||
            _upload.Length + bytes.Length > VisualTerrainPreview.MaximumBytes)
            throw new ArgumentException("Wrong preview offset, digest, id or aggregate size.");
        _upload.Write(bytes);
        int received = (int)_upload.Length;
        if (final)
        {
            preview.Apply(_upload.ToArray(),digest);
            ClearUpload();
        }
        SendJson(req.Client,200,new { ok = true, id, received, applied = final, sha256 = digest });
    }
}
