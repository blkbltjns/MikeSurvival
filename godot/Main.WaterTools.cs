#nullable enable
using System;
using System.Globalization;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class Main
{
    private enum DynamicWaterTool
    {
        Off = 0,
        DropLog = 1,
        DropBoulder = 2,
        DigBed = 3,
        RaiseBerm = 4,
        RemoveObstacle = 5,
    }

    private void UpdateWaterToolBadge()
    {
        bool show = _waterTool != DynamicWaterTool.Off || _dynamicWaterRenderer.DebugOverlayVisible;
        if (!show)
        {
            _waterToolBadge.Update(false, "");
            return;
        }

        string toolName = FormatWaterToolName(_waterTool);
        int gapPct = (int)Math.Round(_waterLogUnderGapFrac * 100.0);
        string debugTag = _dynamicWaterRenderer.DebugOverlayVisible
            ? string.Create(CultureInfo.InvariantCulture,
                $" · Debug {_dynamicWaterRenderer.WetBlockCount}/{_dynamicWaterRenderer.ActiveBlockCount} wet blocks · {_turbulenceParticles.ActiveParticleCount} particles")
            : "";
        string text = string.Create(CultureInfo.InvariantCulture,
            $"Water [F5]: {toolName} · Log {_waterLogAngleDeg:0}° [F6] · Gap {gapPct}% [F7] · Overlay [F8]{debugTag}");
        _waterToolBadge.Update(true, text, new Color(0.92f, 0.95f, 0.98f));
    }

    private static string FormatWaterToolName(DynamicWaterTool tool) => tool switch
    {
        DynamicWaterTool.DropLog => "Drop Log",
        DynamicWaterTool.DropBoulder => "Drop Boulder",
        DynamicWaterTool.DigBed => "Dig Bed",
        DynamicWaterTool.RaiseBerm => "Raise Berm",
        DynamicWaterTool.RemoveObstacle => "Remove Obstacle",
        _ => "Off",
    };

    private bool WaterToolAvailable(double worldXMeters, double worldZMeters)
    {
        if (!_watershedReadyForRouting || _seasonJumpTask != null ||
            !ReferenceEquals(_acceptedRoutingPage, _requestedRoutingPage))
            return false;
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        if (RoutingPage.At(px, pz) != _requestedRoutingPage)
            return false;
        return _world.Terrain.TrySampleUnified2mSurfaceWater(
            Meter.Create(worldXMeters), Meter.Create(worldZMeters), out _, out _, out _, out _);
    }

    private void ApplyWaterToolAtScreenPos(Vector2 screenPos, bool singleClick)
    {
        if (!TryRaycastGroundOrWater(screenPos, out double worldXMeters, out double worldZMeters))
        {
            if (singleClick)
                ShowNotice("no terrain or water target in range");
            return;
        }

        if (!WaterToolAvailable(worldXMeters, worldZMeters))
        {
            if (singleClick)
                ShowNotice("water editing waiting for local terrain");
            return;
        }

        try
        {
            ApplyWaterTool(worldXMeters, worldZMeters, singleClick);
        }
        catch (WaterInputUnavailableException)
        {
            if (singleClick)
                ShowNotice("can't edit water across a watershed boundary");
        }
    }

    private void ApplyWaterTool(double worldXMeters, double worldZMeters, bool singleClick)
    {
        const double halfLenMeters = 1.45;
        const double logRadiusMeters = 0.24;
        const double brushRadiusMeters = 1.25;
        DynamicWaterField dyn = _world.Terrain.DynamicWater;
        switch (_waterTool)
        {
            case DynamicWaterTool.DropLog when singleClick:
            {
                double rad = Mathf.DegToRad(_waterLogAngleDeg);
                double dx = Math.Cos(rad) * halfLenMeters;
                double dz = Math.Sin(rad) * halfLenMeters;
                dyn.AddPlayerLog(
                    Meter.Create(worldXMeters - dx),
                    Meter.Create(worldZMeters - dz),
                    Meter.Create(worldXMeters + dx),
                    Meter.Create(worldZMeters + dz),
                    Meter.Create(logRadiusMeters),
                    Fraction.Of(_waterLogUnderGapFrac));
                int gapPct = (int)Math.Round(_waterLogUnderGapFrac * 100.0);
                ShowNotice(string.Create(CultureInfo.InvariantCulture,
                    $"placed log ({_waterLogAngleDeg:0}°, gap {gapPct}%)"));
                break;
            }
            case DynamicWaterTool.DropBoulder when singleClick:
                dyn.AddBoulder(Meter.Create(worldXMeters), Meter.Create(worldZMeters));
                ShowNotice("placed river boulder");
                break;
            case DynamicWaterTool.DigBed:
                dyn.ModifyBed(
                    Meter.Create(worldXMeters),
                    Meter.Create(worldZMeters),
                    Meter.Create(brushRadiusMeters),
                    Meter.Create(singleClick ? -0.22 : -0.10));
                break;
            case DynamicWaterTool.RaiseBerm:
                dyn.ModifyBed(
                    Meter.Create(worldXMeters),
                    Meter.Create(worldZMeters),
                    Meter.Create(brushRadiusMeters),
                    Meter.Create(singleClick ? 0.22 : 0.10));
                break;
            case DynamicWaterTool.RemoveObstacle when singleClick:
                bool removed = dyn.RemoveNearestPlayerObstacle(Meter.Create(worldXMeters), Meter.Create(worldZMeters));
                ShowNotice(removed ? "removed player obstacle" : "no player obstacle within 8 ft");
                break;
        }
    }

    private bool TryRaycastGroundOrWater(Vector2 screenPos, out double worldXMeters, out double worldZMeters)
    {
        Vector3 rayOrigin = _camera.ProjectRayOrigin(screenPos);
        Vector3 rayDir = _camera.ProjectRayNormal(screenPos);
        double originX = _streamer.OriginXMeters;
        double originZ = _streamer.OriginZMeters;

        const float maxDistMeters = 85.0f;
        const float stepMeters = 0.25f;
        Vector3 prev = rayOrigin;
        for (float t = 0.5f; t <= maxDistMeters; t += stepMeters)
        {
            Vector3 p = rayOrigin + rayDir * t;
            Meter xm = Meter.Create(p.X + originX);
            Meter zm = Meter.Create(p.Z + originZ);
            // Non-solving terrain + watershed water query keeps interactive raycasts free of terrain-solve stalls.
            _world.Terrain.SampleAvailableBedAndWatershedWater(xm, zm, out Meter bedElevMeters, out WaterSample staticWs);
            double targetY = bedElevMeters.Meters().ToDisplayDouble();
            if (staticWs.IsSubmerged)
                targetY = Math.Max(targetY, staticWs.WaterSurfaceMeters.Meters().ToDisplayDouble());
            if (_world.Terrain.DynamicWater.TrySampleWater(xm, zm, out WaterSample dynWs) && dynWs.IsSubmerged)
                targetY = Math.Max(targetY, dynWs.WaterSurfaceMeters.Meters().ToDisplayDouble());

            if (p.Y <= targetY)
            {
                Vector3 hit = (prev + p) * 0.5f;
                worldXMeters = hit.X + originX;
                worldZMeters = hit.Z + originZ;
                return true;
            }
            prev = p;
        }

        worldXMeters = 0.0;
        worldZMeters = 0.0;
        return false;
    }

    private void TickHeldWaterBrush(double deltaSeconds, bool isShowcase, bool noteBlocking, bool mapOpen)
    {
        if (isShowcase || _paused || noteBlocking || mapOpen || _pauseMenuOpen || !_waterBrushHeld
            || _localTerrainWait.IsRunning || _localTerrainError != null
            || (_waterTool != DynamicWaterTool.DigBed && _waterTool != DynamicWaterTool.RaiseBerm))
        {
            return;
        }

        _waterBrushCooldownSeconds -= deltaSeconds;
        if (_waterBrushCooldownSeconds > 0.0)
            return;

        _waterBrushCooldownSeconds = 0.065;
        Vector2 viewSize = GetViewport().GetVisibleRect().Size;
        float sceneRightEdge = viewSize.X - _hud.ActivePanelWidthPx;
        Vector2 aimPos = _mouseLook.IsLocked
            ? new Vector2(sceneRightEdge * 0.5f, viewSize.Y * 0.5f)
            : GetViewport().GetMousePosition();
        ApplyWaterToolAtScreenPos(aimPos, singleClick: false);
    }
}
