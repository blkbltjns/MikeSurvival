using System;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>Camera position, floating origin, and timing inputs for a single sky/cloud frame update.</summary>
public readonly record struct SkyFrameContext(
    double PlayerWorldXMeters,
    double PlayerWorldZMeters,
    double PlayerElevAslMeters,
    double PlayerElevLocalMeters,
    double OriginXMeters,
    double OriginZMeters,
    double VisualSimTimeSeconds,
    double DeltaSeconds);

/// <summary>Physical sky, solar, and atmospheric lighting inputs pushed to the volumetric sky shader.</summary>
public readonly record struct SkyWeatherInputs(
    Vector3 SunDirWorld,
    Color SunColor,
    float SunEnergy,
    Color SkyTop,
    Color SkyHorizon,
    Color GroundHorizon,
    Color GroundBottom,
    Color FogColor,
    float FogDensityPerMeter,
    float ClearAirExtinctionPerMeter,
    float SkyEnergyMult,
    float StormDarkT,
    float FlashBoost,
    float RainMistT = 0.0f);

/// <summary>
/// Manages the deterministic 3D volumetric Rockies cloud sky shader and the 256x256 sun-projected
/// 2D <c>CloudTransmittanceMap</c> viewport modulating direct sunlight across terrain, snow,
/// vegetation, and water shaders.
/// </summary>
public sealed partial class RockiesSkyClouds3D : Node3D
{
    public const int ShadowMapSize = 256;
    public const float ShadowSpanMeters = 4096.0f;
    public const float ShadowTexelMeters = ShadowSpanMeters / ShadowMapSize;

    private const double ShadowRefreshIntervalSeconds = 1.0 / 12.0;
    // Steady upper-level geostrophic Rockies steering direction (WSW -> ENE, aligned with RockiesWeatherModel).
    private const double GeostrophicSteerDirX = 0.9397;
    private const double GeostrophicSteerDirZ = -0.3420;
    // Standing Rockies Chinook mountain-wave orientation locked to the Continental Divide.
    private const float ChinookWaveDirX = 0.985f;
    private const float ChinookWaveDirZ = 0.174f;

    private static Shader? s_skyShader;
    private static Shader? s_shadowShader;

    private ShaderMaterial? _skyMat;
    private ShaderMaterial? _shadowMat;
    private ImageTexture? _lunarSurfaceTex;
    private ImageTexture? _milkyWayTex;
    private SubViewport? _shadowViewport;
    private ColorRect? _shadowRect;

    private readonly ConvectiveCloudCellInfo[] _convCells = new ConvectiveCloudCellInfo[6];
    private readonly Vector4[] _convPosRad = new Vector4[6];
    private readonly Vector4[] _convMeta = new Vector4[6];
    private readonly Vector4[] _convAnvil = new Vector4[6];
    private readonly Vector4[] _lightningFlashes = new Vector4[4];

    private double _shadowCooldownSeconds;
    private double _lastShadowOriginWorldXMeters = double.NaN;
    private double _lastShadowOriginWorldZMeters = double.NaN;
    private Vector3 _lastShadowSunDir = Vector3.Zero;
    private float _lastShadowBaseCoverage = float.NaN;
    private float _lastShadowOvercastStratus = float.NaN;
    private float _lastShadowStormDarkT = float.NaN;
    private int _lastShadowConvCount = -1;
    private double _lastShadowSimTimeSeconds = double.NaN;

    private float _backgroundCover;
    private double _backgroundCoverRefreshSeconds;
    private bool _hasBackgroundCover;
    private int _lastBackgroundResetRevision = int.MinValue;
    private double _lastBackgroundSimTimeSeconds = double.NaN;
    private float _lastBackgroundInputCover = float.NaN;

    private bool _hasGlobalShadowTex;
    private bool _hasGlobalShadowOrigin;
    private bool _hasGlobalShadowRay;

    public ShaderMaterial SkyMaterial => _skyMat ?? throw new InvalidOperationException("RockiesSkyClouds3D has not been initialized.");
    public ShaderMaterial ShadowMaterial => _shadowMat ?? throw new InvalidOperationException("RockiesSkyClouds3D has not been initialized.");
    public Vector4 CloudShadowOriginSpan { get; private set; } = new(0.0f, 0.0f, 1.0f / ShadowSpanMeters, 0.0f);

    /// <summary>
    /// Initializes shared volumetric noise textures, compiles/loads the sky &amp; shadow shaders,
    /// and mounts the 256x256 sun-projected <c>CloudTransmittanceMap</c> viewport.
    /// </summary>
    public void Initialize(string? bakedAssetsDir = null)
    {
        (ImageTexture3D lattice, ImageTexture3D shapeTex, ImageTexture3D detailTex) = CloudNoiseVolumeCache.GetOrCreate(bakedAssetsDir);
        (Shader skyShader, Shader shadowShader) = EnsureShaders();

        _lunarSurfaceTex = LoadSkyMap("lroc_color_poles_1k.jpg");
        _milkyWayTex = LoadSkyMap("milkyway_2020_4k_print.jpg");

        var skyMat = new ShaderMaterial { Shader = skyShader };
        skyMat.SetShaderParameter("u_cloud_lattice", lattice);
        skyMat.SetShaderParameter("u_cloud_shape_tex", shapeTex);
        skyMat.SetShaderParameter("u_cloud_detail_tex", detailTex);
        skyMat.SetShaderParameter("u_star_catalog_tex", BrightStarCatalog.GetOrCreateTexture(bakedAssetsDir));
        if (_lunarSurfaceTex != null)
            skyMat.SetShaderParameter("u_lunar_surface_tex", _lunarSurfaceTex);
        if (_milkyWayTex != null)
            skyMat.SetShaderParameter("u_milky_way_tex", _milkyWayTex);
        _skyMat = skyMat;

        var shadowMat = new ShaderMaterial { Shader = shadowShader };
        shadowMat.SetShaderParameter("u_cloud_lattice", lattice);
        shadowMat.SetShaderParameter("u_cloud_shape_tex", shapeTex);
        shadowMat.SetShaderParameter("u_cloud_detail_tex", detailTex);
        _shadowMat = shadowMat;

        var shadowViewport = new SubViewport
        {
            Name = "CloudShadowViewport",
            Size = new Vector2I(ShadowMapSize, ShadowMapSize),
            Disable3D = true,
            TransparentBg = false,
            UseHdr2D = false,
            Msaa2D = Viewport.Msaa.Disabled,
            RenderTargetClearMode = SubViewport.ClearMode.Always,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Once,
        };
        _shadowViewport = shadowViewport;
        _shadowRect = new ColorRect
        {
            Name = "CloudShadowRect",
            Position = Vector2.Zero,
            Size = new Vector2(ShadowMapSize, ShadowMapSize),
            Color = Colors.White,
            Material = shadowMat,
        };
        shadowViewport.AddChild(_shadowRect);
        AddChild(shadowViewport);

        _hasGlobalShadowTex = ProjectSettings.HasSetting("shader_globals/u_cloud_shadow_tex");
        _hasGlobalShadowOrigin = ProjectSettings.HasSetting("shader_globals/u_cloud_shadow_origin_span");
        _hasGlobalShadowRay = ProjectSettings.HasSetting("shader_globals/u_cloud_shadow_ray");
        if (_hasGlobalShadowTex)
            RenderingServer.GlobalShaderParameterSet("u_cloud_shadow_tex", shadowViewport.GetTexture());
        if (_hasGlobalShadowOrigin)
            RenderingServer.GlobalShaderParameterSet("u_cloud_shadow_origin_span", CloudShadowOriginSpan);
    }

    public override void _ExitTree()
    {
        if (_hasGlobalShadowTex)
        {
            RenderingServer.GlobalShaderParameterSet("u_cloud_shadow_tex", default(Variant));
            _hasGlobalShadowTex = false;
        }
        if (_hasGlobalShadowOrigin)
        {
            RenderingServer.GlobalShaderParameterSet("u_cloud_shadow_origin_span", Vector4.Zero);
            _hasGlobalShadowOrigin = false;
        }
        if (_hasGlobalShadowRay)
        {
            RenderingServer.GlobalShaderParameterSet("u_cloud_shadow_ray", Vector3.Zero);
            _hasGlobalShadowRay = false;
        }
        if (_shadowRect != null && IsInstanceValid(_shadowRect))
        {
            _shadowRect.Material = null;
            _shadowRect.QueueFree();
        }
        _shadowRect = null;
        if (_shadowViewport != null && IsInstanceValid(_shadowViewport))
            _shadowViewport.QueueFree();
        _shadowViewport = null;
        if (_skyMat != null && IsInstanceValid(_skyMat))
        {
            _skyMat.SetShaderParameter("u_cloud_lattice", default(Variant));
            _skyMat.SetShaderParameter("u_cloud_shape_tex", default(Variant));
            _skyMat.SetShaderParameter("u_cloud_detail_tex", default(Variant));
            _skyMat.SetShaderParameter("u_star_catalog_tex", default(Variant));
            _skyMat.SetShaderParameter("u_lunar_surface_tex", default(Variant));
            _skyMat.SetShaderParameter("u_milky_way_tex", default(Variant));
            _skyMat.Dispose();
        }
        _skyMat = null;
        if (_shadowMat != null && IsInstanceValid(_shadowMat))
        {
            _shadowMat.SetShaderParameter("u_cloud_lattice", default(Variant));
            _shadowMat.SetShaderParameter("u_cloud_shape_tex", default(Variant));
            _shadowMat.SetShaderParameter("u_cloud_detail_tex", default(Variant));
            _shadowMat.Dispose();
        }
        _shadowMat = null;
        if (_lunarSurfaceTex != null && IsInstanceValid(_lunarSurfaceTex))
            _lunarSurfaceTex.Dispose();
        _lunarSurfaceTex = null;
        if (_milkyWayTex != null && IsInstanceValid(_milkyWayTex))
            _milkyWayTex.Dispose();
        _milkyWayTex = null;
    }

    public static void ReleaseStaticResources()
    {
        CloudNoiseVolumeCache.ReleaseStaticResources();
        s_skyShader = null;
        s_shadowShader = null;
    }

    /// <summary>Bakes the deterministic 3D cloud shape and detail volume cache into <paramref name="outDir"/>.</summary>
    public static string BakeCloudNoiseCache(string outDir) => CloudNoiseVolumeCache.BakeCloudNoiseCache(outDir);

    /// <summary>
    /// Synchronizes volumetric sky cloud uniforms, 6 convective storm cells, active cold-front plane,
    /// standing Chinook arch, live lightning in-cloud flashes, and the 256x256 ground cloud shadow map.
    /// </summary>
    public void UpdateFromWeather(
        RockiesWeatherModel weather,
        RockiesWeatherSample sampleAtPlayer,
        in SkyFrameContext frame,
        in SkyWeatherInputs inputs,
        ReadOnlySpan<Vector4> activeLightningFlashes)
    {
        if (_skyMat == null || _shadowMat == null || _shadowViewport == null || weather == null)
            return;

        double visualTimeSeconds = double.IsFinite(frame.VisualSimTimeSeconds)
            ? frame.VisualSimTimeSeconds
            : weather.SimTimeSeconds.Seconds().ToDisplayDouble();
        WorldTimeSeconds worldTime = WorldTimeSeconds.Seconds(weather.SimTimeSeconds.Seconds());
        Meter pxM = Meter.Create(frame.PlayerWorldXMeters);
        Meter pzM = Meter.Create(frame.PlayerWorldZMeters);
        Meter elevAslM = Meter.Create(frame.PlayerElevAslMeters);

        double cloudBaseAslMeters = RockiesWeatherModel.ComputeCloudBaseAslMeters(
            sampleAtPlayer.AirTempC, sampleAtPlayer.RelativeHumidityFrac, elevAslM).Meters().ToDisplayDouble();
        float baseAsl = (float)cloudBaseAslMeters;
        float cloudCover = (float)Math.Clamp(sampleAtPlayer.CloudCoverFrac.ToDisplayDouble(), 0.0, 1.0);

        int convCount = weather.FillActiveConvectiveCells(pxM, pzM, worldTime, _convCells);

        // Derive heavy stratus solely from the evaluated physical weather regime (overrides already map to CurrentRegime).
        bool isHeavyStratus = weather.CurrentRegime is RockiesWeatherRegime.WinterSnowstorm or RockiesWeatherRegime.SpringUpslopeStorm;
        float overcastStratus = isHeavyStratus
            ? Math.Clamp((cloudCover - 0.50f) / 0.45f, 0.25f, 1.0f)
            : (convCount > 0
                ? Math.Clamp((cloudCover - 0.70f) / 0.30f, 0.0f, 1.0f) * 0.60f
                : Math.Clamp((cloudCover - 0.72f) / 0.28f, 0.0f, 0.70f));

        float effectiveBaseCoverage = cloudCover;
        if (convCount > 0 && !isHeavyStratus)
        {
            int resetRev = weather.ResetRevision;
            bool bgInvalidated = !_hasBackgroundCover
                || resetRev != _lastBackgroundResetRevision
                || double.IsNaN(_lastBackgroundSimTimeSeconds)
                || Math.Abs(visualTimeSeconds - _lastBackgroundSimTimeSeconds) > 2.0
                || (frame.DeltaSeconds <= 0.0 && MathF.Abs(cloudCover - _lastBackgroundInputCover) > 0.01f);
            _backgroundCoverRefreshSeconds -= Math.Max(0.0, frame.DeltaSeconds);
            if (bgInvalidated || _backgroundCoverRefreshSeconds <= 0.0)
            {
                _backgroundCover = SampleBackgroundCloudCover(weather, pxM, pzM, elevAslM, worldTime, convCount);
                _hasBackgroundCover = true;
                _backgroundCoverRefreshSeconds = 4.0;
                _lastBackgroundResetRevision = resetRev;
                _lastBackgroundSimTimeSeconds = visualTimeSeconds;
                _lastBackgroundInputCover = cloudCover;
            }
            effectiveBaseCoverage = Math.Min(cloudCover, _backgroundCover);
        }
        else
        {
            _hasBackgroundCover = false;
        }

        float cumulusDepthMeters = Mathf.Lerp(700.0f, 1950.0f, effectiveBaseCoverage);
        float stratusDepthMeters = Mathf.Lerp(2750.0f, 3550.0f, MathF.Max(effectiveBaseCoverage, overcastStratus));
        float cloudTopAsl = baseAsl + Mathf.Lerp(cumulusDepthMeters, stratusDepthMeters, overcastStratus);

        for (int i = 0; i < 6; i++)
        {
            if (i < convCount)
            {
                ConvectiveCloudCellInfo c = _convCells[i];
                float stageF = c.Stage switch
                {
                    ConvectiveStage.Cumulus => 0.0f,
                    ConvectiveStage.Mature => 1.0f,
                    _ => 2.0f,
                };
                float peakPrecip = (float)c.PeakPrecipMmPerHour.MmPerHour().ToDisplayDouble();
                float cellBase = MathF.Min(baseAsl, (float)(frame.PlayerElevAslMeters + 850.0));
                float cellTop = c.Stage == ConvectiveStage.Cumulus
                    ? Math.Clamp(cellBase + 4200.0f + peakPrecip * 55.0f, 7400.0f, 9600.0f)
                    : Math.Clamp(cellBase + 6600.0f + peakPrecip * 65.0f, 9800.0f, 12200.0f);
                _convPosRad[i] = new Vector4(
                    (float)c.CenterXMeters.Meters().ToDisplayDouble(),
                    (float)c.CenterZMeters.Meters().ToDisplayDouble(),
                    (float)c.CoreRadiusMeters.Meters().ToDisplayDouble(),
                    peakPrecip);
                _convMeta[i] = new Vector4(
                    (float)c.AgeFrac.ToDisplayDouble(),
                    stageF,
                    cellTop,
                    cellBase);
                _convAnvil[i] = new Vector4(
                    (float)c.AnvilShiftXMeters.Meters().ToDisplayDouble(),
                    (float)c.AnvilShiftZMeters.Meters().ToDisplayDouble(),
                    0.0f,
                    0.0f);
            }
            else
            {
                _convPosRad[i] = Vector4.Zero;
                _convMeta[i] = Vector4.Zero;
                _convAnvil[i] = Vector4.Zero;
            }
        }

        Vector4 frontPlane = new(0.0f, 1.0f, 999999.0f, 0.0f);
        Vector4 frontTiming = new(30000.0f, 14000.0f, 10.0f, 0.0f);
        if (weather.TryGetActiveColdFrontGeometry(pxM, pzM, worldTime, out ColdFrontCloudGeometry front))
        {
            float frontSpeed = MathF.Max(2.0f, (float)front.FrontSpeedMps.Mps().ToDisplayDouble());
            float preLenMeters = MathF.Max(6000.0f, (float)front.PreDurationSeconds.Seconds().ToDisplayDouble() * frontSpeed);
            float postLenMeters = MathF.Max(3000.0f, (float)front.PostDurationSeconds.Seconds().ToDisplayDouble() * frontSpeed);
            frontPlane = new Vector4(
                (float)front.NormalXFrac.ToDisplayDouble(),
                (float)front.NormalZFrac.ToDisplayDouble(),
                (float)front.SignedDistMeters.Meters().ToDisplayDouble(),
                (float)front.ActivityFrac.ToDisplayDouble());
            frontTiming = new Vector4(
                preLenMeters,
                postLenMeters,
                (float)front.SquallPeakMmPerHour.MmPerHour().ToDisplayDouble(),
                frontSpeed);
        }

        float chinookWeight = (float)Math.Clamp(weather.CurrentChinookWeightFrac.ToDisplayDouble(), 0.0, 1.0);
        Vector4 chinookParams = new(chinookWeight, ChinookWaveDirX, ChinookWaveDirZ, 0.85f);

        double stationPressureKpa = sampleAtPlayer.StationPressureKpa.Kpa().ToDisplayDouble();
        float pressureRatio = (float)Math.Clamp(stationPressureKpa / 101.325, 0.55, 1.05);
        float rhFrac = (float)Math.Clamp(sampleAtPlayer.RelativeHumidityFrac.ToDisplayDouble(), 0.0, 1.0);

        LunarState lunar = weather.CurrentLunarState;
        Vector3 moonDir = new(
            (float)lunar.MoonDirXFrac.ToDisplayDouble(),
            (float)lunar.MoonDirYFrac.ToDisplayDouble(),
            (float)lunar.MoonDirZFrac.ToDisplayDouble());
        moonDir = moonDir.LengthSquared() < 1e-6f ? new Vector3(0.0f, -1.0f, 0.0f) : moonDir.Normalized();
        float moonIllum = (float)Math.Clamp(lunar.IlluminationFrac.ToDisplayDouble(), 0.0, 1.0);
        float moonFlux = (float)Math.Clamp(lunar.RelativeMoonlightFluxFrac.ToDisplayDouble(), 0.0, 1.0);
        float localSiderealTimeRad = (float)lunar.LocalSiderealTimeRad.Radians().ToDisplayDouble();

        float sunElevDeg = MathF.Asin(Math.Clamp(inputs.SunDirWorld.Y, -1.0f, 1.0f)) * (180.0f / MathF.PI);
        float twilightLoss =
            0.55f * GodotMath.SmoothStep01(-18.0f, -12.0f, sunElevDeg)
            + 1.95f * GodotMath.SmoothStep01(-12.0f, -6.0f, sunElevDeg)
            + 4.50f * GodotMath.SmoothStep01(-6.0f, 0.0f, sunElevDeg)
            + 6.00f * GodotMath.SmoothStep01(-0.5f, 3.0f, sunElevDeg);
        float moonElevFactor = GodotMath.SmoothStep01(-0.02f, 0.28f, moonDir.Y);
        float moonSkyglowLoss = (2.15f * MathF.Pow(moonFlux, 0.55f)) * moonElevFactor * (1.0f - inputs.StormDarkT * 0.50f);
        float hazeLoss = 0.40f * rhFrac + 1.10f * Math.Clamp(inputs.FogDensityPerMeter / 0.0020f, 0.0f, 1.0f) + 2.20f * inputs.StormDarkT;
        float altBonus = Math.Clamp((1.0f - pressureRatio) * 0.85f, 0.0f, 0.35f);
        float faintestVisibleStarMag = Math.Clamp(6.15f + altBonus - twilightLoss - moonSkyglowLoss - hazeLoss, -4.0f, 6.50f);

        int lightCount = Math.Min(activeLightningFlashes.Length, 4);
        for (int i = 0; i < 4; i++)
            _lightningFlashes[i] = i < lightCount ? activeLightningFlashes[i] : Vector4.Zero;

        var viewport = GetViewport();
        Vector2 fullSize = (viewport.GetVisibleRect().Size * viewport.Scaling3DScale).Floor();

        // Advect clouds using the shared convective steering speed so background cloud decks and storm towers track together.
        double steerSpeedMps = RockiesWeatherModel.ConvectiveSteerSpeedMps.Mps().ToDisplayDouble();
        double travelMeters = visualTimeSeconds * steerSpeedMps;
        double windX = travelMeters * GeostrophicSteerDirX;
        double windZ = travelMeters * GeostrophicSteerDirZ;
        double along = 0.939693 * windX - 0.342020 * windZ;
        double across = 0.342020 * windX + 0.939693 * windZ;
        double rotatedX = 0.8660254 * windX - 0.5 * windZ;
        double rotatedZ = 0.5 * windX + 0.8660254 * windZ;
        static float LatticePhase(double v) => (float)WrapPeriod(v, 64.0);
        static float TilePhase(double v) => (float)WrapPeriod(v, 1.0);

        Vector4 groupPhase = new(
            LatticePhase(along / 11500.0), LatticePhase(across / 7800.0),
            LatticePhase(along / 3700.0), LatticePhase(across / 2700.0));
        Vector4 warpPhase = new(
            LatticePhase(rotatedX * 0.000053), LatticePhase(rotatedZ * 0.000053),
            LatticePhase(rotatedX * 0.000053 * 6.13), LatticePhase(rotatedZ * 0.000053 * 6.13));
        Vector4 shapePhase = new(
            TilePhase(rotatedX * 0.00024), TilePhase(rotatedZ * 0.00024),
            TilePhase(rotatedX * 0.00145), TilePhase(rotatedZ * 0.00145));
        float detailPhase = TilePhase(visualTimeSeconds * 0.0012);
        Vector3 camWorldPos = new((float)frame.PlayerWorldXMeters, (float)frame.PlayerElevAslMeters, (float)frame.PlayerWorldZMeters);
        static Vector3 ToLinearVec3(Color c)
        {
            Color lin = c.SrgbToLinear();
            return new Vector3(lin.R, lin.G, lin.B);
        }

        _skyMat.SetShaderParameter("u_cam_world_pos", camWorldPos);
        _skyMat.SetShaderParameter("u_group_phase", groupPhase);
        _skyMat.SetShaderParameter("u_warp_phase", warpPhase);
        _skyMat.SetShaderParameter("u_shape_phase", shapePhase);
        _skyMat.SetShaderParameter("u_detail_phase", detailPhase);
        var camera = viewport.GetCamera3D();
        if (camera != null && fullSize.Y > 0.0f)
        {
            float projY = MathF.Abs(camera.GetCameraProjection().Y.Y);
            if (projY > 1e-4f)
                _skyMat.SetShaderParameter("u_cloud_pixel_angle", 2.0f / (projY * fullSize.Y));
        }
        _skyMat.SetShaderParameter("u_sun_dir", inputs.SunDirWorld);
        _skyMat.SetShaderParameter("u_sun_color", ToLinearVec3(inputs.SunColor));
        _skyMat.SetShaderParameter("u_sun_energy", inputs.SunEnergy);
        _skyMat.SetShaderParameter("u_pressure_ratio", pressureRatio);
        _skyMat.SetShaderParameter("u_sky_top_tint", ToLinearVec3(inputs.SkyTop));
        _skyMat.SetShaderParameter("u_sky_horizon_tint", ToLinearVec3(inputs.SkyHorizon));
        _skyMat.SetShaderParameter("u_ground_horizon_col", ToLinearVec3(inputs.GroundHorizon));
        _skyMat.SetShaderParameter("u_ground_bottom_col", ToLinearVec3(inputs.GroundBottom));
        _skyMat.SetShaderParameter("u_fog_color", ToLinearVec3(inputs.FogColor));
        _skyMat.SetShaderParameter("u_fog_density", inputs.FogDensityPerMeter);
        _skyMat.SetShaderParameter("u_clear_air_sigma", inputs.ClearAirExtinctionPerMeter);
        _skyMat.SetShaderParameter("u_sky_energy_mult", inputs.SkyEnergyMult);
        _skyMat.SetShaderParameter("u_storm_dark_t", inputs.StormDarkT);
        _skyMat.SetShaderParameter("u_flash_boost", inputs.FlashBoost);
        _skyMat.SetShaderParameter("u_rain_mist_t", inputs.RainMistT);
        _skyMat.SetShaderParameter("u_lst_rad", localSiderealTimeRad);
        _skyMat.SetShaderParameter("u_moon_dir", moonDir);
        _skyMat.SetShaderParameter("u_moon_illum", moonIllum);
        _skyMat.SetShaderParameter("u_moon_flux", moonFlux);
        _skyMat.SetShaderParameter("u_star_limiting_mag", faintestVisibleStarMag);
        _skyMat.SetShaderParameter("u_cloud_base_asl_m", baseAsl);
        _skyMat.SetShaderParameter("u_cloud_top_asl_m", cloudTopAsl);
        _skyMat.SetShaderParameter("u_base_coverage", effectiveBaseCoverage);
        _skyMat.SetShaderParameter("u_overcast_stratus", overcastStratus);
        _skyMat.SetShaderParameter("u_storm_cell_count", convCount);
        _skyMat.SetShaderParameter("u_storm_cell_pos_rad", _convPosRad);
        _skyMat.SetShaderParameter("u_storm_cell_meta", _convMeta);
        _skyMat.SetShaderParameter("u_storm_cell_anvil", _convAnvil);
        _skyMat.SetShaderParameter("u_front_plane", frontPlane);
        _skyMat.SetShaderParameter("u_front_timing", frontTiming);
        _skyMat.SetShaderParameter("u_chinook_params", chinookParams);
        _skyMat.SetShaderParameter("u_lightning_count", lightCount);
        _skyMat.SetShaderParameter("u_lightning_flashes", _lightningFlashes);

        double shadowWorldOriginX = Math.Floor((frame.PlayerWorldXMeters - ShadowSpanMeters * 0.5) / ShadowTexelMeters) * ShadowTexelMeters;
        double shadowWorldOriginZ = Math.Floor((frame.PlayerWorldZMeters - ShadowSpanMeters * 0.5) / ShadowTexelMeters) * ShadowTexelMeters;
        float overcastShadowFade = (1.0f - GodotMath.SmoothStep01(0.58f, 0.92f, cloudCover))
            * (1.0f - GodotMath.SmoothStep01(0.55f, 0.90f, overcastStratus));
        float stormShadowFade = 1.0f - GodotMath.SmoothStep01(0.55f, 0.96f, inputs.StormDarkT);
        float shadowStrength = GodotMath.SmoothStep01(0.03f, 0.16f, inputs.SunDirWorld.Y) * MathF.Min(overcastShadowFade, stormShadowFade);
        CloudShadowOriginSpan = new Vector4(
            (float)(shadowWorldOriginX - frame.OriginXMeters),
            (float)(shadowWorldOriginZ - frame.OriginZMeters),
            1.0f / ShadowSpanMeters,
            shadowStrength);
        if (_hasGlobalShadowOrigin)
            RenderingServer.GlobalShaderParameterSet("u_cloud_shadow_origin_span", CloudShadowOriginSpan);

        _shadowCooldownSeconds = Math.Max(0.0, _shadowCooldownSeconds - Math.Max(0.0, frame.DeltaSeconds));
        bool originSnapped = double.IsNaN(_lastShadowOriginWorldXMeters)
            || Math.Abs(shadowWorldOriginX - _lastShadowOriginWorldXMeters) > 0.5
            || Math.Abs(shadowWorldOriginZ - _lastShadowOriginWorldZMeters) > 0.5;
        bool sunMoved = _lastShadowSunDir.DistanceSquaredTo(inputs.SunDirWorld) > 0.0004f;
        bool weatherChanged = float.IsNaN(_lastShadowBaseCoverage)
            || MathF.Abs(effectiveBaseCoverage - _lastShadowBaseCoverage) > 0.01f
            || MathF.Abs(overcastStratus - _lastShadowOvercastStratus) > 0.01f
            || MathF.Abs(inputs.StormDarkT - _lastShadowStormDarkT) > 0.01f
            || convCount != _lastShadowConvCount
            || double.IsNaN(_lastShadowSimTimeSeconds)
            || Math.Abs(visualTimeSeconds - _lastShadowSimTimeSeconds) > 2.0;

        if (originSnapped || sunMoved || weatherChanged || _shadowCooldownSeconds <= 0.0)
        {
            _shadowMat.SetShaderParameter("u_shadow_world_origin_xz", new Vector2((float)shadowWorldOriginX, (float)shadowWorldOriginZ));
            _shadowMat.SetShaderParameter("u_shadow_span_m", ShadowSpanMeters);
            _shadowMat.SetShaderParameter("u_ref_ground_asl_m", (float)frame.PlayerElevAslMeters);
            Vector3 shadowRay = inputs.SunDirWorld.Y > 0.03f
                ? new Vector3(inputs.SunDirWorld.X / inputs.SunDirWorld.Y, (float)frame.PlayerElevLocalMeters, inputs.SunDirWorld.Z / inputs.SunDirWorld.Y)
                : Vector3.Zero;
            if (_hasGlobalShadowRay)
                RenderingServer.GlobalShaderParameterSet("u_cloud_shadow_ray", shadowRay);
            _shadowMat.SetShaderParameter("u_sun_dir", inputs.SunDirWorld);
            _shadowMat.SetShaderParameter("u_group_phase", groupPhase);
            _shadowMat.SetShaderParameter("u_warp_phase", warpPhase);
            _shadowMat.SetShaderParameter("u_shape_phase", shapePhase);
            _shadowMat.SetShaderParameter("u_cloud_base_asl_m", baseAsl);
            _shadowMat.SetShaderParameter("u_cloud_top_asl_m", cloudTopAsl);
            _shadowMat.SetShaderParameter("u_base_coverage", effectiveBaseCoverage);
            _shadowMat.SetShaderParameter("u_overcast_stratus", overcastStratus);
            _shadowMat.SetShaderParameter("u_storm_dark_t", inputs.StormDarkT);
            _shadowMat.SetShaderParameter("u_detail_phase", detailPhase);
            _shadowMat.SetShaderParameter("u_storm_cell_count", convCount);
            _shadowMat.SetShaderParameter("u_storm_cell_pos_rad", _convPosRad);
            _shadowMat.SetShaderParameter("u_storm_cell_meta", _convMeta);
            _shadowMat.SetShaderParameter("u_storm_cell_anvil", _convAnvil);
            _shadowMat.SetShaderParameter("u_front_plane", frontPlane);
            _shadowMat.SetShaderParameter("u_front_timing", frontTiming);
            _shadowMat.SetShaderParameter("u_cam_world_pos", camWorldPos);
            _shadowMat.SetShaderParameter("u_chinook_params", chinookParams);

            _shadowViewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
            _lastShadowOriginWorldXMeters = shadowWorldOriginX;
            _lastShadowOriginWorldZMeters = shadowWorldOriginZ;
            _lastShadowSunDir = inputs.SunDirWorld;
            _lastShadowBaseCoverage = effectiveBaseCoverage;
            _lastShadowOvercastStratus = overcastStratus;
            _lastShadowStormDarkT = inputs.StormDarkT;
            _lastShadowConvCount = convCount;
            _lastShadowSimTimeSeconds = visualTimeSeconds;
            _shadowCooldownSeconds = ShadowRefreshIntervalSeconds;
        }
    }

    private float SampleBackgroundCloudCover(
        RockiesWeatherModel weather, Meter pxM, Meter pzM, Meter elevAslM, WorldTimeSeconds worldTime, int convCount)
    {
        // Pick the single 20 km ring point farthest from every active convective cell, then sample weather once.
        double originX = pxM.Meters().ToDisplayDouble();
        double originZ = pzM.Meters().ToDisplayDouble();
        double bestSx = originX + 20000.0;
        double bestSz = originZ;
        double bestMinDistSq = -1.0;

        for (int i = 0; i < 8; i++)
        {
            double a = i * (Math.PI / 4.0);
            double sx = originX + 20000.0 * Math.Cos(a);
            double sz = originZ + 20000.0 * Math.Sin(a);
            double minDistSq = double.MaxValue;
            for (int c = 0; c < convCount; c++)
            {
                double dx = sx - _convCells[c].CenterXMeters.Meters().ToDisplayDouble();
                double dz = sz - _convCells[c].CenterZMeters.Meters().ToDisplayDouble();
                double dSq = dx * dx + dz * dz;
                if (dSq < minDistSq)
                    minDistSq = dSq;
            }
            if (minDistSq > bestMinDistSq)
            {
                bestMinDistSq = minDistSq;
                bestSx = sx;
                bestSz = sz;
            }
        }

        RockiesWeatherSample sample = weather.SampleAt(Meter.Create(bestSx), Meter.Create(bestSz), elevAslM, worldTime);
        return (float)Math.Clamp(sample.CloudCoverFrac.ToDisplayDouble(), 0.0, 1.0);
    }

    private static ImageTexture? LoadSkyMap(string filename)
    {
        string path = ProjectSettings.GlobalizePath($"res://assets/astronomy/{filename}");
        using Image? image = Image.LoadFromFile(path);
        if (image == null || image.IsEmpty())
        {
            GD.PushWarning($"[RockiesSkyClouds3D] Failed to load astronomy map '{path}'.");
            return null;
        }
        image.GenerateMipmaps();
        return ImageTexture.CreateFromImage(image);
    }

    private static (Shader Sky, Shader Shadow) EnsureShaders()
    {
        if (s_skyShader == null || !IsInstanceValid(s_skyShader))
            s_skyShader = ResourceLoader.Load<Shader>("res://Shaders/rockies_sky_clouds.gdshader");
        if (s_shadowShader == null || !IsInstanceValid(s_shadowShader))
            s_shadowShader = ResourceLoader.Load<Shader>("res://Shaders/cloud_shadow_map.gdshader");
        return (s_skyShader, s_shadowShader);
    }

    private static double WrapPeriod(double value, double period)
    {
        double r = value % period;
        return r < 0.0 ? r + period : r;
    }
}
