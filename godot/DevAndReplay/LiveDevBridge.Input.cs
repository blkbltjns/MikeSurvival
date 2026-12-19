#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using Godot;

namespace MikeSurvival.Godot;

public sealed partial class LiveDevBridge
{
    private void HandleTeleport(TcpClient client, JsonElement root)
    {
        var sw = Stopwatch.StartNew();
        bool hasX = BridgeJson.TryGetDouble(root, "x", out double x);
        bool hasZ = BridgeJson.TryGetDouble(root, "z", out double z);
        bool hasYaw = BridgeJson.TryGetDouble(root, "yaw", out double yawDegrees);
        bool hasPitch = BridgeJson.TryGetDouble(root, "pitch", out double pitchDegrees);
        bool hasDoy = BridgeJson.TryGetDouble(root, "doy", out double doy);
        bool hasHour = BridgeJson.TryGetDouble(root, "hour", out double hour);
        bool hasHideAvatar = BridgeJson.TryGetBool(root, "hide_avatar", out bool hideAvatar);
        bool hasHideHud = BridgeJson.TryGetBool(root, "hide_hud", out bool hideHud);
        bool rebuildAll = BridgeJson.TryGetBool(root, "rebuild_all", out bool ra) && ra;
        string weatherName = BridgeJson.GetString(root, "weather", "");

        if (hasHideAvatar || hasHideHud)
            _main.BridgeSetVisibility(hasHideAvatar, hideAvatar, hasHideHud, hideHud);
        _main.BridgeTeleport(hasX, x, hasZ, z, hasYaw, (float)yawDegrees, hasPitch, (float)pitchDegrees, rebuildAll);
        if (!string.IsNullOrWhiteSpace(weatherName))
            _main.BridgeSetWeather(weatherName);
        if (hasDoy)
            _main.BridgeSetDayOfYear(doy, hasHour, hour);
        else if (hasHour)
            _main.BridgeSetHour(hour);

        sw.Stop();
        SendJson(client, 200, new
        {
            ok = true,
            elapsed_ms = sw.ElapsedMilliseconds,
            status = _main.BridgeGetStatus(_stagedProps.Count),
        });
    }

    private void HandleLightning(TcpClient client, JsonElement root)
    {
        if (_main.BridgeIsSnowBench)
        {
            SendJson(client, 400, new { ok = false, error = "POST /lightning is not available in --snow-bench mode." });
            return;
        }
        bool hasX = BridgeJson.TryGetDouble(root, "x", out double x);
        bool hasZ = BridgeJson.TryGetDouble(root, "z", out double z);
        bool hasPeakKa = BridgeJson.TryGetDouble(root, "peak_ka", out double peakCurrentKiloAmps);
        float holdSeconds = BridgeJson.TryGetDouble(root, "hold_sec", out double hs) ? (float)Math.Clamp(hs, 0.0, 5.0) : 0.0f;
        object result = _main.BridgeTriggerLightning(hasX, x, hasZ, z, hasPeakKa, peakCurrentKiloAmps, holdSeconds);
        SendJson(client, 200, result);
    }

    private void HandleScreenshot(TcpClient client, JsonElement root)
    {
        if (_pendingShots.Count >= MaxPendingShots)
        {
            SendJson(client, 429, new { ok = false, error = "Too many pending screenshots." });
            return;
        }
        string outPath = BridgeJson.GetString(root, "path", "");
        if (string.IsNullOrWhiteSpace(outPath))
        {
            SendJson(client, 400, new { ok = false, error = "Missing 'path' in screenshot request." });
            return;
        }
        if (!TryValidateSandboxedPath(outPath, out string safeOutPath, out string pathErr, ScreenshotExtensions))
        {
            SendJson(client, 403, new { ok = false, error = pathErr });
            return;
        }
        int frames = Math.Clamp(BridgeJson.GetInt(root, "frames", 12), 1, 240);
        string? dir = Path.GetDirectoryName(safeOutPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var shot = new PendingShot
        {
            Client = client,
            OutputPath = safeOutPath,
            RemainingFrames = frames,
        };
        shot.Timer.Start();
        _pendingShots.Add(shot);
    }

    private async void CaptureShotNowAsync(PendingShot shot)
    {
        try
        {
            string err = await _main.BridgeCaptureShotAsync(shot.OutputPath);
            if (_disposed)
            {
                CloseClientQuietly(shot.Client);
                return;
            }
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
            if (_disposed)
            {
                CloseClientQuietly(shot.Client);
                return;
            }
            try { SendJson(shot.Client, 500, new { ok = false, error = ex.Message }); } catch { }
        }
        finally
        {
            Interlocked.Decrement(ref _captureInFlight);
        }
    }

    private void HandleMouseLock(TcpClient client, JsonElement root)
    {
        bool locked = BridgeJson.TryGetBool(root, "locked", out bool l) && l;
        _main.BridgeSetMouseLocked(locked);
        // Preserves 'env' payload contract used by pause-menu slider automation.
        SendJson(client, 200, new { ok = true, env = _main.BridgeGetEnvSliders() });
    }

    private void HandleMouseDrag(TcpClient client, JsonElement root)
    {
        if (_pendingDrags.Count >= MaxPendingDrags)
        {
            SendJson(client, 429, new { ok = false, error = "Too many pending mouse drags." });
            return;
        }
        float x0 = BridgeJson.TryGetFloat(root, "x0", out float dx0) ? dx0 : 0.0f;
        float y0 = BridgeJson.TryGetFloat(root, "y0", out float dy0) ? dy0 : 0.0f;
        float x1 = BridgeJson.TryGetFloat(root, "x1", out float dx1) ? dx1 : x0;
        float y1 = BridgeJson.TryGetFloat(root, "y1", out float dy1) ? dy1 : y0;
        int steps = Math.Clamp(BridgeJson.GetInt(root, "steps", 10), 1, 60);
        if (BridgeJson.TryGetBool(root, "unlock_mouse", out bool unlock) && unlock)
            _main.BridgeSetMouseLocked(false);

        var drag = new PendingMouseDrag
        {
            Client = client,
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
        // Preserves 'env' payload contract used by pause-menu slider automation.
        SendJson(drag.Client, 200, new
        {
            ok = true,
            elapsed_ms = drag.Timer.ElapsedMilliseconds,
            max_frame_ms = drag.MaxFrameMs,
            env = _main.BridgeGetEnvSliders(),
        });
        return true;
    }
}
