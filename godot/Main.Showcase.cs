#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class Main
{
    private const double ShowcaseGroundSmoothTimeSeconds = 0.35;
    private const double ShowcaseWaterSurfaceThresholdMeters = 0.005;

    internal async Task<string> CaptureViewportToFileAsync(string path, float jpgQuality = 0.86f)
    {
        try
        {
            string fullPath = Path.GetFullPath(path);
            string? dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            if (_quitting || !IsInstanceValid(this))
                return "Shutting down.";

            using Image? shot = GetViewport()?.GetTexture()?.GetImage();
            if (shot == null)
                return "Viewport image was null.";

            Error err = (fullPath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                || fullPath.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase))
                ? shot.SaveJpg(fullPath, jpgQuality)
                : shot.SavePng(fullPath);
            return err == Error.Ok ? "" : $"Image save failed ({err}).";
        }
        catch (Exception ex)
        {
            return $"Capture failed: {ex.Message}";
        }
    }

    private double SampleShowcaseSurfaceYMeters(double worldXMeters, double worldZMeters)
    {
        Meter xm = Meter.Create(worldXMeters);
        Meter zm = Meter.Create(worldZMeters);
        double bareY = _streamer.TrySampleCellBareHeightMeters(worldXMeters, worldZMeters, out float renderedBareY)
            ? renderedBareY
            : SampleTerrainElevationNonSolvingMeters(worldXMeters, worldZMeters);
        float snowMeters = SampleVisualSnowDepthMeters(worldXMeters, worldZMeters, bareY, out _);
        double surfaceY = bareY + snowMeters;
        if (_world.Terrain.TrySampleUnified2mSurfaceWater(xm, zm, out Meter waterDepthMeters, out _, out _, out _))
        {
            double wd = waterDepthMeters.Meters().ToDisplayDouble();
            if (wd > ShowcaseWaterSurfaceThresholdMeters)
                surfaceY = Math.Max(surfaceY, bareY + wd);
        }
        return surfaceY;
    }

    private void PlaceShowcaseCamera(in ShowcasePose pose, double deltaSeconds)
    {
        if (_showcase == null)
            return;

        double surfaceY = SampleShowcaseSurfaceYMeters(pose.XMeters, pose.ZMeters);

        double desiredWorldY;
        if (!_showcase.FollowTerrain && pose.HasResolvedWorldY)
        {
            desiredWorldY = pose.WorldYMeters;
        }
        else
        {
            if (!_hasShowcaseGroundYSmooth || deltaSeconds <= 0.0)
            {
                _showcaseGroundYSmoothMeters = surfaceY;
                _hasShowcaseGroundYSmooth = true;
            }
            else
            {
                double alpha = 1.0 - Math.Exp(-deltaSeconds / ShowcaseGroundSmoothTimeSeconds);
                _showcaseGroundYSmoothMeters += (surfaceY - _showcaseGroundYSmoothMeters) * Math.Clamp(alpha, 0.0, 1.0);
            }
            desiredWorldY = _showcaseGroundYSmoothMeters + pose.AglMeters;
        }

        double minCamY = surfaceY + _showcase.MinClearanceMeters;
        double camWorldY = Math.Max(desiredWorldY, minCamY);

        float relX = (float)(pose.XMeters - _streamer.OriginXMeters);
        float relZ = (float)(pose.ZMeters - _streamer.OriginZMeters);
        _camera.GlobalPosition = new Vector3(relX, (float)camWorldY, relZ);
        _camera.GlobalBasis = Basis.FromEuler(new Vector3(_pitchRad, _yawRad, 0.0f), EulerOrder.Yxz);
        _camera.Fov = (float)pose.FovDegrees;
    }

    private async void CaptureShowcasePreviewAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        _showcaseCaptureInFlight = true;
        try
        {
            string err = await CaptureViewportToFileAsync(path, jpgQuality: 0.90f);
            if (err.Length == 0)
                GD.Print($"[Showcase] Saved preview frame -> {Path.GetFullPath(path)}");
            else
                GD.PrintErr($"[Showcase] Failed to save preview frame '{path}': {err}");
        }
        finally
        {
            _showcaseCaptureInFlight = false;
        }
    }

    private async void SaveShotAndQuit()
    {
        string path = _shotPath;
        _shotPath = "";
        int exitCode = 0;
        try
        {
            string err = await CaptureViewportToFileAsync(path, jpgQuality: 0.86f);
            if (err.Length > 0)
            {
                GD.PrintErr($"[Main] SaveShotAndQuit failed for '{path}': {err}");
                exitCode = 1;
            }
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[Main] SaveShotAndQuit failed: {ex.Message}");
            exitCode = 1;
        }
        finally
        {
            if (!_quitting && IsInstanceValid(this))
                QuitSim(exitCode);
        }
    }
}
