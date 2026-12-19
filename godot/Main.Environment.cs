#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.GpuCompute;
using MikeSurvival.Model;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

public partial class Main
{
    private const int SurfaceIceMapSize = 128;
    private const float SurfaceIceMapSpanMeters = 512.0f;
    private const double SurfaceIceRecenterThresholdMeters = 32.0;
    // [D] Default player spawn on natural ~3,048 m (10,000 ft) ASL subalpine grass slope (4.35° grade, seed 20260412).
    private const double DefaultSpawnXMeters = 5070.0;
    private const double DefaultSpawnZMeters = -4704.0;

    private double? _cliWeatherIntensity;
    private float _currentAspenLeafFrac;
    private float _currentSnowMelt = 0.5f;
    private bool _snowDeformReleased = true;

    private Image? _surfaceIceImage;
    private ImageTexture? _surfaceIceTexture;
    private float[]? _surfaceIceSamples;
    private byte[]? _surfaceIceBytes;
    private double _surfaceIceOriginWorldXMeters;
    private double _surfaceIceOriginWorldZMeters;
    private double _lastSurfaceIceCenterXMeters = double.NaN;
    private double _lastSurfaceIceCenterZMeters = double.NaN;
    private int _lastSurfaceIceSnowRev = int.MinValue;
    private int _lastSurfaceIceWaterRev = int.MinValue;
    private int _lastSurfaceIceLiveUpdates = int.MinValue;
    private double _lastSurfaceIcePushedOriginX = double.NaN;
    private double _lastSurfaceIcePushedOriginZ = double.NaN;
    private bool _surfaceIceHasAnyIce;
    private float _rainWetness;
    private bool _hasRainWetness;
    private int _lastRainWetnessResetRevision = int.MinValue;
    private RockiesWeatherOverride _lastRainWetnessOverride;
    private double _lastRainWetnessSimTimeSeconds = double.NaN;

    private readonly record struct LightingFrameState(
        Vector3 TrueSunDir,
        Vector3 SunDirWorld,
        float SunElevationSin,
        float DayBlend,
        float GlobalSunBeamFrac,
        float SunDirectFrac,
        float DayEnergy,
        float Overcast,
        float StormDarkT,
        float StormFogBlend,
        float EffMoonLight,
        float FlashBoost,
        float ClearDayWeight,
        Palette.Key Look);

    private readonly record struct SkyFogFrameState(
        Color SkyTop,
        Color SkyHorizon,
        Color GroundHorizon,
        Color GroundBottom,
        Color FogLightColor,
        Color ThunderheadTop,
        Color ThunderheadHorizon,
        float WhiteoutSkyT,
        float SkyEnergyMult,
        float ClearAirSigmaPerMeter,
        float FogDensityPerMeter,
        float RainMistT);

    private void BuildWorld()
    {
        var field = new TerrainField();
        _gpuStageB = new GpuStageBCompute(_watershedBudget);
        field.AttachStageBCompute(_gpuStageB);
        GD.Print($"[Main] Attached GpuStageBCompute ({_gpuStageB.DeviceName}, {_gpuStageB.BackendName})");

        double startHour = 7.5;
        if (_showcase?.Script.HourOfDay is double scHour && double.IsFinite(scHour))
            startHour = ((scHour % 24.0) + 24.0) % 24.0;
        else if (TryGetArgDouble("--hour", out double parsedHour))
            startHour = ((parsedHour % 24.0) + 24.0) % 24.0;

        double startDoy = double.NaN;
        if (_showcase?.Script.DayOfYear is double scDoy && double.IsFinite(scDoy))
            startDoy = Math.Clamp(scDoy, 1.0, 365.0);
        else if (TryGetArgDouble("--doy", out double parsedDoy))
            startDoy = Math.Clamp(parsedDoy, 1.0, 365.0);

        if (TryGetArgDouble("--weather-intensity", out double parsedWeatherIntensity))
            _cliWeatherIntensity = Math.Clamp(parsedWeatherIntensity, 0.0, 1.0);

        Meter startX = Meter.Create(DefaultSpawnXMeters);
        Meter startZ = Meter.Create(DefaultSpawnZMeters);
        // TerrainWorld samples the starting surface in its constructor, resolving the starting catchment.
        if (_showcase != null)
        {
            startX = Meter.Create(_showcase.InitialKeyframe.XMeters);
            startZ = Meter.Create(_showcase.InitialKeyframe.ZMeters);
        }
        else
        {
            if (TryGetArgDouble("--start-x", out double sx))
                startX = Meter.Create(sx);
            if (TryGetArgDouble("--start-z", out double sz))
                startZ = Meter.Create(sz);
        }

        _world = new TerrainWorld(
            field,
            startX,
            startZ,
            new WorldClock(HourOfDay.Hours(startHour)),
            WorldSeconds.Seconds(0.25))
        {
            FoodFraction = _showcase != null ? FoodFraction.Full : FoodFraction.Fraction(0.0),
            AmbientHydration = _showcase != null,
            UseDynamicWeather = true,
        };
        if (_showcase != null)
            _world.SetIdle(LoadKg.Zero, LoadKg.Zero);
        if (double.IsFinite(startDoy))
            _world.ResetWeather(Fraction.Of(startDoy), HourOfDay.Hours(startHour));
        if (TryParseWeatherOverride(out RockiesWeatherOverride initialOv))
            _world.SetWeatherOverride(initialOv);
        ApplyClothingPreset();
        _world.ForceSyncDynamicEnvironmentNow();
    }

    private void BuildEnvironment3D()
    {
        _skyClouds = new RockiesSkyClouds3D { Name = "RockiesSkyClouds3D" };
        AddChild(_skyClouds);
        if (_disablePlayAssets)
            _skyClouds.Initialize();
        else
            _skyClouds.Initialize(ProjectSettings.GlobalizePath(WildernessAssets.DefaultPlayAssetsDir));
        if (_streamer.Assets != null
            && _skyClouds.SkyMaterial is { } skyMat
            && skyMat.Shader is { } skyShader
            && _skyClouds.ShadowMaterial is { } cloudShadowMat
            && cloudShadowMat.Shader is { } cloudShadowShader)
        {
            _streamer.Assets.RegisterSkyCloudShaders(skyShader, skyMat, cloudShadowShader, cloudShadowMat);
        }

        _sky = new Sky
        {
            SkyMaterial = _skyClouds.SkyMaterial,
            ProcessMode = Sky.ProcessModeEnum.Incremental,
        };

        var env = new global::Godot.Environment
        {
            BackgroundMode = global::Godot.Environment.BGMode.Sky,
            Sky = _sky,
            TonemapMode = global::Godot.Environment.ToneMapper.Agx,
            TonemapExposure = 1.14f,
            TonemapWhite = 6.0f,
            SsaoEnabled = true,
            SsaoRadius = 1.0f,
            SsaoIntensity = 1.15f,
            SsaoPower = 1.55f,
            SsaoDetail = 0.55f,
            SsaoHorizon = 0.06f,
            SsaoLightAffect = 0.12f,
            SsilEnabled = true,
            SsilRadius = 3.0f,
            SsilIntensity = 0.18f,
            SsilSharpness = 0.90f,
            SsilNormalRejection = 1.0f,
            SsrEnabled = false,
            GlowEnabled = true,
            GlowBloom = 0.08f,
            GlowIntensity = 0.28f,
            GlowHdrThreshold = 1.18f,
            GlowStrength = 0.60f,
            AmbientLightSource = global::Godot.Environment.AmbientSource.Sky,
            AmbientLightSkyContribution = 0.50f,
            AmbientLightColor = new Color(0.48f, 0.66f, 0.96f),
            AmbientLightEnergy = 0.64f,
            FogEnabled = true,
            FogMode = global::Godot.Environment.FogModeEnum.Exponential,
            FogDensity = 0.000024f,
            FogAerialPerspective = 0.80f,
        };
        _worldEnv = new WorldEnvironment { Environment = env };
        AddChild(_worldEnv);
        _hasGlobalRainWetness = ProjectSettings.HasSetting("shader_globals/u_rain_wetness");
        _hasGlobalWindDirXZ = ProjectSettings.HasSetting("shader_globals/u_wind_dir_xz");

        UpdateMeshLodThreshold();
        GetWindow().SizeChanged += UpdateMeshLodThreshold;
        _watchingWindowSize = true;
        RenderingServer.DirectionalSoftShadowFilterSetQuality(RenderingServer.ShadowQuality.SoftLow);

        _sunLight = new DirectionalLight3D
        {
            ShadowEnabled = true,
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel4Splits,
            DirectionalShadowBlendSplits = true,
            DirectionalShadowMaxDistance = 420.0f,
            DirectionalShadowSplit1 = 14.0f / 420.0f,
            DirectionalShadowSplit2 = 45.0f / 420.0f,
            DirectionalShadowSplit3 = 145.0f / 420.0f,
            DirectionalShadowFadeStart = 0.85f,
            ShadowBias = 0.025f,
            ShadowNormalBias = 0.35f,
            DirectionalShadowPancakeSize = 40.0f,
            ShadowBlur = 1.25f,
        };
        AddChild(_sunLight);
    }

    private void BuildTerrain3D()
    {
        _world.Terrain.SpinUpEcohydrologyOnStageBCommit = true;

        _streamer = new TerrainStreamer3D { DisablePlayAssets = _disablePlayAssets };
        AddChild(_streamer);

        float aslDatumMeters = (float)_world.Terrain.ValleyDatumAslMeters.Meters().ToDisplayDouble();
        _streamer.Assets.SetTerrainAslMapping(aslDatumMeters);
        _streamer.Assets.SetPropAslMapping(aslDatumMeters);

        _dynamicWaterRenderer = new DynamicWaterRenderer3D { Name = "DynamicWaterRenderer3D" };
        AddChild(_dynamicWaterRenderer);
        _dynamicWaterRenderer.InitializeMaterials(_streamer.Assets);

        _turbulenceParticles = new TurbulenceParticles3D { Name = "TurbulenceParticles3D" };
        AddChild(_turbulenceParticles);

        _lightningVisuals = new LightningVisuals3D { Name = "LightningVisuals3D" };
        AddChild(_lightningVisuals);

        ApplyAllLodSettings();
    }

    private void BuildPrecipitationAndSnow3D()
    {
        Debug.Assert(_streamer != null, "BuildTerrain3D must run before BuildPrecipitationAndSnow3D.");
        _precipitation3D = new Precipitation3D { Name = "Precipitation3D" };
        AddChild(_precipitation3D);
        _streamer.Assets.RegisterPrecipitationShaders(
            _precipitation3D.PrecipShader,
            _precipitation3D.GetPrecipMaterials(),
            _precipitation3D.SpindriftShader,
            _precipitation3D.SpindriftMaterial);

        _snowTracks3D = new SnowTracks3D();
        _snowDeformMesh3D = new SnowDeformMesh3D { Name = "SnowDeformMesh3D" };
        AddChild(_snowDeformMesh3D);
        _snowDeformMesh3D.AttachAssets(_streamer.Assets);

        _snowClods3D = new SnowClods3D { Name = "SnowClods3D" };
        AddChild(_snowClods3D);
        _snowClods3D.AttachAssets(_streamer.Assets);
        _snowClods3D.AttachTerrainMaterial(_streamer.Assets.TerrainMaterial);
        float aslDatumMeters = (float)_world.Terrain.ValleyDatumAslMeters.Meters().ToDisplayDouble();
        _snowDeformMesh3D.SetAslDatum(aslDatumMeters);
        _snowClods3D.SetAslDatum(aslDatumMeters);
        _snowDeformMesh3D.BindClodShadowTexture(_snowClods3D.ClodShadowTexture);
    }

    private bool TryParseWeatherOverride(out RockiesWeatherOverride weatherOverride)
    {
        string? weatherName = !string.IsNullOrWhiteSpace(_showcase?.Script.Weather)
            ? _showcase?.Script.Weather
            : (TryGetArgValue("--weather", out string cliWeatherName) ? cliWeatherName : null);
        if (string.IsNullOrWhiteSpace(weatherName))
        {
            weatherOverride = default;
            return false;
        }
        if (!RockiesWeatherModel.TryParseWeatherOverride(weatherName, out weatherOverride))
            weatherOverride = RockiesWeatherOverride.ClearWarm;
        return true;
    }

    private void SyncSnowpackLutToStreamer(bool forceImmediate, double deltaSeconds)
    {
        if (deltaSeconds > 0.0)
            _snowLutSyncCooldownSeconds = Math.Max(0.0, _snowLutSyncCooldownSeconds - deltaSeconds);

        int rev = _world.Weather.SnowpackRevision;
        if (forceImmediate || (rev != _lastSnowpackRevision && _snowLutSyncCooldownSeconds <= 0.0))
        {
            _streamer.UpdateSnowpackLut(_world.Weather);
            _lastSnowpackRevision = rev;
            _snowLutSyncCooldownSeconds = 0.25;
        }
    }

    private void UpdateWorldEnvironment(bool skipEcohydrology = false, bool forceSync = false)
    {
        if (skipEcohydrology || forceSync)
            _world.ForceSyncDynamicEnvironmentNow();
        else if (_localTerrainError == null)
            _world.SyncDynamicEnvironment();

        SyncSeasonalFoliageUniforms(skipEcohydrology);
        double precipMmH = _world.Weather.CurrentPrecipRateMmPerHour.MmPerHour().ToDisplayDouble();
        double rainFrac = _world.Weather.SampleRainFrac(_world.Environment.AmbientTempC).ToDisplayDouble();
        double dynWindMps = _world.Environment.WindSpeedMps.Mps().ToDisplayDouble();

        if (_world.Weather.Override == RockiesWeatherOverride.AlpineBlizzard)
        {
            _weather = new WeatherState(WeatherKind.Snow, 1.0f);
        }
        else if (_world.Weather.Override == RockiesWeatherOverride.SummerMonsoonStorm
            || _world.Weather.CurrentRegime == RockiesWeatherRegime.SummerMonsoonStorm)
        {
            float intensity = (float)Math.Clamp(precipMmH / 18.0, 0.55, 1.0);
            _weather = new WeatherState(WeatherKind.Storm, intensity);
        }
        else if (_world.Weather.Override == RockiesWeatherOverride.WindyRidge)
        {
            _weather = new WeatherState(WeatherKind.Wind, 0.95f);
        }
        else if (precipMmH > 0.1)
        {
            if (rainFrac < 0.35)
            {
                float intensity = (float)Math.Clamp(precipMmH / 6.0, 0.25, 1.0);
                _weather = new WeatherState(WeatherKind.Snow, intensity);
            }
            else if (dynWindMps >= 11.0 && precipMmH >= 8.0)
            {
                float intensity = (float)Math.Clamp(precipMmH / 24.0, 0.40, 1.0);
                _weather = new WeatherState(WeatherKind.Storm, intensity);
            }
            else
            {
                float intensity = (float)Math.Clamp(precipMmH / 10.0, 0.25, 1.0);
                _weather = new WeatherState(WeatherKind.Rain, intensity);
            }
        }
        else if (dynWindMps >= 6.5)
        {
            float intensity = (float)Math.Clamp((dynWindMps - 4.0) / 10.0, 0.25, 1.0);
            _weather = new WeatherState(WeatherKind.Wind, intensity);
        }
        else
        {
            _weather = WeatherState.Clear;
        }

        double? intensityOverride = _showcase?.Script.WeatherIntensity ?? _cliWeatherIntensity;
        if (intensityOverride is double ovIntensity && double.IsFinite(ovIntensity) && _weather.Kind != WeatherKind.Clear)
        {
            _weather = new WeatherState(_weather.Kind, (float)Math.Clamp(ovIntensity, 0.0, 1.0));
        }
    }

    private void SyncSeasonalFoliageUniforms(bool skipEcohydrology)
    {
        Debug.Assert(_streamer != null, "Streamer must be initialized before SyncSeasonalFoliageUniforms.");
        if (_streamer.Assets == null)
            return;

        float doy = Math.Clamp((float)_world.Weather.DayOfYear.ToDisplayDouble(), 1.0f, 365.0f);

        float aspenSpringRamp = GodotMath.SmoothStep01(106.0f, 162.0f, doy);
        float aspenAutumnDrop = 1.0f - GodotMath.SmoothStep01(258.0f, 300.0f, doy);
        float aspenLeafFrac = Math.Clamp(aspenSpringRamp * aspenAutumnDrop, 0.0f, 1.0f);
        float aspenSpringFrac = GodotMath.SmoothStep01(104.0f, 122.0f, doy) * (1.0f - GodotMath.SmoothStep01(148.0f, 176.0f, doy));
        float aspenAutumnFrac = GodotMath.SmoothStep01(240.0f, 270.0f, doy) * (1.0f - GodotMath.SmoothStep01(306.0f, 322.0f, doy));

        float shrubSpringRamp = GodotMath.SmoothStep01(100.0f, 154.0f, doy);
        float shrubAutumnDrop = 1.0f - GodotMath.SmoothStep01(260.0f, 304.0f, doy);
        float shrubLeafFrac = Math.Clamp(shrubSpringRamp * shrubAutumnDrop, 0.0f, 1.0f);
        float shrubSpringFrac = GodotMath.SmoothStep01(98.0f, 118.0f, doy) * (1.0f - GodotMath.SmoothStep01(142.0f, 168.0f, doy));
        float shrubAutumnFrac = GodotMath.SmoothStep01(242.0f, 272.0f, doy) * (1.0f - GodotMath.SmoothStep01(308.0f, 324.0f, doy));

        float springGreen = GodotMath.SmoothStep01(115.0f, 165.0f, doy);
        float autumnCure = GodotMath.SmoothStep01(215.0f, 282.0f, doy);
        float grassCuringFrac = Math.Clamp(0.90f - 0.76f * springGreen + 0.74f * autumnCure, 0.10f, 0.95f);
        float wildflowerBloomFrac = GodotMath.SmoothStep01(124.0f, 162.0f, doy) * (1.0f - GodotMath.SmoothStep01(246.0f, 276.0f, doy));

        if (!skipEcohydrology)
        {
            (Meter px, Meter pz) = _world.ProjectedPositionMeters;
            int subX = WorldGrid.WorldToCoord(WorldGridLevel.L3, px);
            int subZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, pz);
            if (_world.Terrain.HasEcohydrologyCell(subX, subZ))
            {
                EcoCellFeaturesView eco = _world.Terrain.GetCellFeatures(subX, subZ, materializeIfCompacted: false);
                WorldTimeSeconds worldNow = WorldTimeSeconds.Seconds(_world.Weather.SimTimeSeconds.Seconds());
                if (eco.LastUpdatedWorldTimeSeconds > _world.Terrain.Ecohydrology.WaterYearStartWorldTime
                    && worldNow.SignedDeltaSeconds(eco.LastUpdatedWorldTimeSeconds).Abs().ToDisplayDouble() <= 3.0 * 86400.0)
                {
                    aspenLeafFrac = Math.Clamp((float)eco.GuildPhenology[PlantGuild.QuakingAspen].ToDisplayDouble(), 0.0f, 1.0f);
                    shrubLeafFrac = Math.Clamp((float)eco.GuildPhenology[PlantGuild.RiparianShrub].ToDisplayDouble(), 0.0f, 1.0f);
                    grassCuringFrac = Math.Clamp((float)eco.GrassCuringFrac.ToDisplayDouble(), 0.08f, 0.96f);
                }
            }
        }

        _currentAspenLeafFrac = aspenLeafFrac;
        _streamer.SetSeasonalFoliageState(
            aspenLeafFrac,
            aspenAutumnFrac,
            aspenSpringFrac,
            shrubLeafFrac,
            shrubAutumnFrac,
            shrubSpringFrac,
            grassCuringFrac,
            wildflowerBloomFrac);
    }

    private void AdvanceToHourOfDay(double targetHour)
    {
        double wrapped = ((targetHour % 24.0) + 24.0) % 24.0;
        _world.SetWeatherHourOfDayWithinCurrentDay(HourOfDay.Hours(wrapped));
    }

    private double SampleTerrainElevationNonSolvingMeters(double worldXMeters, double worldZMeters)
    {
        _world.Terrain.SampleAvailableBedAndWatershedWater(
            Meter.Create(worldXMeters), Meter.Create(worldZMeters), out Meter elevationMeters, out _);
        return elevationMeters.Meters().ToDisplayDouble();
    }

    private void UpdateGroundReflection(Meter px, Meter pz, Vector3 toSun, float skyMix)
    {
        global::Godot.Environment env = _worldEnv.Environment;
        env.AmbientLightSkyContribution = skyMix;
        if (_skyClouds == null) return;

        ShaderMaterial sky = _skyClouds.SkyMaterial;
        float daylight = GodotMath.SmoothStep01(0f, 0.16f, toSun.Y);
        double x = px.Meters().ToDisplayDouble(), z = pz.Meters().ToDisplayDouble();
        if (daylight == 0f || !_streamer.TryGroundReflection(_world, x, z, toSun, out Vector3 diffuse, out Vector3 beam))
        {
            sky.SetShaderParameter("u_ground_sky_factor", Vector4.Zero);
            return;
        }

        env.AmbientLightSkyContribution = Mathf.Lerp(skyMix, 1f, daylight);
        Color fill = env.AmbientLightColor.SrgbToLinear() * env.AmbientLightEnergy;
        Color sun = _sunLight.LightColor.SrgbToLinear() * _sunLight.LightEnergy;
        Vector4 map = _skyClouds.CloudShadowOriginSpan;
        var uv = new Vector2((float)(x - _streamer.OriginXMeters) - map.X,
            (float)(z - _streamer.OriginZMeters) - map.Y) * map.Z;
        sky.SetShaderParameter("u_sky_fill", new Vector4(fill.R, fill.G, fill.B, skyMix));
        sky.SetShaderParameter("u_ground_sky_factor", new Vector4(diffuse.X, diffuse.Y, diffuse.Z, daylight));
        sky.SetShaderParameter("u_ground_beam", new Vector3(sun.R, sun.G, sun.B) * beam);
        sky.SetShaderParameter("u_ground_shadow_uv", uv);
    }

    private static Vector3 ToLinearVec3(Color c)
    {
        Color lin = c.SrgbToLinear();
        return new Vector3(lin.R, lin.G, lin.B);
    }

    private void UpdateAtmosphere(WorldReadout readout, double deltaSeconds, bool forceSyncLut = false)
    {
        (Meter playerX, Meter playerZ) = _world.ProjectedPositionMeters;
        WorldTimeSeconds weatherTime = WorldTimeSeconds.Seconds(_world.Weather.SimTimeSeconds.Seconds());
        RockiesWeatherSample localWeather = _world.Weather.SampleAt(playerX, playerZ, Meter.Create(readout.ElevationAslMeters), weatherTime);
        PrecipitationDynamicsSample precipSample = _world.CurrentPrecipitation;
        float precipRateMmH = (float)precipSample.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble();
        float snowFrac = (float)precipSample.SnowFrac.ToDisplayDouble();

        LightingFrameState lighting = UpdateSolarAndLunarLighting(localWeather, precipRateMmH);
        SkyFogFrameState skyFog = UpdateFogAndSkyColor(readout, precipSample, precipRateMmH, snowFrac, in lighting);
        UpdateRainWetness(readout, localWeather, precipRateMmH, snowFrac, in lighting, deltaSeconds, forceSyncLut);
        UpdateCloudAndPrecipSystems(readout, playerX, playerZ, localWeather, precipSample, in lighting, in skyFog, deltaSeconds, out float snowFreshness);
        SyncSnowpackAndDeform(playerX, playerZ, in lighting, snowFreshness, deltaSeconds, forceSyncLut);
        UpdateWaterSurfaceIceMap(playerX.Meters().ToDisplayDouble(), playerZ.Meters().ToDisplayDouble(), force: forceSyncLut);
    }

    private LightingFrameState UpdateSolarAndLunarLighting(RockiesWeatherSample localWeather, float precipRateMmH)
    {
        float overcast = (float)Math.Clamp(localWeather.CloudCoverFrac.ToDisplayDouble(), 0.0, 1.0);
        float sunDirX = (float)_world.Weather.SunDirX.ToDisplayDouble();
        float sunDirY = (float)_world.Weather.SunDirY.ToDisplayDouble();
        float sunDirZ = (float)_world.Weather.SunDirZ.ToDisplayDouble();
        double sunElevationDeg = Math.Asin(Math.Clamp(sunDirY, -1.0, 1.0)) * (180.0 / Math.PI);
        Palette.Key look = Palette.AtSolarElevation(sunElevationDeg, overcast);

        // Broken cumulus (overcast <= 0.65) keeps 100% direct Colorado sunlight in clear gaps while per-pixel
        // u_cloud_shadow_tex casts drifting cloud shadows — dim global sun only under solid overcast or storm.
        float solidOvercastDim = GodotMath.SmoothStep01(0.65f, 0.96f, overcast);
        float precipDim = 1.0f - MathF.Exp(-MathF.Max(0.0f, precipRateMmH) * 0.35f);
        float globalSunBeamFrac = (1.0f - solidOvercastDim * 0.88f) * (1.0f - precipDim * 0.85f);

        float flashBoost = _lightningVisuals != null ? _lightningVisuals.CurrentFlashBoost : 0.0f;
        bool isThunderstorm = localWeather.ConvectiveStage != ConvectiveStage.None;
        float stormDarkT = isThunderstorm ? GodotMath.SmoothStep01(0.65f, 0.94f, overcast) : 0.0f;
        float stormFogBlend = Math.Clamp(stormDarkT / 0.90f, 0.0f, 1.0f);

        LunarState lunar = _world.Weather.CurrentLunarState;
        Vector3 trueSunDir = new Vector3(sunDirX, sunDirY, sunDirZ);
        trueSunDir = trueSunDir.LengthSquared() > 1e-6f ? trueSunDir.Normalized() : Vector3.Up;
        Vector3 moonDir = new Vector3(
            (float)lunar.MoonDirXFrac.ToDisplayDouble(),
            (float)lunar.MoonDirYFrac.ToDisplayDouble(),
            (float)lunar.MoonDirZFrac.ToDisplayDouble());
        moonDir = moonDir.LengthSquared() > 1e-6f ? moonDir.Normalized() : Vector3.Down;
        float moonFlux = (float)Math.Clamp(lunar.RelativeMoonlightFluxFrac.ToDisplayDouble(), 0.0, 1.0);
        float moonVisElev = GodotMath.SmoothStep01(0.02f, 0.16f, moonDir.Y);
        float nightCloudTrans = 1.0f - overcast * 0.85f;
        float effMoonLight = moonFlux * moonVisElev * nightCloudTrans * (1.0f - stormDarkT * 0.80f);

        float sunElevationSin = sunDirY;
        float dayBlend = Mathf.Clamp((sunElevationSin + 0.10f) / 0.18f, 0f, 1f);
        dayBlend = dayBlend * dayBlend * (3f - 2f * dayBlend);
        Vector3 dayDir = new Vector3(sunDirX, MathF.Max(sunDirY, 0.035f), sunDirZ).Normalized();
        Vector3 nightDir = moonDir.Y > 0.02f
            ? new Vector3(moonDir.X, MathF.Max(moonDir.Y, 0.14f), moonDir.Z).Normalized()
            : new Vector3(0.14f, 0.99f, 0.0f).Normalized();
        Vector3 toLight = nightDir.Lerp(dayDir, dayBlend).Normalized();
        if (MathF.Abs(toLight.Y) > 0.99f)
            toLight = new Vector3(0.14f, 0.99f, 0.0f).Normalized();
        _sunLight.Basis = Basis.LookingAt(-toLight, Vector3.Up);
        Color moonlight = new Color(0.66f, 0.76f, 0.96f);
        _sunLight.LightColor = moonlight.Lerp(look.Light, dayBlend);

        float dayEnergy = Mathf.Lerp(0.55f, 1.72f, Mathf.Clamp((sunElevationSin + 0.04f) / 0.64f, 0f, 1f));
        // Positive-elevation clear-sky golden-hour lift keeps ~2.5-3.5x sun:ambient without brightening twilight or overcast rain (07).
        float clearGoldenMask = (1.0f - solidOvercastDim) * (1.0f - stormDarkT) * (1.0f - precipDim)
            * GodotMath.SmoothStep01(0.01f, 0.06f, sunElevationSin)
            * (1.0f - GodotMath.SmoothStep01(0.18f, 0.42f, sunElevationSin));
        dayEnergy += 0.48f * clearGoldenMask; // [D]
        float daySunEnergy = dayEnergy * globalSunBeamFrac;
        float heavyOvercastT = MathF.Max(stormDarkT, solidOvercastDim);
        if (stormDarkT > 0.001f)
            daySunEnergy *= (1.0f - stormDarkT * 0.82f);
        if (heavyOvercastT > 0.001f)
        {
            float diffuseKeyFloor = Mathf.Lerp(0.14f, 0.18f, Mathf.Clamp((sunElevationSin - 0.04f) / 0.50f, 0f, 1f)) * heavyOvercastT;
            daySunEnergy = MathF.Max(daySunEnergy, diffuseKeyFloor);
        }
        float nightMoonEnergy = 0.38f * effMoonLight;
        _sunLight.LightEnergy = Mathf.Lerp(nightMoonEnergy, daySunEnergy, dayBlend);

        if (flashBoost > 0.005f)
        {
            _sunLight.LightColor = _sunLight.LightColor.Lerp(new Color(0.76f, 0.88f, 1.0f), flashBoost * 0.68f);
            _sunLight.LightEnergy += flashBoost * (isThunderstorm ? 0.36f : 0.72f);
        }

        float beamShadowT = GodotMath.SmoothStep01(0.08f, 0.55f, globalSunBeamFrac);
        float dayShadowOpacity = beamShadowT * (1.0f - stormDarkT * 0.85f);
        float nightShadowOpacity = Mathf.Lerp(0.0f, 0.72f, effMoonLight);
        float baseShadowOpacity = Mathf.Lerp(nightShadowOpacity, dayShadowOpacity, dayBlend);
        _sunLight.ShadowOpacity = flashBoost > 0.005f
            ? MathF.Max(baseShadowOpacity, Mathf.Lerp(0.18f, isThunderstorm ? 0.34f : 0.75f, flashBoost))
            : baseShadowOpacity;

        Vector3 sunDirWorld = _sunLight.Basis.Z.Normalized();
        float sunDirectFrac = sunElevationSin > -0.05f
            ? globalSunBeamFrac * GodotMath.SmoothStep01(-0.05f, 0.08f, sunElevationSin) * (1.0f - stormDarkT * 0.85f)
            : 0.0f;
        _streamer.Assets.TerrainMaterial.SetShaderParameter("u_sun_dir", sunDirWorld);
        _streamer.Assets.TerrainMaterial.SetShaderParameter("u_sun_direct_frac", sunDirectFrac);

        float clearDayWeight = dayBlend * globalSunBeamFrac;
        return new LightingFrameState(
            trueSunDir, sunDirWorld, sunElevationSin, dayBlend, globalSunBeamFrac, sunDirectFrac,
            dayEnergy, overcast, stormDarkT, stormFogBlend, effMoonLight, flashBoost, clearDayWeight, look);
    }

    private SkyFogFrameState UpdateFogAndSkyColor(
        WorldReadout readout,
        PrecipitationDynamicsSample precipSample,
        float precipRateMmH,
        float snowFrac,
        in LightingFrameState lighting)
    {
        global::Godot.Environment env = _worldEnv.Environment;
        // [D] Balanced AgX exposure: 0.86 at night, 1.15 in overcast/golden-hour twilight, 1.14 in clear sun.
        float highSunFrac = GodotMath.SmoothStep01(0.06f, 0.24f, lighting.SunElevationSin);
        float clearSunExposureT = lighting.ClearDayWeight * highSunFrac;
        float dayTargetExposure = Mathf.Lerp(1.15f, 1.14f, clearSunExposureT);
        env.TonemapExposure = Mathf.Lerp(0.86f, dayTargetExposure, lighting.DayBlend);

        bool isSnowPrecip = snowFrac >= 0.35f;
        float rawBlowingPerM = (float)precipSample.BlowingExtinctionPerMeter.PerMeter().ToDisplayDouble();
        // [D] Gate blowing-snow fog coupling strictly on active falling winter storms so clear windy alpine vistas remain crisp.
        float sigmaBlowingPerM = (isSnowPrecip && precipRateMmH > 0.25f)
            ? MathF.Min(rawBlowingPerM * 0.14f, 0.042f)
            : 0.0f;
        float blowingSnowVeil = GodotMath.SmoothStep01(0.0005f, 0.012f, sigmaBlowingPerM);
        Color clearBlueGreyHaze = new Color(0.50f, 0.64f, 0.82f);
        float stormSnowVeil = Math.Clamp(MathF.Max((precipRateMmH / 4.0f) * snowFrac, blowingSnowVeil), 0.0f, 1.0f);
        float nightFogScale = Mathf.Lerp(0.045f, 0.18f, lighting.EffMoonLight);
        float dayFogScale = Mathf.Lerp(nightFogScale, 0.92f, lighting.DayBlend);
        Color snowyHaze = new Color(0.76f, 0.81f, 0.87f) * dayFogScale;
        Color rainMistCol = new Color(0.42f, 0.46f, 0.51f) * dayFogScale;
        Color stormFogCol = new Color(0.36f, 0.41f, 0.48f) * dayFogScale;
        float rainMistT = (!isSnowPrecip && precipRateMmH > 0.25f)
            ? Math.Clamp(GodotMath.SmoothStep01(0.25f, 5.0f, precipRateMmH) * (1.0f - snowFrac) * GodotMath.SmoothStep01(0.45f, 0.92f, lighting.Overcast) * (1.0f - lighting.StormDarkT), 0.0f, 1.0f)
            : 0.0f;
        env.FogLightColor = lighting.Look.Haze
            .Lerp(clearBlueGreyHaze, (1.0f - lighting.Overcast) * 0.62f * lighting.DayBlend)
            .Lerp(snowyHaze, stormSnowVeil * (1.0f - lighting.StormDarkT * 0.75f) * 0.88f)
            .Lerp(rainMistCol, rainMistT * 0.78f)
            .Lerp(stormFogCol, lighting.StormFogBlend);

        Color flashSkyTint = new Color(0.54f, 0.68f, 0.92f);
        float whiteoutSkyT = GodotMath.SmoothStep01(0.55f, 0.96f, lighting.Overcast)
            * (0.55f + 0.45f * stormSnowVeil) * (1.0f - lighting.StormDarkT * 0.85f);
        Color fogDome = env.FogLightColor;
        Color thunderheadTop = new Color(0.06f, 0.08f, 0.14f) * dayFogScale;
        Color thunderheadHoriz = new Color(0.14f, 0.17f, 0.23f) * dayFogScale;
        Color baseSkyTop = lighting.Look.SkyTop.Lerp(fogDome, whiteoutSkyT).Lerp(thunderheadTop, lighting.StormDarkT * 0.94f);
        Color baseSkyHoriz = lighting.Look.SkyHorizon.Lerp(fogDome, whiteoutSkyT).Lerp(thunderheadHoriz, lighting.StormDarkT * 0.90f);
        Color skyTopCol = baseSkyTop.Lerp(flashSkyTint, lighting.FlashBoost * 0.24f);
        Color skyHorizCol = baseSkyHoriz.Lerp(flashSkyTint, lighting.FlashBoost * 0.16f);
        Color groundHorizCol = lighting.Look.Haze.Lerp(fogDome, whiteoutSkyT).Lerp(stormFogCol, lighting.StormDarkT * 0.92f);
        Color groundBotCol = lighting.Look.Haze.Darkened(0.45f).Lerp(fogDome, whiteoutSkyT * 0.85f).Lerp(thunderheadTop, lighting.StormDarkT * 0.88f);

        float precipDim = 1.0f - MathF.Exp(-MathF.Max(0.0f, precipRateMmH) * 0.35f);
        float clearGoldenMask = (1.0f - GodotMath.SmoothStep01(0.65f, 0.96f, lighting.Overcast))
            * (1.0f - lighting.StormDarkT) * (1.0f - precipDim)
            * GodotMath.SmoothStep01(0.01f, 0.06f, lighting.SunElevationSin)
            * (1.0f - GodotMath.SmoothStep01(0.18f, 0.42f, lighting.SunElevationSin));
        float daySkyEnergy = (Mathf.Lerp(0.62f, 1.15f, Mathf.Clamp((lighting.SunElevationSin + 0.05f) / 0.65f, 0f, 1f)) + 0.22f * clearGoldenMask) // [D]
            * (1.0f - lighting.Overcast * 0.22f) * (1.0f - lighting.StormDarkT * 0.28f); // [D]
        float nightSkyEnergy = Mathf.Lerp(0.28f, 0.64f, lighting.EffMoonLight) * (1.0f - lighting.StormDarkT * 0.42f);
        float skyEnergyMult = Mathf.Lerp(nightSkyEnergy, daySkyEnergy, lighting.DayBlend) + lighting.FlashBoost * 0.22f;

        EnvironmentState atmoEnv = _world.Environment;
        float sigmaClearPerM = (float)PrecipitationPhysics.ComputeClearAirExtinctionPerMeter(
            atmoEnv.RelativeHumidityFrac, atmoEnv.AmbientTempC, elevationAslMeters: Meter.Create(readout.ElevationAslMeters))
            .PerMeter().ToDisplayDouble();
        float sigmaPrecipPerM = (float)precipSample.FallingExtinctionPerMeter.PerMeter().ToDisplayDouble();
        float whiteoutSigmaPerM = 0.00165f * GodotMath.SmoothStep01(0.68f, 0.96f, lighting.Overcast);
        // [D] 0.45 /m (~8.7 m Koschmieder visibility) is the whiteout floor.
        env.FogDensity = Math.Clamp(sigmaClearPerM + sigmaPrecipPerM + sigmaBlowingPerM + whiteoutSigmaPerM, 0.000001f, 0.45f);
        float blowingFogT = GodotMath.SmoothStep01(0.0005f, 0.0060f, sigmaBlowingPerM);
        float heavyFogFlatT = MathF.Max(
            lighting.StormDarkT,
            MathF.Max(GodotMath.SmoothStep01(0.55f, 0.92f, lighting.Overcast), blowingFogT));
        env.FogAerialPerspective = Mathf.Lerp(0.80f, 0.12f, heavyFogFlatT);
        // Keep FogSkyAffect low (0.08..0.24) outside active snowstorms/blizzards so volumetric overcast & monsoon clouds stay vivid,
        // rising (0.45..0.92) only during active snowstorm/blizzard whiteout.
        float snowWhiteoutT = (isSnowPrecip && precipRateMmH > 0.25f)
            ? Math.Clamp(MathF.Max(GodotMath.SmoothStep01(0.25f, 3.5f, precipRateMmH) * snowFrac, blowingFogT)
                * GodotMath.SmoothStep01(0.45f, 0.92f, lighting.Overcast), 0.0f, 1.0f)
            : 0.0f;
        float nonSnowSkyAffect = Mathf.Lerp(0.08f, 0.24f, MathF.Max(lighting.Overcast, lighting.StormDarkT));
        nonSnowSkyAffect = Mathf.Lerp(nonSnowSkyAffect, 0.48f, rainMistT);
        float snowWhiteoutSkyAffect = Mathf.Lerp(0.45f, 0.92f, snowWhiteoutT);
        env.FogSkyAffect = snowWhiteoutT > 0.01f
            ? Mathf.Lerp(nonSnowSkyAffect, snowWhiteoutSkyAffect, GodotMath.SmoothStep01(0.01f, 0.25f, snowWhiteoutT))
            : nonSnowSkyAffect;

        return new SkyFogFrameState(
            skyTopCol, skyHorizCol, groundHorizCol, groundBotCol, env.FogLightColor,
            thunderheadTop, thunderheadHoriz, whiteoutSkyT, skyEnergyMult, sigmaClearPerM, env.FogDensity, rainMistT);
    }

    private void UpdateRainWetness(
        WorldReadout readout,
        RockiesWeatherSample localWeather,
        float precipRateMmH,
        float snowFrac,
        in LightingFrameState lighting,
        double deltaSeconds,
        bool forceReseed)
    {
        float rainFrac = Math.Clamp(1.0f - snowFrac, 0.0f, 1.0f);
        float liquidPrecipMmH = MathF.Max(0.0f, precipRateMmH) * rainFrac;
        float wetRatePerSec = liquidPrecipMmH > 0.01f
            ? (0.0012f * MathF.Sqrt(liquidPrecipMmH) + 0.0035f * MathF.Min(liquidPrecipMmH / 3.0f, 2.0f))
            : 0.0f;

        float windMps = MathF.Max(0.0f, (float)_world.Environment.WindSpeedMps.Mps().ToDisplayDouble());
        float rh = Math.Clamp((float)localWeather.RelativeHumidityFrac.ToDisplayDouble(), 0.0f, 1.0f);
        float tempFactor = Math.Clamp(((float)readout.AmbientTempC + 5.0f) / 25.0f, 0.15f, 1.6f);
        float solarDry = 0.0014f * lighting.ClearDayWeight * Math.Clamp(lighting.SunElevationSin, 0.0f, 1.0f);
        float dryRatePerSec = MathF.Max(
            0.00005f,
            (0.00025f + solarDry + 0.00012f * Math.Clamp(windMps, 0.0f, 20.0f)) * tempFactor * (1.0f - 0.70f * rh));

        float totalRate = wetRatePerSec + dryRatePerSec;
        float eqWetness = totalRate > 1e-6f ? Math.Clamp(wetRatePerSec / totalRate, 0.0f, 1.0f) : 0.0f;

        double simTimeSec = _world.Weather.SimTimeSeconds.Seconds().ToDisplayDouble();
        int resetRev = _world.Weather.ResetRevision;
        RockiesWeatherOverride weatherOv = _world.Weather.Override;
        double simDt = double.IsNaN(_lastRainWetnessSimTimeSeconds) ? 0.0 : (simTimeSec - _lastRainWetnessSimTimeSeconds);
        bool reseed = !_hasRainWetness
            || forceReseed
            || resetRev != _lastRainWetnessResetRevision
            || weatherOv != _lastRainWetnessOverride
            || simDt < 0.0;

        if (reseed)
        {
            _rainWetness = eqWetness;
        }
        else if (deltaSeconds > 0.0 && simDt > 0.0)
        {
            float stepDt = (float)Math.Min(simDt, 86400.0);
            _rainWetness = Math.Clamp(eqWetness + (_rainWetness - eqWetness) * MathF.Exp(-totalRate * stepDt), 0.0f, 1.0f);
        }

        _hasRainWetness = true;
        _lastRainWetnessResetRevision = resetRev;
        _lastRainWetnessOverride = weatherOv;
        _lastRainWetnessSimTimeSeconds = simTimeSec;
        if (_hasGlobalRainWetness)
            RenderingServer.GlobalShaderParameterSet("u_rain_wetness", _rainWetness);
    }

    private void UpdateCloudAndPrecipSystems(
        WorldReadout readout,
        Meter playerX,
        Meter playerZ,
        RockiesWeatherSample localWeather,
        PrecipitationDynamicsSample precipSample,
        in LightingFrameState lighting,
        in SkyFogFrameState skyFog,
        double deltaSeconds,
        out float snowFreshness)
    {
        WorldSeconds flowTime = _world.ElapsedSeconds + _world.PendingSeconds;
        double visualSimTimeSeconds = flowTime.Seconds().ToDisplayDouble();

        if (_skyClouds != null)
        {
            double playerWx = playerX.Meters().ToDisplayDouble();
            double playerWz = playerZ.Meters().ToDisplayDouble();
            float valleyDatumAslMeters = (float)_world.Terrain.ValleyDatumAslMeters.Meters().ToDisplayDouble();
            int flashCount = _lightningVisuals != null
                ? _lightningVisuals.FillActiveCloudFlashes(_activeCloudFlashes, valleyDatumAslMeters)
                : 0;

            var skyFrame = new SkyFrameContext(
                playerWx, playerWz, readout.ElevationAslMeters, readout.ElevationMeters,
                _streamer.OriginXMeters, _streamer.OriginZMeters, visualSimTimeSeconds, deltaSeconds);
            var skyInputs = new SkyWeatherInputs(
                lighting.TrueSunDir, lighting.Look.Light, lighting.DayEnergy,
                skyFog.SkyTop, skyFog.SkyHorizon, skyFog.GroundHorizon, skyFog.GroundBottom,
                skyFog.FogLightColor, skyFog.FogDensityPerMeter, skyFog.ClearAirSigmaPerMeter,
                skyFog.SkyEnergyMult, lighting.StormDarkT, lighting.FlashBoost, skyFog.RainMistT);
            _skyClouds.UpdateFromWeather(_world.Weather, localWeather, in skyFrame, in skyInputs, _activeCloudFlashes.AsSpan(0, flashCount));
        }

        float snowCover = SnowCoverFromModelSwe();

        global::Godot.Environment env = _worldEnv.Environment;
        Color flashSkyTint = new Color(0.54f, 0.68f, 0.92f);
        Color stormAmbient = new Color(0.48f, 0.55f, 0.66f); // [D]
        Color nightAmbientCol = new Color(0.10f, 0.15f, 0.28f).Lerp(new Color(0.28f, 0.38f, 0.58f), lighting.EffMoonLight);
        Color dayAmbientCol = new Color(0.48f, 0.66f, 0.96f)
            .Lerp(new Color(0.64f, 0.70f, 0.78f), lighting.Overcast * 0.65f);
        env.AmbientLightColor = nightAmbientCol
            .Lerp(dayAmbientCol, lighting.DayBlend)
            .Lerp(stormAmbient, lighting.StormFogBlend)
            .Lerp(flashSkyTint, lighting.FlashBoost * 0.22f);
        float baseDayAmbient = Mathf.Lerp(0.64f, 0.90f, lighting.Overcast);
        float dayAmbientEnergy = Mathf.Lerp(baseDayAmbient, 0.72f, lighting.StormDarkT); // [D]
        float nightAmbientEnergy = Mathf.Lerp(0.015f, 0.14f, lighting.EffMoonLight) + snowCover * 0.045f * lighting.EffMoonLight;
        env.AmbientLightEnergy = Mathf.Lerp(nightAmbientEnergy, dayAmbientEnergy, lighting.DayBlend) + lighting.FlashBoost * 0.14f;
        UpdateGroundReflection(playerX, playerZ, lighting.TrueSunDir, Mathf.Lerp(0.50f, 0.62f, lighting.ClearDayWeight));

        float precipRateMmH = (float)precipSample.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble();
        float snowFrac = (float)precipSample.SnowFrac.ToDisplayDouble();
        float snowMelt = Math.Clamp(((float)readout.AmbientTempC + 2.0f) / 8.0f, 0.08f, 1.0f);
        _currentSnowMelt = snowMelt;
        snowFreshness = Math.Clamp(1.0f - snowMelt * 0.85f, 0.15f, 0.95f);
        if (precipRateMmH > 0.05f && snowFrac > 0.35f)
        {
            float fallBoost = GodotMath.SmoothStep01(0.05f, 1.5f, precipRateMmH) * snowFrac;
            snowFreshness = Math.Clamp(snowFreshness + (0.95f - snowFreshness) * fallBoost, 0.15f, 0.95f);
        }
        if (_snowTracks3D != null && _snowTracks3D.Tuning.SnowFreshness >= 0.0f)
            snowFreshness = Math.Clamp(_snowTracks3D.Tuning.SnowFreshness, 0.0f, 1.0f);

        _streamer.SetSnowCover(snowCover, snowMelt, snowFreshness);

        float surfaceWindDirX = (float)_world.Weather.SurfaceWindDirXFrac.ToDisplayDouble();
        float surfaceWindDirZ = (float)_world.Weather.SurfaceWindDirZFrac.ToDisplayDouble();
        _streamer.SetWindState(surfaceWindDirX, surfaceWindDirZ);

        Vector3 waterSunDir = lighting.SunDirWorld;
        Vector3 waterSunColor = ToLinearVec3(_sunLight.LightColor) * (_sunLight.LightEnergy * 0.68f);
        Color attenuatedSkyMid = lighting.Look.SkyMid
            .Lerp(skyFog.FogLightColor, skyFog.WhiteoutSkyT)
            .Lerp(skyFog.ThunderheadHorizon.Lerp(skyFog.ThunderheadTop, 0.5f), lighting.StormDarkT * 0.92f)
            .Lerp(flashSkyTint, lighting.FlashBoost * 0.20f);
        float waterSkyScale = Math.Clamp(skyFog.SkyEnergyMult, 0.06f, 1.15f);
        Vector3 skyTopLin = ToLinearVec3(skyFog.SkyTop) * waterSkyScale;
        Vector3 skyMidLin = ToLinearVec3(attenuatedSkyMid) * waterSkyScale;
        Vector3 waterSkyZenith = skyTopLin * 0.72f + skyMidLin * 0.28f;
        Vector3 waterSkyHorizon = ToLinearVec3(skyFog.SkyHorizon) * (0.78f * waterSkyScale);
        Vector3 waterFogColor = ToLinearVec3(skyFog.FogLightColor);
        float waterFogDensity = skyFog.FogDensityPerMeter;

        PushHydrologyAtmosphereUniforms(
            _streamer.Assets.HydrologyWaterMaterial,
            waterSunDir, waterSunColor, waterSkyZenith, waterSkyHorizon, waterFogColor, waterFogDensity);

        _dynamicWaterRenderer?.SetFlowTime(visualSimTimeSeconds);
        _dynamicWaterRenderer?.SetAtmosphere(
            waterSunDir, waterSunColor, waterSkyZenith, waterSkyHorizon, waterFogColor, waterFogDensity);

        float spraySkySrgbScale = MathF.Pow(waterSkyScale, 1.0f / 2.2f);
        Color spraySkyCol = new Color(
            Math.Clamp(skyFog.SkyHorizon.R * spraySkySrgbScale, 0.0f, 1.0f),
            Math.Clamp(skyFog.SkyHorizon.G * spraySkySrgbScale, 0.0f, 1.0f),
            Math.Clamp(skyFog.SkyHorizon.B * spraySkySrgbScale, 0.0f, 1.0f));
        _turbulenceParticles?.SetAtmosphere(_sunLight.LightColor, spraySkyCol, _sunLight.LightEnergy);

        _windPhase += (float)deltaSeconds * (1.2f + _weather.Wind * 2.2f);

        double localWindX = _world.CurrentLocalWind.WindXMps.Mps().ToDisplayDouble();
        double localWindZ = _world.CurrentLocalWind.WindZMps.Mps().ToDisplayDouble();
        double synopticSpeedMps = _world.Weather.WindSpeedMps.Mps().ToDisplayDouble();
        double synopticWindX = surfaceWindDirX * synopticSpeedMps;
        double synopticWindZ = surfaceWindDirZ * synopticSpeedMps;

        float precipDiffuseGain = lighting.SunElevationSin > -0.05f ? (1.0f + lighting.Overcast * 0.45f) : 1.0f;
        float stormSkyWeight = GodotMath.SmoothStep01(-0.07f, 0.10f, lighting.SunElevationSin) * lighting.StormDarkT;
        Vector3 stormSkyDiffuse = new Vector3(0.045f, 0.052f, 0.065f) * stormSkyWeight;
        Vector3 camForward = -_camera.GlobalTransform.Basis.Z;

        if (_precipitation3D != null)
        {
            var precipInputs = new PrecipitationFrameInputs(
                precipSample,
                _camera.GlobalPosition,
                camForward,
                _streamer.OriginXMeters,
                _streamer.OriginZMeters,
                (float)localWindX,
                (float)localWindZ,
                (float)synopticWindX,
                (float)synopticWindZ,
                waterSunDir,
                waterSunColor,
                waterSkyZenith.Max(stormSkyDiffuse) * precipDiffuseGain,
                waterSkyHorizon.Max(stormSkyDiffuse) * precipDiffuseGain,
                waterFogDensity,
                deltaSeconds,
                Paused: deltaSeconds <= 0.0,
                SampleSurfaceMeters: _samplePrecipSurfaceDelegate ??= SamplePrecipitationSurfaceFast,
                CollectObstacles: _collectPrecipObstaclesDelegate ??= CollectPrecipObstaclesFast,
                SnowRevision: _world.Weather.SnowpackRevision);
            _precipitation3D.UpdatePrecipitation(in precipInputs);
        }
    }

    private void SyncSnowpackAndDeform(
        Meter playerX,
        Meter playerZ,
        in LightingFrameState lighting,
        float snowFreshness,
        double deltaSeconds,
        bool forceSyncLut)
    {
        SyncSnowpackLutToStreamer(forceImmediate: forceSyncLut, deltaSeconds);

        bool hasAnyLocalSnow = _world.CurrentSnowSupport.SnowDepthMeters > Meter.Create(0.002)
            || _world.SnowTracks.ActiveTrackCount > 0;
        if (hasAnyLocalSnow || _wasLocalSnowActive)
        {
            double trackX = playerX.Meters().ToDisplayDouble();
            double trackZ = playerZ.Meters().ToDisplayDouble();
            _sampleTerrainElevationDelegate ??= SampleTerrainElevationNonSolvingMeters;
            _snowTracks3D?.Update(
                _world.SnowTracks,
                trackX,
                trackZ,
                _streamer.OriginXMeters,
                _streamer.OriginZMeters,
                _streamer.Assets.TerrainMaterial,
                _sampleTerrainElevationDelegate);
            if (_snowClods3D != null)
            {
                _snowClods3D.Visible = hasAnyLocalSnow;
                _snowClods3D.SetAtmosphere(lighting.SunDirWorld, lighting.SunDirectFrac, snowFreshness);
                _snowClods3D.Update(
                    _world.SnowTracks,
                    trackX,
                    trackZ,
                    _streamer.OriginXMeters,
                    _streamer.OriginZMeters,
                    _sampleSnowSurfaceYDelegate ??= SampleSolidSnowSurfaceYMetersFast,
                    snowFreshness,
                    _snowTracks3D,
                    _sampleSnowCanopyShadeDelegate ??= SampleSnowCanopyShadeFast);
            }
            if (_snowDeformMesh3D != null)
            {
                _snowDeformMesh3D.Visible = hasAnyLocalSnow && _snowTracks3D?.HasNearDeformation == true;
                if (hasAnyLocalSnow && _snowTracks3D != null)
                {
                    _snowDeformMesh3D.SetAtmosphere(lighting.SunDirWorld, lighting.SunDirectFrac, snowFreshness);
                    _snowDeformMesh3D.SetClodShadowEnabled(_snowClods3D != null && _snowClods3D.Tuning.Enabled);
                    _snowDeformMesh3D.Update(
                        trackX,
                        trackZ,
                        _streamer.OriginXMeters,
                        _streamer.OriginZMeters,
                        _snowTracks3D,
                        _streamer.Assets.TerrainMaterial,
                        _sampleSnowDeformSurfaceDelegate ??= SampleSnowDeformBaseSurfaceFast,
                        _streamer,
                        _clipmapUploader.UploadRevision);
                    _snowDeformReleased = false;
                }
                else if (!_snowDeformReleased)
                {
                    _snowDeformMesh3D.ReleaseTerrain();
                    _snowDeformReleased = true;
                }
            }
            _wasLocalSnowActive = hasAnyLocalSnow;
        }
        else if (!_snowDeformReleased)
        {
            if (_snowDeformMesh3D != null && _snowDeformMesh3D.Visible)
                _snowDeformMesh3D.Visible = false;
            if (_snowClods3D != null && _snowClods3D.Visible)
                _snowClods3D.Visible = false;
            _snowDeformMesh3D?.ReleaseTerrain();
            _snowDeformReleased = true;
        }
    }

    private void UpdateWaterSurfaceIceMap(double playerXMeters, double playerZMeters, bool force = false)
    {
        if (_world == null || _streamer?.Assets == null)
            return;

        int snowRev = _world.Weather.SnowpackRevision;
        int waterRev = _world.Terrain.WaterStageRevision;
        int liveUpdates = _gpuWatershed?.LiveWaterUpdates ?? 0;

        bool focusShifted = double.IsNaN(_lastSurfaceIceCenterXMeters)
            || Math.Abs(playerXMeters - _lastSurfaceIceCenterXMeters) > SurfaceIceRecenterThresholdMeters
            || Math.Abs(playerZMeters - _lastSurfaceIceCenterZMeters) > SurfaceIceRecenterThresholdMeters;
        bool revisionChanged = snowRev != _lastSurfaceIceSnowRev
            || waterRev != _lastSurfaceIceWaterRev
            || liveUpdates != _lastSurfaceIceLiveUpdates;
        bool needsSample = force || _surfaceIceTexture == null || focusShifted || revisionChanged;

        if (needsSample)
        {
            _surfaceIceSamples ??= new float[SurfaceIceMapSize * SurfaceIceMapSize];
            _surfaceIceBytes ??= new byte[SurfaceIceMapSize * SurfaceIceMapSize * sizeof(float)];

            double halfSpan = SurfaceIceMapSpanMeters * 0.5;
            double texelMeters = SurfaceIceMapSpanMeters / SurfaceIceMapSize;
            _surfaceIceOriginWorldXMeters = Math.Floor((playerXMeters - halfSpan) / texelMeters) * texelMeters;
            _surfaceIceOriginWorldZMeters = Math.Floor((playerZMeters - halfSpan) / texelMeters) * texelMeters;

            bool hasAnyIce = false;
            TerrainField terrain = _world.Terrain;
            for (int iz = 0; iz < SurfaceIceMapSize; iz++)
            {
                Meter wz = Meter.Create(_surfaceIceOriginWorldZMeters + (iz + 0.5) * texelMeters);
                int row = iz * SurfaceIceMapSize;
                for (int ix = 0; ix < SurfaceIceMapSize; ix++)
                {
                    Meter wx = Meter.Create(_surfaceIceOriginWorldXMeters + (ix + 0.5) * texelMeters);
                    float iceM = (float)terrain.SampleSurfaceIceMeters(wx, wz).Meters().ToDisplayDouble();
                    if (!float.IsFinite(iceM) || iceM < 0.0f)
                        iceM = 0.0f;
                    if (iceM > 1e-4f)
                        hasAnyIce = true;
                    _surfaceIceSamples[row + ix] = iceM;
                }
            }

            MemoryMarshal.AsBytes(_surfaceIceSamples.AsSpan()).CopyTo(_surfaceIceBytes);
            if (_surfaceIceImage == null)
            {
                _surfaceIceImage = Image.CreateFromData(
                    SurfaceIceMapSize, SurfaceIceMapSize, false, Image.Format.Rf, _surfaceIceBytes);
                _surfaceIceTexture = ImageTexture.CreateFromImage(_surfaceIceImage);
            }
            else
            {
                _surfaceIceImage.SetData(
                    SurfaceIceMapSize, SurfaceIceMapSize, false, Image.Format.Rf, _surfaceIceBytes);
                _surfaceIceTexture!.Update(_surfaceIceImage);
            }

            _surfaceIceHasAnyIce = hasAnyIce;
            _lastSurfaceIceCenterXMeters = playerXMeters;
            _lastSurfaceIceCenterZMeters = playerZMeters;
            _lastSurfaceIceSnowRev = snowRev;
            _lastSurfaceIceWaterRev = waterRev;
            _lastSurfaceIceLiveUpdates = liveUpdates;
        }

        bool originShifted = double.IsNaN(_lastSurfaceIcePushedOriginX)
            || Math.Abs(_streamer.OriginXMeters - _lastSurfaceIcePushedOriginX) > 0.01
            || Math.Abs(_streamer.OriginZMeters - _lastSurfaceIcePushedOriginZ) > 0.01;
        if (needsSample || originShifted)
        {
            var relOriginXz = new Vector2(
                (float)(_surfaceIceOriginWorldXMeters - _streamer.OriginXMeters),
                (float)(_surfaceIceOriginWorldZMeters - _streamer.OriginZMeters));
            _streamer.Assets.SetWaterSurfaceIceMap(
                _surfaceIceTexture,
                relOriginXz,
                SurfaceIceMapSpanMeters,
                enabled: _surfaceIceHasAnyIce);
            _lastSurfaceIcePushedOriginX = _streamer.OriginXMeters;
            _lastSurfaceIcePushedOriginZ = _streamer.OriginZMeters;
        }
    }

    private void DisposeSurfaceIceMap()
    {
        if (_streamer?.Assets != null)
            _streamer.Assets.SetWaterSurfaceIceMap(null, Vector2.Zero, SurfaceIceMapSpanMeters, enabled: false);
        if (_surfaceIceTexture != null && IsInstanceValid(_surfaceIceTexture))
            _surfaceIceTexture.Dispose();
        if (_surfaceIceImage != null && IsInstanceValid(_surfaceIceImage))
            _surfaceIceImage.Dispose();
        _surfaceIceTexture = null;
        _surfaceIceImage = null;
    }

    private static void PushHydrologyAtmosphereUniforms(
        ShaderMaterial? mat,
        Vector3 sunDir,
        Vector3 sunColor,
        Vector3 skyZenith,
        Vector3 skyHorizon,
        Vector3 fogColor,
        float fogDensity)
    {
        if (mat == null) return;
        mat.SetShaderParameter("u_sun_dir", sunDir);
        mat.SetShaderParameter("u_sun_color", sunColor);
        mat.SetShaderParameter("u_sky_zenith", skyZenith);
        mat.SetShaderParameter("u_sky_horizon", skyHorizon);
        mat.SetShaderParameter("u_fog_color", fogColor);
        mat.SetShaderParameter("u_fog_density", fogDensity);
    }

    // Collects tree trunks, boulders, overhangs, and deadfall logs from the 3x3 cells around the precipitation volume
    // so Precipitation3D can splat a 128x128 (0.5 m/texel) solid-blocking & aerodynamic wake/deflection field.
    private void CollectPrecipObstaclesFast(
        double centerX,
        double centerZ,
        double halfSpanMeters,
        List<Precipitation3D.PrecipObstacle> dest)
    {
        double bound = halfSpanMeters + 14.0;
        double cellSize = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        int minCx = (int)Math.Floor((centerX - bound) / cellSize);
        int maxCx = (int)Math.Floor((centerX + bound) / cellSize);
        int minCz = (int)Math.Floor((centerZ - bound) / cellSize);
        int maxCz = (int)Math.Floor((centerZ + bound) / cellSize);

        for (int cz = minCz; cz <= maxCz; cz++)
        {
            for (int cx = minCx; cx <= maxCx; cx++)
            {
                if (!_world.Cells.TryGet(new CellCoord(cx, cz), out CellState? state) || state == null)
                    continue;

                IReadOnlyList<WorldFeature> features = state.Features;
                for (int i = 0; i < features.Count; i++)
                {
                    WorldFeature f = features[i];
                    if (f.Kind is not (FeatureKind.ConiferTree
                        or FeatureKind.DeciduousTree
                        or FeatureKind.Boulder
                        or FeatureKind.RockOverhang
                        or FeatureKind.DeadfallLog))
                        continue;

                    double fx = f.XMeters.Meters().ToDisplayDouble();
                    double fz = f.ZMeters.Meters().ToDisplayDouble();
                    if (Math.Abs(fx - centerX) > bound || Math.Abs(fz - centerZ) > bound)
                        continue;

                    float h = MathF.Max(0.25f, (float)f.HeightMeters.Meters().ToDisplayDouble());
                    float s = MathF.Max(0.25f, (float)f.ScaleFrac.ToDisplayDouble());
                    double obsX = fx;
                    double obsZ = fz;
                    if (f.Kind == FeatureKind.RockOverhang)
                    {
                        float yaw = (float)f.YawRadians.Radians().ToDisplayDouble();
                        double shiftDist = 0.35 * s + 0.12 * Math.Max(2.0, h);
                        obsX = fx - shiftDist * Math.Sin(yaw);
                        obsZ = fz - shiftDist * Math.Cos(yaw);
                    }

                    float baseY = _streamer.TrySampleCellBareHeightMeters(obsX, obsZ, out float bareY)
                        ? bareY
                        : (float)SampleTerrainElevationNonSolvingMeters(obsX, obsZ);

                    switch (f.Kind)
                    {
                        case FeatureKind.ConiferTree:
                        {
                            float trunkR = Math.Clamp(
                                (float)WorldCellStore.EstimateTreeTrunkClearanceRadiusMeters(f.HeightMeters).Meters().ToDisplayDouble() * 0.70f,
                                0.16f, 0.52f);
                            float deadness = Math.Clamp((float)f.DeadnessFrac.ToDisplayDouble(), 0.0f, 1.0f);
                            float liveFrac = 1.0f - deadness;
                            float porosity = Math.Clamp(0.42f + 0.24f * MathF.Max(0.0f, deadness - 0.50f), 0.42f, 0.66f);
                            // Beer-Lambert single-crown spruce/fir peak LAI (Hedstrom & Pomeroy 1998).
                            float laiPeak = (1.47f + 0.63f * Math.Clamp((h - 5.0f) / 10.0f, 0.0f, 1.0f)) * liveFrac;
                            dest.Add(new Precipitation3D.PrecipObstacle(
                                obsX, obsZ, baseY,
                                SolidRadiusMeters: trunkR + 0.12f,
                                SolidHeightMeters: h * 0.85f,
                                CanopyRadiusMeters: Math.Clamp(h * 0.18f, 1.2f, 3.4f),
                                WakePorosityFrac: porosity,
                                OverheadLaiPeak: laiPeak));
                            break;
                        }
                        case FeatureKind.DeciduousTree:
                        {
                            float trunkR = Math.Clamp(
                                (float)WorldCellStore.EstimateTreeTrunkClearanceRadiusMeters(f.HeightMeters).Meters().ToDisplayDouble() * 0.65f,
                                0.14f, 0.48f);
                            float deadness = Math.Clamp((float)f.DeadnessFrac.ToDisplayDouble(), 0.0f, 1.0f);
                            // Seasonal aspen canopy: bare winter branches (~0.22 LAI) to full summer leaf-out (~1.60 LAI).
                            float laiPeak = (0.22f + 1.38f * _currentAspenLeafFrac) * (1.0f - 0.5f * deadness);
                            dest.Add(new Precipitation3D.PrecipObstacle(
                                obsX, obsZ, baseY,
                                SolidRadiusMeters: trunkR + 0.12f,
                                SolidHeightMeters: h * 0.75f,
                                CanopyRadiusMeters: Math.Clamp(h * 0.22f, 1.2f, 3.2f),
                                WakePorosityFrac: Math.Clamp(0.62f - 0.16f * _currentAspenLeafFrac, 0.44f, 0.68f),
                                OverheadLaiPeak: laiPeak));
                            break;
                        }
                        case FeatureKind.Boulder:
                        {
                            float solidH = (float)f.ExposedHeightMeters.Meters().ToDisplayDouble();
                            if (solidH < 0.35f) break;
                            float solidR = (float)f.RadiusMeters.Meters().ToDisplayDouble();
                            dest.Add(new Precipitation3D.PrecipObstacle(
                                obsX, obsZ, baseY,
                                SolidRadiusMeters: solidR,
                                SolidHeightMeters: solidH,
                                CanopyRadiusMeters: solidR,
                                WakePorosityFrac: 0.0f,
                                OverheadLaiPeak: 0.0f));
                            break;
                        }
                        case FeatureKind.RockOverhang:
                        {
                            float rockR = (float)WorldCellStore.RockFootprintRadiusMeters(f).Meters().ToDisplayDouble();
                            float solidR = MathF.Max(1.1f, rockR * 0.78f) + 0.12f;
                            float solidH = MathF.Max(2.0f, h) * 0.92f;
                            dest.Add(new Precipitation3D.PrecipObstacle(
                                obsX, obsZ, baseY,
                                SolidRadiusMeters: solidR,
                                SolidHeightMeters: solidH,
                                CanopyRadiusMeters: solidR,
                                WakePorosityFrac: 0.0f,
                                OverheadLaiPeak: 0.0f));
                            break;
                        }
                        case FeatureKind.DeadfallLog:
                        {
                            float solidR = Math.Clamp(0.35f + 0.12f * s, 0.35f, 0.60f) + 0.12f;
                            float solidH = Math.Clamp(0.45f + 0.16f * s, 0.45f, 0.75f);
                            dest.Add(new Precipitation3D.PrecipObstacle(
                                obsX, obsZ, baseY,
                                SolidRadiusMeters: solidR,
                                SolidHeightMeters: solidH,
                                CanopyRadiusMeters: Math.Clamp(1.5f * s, 1.2f, 2.2f),
                                WakePorosityFrac: 0.15f,
                                OverheadLaiPeak: 0.0f));
                            break;
                        }
                    }
                }
            }
        }
    }

    // X = solid surface Y (open water surface over water), Y = local snow depth in meters; X = -10000 when no cell is loaded.
    private Vector2 SamplePrecipitationSurfaceFast(double wx, double wz)
    {
        if (!TrySampleSnowDepthFast(wx, wz, out float bareY, out float snowMeters, out float distToWaterMeters))
            return new Vector2(-10000.0f, 0.0f);

        if (distToWaterMeters <= 0.05f)
        {
            _world.Terrain.SampleAvailableBedAndWatershedWater(
                Meter.Create(wx), Meter.Create(wz), out _, out WaterSample ws);
            float waterDepthMeters = MathF.Max(0.0f, (float)ws.WaterDepthMeters.Meters().ToDisplayDouble());
            return new Vector2(bareY + waterDepthMeters, 0.0f);
        }

        return new Vector2(bareY + snowMeters, snowMeters);
    }

    private double SampleSolidSnowSurfaceYMetersFast(double wx, double wz)
    {
        if (!TrySampleSnowDepthFast(wx, wz, out float bareY, out float snowMeters, out _))
            return double.NegativeInfinity;
        return bareY + snowMeters;
    }

    private float SampleSnowCanopyShadeFast(double wx, double wz)
    {
        if (_streamer != null && _streamer.TrySampleCellSnowAndSurface(
                wx, wz,
                out _, out _, out _, out _, out _, out _,
                out float canopyShade))
        {
            return Math.Clamp(canopyShade, 0.0f, 1.0f);
        }
        return 0.0f;
    }

    private void SampleSnowDeformBaseSurfaceFast(
        double wx, double wz, out float y, out float depth, out float canopy, out float slope)
    {
        if (!_streamer.TryGetSnowTriangle(wx, wz, out SnowTriangleCorner a, out SnowTriangleCorner b, out SnowTriangleCorner c))
        {
            y = float.NaN;
            depth = canopy = slope = 0f;
            return;
        }

        (Meter cellMinX, Meter cellMinZ) = CellCoord.FromWorld(Meter.Create(wx), Meter.Create(wz)).OriginMeters();
        double minX = cellMinX.Meters().ToDisplayDouble();
        double minZ = cellMinZ.Meters().ToDisplayDouble();

        Vector4 Corner(in SnowTriangleCorner corner)
        {
            if (corner.Weight <= 0f) return default;
            SampleSnowDeformCorner(
                minX + corner.LocalXMeters,
                minZ + corner.LocalZMeters,
                out float h, out float d, out float s, out float m);
            return new Vector4(h, d, s, m) * corner.Weight;
        }

        Vector4 v = Corner(in a) + Corner(in b) + Corner(in c);
        y = v.X;
        depth = v.Y;
        canopy = v.Z;
        slope = v.W;
    }

    private float ApplyBasalTreeWellHollow(float snowDepthMeters, float trunkMeltProx)
    {
        if (trunkMeltProx <= 0.0001f || snowDepthMeters <= 0.04f)
            return snowDepthMeters;
        float basalMeltGate = GodotMath.SmoothStep01(0.12f, 0.55f, Math.Clamp(_currentSnowMelt, 0.0f, 1.0f));
        float basalWell = trunkMeltProx * GodotMath.Lerp(0.12f, 0.34f, basalMeltGate) * GodotMath.SmoothStep01(0.04f, 0.28f, snowDepthMeters);
        return MathF.Max(0.0f, snowDepthMeters - basalWell);
    }

    private void SampleSnowDeformCorner(
        double wx,
        double wz,
        out float surfaceYMeters,
        out float snowDepthMeters,
        out float canopyShade,
        out float slopeMask)
    {
        surfaceYMeters = float.NaN;
        snowDepthMeters = 0.0f;
        canopyShade = 0.0f;
        slopeMask = 0.0f;
        if (!_streamer.TrySampleCellSnowAndSurface(
                wx, wz,
                out float bareY,
                out Vector3 bareNorm,
                out float distToWaterMeters,
                out float treeWellDeficit,
                out float dripBermGain,
                out float emergentDriftMult,
                out float cellCanopyShade,
                out float trunkMeltProx))
        {
            return;
        }

        canopyShade = Math.Clamp(cellCanopyShade, 0.0f, 1.0f);
        float cliffOk = GodotMath.SmoothStep01(0.52f, 0.78f, bareNorm.Y);
        if (_world.Weather.Override == RockiesWeatherOverride.Auto
            && _clipmapUploader.TryLocalSnow(wx, wz, out float filtered))
        {
            float full = MathF.Max(0f, filtered)
                * MathF.Max(0.08f, 1f - treeWellDeficit + dripBermGain)
                * MathF.Max(0.0f, emergentDriftMult)
                * cliffOk;
            snowDepthMeters = distToWaterMeters >= 5.95f
                ? full
                : (float)SnowpackPhysics.ComputeCreekReposeSnowDepthMeters(
                    Meter.Create(full), Meter.Create(distToWaterMeters)).Meters().ToDisplayDouble();
        }
        else if (cliffOk > 0.001f)
        {
            snowDepthMeters = ComputeVisualSnowDepthMeters(
                wx, wz, bareY, bareNorm, distToWaterMeters,
                treeWellDeficit, dripBermGain, emergentDriftMult, cellCanopyShade);
        }
        snowDepthMeters = ApplyBasalTreeWellHollow(snowDepthMeters, trunkMeltProx);
        surfaceYMeters = bareY + snowDepthMeters;
        slopeMask = cliffOk * GodotMath.SmoothStep01(0.015f, 0.045f, snowDepthMeters);
    }

    private bool TrySampleSnowDepthFast(double wx, double wz, out float bareY, out float snowMeters, out float distToWaterMeters)
    {
        snowMeters = 0.0f;
        if (!_streamer.TrySampleCellSnowAndSurface(
                wx, wz,
                out bareY,
                out Vector3 bareNorm,
                out distToWaterMeters,
                out float treeWellDeficit,
                out float dripBermGain,
                out float emergentDriftMult,
                out float canopyShade,
                out float trunkMeltProx))
        {
            return false;
        }

        if (distToWaterMeters <= 0.05f)
            return true;

        snowMeters = ApplyBasalTreeWellHollow(
            ComputeVisualSnowDepthMeters(
                wx, wz, bareY, bareNorm, distToWaterMeters,
                treeWellDeficit, dripBermGain, emergentDriftMult, canopyShade),
            trunkMeltProx);
        return true;
    }

    private float BareYToApproxAslMeters(float bareYMeters)
        => (float)(_world != null ? _world.Terrain.ValleyDatumAslMeters.Meters().ToDisplayDouble() : 2400.0) + bareYMeters;

    // Real SWE -> visual cover mapping: prefers authoritative 2 m GPU watershed SWE under Auto weather, falling back to Weather LUT otherwise.
    private float SnowCoverFromModelSwe()
    {
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        float sweMeters;
        if (_world.Weather.Override == RockiesWeatherOverride.Auto
            && _world.Terrain.TrySampleWatershedSnowSweMeters(px, pz, out Meter gpuSwe))
        {
            sweMeters = (float)gpuSwe.Meters().ToDisplayDouble();
        }
        else
        {
            if (!_streamer.TrySampleCellBareHeightMeters(
                    px.Meters().ToDisplayDouble(), pz.Meters().ToDisplayDouble(), out float bareY))
                return 0.0f;
            float elevAslMeters = BareYToApproxAslMeters(bareY);
            sweMeters = (float)_world.Weather.SampleSnowSweMeters(
                Meter.Create(elevAslMeters), Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        }
        if (sweMeters <= 0.0005f)
            return 0.0f;
        return 0.85f * GodotMath.SmoothStep01(0.0f, 0.24f, sweMeters);
    }

    private float SampleVisualSnowDepthMeters(
        double worldXMeters,
        double worldZMeters,
        double bareGroundYMeters,
        out bool submerged)
    {
        if (!_streamer.TrySampleCellSnowAndSurface(
                worldXMeters, worldZMeters,
                out _,
                out Vector3 bareNorm,
                out float distToWaterMeters,
                out float treeWellDeficit,
                out float dripBermGain,
                out float emergentDriftMult,
                out float canopyShade,
                out float trunkMeltProx))
        {
            return (float)_world.SampleVisualSnowDepthMeters(
                Meter.Create(worldXMeters), Meter.Create(worldZMeters), Meter.Create(bareGroundYMeters),
                Fraction.Zero, Fraction.Zero, Fraction.Zero,
                out submerged).Meters().ToDisplayDouble();
        }

        submerged = distToWaterMeters <= 0.001f;
        if (submerged)
            return 0.0f;

        return ApplyBasalTreeWellHollow(
            ComputeVisualSnowDepthMeters(
                worldXMeters, worldZMeters, bareGroundYMeters, bareNorm, distToWaterMeters,
                treeWellDeficit, dripBermGain, emergentDriftMult, canopyShade),
            trunkMeltProx);
    }

    private float ComputeVisualSnowDepthMeters(
        double wx,
        double wz,
        double bareY,
        Vector3 bareNorm,
        float distToWaterMeters,
        float treeWellDeficit,
        float dripBermGain,
        float emergentDriftMult,
        float canopyShade)
    {
        if (_world == null)
            return 0.0f;

        Meter sweMeters = Meter.Zero;
        bool fromWatershedGpu = _world.Weather.Override == RockiesWeatherOverride.Auto
            && _world.Terrain.TrySampleWatershedSnowSweMeters(Meter.Create(wx), Meter.Create(wz), out sweMeters);
        if (!fromWatershedGpu)
        {
            float elevAslMeters = BareYToApproxAslMeters((float)bareY);
            sweMeters = _world.Weather.SampleSnowSweMeters(
                Meter.Create(elevAslMeters), Fraction.Of(bareNorm.X), Fraction.Of(bareNorm.Y), Fraction.Of(bareNorm.Z), Fraction.Of(canopyShade));
        }

        return (float)SnowpackPhysics.ComputeSnowDepthFromFactorsMeters(
            sweMeters,
            UnifiedWatershedConstants.SnowDensityKgPerM3,
            Fraction.Of(bareNorm.Y),
            Meter.Create(distToWaterMeters),
            Fraction.Of(treeWellDeficit),
            Fraction.Of(dripBermGain),
            Fraction.Of(emergentDriftMult)).Meters().ToDisplayDouble();
    }

    private void ResetLightningVisualAndAudioState()
    {
        _hasLastLightningPollTime = false;
        _pendingLightningCellRefreshes.Clear();
        _lightningVisuals?.Clear();
        _audio?.ClearPendingThunder();
    }

    private void TickPendingLightningCellRefreshes(double deltaSeconds)
    {
        if (_pendingLightningCellRefreshes.Count == 0)
            return;
        for (int i = _pendingLightningCellRefreshes.Count - 1; i >= 0; i--)
        {
            var entry = _pendingLightningCellRefreshes[i];
            double remaining = entry.DelaySeconds - deltaSeconds;
            if (remaining <= 0.0)
            {
                _pendingLightningCellRefreshes.RemoveAt(i);
                _streamer.RefreshLoadedCellImmediately(_world, entry.Coord);
            }
            else
            {
                _pendingLightningCellRefreshes[i] = (entry.Coord, remaining);
            }
        }
    }

    private void PollAndProcessLiveLightning(Meter playerXMeters, Meter playerZMeters)
    {
        WorldTimeSeconds nowTime = WorldTimeSeconds.Seconds(_world.Weather.SimTimeSeconds.Seconds());
        if (!_hasLastLightningPollTime || nowTime < _lastLightningPollTime)
        {
            _lastLightningPollTime = nowTime;
            _hasLastLightningPollTime = true;
            return;
        }
        if (nowTime <= _lastLightningPollTime)
            return;

        WorldTimeSeconds prevTime = _lastLightningPollTime;
        _lastLightningPollTime = nowTime;

        if (prevTime.Seconds().FloorToLong() == nowTime.Seconds().FloorToLong())
            return;
        _liveLightningEvents.Clear();
        int count = _world.Terrain.PollLiveThunderstormStrikes(
            playerXMeters, playerZMeters, cellRadius: 10, prevTime, nowTime, _liveLightningEvents);
        for (int i = 0; i < count; i++)
            HandleLightningStrikeEvent(_liveLightningEvents[i], holdSeconds: 0.0f);

        _liveLightningEvents.Clear();
        int horizonCount = _world.Terrain.PollDistantHorizonThunderstormStrikes(
            playerXMeters, playerZMeters, prevTime, nowTime, _liveLightningEvents, maxEvents: 2);
        for (int i = 0; i < horizonCount; i++)
            HandleLightningStrikeEvent(_liveLightningEvents[i], holdSeconds: 0.0f);
    }

    private (double DistanceMeters, double ThunderDelaySeconds, double AcousticGainFrac, bool CellRefreshed)
        HandleLightningStrikeEvent(in EcoLightningStrikeEvent ev, float holdSeconds)
    {
        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        double playerX = px.Meters().ToDisplayDouble();
        double playerZ = pz.Meters().ToDisplayDouble();
        double playerY = SampleTerrainElevationNonSolvingMeters(playerX, playerZ);

        double sx = ev.WorldXMeters.Meters().ToDisplayDouble();
        double sz = ev.WorldZMeters.Meters().ToDisplayDouble();
        double horizDistApproxSq = (sx - playerX) * (sx - playerX) + (sz - playerZ) * (sz - playerZ);
        double groundY = (ev.HitTreeStableId == 0UL && horizDistApproxSq > 500.0 * 500.0)
            ? _world.Terrain.SampleMacroElevationMeters(ev.WorldXMeters, ev.WorldZMeters).Meters().ToDisplayDouble()
            : SampleTerrainElevationNonSolvingMeters(sx, sz);
        double strikeY = groundY + ev.StrikeHeightMeters.Meters().ToDisplayDouble();

        double strikeAslMeters = BareYToApproxAslMeters((float)groundY);
        double cloudBaseAslMeters = _world.Weather.SampleCloudBaseAslMeters(
            ev.WorldXMeters, ev.WorldZMeters, Meter.Create(strikeAslMeters),
            WorldTimeSeconds.Seconds(_world.Weather.SimTimeSeconds.Seconds())).Meters().ToDisplayDouble();
        float cloudBaseAglMeters = (float)Math.Clamp(cloudBaseAslMeters - strikeAslMeters, 380.0, 2200.0);
        _lightningVisuals?.SpawnBolt(ev, groundY, _streamer.OriginXMeters, _streamer.OriginZMeters, playerX, playerZ, holdSeconds, cloudBaseAglMeters);

        double dx = sx - playerX;
        double dy = strikeY - playerY;
        double dz = sz - playerZ;
        double distMeters = Math.Sqrt(dx * dx + dy * dy + dz * dz);

        WorldSeconds delay = RockiesWeatherModel.ComputeThunderDelaySeconds(Meter.Create(distMeters), _world.Environment.AmbientTempC);
        Fraction atten = EcoLightningStrikeEvent.ComputeThunderAttenuationFrac(Meter.Create(distMeters));
        double delaySeconds = delay.Seconds().ToDisplayDouble();
        double gainFrac = atten.ToDisplayDouble();

        Vector3 fwd = LookForward3D();
        Vector2 right2 = new Vector2(-fwd.Z, fwd.X);
        if (right2.LengthSquared() > 1e-6f) right2 = right2.Normalized();
        double horizDist = Math.Sqrt(dx * dx + dz * dz);
        float stereoPan = horizDist > 1.0
            ? Math.Clamp((float)((dx * right2.X + dz * right2.Y) / horizDist) * 0.85f, -0.85f, 0.85f)
            : 0.0f;

        _audio?.ScheduleLightningThunder(
            delaySeconds,
            (float)gainFrac,
            (float)distMeters,
            stereoPan,
            (float)ev.PeakCurrentKiloAmps.KiloAmps().ToDisplayDouble(),
            hitTree: ev.HitTreeStableId != 0UL);

        bool refreshed = false;
        if (ev.HitTreeStableId != 0UL)
        {
            double deferSeconds = Math.Max(0.22, (double)holdSeconds + 0.22);
            _pendingLightningCellRefreshes.Add((new CellCoord(ev.SubX, ev.SubZ), deferSeconds));
            refreshed = true;
        }

        return (distMeters, delaySeconds, gainFrac, refreshed);
    }

    private static float GetMidMonthDoy(int monthIndex)
    {
        int idx = Math.Clamp(monthIndex, 0, 11);
        int doy = 15;
        for (int i = 0; i < idx; i++)
            doy += GodotMath.CalendarMonthDays[i];
        return doy;
    }

    private static int FindEnvWeatherPresetIndex(RockiesWeatherOverride ov)
    {
        for (int i = 0; i < EnvWeatherPresets.Length; i++)
        {
            if (EnvWeatherPresets[i].Override == ov)
                return i;
        }
        return 0;
    }

    private void ApplyEnvWeatherPreset(RockiesWeatherOverride ov, bool showNotice)
    {
        _world.SetWeatherOverride(ov);
        ResetLightningVisualAndAudioState();
        UpdateWorldEnvironment(forceSync: true);
        UpdateAtmosphere(Readout(), 0.0, forceSyncLut: true);
        SyncEnvSlidersFromState();
        if (showNotice)
        {
            int idx = FindEnvWeatherPresetIndex(ov);
            PrecipitationDynamicsSample precip = _world.CurrentPrecipitation;
            double precipInPerHr = DisplayUnits.MmToInches(precip.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble());
            string visText = DisplayUnits.FormatVisibility(precip.VisibilityMeters.Meters().ToDisplayDouble());
            ShowNotice(DisplayUnits.Inv($"weather: {EnvWeatherPresets[idx].Label} ({precipInPerHr:0.00} in/h, visibility {visText})"));
        }
    }

    private static float WaterYearDayOffset(float doy)
        => doy >= 274.0f ? (doy - 274.0f) : (doy + (365.0f - 274.0f));

    private void SyncEcohydrologyAfterCalendarJump(float prevDoy, float targetDoy)
    {
        if (_world == null)
            return;
        _world.Terrain.AttachWeather(_world.Weather);
        // Compare water-year day offset (Oct 1 = day 0) so forward Oct->Jan jumps do not falsely reset ecohydrology.
        bool isBackwardCalendarJump = WaterYearDayOffset(targetDoy) < WaterYearDayOffset(prevDoy);
        if (isBackwardCalendarJump)
            _world.Terrain.Ecohydrology.ResetLoadedCellsToWaterYearBaseline();

        (Meter px, Meter pz) = _world.ProjectedPositionMeters;
        int centerSubX = WorldGrid.WorldToCoord(WorldGridLevel.L3, px);
        int centerSubZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, pz);
        WorldTimeSeconds worldNow = WorldTimeSeconds.Seconds(_world.Weather.SimTimeSeconds.Seconds());
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int sx = centerSubX + dx;
                int sz = centerSubZ + dz;
                if (_world.Terrain.HasEcohydrologyCell(sx, sz))
                    _world.Terrain.Ecohydrology.JumpCellToWorldTime(sx, sz, worldNow);
            }
        }
    }

    private void StartBackgroundSeasonJump(float targetDoy, float targetHour, bool closeMenuOnDone = true)
    {
        if (_seasonJumpTask != null && !_seasonJumpTask.IsCompleted)
            return;
        _seasonJumpTargetLabel = CalendarMonthNames[GodotMath.GetMonthIndexFromDayOfYear(targetDoy)];
        _seasonJumpCloseMenuOnDone = closeMenuOnDone;
        bool applyWeather = _seasonJumpApplyWeather;
        RockiesWeatherOverride targetWeather = _seasonJumpTargetWeather;
        _seasonJumpApplyWeather = false;
        float prevDoy = (float)_world.Weather.DayOfYear.ToDisplayDouble();

        // Set the requested routing page on the main thread before launching the background season-jump worker.
        bool resetWatershed = !SkipWatershed && _gpuWatershed != null && _watershedReadyForRouting;
        RoutingPage? targetPage = null;
        if (resetWatershed)
        {
            (Meter px, Meter pz) = _world.ProjectedPositionMeters;
            targetPage = RoutingPage.At(px, pz);
            _requestedRoutingPage = targetPage;
        }
        else
        {
            _requestedRoutingPage = null;
        }

        _pauseMenu.SetInteractable(false);
        UpdatePauseMenuStatusText();
        _seasonJumpSw = Stopwatch.StartNew();
        _seasonJumpTask = Task.Run(() =>
        {
            if (_quitting || _world == null)
                return;
            _world.ResetWeather(Fraction.Of(targetDoy), HourOfDay.Hours(targetHour));
            if (applyWeather)
                _world.SetWeatherOverride(targetWeather);
            SyncEcohydrologyAfterCalendarJump(prevDoy, targetDoy);
            if (_quitting)
                return;
            if (targetPage != null)
                ResetWatershedForCurrentWeather(targetPage);
        });
    }

    private void ResetWatershedForCurrentWeather(RoutingPage targetPage)
    {
        if (_quitting || SkipWatershed || _gpuWatershed == null || !_watershedReadyForRouting || _world == null)
            return;

        ComputeWeatherEpoch(_world.Weather, out int epochDoy, out double epochHour, out double simSeconds);
        _gpuWatershed.DiscardRoutingStates();
        _activeSubBasin = null;
        _routingWeather = _routingWeather is not null
            ? _routingWeather.WithCalendarReset(epochDoy, epochHour, _world.Weather.Override)
            : new WatershedRoutingHistory(_world.Terrain.Seed, epochDoy, epochHour, _world.Weather.Override);
        long minute = (long)Math.Floor(simSeconds / 60.0);
        bool bypassCache = _args.ContainsKey("--fresh-world") || _args.ContainsKey("--no-world-cache");
        if (!ActivateRoutingWatershed(_gpuWatershed, _world.Terrain, targetPage, bypassCache, _routingWeather)
            || _activeSubBasin is null
            || !_routingWeather.ReplayTo(_gpuWatershed, _activeSubBasin.Id, minute, () => _quitting))
        {
            _requestedRoutingPage = null;
            _lastGpuClipOriginXMeters = _lastGpuClipOriginZMeters = double.NaN;
            return;
        }
        _gpuWatershed.PublishResidentHydrology();
        Volatile.Write(ref _lastGpuCanonicalMinute, minute);
        _acceptedRoutingPage = targetPage;
        _lastGpuClipOriginXMeters = _lastGpuClipOriginZMeters = double.NaN;
    }

    private WorldReadout SyncVisualsAfterSeasonJump()
    {
        ResetLightningVisualAndAudioState();
        ResetWaterProjectionState();
        UpdateWorldEnvironment(forceSync: true);
        (Meter syncPx, Meter syncPz) = _world.ProjectedPositionMeters;
        double wx = syncPx.Meters().ToDisplayDouble();
        double wz = syncPz.Meters().ToDisplayDouble();
        _world.Terrain.DynamicWater.UpdateFocus(syncPx, syncPz);
        _dynamicWaterRenderer.Sync(
            _world.Terrain.DynamicWater,
            _streamer.OriginXMeters,
            _streamer.OriginZMeters,
            wx,
            wz,
            _world.Terrain);
        PushGpuWatershedClipmapToStreamer(wx, wz, 1.0f, force: true);
        WorldReadout syncReadout = Readout();
        UpdateAtmosphere(syncReadout, 0.0, forceSyncLut: true);
        _streamer.UpdateStreaming(_world, LookForward3D(), _timeScale);
        _streamer.FlushPendingDynamicWaterObstacles(_world.Terrain.DynamicWater);
        return syncReadout;
    }

    private void JumpToDayAndHour(float targetDoy, float targetHour)
    {
        long t0 = Stopwatch.GetTimestamp();
        float prevDoy = (float)_world.Weather.DayOfYear.ToDisplayDouble();
        _world.ResetWeather(Fraction.Of(targetDoy), HourOfDay.Hours(targetHour));
        SyncEcohydrologyAfterCalendarJump(prevDoy, targetDoy);
        if (!SkipWatershed && _gpuWatershed != null && _watershedReadyForRouting)
        {
            (Meter px, Meter pz) = _world.ProjectedPositionMeters;
            RoutingPage targetPage = RoutingPage.At(px, pz);
            _requestedRoutingPage = targetPage;
            ResetWatershedForCurrentWeather(targetPage);
        }
        else
        {
            _requestedRoutingPage = null;
        }
        SyncVisualsAfterSeasonJump();
        SyncEnvSlidersFromState();
        _lastMonthJumpMs = GodotMath.StopwatchTicksToMilliseconds(Stopwatch.GetTimestamp() - t0);
    }
}
