#nullable enable
using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.Model;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

public partial class Main
{
    private void TryStartLiveBridge()
    {
        if (!_args.TryGetValue("--live-bridge", out string? bridgeVal))
            return;

        int port;
        if (bridgeVal == null)
        {
            port = 19876;
        }
        else if (!int.TryParse(bridgeVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out port)
            || port is <= 1024 or > 65535)
        {
            throw new ArgumentException($"--live-bridge port '{bridgeVal}' must be an integer in 1025..65535.");
        }

        TryGetArgValue("--profile-cache-dir", out string profileCacheDir);
        _liveBridge = new LiveDevBridge(
            this,
            port,
            authToken: _liveBridgeToken,
            profileCacheDir: profileCacheDir.Length > 0 ? profileCacheDir : null,
            extraAllowDirs: _liveBridgeAllowDirs);
    }

    internal WildernessAssets BridgeAssets => _isSnowBench && _snowBench != null ? _snowBench.Assets : _streamer.Assets;
    internal TerrainStreamer3D.PlacementTuning BridgeGetTuning() => _streamer.Tuning;
    internal Vector3 BridgeLookForward() => _isSnowBench && _snowBench != null ? _snowBench.LookForward() : LookForward3D();
    internal Vector3 BridgeWorldToLocal(double wx, double wy, double wz) => _isSnowBench ? new Vector3((float)wx, (float)wy, (float)wz) : _streamer.WorldToLocal(wx, wy, wz);
    internal bool BridgeIsSnowBench => _isSnowBench;
    internal SnowBenchMode? BridgeSnowBench => _snowBench;
    internal bool BridgeSeasonJumpBusy => _seasonJumpTask != null;

    internal void BridgeGetOriginXZ(out double ox, out double oz)
    {
        if (_isSnowBench || _streamer == null)
        {
            ox = 0.0;
            oz = 0.0;
            return;
        }
        ox = _streamer.OriginXMeters;
        oz = _streamer.OriginZMeters;
    }

    internal float BridgeSampleTerrainYMeters(double wx, double wz)
        => _isSnowBench && _snowBench != null
            ? (float)_snowBench.SampleSurfaceYMeters(wx, wz)
            : (float)SampleTerrainElevationNonSolvingMeters(wx, wz);

    internal void BridgeGetPlayerWorldXZ(out double wx, out double wz)
    {
        if (_isSnowBench && _snowBench != null)
        {
            wx = _snowBench.CameraXMeters;
            wz = _snowBench.CameraZMeters;
            return;
        }
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        wx = px.Meters().ToDisplayDouble();
        wz = pz.Meters().ToDisplayDouble();
    }

    internal object BridgeGetStatus(int stagedPropCount)
    {
        if (_isSnowBench && _snowBench != null)
        {
            return new
            {
                ok = true,
                mode = "snow_bench",
                x = _snowBench.CameraXMeters,
                z = _snowBench.CameraZMeters,
                elevation_m = _snowBench.SampleSurfaceYMeters(_snowBench.CameraXMeters, _snowBench.CameraZMeters),
                surface = "snow",
                yaw_deg = _snowBench.YawDeg,
                pitch_deg = _snowBench.PitchDeg,
                hour = _snowBench.SunHour,
                fps = Engine.GetFramesPerSecond(),
                staged_props = stagedPropCount,
                snow_clods_visible = _snowBench.Clods3D.VisibleClodCount,
                shader_targets = new[] { "terrain", "snow_deform", "snow_clods" },
            };
        }

        WorldReadout r = Readout();
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        DynamicWaterField dynamicWater = _world.Terrain.DynamicWater;
        LunarState bridgeLunar = _world.Weather.CurrentLunarState;
        double mx = bridgeLunar.MoonDirXFrac.ToDisplayDouble();
        double my = bridgeLunar.MoonDirYFrac.ToDisplayDouble();
        double mz = bridgeLunar.MoonDirZFrac.ToDisplayDouble();
        var stormCellBuffer = new ConvectiveCloudCellInfo[6];
        int stormCellCount = _world.Weather.FillActiveConvectiveCells(
            px, pz, WorldTimeSeconds.Seconds(_world.Weather.SimTimeSeconds.Seconds()), stormCellBuffer);
        var stormCellList = new object[stormCellCount];
        double curWx = px.Meters().ToDisplayDouble();
        double curWz = pz.Meters().ToDisplayDouble();
        for (int ci = 0; ci < stormCellCount; ci++)
        {
            double cx = stormCellBuffer[ci].CenterXMeters.Meters().ToDisplayDouble();
            double cz = stormCellBuffer[ci].CenterZMeters.Meters().ToDisplayDouble();
            double cdx = cx - curWx;
            double cdz = cz - curWz;
            stormCellList[ci] = new
            {
                center_x = Math.Round(cx, 1),
                center_z = Math.Round(cz, 1),
                dist_m = Math.Round(Math.Sqrt(cdx * cdx + cdz * cdz), 1),
                yaw_deg = Math.Round(Math.Atan2(-cdx, -cdz) * (180.0 / Math.PI), 1),
                core_r_m = Math.Round(stormCellBuffer[ci].CoreRadiusMeters.Meters().ToDisplayDouble(), 1),
                stage = stormCellBuffer[ci].Stage.ToString(),
                peak_mm_h = Math.Round(stormCellBuffer[ci].PeakPrecipMmPerHour.MmPerHour().ToDisplayDouble(), 1),
            };
        }

        ILiveWaterView? liveWater = _gpuWatershed?.LiveWater;
        var liveWork = _gpuWatershed?.LiveWork ?? default;
        WaterSample station = dynamicWater.SampleNaturalPointWater(px, pz, liveWater);
        object ReadWetSection()
        {
            if (!dynamicWater.SampleWettedCrossSection(px, pz, out WettedCrossSectionSample sec, liveWater) || !sec.Available)
                return new { available = false };
            return new
            {
                available = sec.Available,
                truncated = sec.Truncated,
                width_m = sec.WidthMeters.Meters().ToDisplayDouble(),
                area_m2 = sec.AreaM2.SquareMeters().ToDisplayDouble(),
                mean_depth_m = sec.MeanDepthMeters.Meters().ToDisplayDouble(),
                peak_depth_m = sec.PeakDepthMeters.Meters().ToDisplayDouble(),
                mean_speed_mps = sec.MeanSpeedMps.Mps().ToDisplayDouble(),
                flux_m3s = sec.FluxM3PerSec.CubicMetersPerSec().ToDisplayDouble(),
                u = sec.FlowDirXFrac.ToDisplayDouble(),
                v = sec.FlowDirZFrac.ToDisplayDouble(),
            };
        }

        // ViewportTexture dimensions include canvas stretch. Inspect the GPU allocation directly.
        RenderingDevice? device = RenderingServer.GetRenderingDevice();
        Rid target = device != null
            ? RenderingServer.TextureGetRdTexture(GetViewport().GetTexture().GetRid())
            : default;
        using RDTextureFormat? format = device != null && target.IsValid ? device.TextureGetFormat(target) : null;

        return new
        {
            ok = true,
            x = curWx,
            z = curWz,
            elevation_m = r.ElevationMeters,
            elevation_asl_m = r.ElevationAslMeters,
            surface = r.SurfaceName,
            grade_pct = r.ActualGradePct,
            camera_y_m = _camera.GlobalPosition.Y,
            fog_density_per_m = _worldEnv.Environment.FogDensity,
            spindrift_extinction_per_m = _world.CurrentPrecipitation.BlowingExtinctionPerMeter.PerMeter().ToDisplayDouble(),
            ground_grade_pct = _world.Terrain.SteepnessPctAt(px, pz).Percent().ToDisplayDouble(),
            yaw_deg = Mathf.RadToDeg(_yawRad),
            pitch_deg = Mathf.RadToDeg(_pitchRad),
            doy = _world.Weather.DayOfYear.ToDisplayDouble(),
            hour = _world.HourOfDay.Hours().ToDisplayDouble(),
            weather_regime = _world.Weather.CurrentRegime.ToString(),
            precipitation_mm_h = _world.CurrentPrecipitation.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble(),
            snow_fraction = _world.CurrentPrecipitation.SnowFrac.ToDisplayDouble(),
            cloud_cover = Math.Round(_world.Weather.CloudCoverFrac.ToDisplayDouble(), 3),
            chinook_weight = Math.Round(_world.Weather.CurrentChinookWeightFrac.ToDisplayDouble(), 3),
            sun_elev_deg = Math.Round(Math.Asin(Math.Clamp(_world.Weather.SunDirY.ToDisplayDouble(), -1.0, 1.0)) * (180.0 / Math.PI), 2),
            moon_elev_deg = Math.Round(Math.Asin(Math.Clamp(my, -1.0, 1.0)) * (180.0 / Math.PI), 2),
            moon_yaw_deg = Math.Round(Math.Atan2(-mx, -mz) * (180.0 / Math.PI), 2),
            moon_illum = Math.Round(bridgeLunar.IlluminationFrac.ToDisplayDouble(), 3),
            moon_flux = Math.Round(bridgeLunar.RelativeMoonlightFluxFrac.ToDisplayDouble(), 3),
            conv_cells = stormCellList,
            fps = Engine.GetFramesPerSecond(),
            frames_drawn = Engine.GetFramesDrawn(),
            window_mode = GetWindow().Mode.ToString(),
            window_width_px = GetWindow().Size.X,
            window_height_px = GetWindow().Size.Y,
            viewport_width_px = format?.Width,
            viewport_height_px = format?.Height,
            scale_3d = GetViewport().Scaling3DScale,
            taa = GetViewport().UseTaa,
            loaded_cells = _streamer.LoadedCellCount,
            assets_load_ms = Math.Round(_streamer.Assets.LastLoadMs, 1),
            assets_baked = _streamer.Assets.LoadedFromPlayAssets,
            staged_props = stagedPropCount,
            avatar_visible = _survivor.Visible,
            hud_visible = _hud.Visible,
            water_present = station.IsSubmerged,
            water_section = ReadWetSection(),
            ice_thickness_m = _gpuWatershed?.SampleSurfaceIceMeters(px, pz).Meters().ToDisplayDouble(),
            water_live_updates = _gpuWatershed?.LiveWaterUpdates ?? 0,
            water_live_step = liveWork.Step,
            water_active_parents = liveWork.ActiveParents,
            water_basin_parents = liveWork.BasinParents,
            water_display_revision = _installedWaterRevision,
            water_depth_m = station.WaterDepthMeters.Meters().ToDisplayDouble(),
            water_discharge_m3s = station.DischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble(),
            local_terrain_loading = _localTerrainWait.IsRunning,
            local_terrain_uncommitted_sec = _remainingGameplayTime.Seconds().ToDisplayDouble(),
            local_terrain_wait_ms = _localTerrainWait.ElapsedMilliseconds,
            local_terrain_error = _localTerrainError,
            local_terrain_page = _world.PendingWeatherPage?.ToString(),
            watershed_gpu_time = _watershedBudget.Time,
            watershed_gpu_memory = _watershedBudget.Memory,
            forest_preparation_bytes = _world.Terrain.ForestBaselineBytes,
            forest_preparation_failure = _world.Terrain.ForestPreparationFailure?.Message,
            terrain_solve_job_id = _world.Terrain.StageBCoverage.CurrentTerrainJob.Value,
            terrain_solve_started = _world.Terrain.StageBCoverage.TerrainSolvesStarted,
            terrain_solve_completed = _world.Terrain.StageBCoverage.TerrainSolvesCompleted,
            terrain_solve_outstanding = _world.Terrain.StageBCoverage.OutstandingNeighborhoodBasins,
            basin_unsurveyed = _world.Terrain.StageBCoverage.UndiscoveredSectorCount,
            basin_ready_sectors = _world.Terrain.StageBCoverage.PreparedSectorCount,
            terrain_solve_preemptions = _world.Terrain.StageBCoverage.InterruptedBackgroundSolves,
            terrain_solve_device_blocked = _world.Terrain.StageBCoverage.DeviceBlockedBasins,
            terrain_solve_deferrals = _world.Terrain.StageBCoverage.DeferredBackgroundSolves,
            basin_solved_count = _world.Terrain.StageBCoverage.CachedSubBasinCount,
            terrain_solve_bg_running = _world.Terrain.StageBCoverage.IsBackgroundWorkerRunning,
            gpu_resident_basins = _gpuWatershed?.ResidentSubBasinCount ?? 0,
            gpu_resident_vram_mb = _gpuWatershed != null ? Math.Round(_gpuWatershed.AllocatedVramBytes / (1024.0 * 1024.0), 1) : 0.0,
            perf = _perfTracker.SerializeForStatus(),
            dyn_water = new
            {
                active_blocks = _dynamicWaterRenderer.ActiveBlockCount,
                wet_blocks = _dynamicWaterRenderer.WetBlockCount,
                rebuilt_blocks = _dynamicWaterRenderer.RebuiltBlocksLastFrame,
                active_particles = _turbulenceParticles.ActiveParticleCount,
                emitter_count = _turbulenceParticles.LastEmitterCount,
                dirty_bed_cells = _lastDirtyBedCellCount,
                bed_revision = dynamicWater.BedRevision,
                surface_revision = dynamicWater.SurfaceStateRevision,
                water_stage_revision = _world.Terrain.WaterStageRevision,
                cell_feature_revision = _world.Terrain.CellFeatureRevision,
            },
            shader_targets = WildernessAssets.ShaderTargetNames,
            asset_slots = WildernessAssets.AssetSlotNames,
        };
    }

    internal void BridgeSetVisibility(bool hasHideAvatar, bool hideAvatar, bool hasHideHud, bool hideHud)
    {
        if (_isSnowBench) return;
        if (hasHideAvatar) _survivor.Visible = !hideAvatar;
        if (hasHideHud)
        {
            _hud.Visible = !hideHud;
            if (hideHud && _pauseMenuOpen && _seasonJumpTask == null)
                ClosePauseMenu(lockMouse: false);
            UpdateEnvControlPanelVisibility();
        }
    }

    internal void BridgeSetWeather(string weatherName)
    {
        if (_seasonJumpTask != null || _isSnowBench || string.IsNullOrWhiteSpace(weatherName)) return;
        if (!RockiesWeatherModel.TryParseWeatherOverride(weatherName, out RockiesWeatherOverride weatherOv))
            weatherOv = RockiesWeatherOverride.Auto;
        _world.SetWeatherOverride(weatherOv);
        ResetLightningVisualAndAudioState();
        UpdateWorldEnvironment(forceSync: true);
        UpdateAtmosphere(Readout(), 0.0, forceSyncLut: true);
        SyncEnvSlidersFromState();
    }

    internal void BridgeSetDayOfYear(double dayOfYear, bool hasHour, double targetHour)
    {
        if (_seasonJumpTask != null) return;
        if (_isSnowBench && _snowBench != null)
        {
            if (hasHour)
                _snowBench.SetHour(targetHour);
            return;
        }
        float clampedDoy = (float)Math.Clamp(dayOfYear, 1.0, 365.0);
        float hour = hasHour ? (float)Math.Clamp(targetHour, 0.0, 23.99) : (float)_world.Weather.HourOfDay.Hours().ToDisplayDouble();
        JumpToDayAndHour(clampedDoy, hour);
    }

    internal void BridgeSetMouseLocked(bool locked)
    {
        _mouseLook.SetLocked(locked);
        if (!locked)
        {
            _mouseLook.CancelDrag();
            _waterBrushHeld = false;
        }
    }

    internal object BridgeGetEnvSliders()
    {
        var (month, time, weather, realTrees) = _pauseMenu.GetBridgeSliderRects();
        return new
        {
            panel_visible = _pauseMenu.IsPanelVisible,
            mouse_locked = _mouseLook.IsLocked,
            drag_looking = _mouseLook.IsDragLooking,
            paused = _paused || _pauseMenuOpen,
            any_dragging = _pauseMenu.IsAnyEnvSliderDragging(),
            season_jump_busy = _seasonJumpTask != null,
            last_month_jump_ms = _lastMonthJumpMs,
            doy = _world != null ? (float)_world.Weather.DayOfYear.ToDisplayDouble() : 0f,
            hour = _world != null ? _world.Weather.HourOfDay.Hours().ToDisplayDouble() : 0.0,
            weather_override = _world != null ? _world.Weather.Override.ToString() : "",
            month,
            time,
            weather,
            real_trees = realTrees,
        };
    }

    internal void BridgeSetHour(double targetHour)
    {
        if (_seasonJumpTask != null) return;
        if (_isSnowBench && _snowBench != null)
        {
            _snowBench.SetHour(targetHour);
            return;
        }
        AdvanceToHourOfDay(targetHour);
        UpdateWorldEnvironment(forceSync: true);
        UpdateAtmosphere(Readout(), 0.0, forceSyncLut: true);
        SyncEnvSlidersFromState();
    }

    internal object BridgeTriggerLightning(
        bool hasX, double x, bool hasZ, double z,
        bool hasPeakKa, double peakCurrentKiloAmps, float holdSeconds)
    {
        if (_isSnowBench)
            return new { ok = false, error = "Lightning trigger unavailable in snow_bench mode." };

        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        double targetX = hasX ? x : px.Meters().ToDisplayDouble() + LookForward3D().X * 28.0;
        double targetZ = hasZ ? z : pz.Meters().ToDisplayDouble() + LookForward3D().Z * 28.0;

        WorldTimeSeconds nowTime = WorldTimeSeconds.Seconds(_world.Weather.SimTimeSeconds.Seconds());
        CurrentKiloAmps? peakOverride = hasPeakKa
            ? CurrentKiloAmps.KiloAmps(Math.Clamp(peakCurrentKiloAmps, 8.0, 180.0))
            : null;

        EcoLightningStrikeEvent ev = _world.Terrain.TriggerLightningStrikeNear(
            Meter.Create(targetX),
            Meter.Create(targetZ),
            nowTime,
            preferredRadiusMeters: Meter.Create(22.0),
            minPreferredHeightMeters: Meter.Create(5.0),
            peakCurrentOverrideKiloAmps: peakOverride);

        var (distM, delaySec, gainFrac, refreshed) = HandleLightningStrikeEvent(ev, holdSeconds);
        UpdateAtmosphere(Readout(), 0.0);

        return new
        {
            ok = true,
            strike_id = ev.StrikeId,
            sub_x = ev.SubX,
            sub_z = ev.SubZ,
            strike_x = ev.WorldXMeters.Meters().ToDisplayDouble(),
            strike_z = ev.WorldZMeters.Meters().ToDisplayDouble(),
            strike_height_m = ev.StrikeHeightMeters.Meters().ToDisplayDouble(),
            hit_tree_id = ev.HitTreeStableId,
            felled_tree = ev.FelledTree,
            scarred_snag = ev.ScarredSnag,
            peak_current_ka = ev.PeakCurrentKiloAmps.KiloAmps().ToDisplayDouble(),
            flash_intensity = ev.FlashIntensityFrac.ToDisplayDouble(),
            distance_m = distM,
            thunder_delay_s = delaySec,
            acoustic_gain = gainFrac,
            cell_refreshed = refreshed,
            active_bolts = _lightningVisuals != null ? _lightningVisuals.ActiveBoltCount : 0,
        };
    }

    internal void BridgeTeleport(
        bool hasX, double x, bool hasZ, double z,
        bool hasYaw, float yawDegrees, bool hasPitch, float pitchDegrees, bool rebuildAll)
    {
        if (_seasonJumpTask != null)
            return;
        if (_isSnowBench && _snowBench != null)
        {
            _snowBench.Teleport(hasX, x, hasZ, z, hasYaw, yawDegrees, hasPitch, pitchDegrees);
            return;
        }

        double prevX = _world.StepPositionXMeters.Meters().ToDisplayDouble();
        double prevZ = _world.StepPositionZMeters.Meters().ToDisplayDouble();
        if (hasX || hasZ)
        {
            _world.TeleportTo(
                hasX ? Meter.Create(x) : (Meter?)null,
                hasZ ? Meter.Create(z) : (Meter?)null);
        }
        double nextX = _world.StepPositionXMeters.Meters().ToDisplayDouble();
        double nextZ = _world.StepPositionZMeters.Meters().ToDisplayDouble();
        double jumpDistMeters = Math.Sqrt((nextX - prevX) * (nextX - prevX) + (nextZ - prevZ) * (nextZ - prevZ));
        if (hasX || hasZ)
        {
            _world.Terrain.EnsureStageBActiveSubBasinAround(
                _world.StepPositionXMeters, _world.StepPositionZMeters,
                waitForEcohydrologyIdle: false);
            if (!SkipWatershed)
            {
                _world.Terrain.EnqueueStageBNeighborhoodAround(
                    _world.StepPositionXMeters, _world.StepPositionZMeters);
            }
        }
        if (hasYaw)
        {
            _yawRad = Mathf.DegToRad(yawDegrees);
            _world.SetHeading(AngleRad.Radians(_yawRad));
        }
        if (hasPitch)
            _pitchRad = Mathf.Clamp(Mathf.DegToRad(pitchDegrees), Mathf.DegToRad(CameraMinPitchDeg), Mathf.DegToRad(CameraMaxPitchDeg));

        if (rebuildAll || jumpDistMeters > 500.0)
            _streamer.RebuildLoadedCells(_world, LookForward3D(), _timeScale, radiusCells: 0, includeFar: true);
        else
            _streamer.UpdateStreaming(_world, LookForward3D(), _timeScale, immediateBootstrap: true);
        UpdateWorldEnvironment(forceSync: true);
        WorldReadout r = Readout();
        PlaceSurvivorAndCamera(0f, 0.0, moving: false);
        UpdateAtmosphere(r, 0.0, forceSyncLut: true);
        UpdateHud(r, _paused, 0.0);
    }

    internal SnowTrackVisualTuning BridgeGetSnowTrackTuning()
        => _isSnowBench && _snowBench != null ? _snowBench.Tracks3D.Tuning : _snowTracks3D.Tuning;

    internal void BridgeRefreshSnowTracks()
    {
        if (_isSnowBench && _snowBench != null)
        {
            _snowBench.RefreshTracksNow();
            return;
        }
        if (_snowTracks3D == null || _streamer == null || _world == null || _streamer.Assets?.TerrainMaterial is not ShaderMaterial terrainMat)
            return;

        _snowTracks3D.ForceRebuildAll();
        if (_snowTracks3D.Tuning.SnowFreshness >= 0.0f)
        {
            terrainMat.SetShaderParameter(
                "u_snow_freshness",
                Math.Clamp(_snowTracks3D.Tuning.SnowFreshness, 0.0f, 1.0f));
        }

        (Meter trackPx, Meter trackPz) = _world.ProjectedPositionMeters;
        _sampleTerrainElevationDelegate ??= SampleTerrainElevationNonSolvingMeters;
        _snowTracks3D.Update(
            _world.SnowTracks,
            trackPx.Meters().ToDisplayDouble(),
            trackPz.Meters().ToDisplayDouble(),
            _streamer.OriginXMeters,
            _streamer.OriginZMeters,
            terrainMat,
            _sampleTerrainElevationDelegate);
        if (_snowDeformMesh3D != null)
        {
            _snowDeformMesh3D.ForceRebuild();
            _snowDeformMesh3D.Update(
                trackPx.Meters().ToDisplayDouble(),
                trackPz.Meters().ToDisplayDouble(),
                _streamer.OriginXMeters,
                _streamer.OriginZMeters,
                _snowTracks3D,
                terrainMat,
                _sampleSnowDeformSurfaceDelegate ??= SampleSnowDeformBaseSurfaceFast, _streamer, _clipmapUploader.UploadRevision);
        }
        if (_snowClods3D != null)
        {
            _snowClods3D.ForceRebuild();
            float refreshFreshness = _snowTracks3D.Tuning.SnowFreshness >= 0.0f
                ? Math.Clamp(_snowTracks3D.Tuning.SnowFreshness, 0.0f, 1.0f)
                : 0.85f;
            _snowClods3D.Update(
                _world.SnowTracks,
                trackPx.Meters().ToDisplayDouble(),
                trackPz.Meters().ToDisplayDouble(),
                _streamer.OriginXMeters,
                _streamer.OriginZMeters,
                _sampleSnowSurfaceYDelegate ??= SampleSolidSnowSurfaceYMetersFast,
                refreshFreshness,
                _snowTracks3D,
                _sampleSnowCanopyShadeDelegate ??= SampleSnowCanopyShadeFast);
        }
    }

    internal int BridgeRebuildCells(int radiusCells, bool includeFar)
    {
        if (_isSnowBench) return 0;
        return _streamer.RebuildLoadedCells(_world, LookForward3D(), _timeScale, radiusCells, includeFar);
    }

    internal Task<string> BridgeCaptureShotAsync(string path)
        => CaptureViewportToFileAsync(path, jpgQuality: 0.86f);

    internal void BridgeQuit() => QuitSim();

    internal bool BridgeProfileRoutingGap(int seconds)
    {
        if (!_args.ContainsKey("--profile-watershed") || !_watershedReadyForRouting || seconds is < 0 or > 120)
            return false;
        System.Threading.Interlocked.Exchange(ref _profileRoutingResume,
            seconds == 0 ? 0 : Stopwatch.GetTimestamp() + Stopwatch.Frequency * seconds);
        return true;
    }

    internal bool BridgeProfileRender(string omit)
    {
        if (!_args.ContainsKey("--profile-watershed") || _isSnowBench || !_watershedReadyForRouting
            || omit is not ("none" or "trees" or "rocks" or "plants" or "debris" or "ground" or "water" or "props" or "horizon"))
            return false;
        _streamer.ProfileRenderGroup(omit);
        _dynamicWaterRenderer.Visible = omit != "water";
        GD.Print($"[RenderProfile] omit={omit}");
        return true;
    }

    internal bool BridgeProfileMeshLod(float pixels)
    {
        if (!_args.ContainsKey("--profile-watershed") || !float.IsFinite(pixels) || pixels <= 0)
            return false;
        _meshErrorPixels = pixels;
        UpdateMeshLodThreshold();
        return true;
    }
}
