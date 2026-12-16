using System;
using System.IO;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Manages the 100% deterministic procedural 3D volumetric Rockies cloud sky shader,
/// its tileable 3D Perlin-Worley / Worley detail / 2D blue-noise textures (cached on disk and
/// compatible with offline Play asset baking), and the 256x256 sun-projected 2D
/// <c>CloudTransmittanceMap</c> viewport modulating direct sunlight across terrain, snow,
/// vegetation, and water shaders.
/// </summary>
public sealed partial class RockiesSkyClouds3D : Node3D
{
    public const int ShapeVolumeSize = 128;
    public const int DetailVolumeSize = 64;
    public const int BlueNoiseSize = 128;
    public const int ShadowMapSize = 256;
    public const float ShadowSpanMeters = 4096.0f;
    public const float ShadowTexelMeters = ShadowSpanMeters / ShadowMapSize;

    private const uint CacheMagic = 0x52434C44u; // "RCLD"
    private const int CacheFormatVersion = 5;
    private const string NoiseCacheFileName = "cloud_noise_v4.bin";
    private const double ShadowRefreshIntervalSec = 1.0 / 12.0;
    // Steady upper-level geostrophic Rockies steering flow (~11 mph WSW -> ENE, matching RockiesWeatherModel.ConvectiveSteerDirXZ).
    private const double GeostrophicSteerDirX = 0.9397;
    private const double GeostrophicSteerDirZ = -0.3420;
    private const double GeostrophicSteerSpeedMps = 4.8;
    // Standing Rockies Chinook mountain-wave orientation locked strictly to the Continental Divide (NEVER gusting surface wind!).
    private const float ChinookWaveDirX = 0.985f;
    private const float ChinookWaveDirZ = 0.174f;

    private static ImageTexture3D s_cloudLattice;
    private static ImageTexture3D s_shapeTex;
    private static ImageTexture3D s_detailTex;
    private static ImageTexture s_blueNoiseTex;
    private static Shader s_skyShader;
    private static Shader s_shadowShader;

    private ShaderMaterial _skyMat;
    private ShaderMaterial _shadowMat;
    private SubViewport _shadowViewport;
    private ColorRect _shadowRect;

    private readonly ConvectiveCloudCellInfo[] _convCells = new ConvectiveCloudCellInfo[6];
    private readonly Vector4[] _convPosRad = new Vector4[6];
    private readonly Vector4[] _convMeta = new Vector4[6];
    private readonly Vector4[] _convAnvil = new Vector4[6];
    private readonly Vector4[] _lightningFlashes = new Vector4[4];

    private double _shadowCooldownSec;
    private double _lastShadowOriginWorldX = double.NaN;
    private double _lastShadowOriginWorldZ = double.NaN;
    private Vector3 _lastShadowSunDir = Vector3.Zero;
    private double _smoothVisualTimeSec;
    private double _lastObservedSimTimeSec;
    private double _realAccumSinceSimTick;
    private double _estimatedTimeScale = 1.0;
    private bool _hasSmoothVisualTime;
    private ulong _frameIndex;
    private float _backgroundCover;
    private double _backgroundCoverRefreshSec;
    private bool _hasBackgroundCover;
    private bool _hasGlobalShadowTex;
    private bool _hasGlobalShadowOrigin;

    public ShaderMaterial SkyMaterial => _skyMat;
    public Texture2D CloudShadowTexture => _shadowViewport != null ? _shadowViewport.GetTexture() : null;
    public Vector4 CloudShadowOriginSpan { get; private set; } = new Vector4(0f, 0f, 1.0f / ShadowSpanMeters, 0f);

    /// <summary>
    /// Initializes shared volumetric noise textures, compiles/loads the sky &amp; shadow shaders,
    /// and mounts the 256x256 sun-projected <c>CloudTransmittanceMap</c> viewport.
    /// </summary>
    public void Initialize(string bakedAssetsDir = null)
    {
        EnsureNoiseTextures(bakedAssetsDir);
        EnsureShaders();

        _skyMat = new ShaderMaterial { Shader = s_skyShader };
        _skyMat.SetShaderParameter("u_cloud_lattice", s_cloudLattice);
        _skyMat.SetShaderParameter("u_cloud_shape_tex", s_shapeTex);
        _skyMat.SetShaderParameter("u_cloud_detail_tex", s_detailTex);
        _skyMat.SetShaderParameter("u_blue_noise_tex", s_blueNoiseTex);
        _skyMat.SetShaderParameter("u_star_catalog_tex", BrightStarCatalog.GetOrCreateTexture(bakedAssetsDir));
        _skyMat.SetShaderParameter("u_lunar_surface_tex", LoadSkyMap("lroc_color_poles_1k.jpg"));
        _skyMat.SetShaderParameter("u_milky_way_tex", LoadSkyMap("milkyway_2020_4k_print.jpg"));

        _shadowMat = new ShaderMaterial { Shader = s_shadowShader };
        _shadowMat.SetShaderParameter("u_cloud_lattice", s_cloudLattice);
        _shadowMat.SetShaderParameter("u_cloud_shape_tex", s_shapeTex);
        _shadowMat.SetShaderParameter("u_cloud_detail_tex", s_detailTex);

        _shadowViewport = new SubViewport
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
        _shadowRect = new ColorRect
        {
            Name = "CloudShadowRect",
            Position = Vector2.Zero,
            Size = new Vector2(ShadowMapSize, ShadowMapSize),
            Color = Colors.White,
            Material = _shadowMat,
        };
        _shadowViewport.AddChild(_shadowRect);
        AddChild(_shadowViewport);

        _hasGlobalShadowTex = ProjectSettings.HasSetting("shader_globals/u_cloud_shadow_tex");
        _hasGlobalShadowOrigin = ProjectSettings.HasSetting("shader_globals/u_cloud_shadow_origin_span");
        if (_hasGlobalShadowTex)
            RenderingServer.GlobalShaderParameterSet("u_cloud_shadow_tex", _shadowViewport.GetTexture());
        if (_hasGlobalShadowOrigin)
            RenderingServer.GlobalShaderParameterSet("u_cloud_shadow_origin_span", CloudShadowOriginSpan);
    }

    /// <summary>
    /// Bakes the deterministic 3D Perlin-Worley, 3D Worley detail, and 2D blue-noise volume cache
    /// into <paramref name="outDir"/> for zero-generation-cost Play launches.
    /// </summary>
    public static string BakeCloudNoiseCache(string outDir)
    {
        Directory.CreateDirectory(outDir);
        string cachePath = Path.Combine(outDir, NoiseCacheFileName);
        GenerateNoiseArrays(out byte[] shapeBytes, out byte[] detailBytes, out byte[] blueBytes);
        WriteNoiseCache(cachePath, shapeBytes, detailBytes, blueBytes);
        return cachePath;
    }

    /// <summary>
    /// Synchronizes all volumetric sky cloud uniforms, 6 convective storm cells, active cold-front plane,
    /// standing Chinook arch, live lightning in-cloud flashes, and the 256x256 ground cloud shadow map
    /// directly from <paramref name="weather"/>.
    /// </summary>
    public void UpdateFromWeather(
        RockiesWeatherModel weather,
        RockiesWeatherSample sampleAtPlayer,
        double playerWorldX,
        double playerWorldZ,
        double playerElevAslM,
        double playerElevLocalM,
        double originX,
        double originZ,
        Vector3 sunDirWorld,
        Color sunColor,
        float sunEnergy,
        Color skyTop,
        Color skyHorizon,
        Color groundHorizon,
        Color groundBottom,
        Color fogColor,
        float fogDensity,
        float clearAirSigmaPerM,
        float skyEnergyMult,
        float stormDarkT,
        float flashBoost,
        double deltaSec,
        ReadOnlySpan<Vector4> activeLightningFlashes,
        float localAdaptationLux = 0.0f)
    {
        if (_skyMat == null || _shadowMat == null || weather == null)
            return;

        double simTimeSec = weather.SimTimeSeconds.Seconds().ToDisplayDouble();
        WorldTimeSeconds worldTime = WorldTimeSeconds.Seconds(weather.SimTimeSeconds.Seconds());
        Meter pxM = Meter.Create(playerWorldX);
        Meter pzM = Meter.Create(playerWorldZ);
        Meter elevAslM = Meter.Create(playerElevAslM);

        // Continuous 60 FPS visual clock synced cleanly to simTimeSec (zero 4 Hz stepping, zero gust-induced sloshing!).
        if (!_hasSmoothVisualTime || Math.Abs(simTimeSec - _lastObservedSimTimeSec) > 2.0)
        {
            _smoothVisualTimeSec = simTimeSec;
            _lastObservedSimTimeSec = simTimeSec;
            _realAccumSinceSimTick = 0.0;
            _estimatedTimeScale = 1.0;
            _hasSmoothVisualTime = true;
        }
        else if (deltaSec > 0.0)
        {
            _realAccumSinceSimTick += deltaSec;
            if (Math.Abs(simTimeSec - _lastObservedSimTimeSec) > 1e-6)
            {
                double instScale = Math.Clamp((simTimeSec - _lastObservedSimTimeSec) / Math.Max(_realAccumSinceSimTick, 1e-3), 0.0, 120.0);
                // Snap small 4 Hz frame-quantization wobble around 1x real-time straight to exact 1.0x for rock-steady glide.
                if (Math.Abs(instScale - 1.0) < 0.18)
                    instScale = 1.0;
                _estimatedTimeScale = _estimatedTimeScale * 0.80 + instScale * 0.20;
                _lastObservedSimTimeSec = simTimeSec;
                _realAccumSinceSimTick = 0.0;
            }
            if (_realAccumSinceSimTick <= 0.60)
            {
                _smoothVisualTimeSec += deltaSec * _estimatedTimeScale;
                double drift = simTimeSec - _smoothVisualTimeSec;
                if (Math.Abs(drift) > 0.50)
                    _smoothVisualTimeSec += drift * Math.Min(deltaSec * 1.2, 0.20);
            }
        }

        // Espy Lifting Condensation Level (LCL) cloud base ASL from RockiesWeatherModel.
        double lclAsl = RockiesWeatherModel.ComputeLclCloudBaseAslMeters(
            sampleAtPlayer.AirTempC, sampleAtPlayer.RelativeHumidityFrac, elevAslM).Meters().ToDisplayDouble();
        float baseAsl = (float)lclAsl;
        float cloudCover = (float)Math.Clamp(sampleAtPlayer.CloudCoverFrac.ToDisplayDouble(), 0.0, 1.0);

        // 1. Query up to 6 active deterministic 3-stage convective Cumulonimbus cells.
        int convCount = weather.FillActiveConvectiveCells(pxM, pzM, worldTime, _convCells);

        bool isHeavyStratus = weather.CurrentRegime is RockiesWeatherRegime.WinterSnowstorm or RockiesWeatherRegime.SpringUpslopeStorm
            || weather.Override is RockiesWeatherOverride.WinterSnowstorm or RockiesWeatherOverride.SpringUpslopeStorm or RockiesWeatherOverride.AlpineBlizzard;
        // Cloud-cover input is the model cloudCover everywhere: between convective cells the background cumulus field follows it
        // (open gaps stay visible); the shader adds the discrete cell towers and anvils on top. A stratus deck only forms
        // once cover is near-total (convective anvil shield above 0.70, frontal/upslope decks from 0.50).
        float overcastStratus = isHeavyStratus
            ? Math.Clamp((cloudCover - 0.50f) / 0.45f, 0.25f, 1.0f)
            : (convCount > 0
                ? Math.Clamp((cloudCover - 0.70f) / 0.30f, 0.0f, 1.0f) * 0.60f
                : Math.Clamp((cloudCover - 0.72f) / 0.28f, 0.0f, 0.70f));
        float effectiveBaseCoverage = cloudCover;
        if (convCount > 0 && !isHeavyStratus)
        {
            // The sampled cloudCover includes the blend toward each nearby convective cell, which the shader draws explicitly as
            // towers and anvils. The background cumulus field between cells is the model cover away from every cell.
            _backgroundCoverRefreshSec -= Math.Max(0.0, deltaSec);
            if (_backgroundCoverRefreshSec <= 0.0 || !_hasBackgroundCover)
            {
                _backgroundCover = SampleBackgroundCloudCover(weather, pxM, pzM, elevAslM, worldTime, convCount);
                _hasBackgroundCover = true;
                _backgroundCoverRefreshSec = 4.0;
            }
            effectiveBaseCoverage = Math.Min(cloudCover, _backgroundCover);
        }
        else
        {
            _hasBackgroundCover = false;
        }
        // [D] Continental cumulus with realistic convective depth and a separate deep stratus envelope.
        // Convective cells supply their own bases, cloud tops and anvils below.
        float cumulusDepthM = Mathf.Lerp(700.0f, 1950.0f, effectiveBaseCoverage);
        float stratusDepthM = Mathf.Lerp(2750.0f, 3550.0f, MathF.Max(effectiveBaseCoverage, overcastStratus));
        float cloudTopAsl = baseAsl + Mathf.Lerp(cumulusDepthM, stratusDepthM, overcastStratus);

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
                float cellBase = MathF.Min(baseAsl, (float)(playerElevAslM + 850.0));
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

        // 2. Query active synoptic baroclinic cold-front plane.
        Vector4 frontPlane = new Vector4(0.0f, 1.0f, 999999.0f, 0.0f);
        Vector4 frontTiming = new Vector4(30000.0f, 14000.0f, 10.0f, 0.0f);
        if (weather.TryGetActiveColdFrontGeometry(pxM, pzM, worldTime, out ColdFrontCloudGeometry front))
        {
            float frontSpeed = MathF.Max(2.0f, (float)front.FrontSpeedMps.Mps().ToDisplayDouble());
            float preLenM = MathF.Max(6000.0f, (float)front.PreDurationSeconds.Seconds().ToDisplayDouble() * frontSpeed);
            float postLenM = MathF.Max(3000.0f, (float)front.PostDurationSeconds.Seconds().ToDisplayDouble() * frontSpeed);
            frontPlane = new Vector4(
                (float)front.NormalXFrac.ToDisplayDouble(),
                (float)front.NormalZFrac.ToDisplayDouble(),
                (float)front.SignedDistMeters.Meters().ToDisplayDouble(),
                (float)front.ActivityFrac.ToDisplayDouble());
            frontTiming = new Vector4(
                preLenM,
                postLenM,
                (float)front.SquallPeakMmPerHour.MmPerHour().ToDisplayDouble(),
                frontSpeed);
        }

        // 3. Standing Chinook arch / lenticular mountain-wave locked to steady cross-ridge westerly vector (ZERO gusting!).
        float chinookWeight = (float)Math.Clamp(weather.CurrentChinookWeightFrac.ToDisplayDouble(), 0.0, 1.0);
        Vector4 chinookParams = new Vector4(chinookWeight, ChinookWaveDirX, ChinookWaveDirZ, 0.85f);

        // 4. High-altitude station pressure ratio (P / P0), 40 deg N lunar state, and Schaefer (1990) / Krisciunas & Schaefer (1991) limiting magnitude.
        double stationP = sampleAtPlayer.StationPressureKpa.Kpa().ToDisplayDouble();
        float pressureRatio = (float)Math.Clamp(stationP / 101.325, 0.55, 1.05);
        float rhFrac = (float)Math.Clamp(sampleAtPlayer.RelativeHumidityFrac.ToDisplayDouble(), 0.0, 1.0);

        LunarState lunar = weather.CurrentLunarState;
        Vector3 moonDir = new Vector3(
            (float)lunar.MoonDirXFrac.ToDisplayDouble(),
            (float)lunar.MoonDirYFrac.ToDisplayDouble(),
            (float)lunar.MoonDirZFrac.ToDisplayDouble());
        if (moonDir.LengthSquared() < 1e-6f)
            moonDir = new Vector3(0.0f, -1.0f, 0.0f);
        else
            moonDir = moonDir.Normalized();
        float moonIllum = (float)Math.Clamp(lunar.IlluminationFrac.ToDisplayDouble(), 0.0, 1.0);
        float moonFlux = (float)Math.Clamp(lunar.RelativeMoonlightFluxFrac.ToDisplayDouble(), 0.0, 1.0);
        float lstRad = (float)lunar.LocalSiderealTimeRad.ToDisplayDouble();

        // Zenith naked-eye limiting magnitude at ~3,000 m Colorado altitude:
        // ~6.35 dry new moon -> dimmed by twilight (-18/-12/-6/0 deg), moonlight skyglow, humidity, and fog haze.
        float sunElevDeg = MathF.Asin(Math.Clamp(sunDirWorld.Y, -1.0f, 1.0f)) * (180.0f / MathF.PI);
        float twilightLoss =
            0.55f * GodotMath.SmoothStep01(-18.0f, -12.0f, sunElevDeg)
            + 1.95f * GodotMath.SmoothStep01(-12.0f, -6.0f, sunElevDeg)
            + 4.50f * GodotMath.SmoothStep01(-6.0f, 0.0f, sunElevDeg)
            + 6.00f * GodotMath.SmoothStep01(-0.5f, 3.0f, sunElevDeg);
        float moonElevFactor = GodotMath.SmoothStep01(-0.02f, 0.28f, moonDir.Y);
        float moonSkyglowLoss = (2.15f * MathF.Pow(moonFlux, 0.55f)) * moonElevFactor * (1.0f - stormDarkT * 0.50f);
        float hazeLoss = 0.40f * rhFrac + 1.10f * Math.Clamp(fogDensity / 0.0020f, 0.0f, 1.0f) + 2.20f * stormDarkT;
        float altBonus = Math.Clamp((1.0f - pressureRatio) * 0.85f, 0.0f, 0.35f);
        float starLimitingMag = Math.Clamp(6.15f + altBonus - twilightLoss - moonSkyglowLoss - hazeLoss, -4.0f, 6.50f);
        float starVis = GodotMath.SmoothStep01(0.02f, -0.10f, sunDirWorld.Y) * (1.0f - overcastStratus * 0.85f);

        // 5. Pack up to 4 live lightning flash points for in-cloud storm illumination.
        int lightCount = Math.Min(activeLightningFlashes.Length, 4);
        for (int i = 0; i < 4; i++)
            _lightningFlashes[i] = i < lightCount ? activeLightningFlashes[i] : Vector4.Zero;

        _frameIndex++;
        float frameJitter = (float)((_frameIndex * 0.61803398875) % 1.0);
        var viewport = GetViewport();
        Vector2 vpSize = viewport.GetVisibleRect().Size * viewport.Scaling3DScale;
        Vector2 fullSize = vpSize.Floor();
        // The two coverage scales, two lattice warps and two texture samplers
        // have different periods. Rotate the travelled distance before reducing
        // each phase, in double precision, so every wrap is an integral tile.
        double travelM = _smoothVisualTimeSec * GeostrophicSteerSpeedMps;
        double windX = travelM * GeostrophicSteerDirX;
        double windZ = travelM * GeostrophicSteerDirZ;
        double along = 0.939693 * windX - 0.342020 * windZ;
        double across = 0.342020 * windX + 0.939693 * windZ;
        double rotatedX = 0.8660254 * windX - 0.5 * windZ;
        double rotatedZ = 0.5 * windX + 0.8660254 * windZ;
        static float LatticePhase(double v) => (float)WrapModulo(v, 64.0);
        static float TilePhase(double v) => (float)WrapModulo(v, 1.0);
        Vector4 groupPhase = new(
            LatticePhase(along / 11500.0), LatticePhase(across / 7800.0),
            LatticePhase(along / 3700.0), LatticePhase(across / 2700.0));
        Vector4 warpPhase = new(
            LatticePhase(rotatedX * 0.000053), LatticePhase(rotatedZ * 0.000053),
            LatticePhase(rotatedX * 0.000053 * 6.13), LatticePhase(rotatedZ * 0.000053 * 6.13));
        Vector4 shapePhase = new(
            TilePhase(rotatedX * 0.00024), TilePhase(rotatedZ * 0.00024),
            TilePhase(rotatedX * 0.00145), TilePhase(rotatedZ * 0.00145));
        float detailPhase = TilePhase(_smoothVisualTimeSec * 0.0012);
        Vector3 camWorldPos = new Vector3((float)playerWorldX, (float)playerElevAslM, (float)playerWorldZ);

        // Push sky shader uniforms.
        _skyMat.SetShaderParameter("u_cam_world_pos", camWorldPos);
        _skyMat.SetShaderParameter("u_group_phase", groupPhase);
        _skyMat.SetShaderParameter("u_warp_phase", warpPhase);
        _skyMat.SetShaderParameter("u_shape_phase", shapePhase);
        _skyMat.SetShaderParameter("u_detail_phase", detailPhase);
        _skyMat.SetShaderParameter("u_frame_jitter", frameJitter);
        var camera = viewport.GetCamera3D();
        if (camera != null && fullSize.Y > 0.0f)
            _skyMat.SetShaderParameter("u_cloud_pixel_angle",
                2.0f / (MathF.Abs(camera.GetCameraProjection().Y.Y) * fullSize.Y));
        _skyMat.SetShaderParameter("u_sky_res_size", fullSize);
        _skyMat.SetShaderParameter("u_sun_dir", sunDirWorld);
        _skyMat.SetShaderParameter("u_sun_color", new Vector3(sunColor.R, sunColor.G, sunColor.B));
        _skyMat.SetShaderParameter("u_sun_energy", sunEnergy);
        _skyMat.SetShaderParameter("u_pressure_ratio", pressureRatio);
        _skyMat.SetShaderParameter("u_sky_top_tint", new Vector3(skyTop.R, skyTop.G, skyTop.B));
        _skyMat.SetShaderParameter("u_sky_horizon_tint", new Vector3(skyHorizon.R, skyHorizon.G, skyHorizon.B));
        _skyMat.SetShaderParameter("u_ground_horizon_col", new Vector3(groundHorizon.R, groundHorizon.G, groundHorizon.B));
        _skyMat.SetShaderParameter("u_ground_bottom_col", new Vector3(groundBottom.R, groundBottom.G, groundBottom.B));
        _skyMat.SetShaderParameter("u_fog_color", new Vector3(fogColor.R, fogColor.G, fogColor.B));
        _skyMat.SetShaderParameter("u_clear_air_sigma", clearAirSigmaPerM);
        _skyMat.SetShaderParameter("u_sky_energy_mult", skyEnergyMult);
        _skyMat.SetShaderParameter("u_storm_dark_t", stormDarkT);
        _skyMat.SetShaderParameter("u_flash_boost", flashBoost);
        _skyMat.SetShaderParameter("u_star_visibility", starVis);
        _skyMat.SetShaderParameter("u_lst_rad", lstRad);
        _skyMat.SetShaderParameter("u_moon_dir", moonDir);
        _skyMat.SetShaderParameter("u_moon_illum", moonIllum);
        _skyMat.SetShaderParameter("u_moon_flux", moonFlux);
        _skyMat.SetShaderParameter("u_star_limiting_mag", starLimitingMag);
        _skyMat.SetShaderParameter("u_local_adaptation_lux", MathF.Max(0.0f, localAdaptationLux));
        _skyMat.SetShaderParameter("u_lcl_asl_m", baseAsl);
        _skyMat.SetShaderParameter("u_cloud_top_asl_m", cloudTopAsl);
        _skyMat.SetShaderParameter("u_base_coverage", effectiveBaseCoverage);
        _skyMat.SetShaderParameter("u_overcast_stratus", overcastStratus);
        _skyMat.SetShaderParameter("u_conv_count", convCount);
        _skyMat.SetShaderParameter("u_conv_pos_rad", _convPosRad);
        _skyMat.SetShaderParameter("u_conv_meta", _convMeta);
        _skyMat.SetShaderParameter("u_conv_anvil", _convAnvil);
        _skyMat.SetShaderParameter("u_front_plane", frontPlane);
        _skyMat.SetShaderParameter("u_front_timing", frontTiming);
        _skyMat.SetShaderParameter("u_chinook_params", chinookParams);
        _skyMat.SetShaderParameter("u_lightning_count", lightCount);
        _skyMat.SetShaderParameter("u_lightning_flashes", _lightningFlashes);

        // Snap ground cloud shadow window origin to exact 16 m texel increments so ground shadows never shimmer.
        double shadowWorldOriginX = Math.Floor((playerWorldX - ShadowSpanMeters * 0.5) / ShadowTexelMeters) * ShadowTexelMeters;
        double shadowWorldOriginZ = Math.Floor((playerWorldZ - ShadowSpanMeters * 0.5) / ShadowTexelMeters) * ShadowTexelMeters;
        // Ramp cloud shadow strength smoothly down under heavy overcast (blizzards, winter/spring storms, monsoon)
        // because globalSunBeamFrac already attenuates direct sunlight under solid overcast (prevents quadruple-darkening!).
        float overcastShadowFade = 1.0f - GodotMath.SmoothStep01(0.58f, 0.92f, cloudCover) * 0.88f;
        float stormShadowFade = 1.0f - stormDarkT * 0.85f;
        float shadowStrength = GodotMath.SmoothStep01(0.03f, 0.16f, sunDirWorld.Y) * MathF.Min(overcastShadowFade, stormShadowFade);
        CloudShadowOriginSpan = new Vector4(
            (float)(shadowWorldOriginX - originX),
            (float)(shadowWorldOriginZ - originZ),
            1.0f / ShadowSpanMeters,
            shadowStrength);
        if (_hasGlobalShadowOrigin)
            RenderingServer.GlobalShaderParameterSet("u_cloud_shadow_origin_span", CloudShadowOriginSpan);

        // Throttle 256x256 shadow viewport redraws to ~12 Hz (or immediate on origin snap / large sun shift).
        _shadowCooldownSec = Math.Max(0.0, _shadowCooldownSec - Math.Max(0.0, deltaSec));
        bool originSnapped = double.IsNaN(_lastShadowOriginWorldX)
            || Math.Abs(shadowWorldOriginX - _lastShadowOriginWorldX) > 0.5
            || Math.Abs(shadowWorldOriginZ - _lastShadowOriginWorldZ) > 0.5;
        bool sunMoved = _lastShadowSunDir.DistanceSquaredTo(sunDirWorld) > 0.0004f;
        if (originSnapped || sunMoved || _shadowCooldownSec <= 0.0)
        {
            _shadowMat.SetShaderParameter("u_shadow_world_origin_xz", new Vector2((float)shadowWorldOriginX, (float)shadowWorldOriginZ));
            _shadowMat.SetShaderParameter("u_shadow_span_m", ShadowSpanMeters);
            _shadowMat.SetShaderParameter("u_ref_ground_asl_m", (float)playerElevAslM);
            // Match the receiver transform to this map's plane and ray until the next redraw.
            // The shadow pass is inactive when the Sun's vertical component is <= 0.03.
            Vector3 shadowRay = sunDirWorld.Y > 0.03f
                ? new Vector3(sunDirWorld.X / sunDirWorld.Y, (float)playerElevLocalM, sunDirWorld.Z / sunDirWorld.Y)
                : Vector3.Zero;
            RenderingServer.GlobalShaderParameterSet("u_cloud_shadow_ray", shadowRay);
            _shadowMat.SetShaderParameter("u_sun_dir", sunDirWorld);
            _shadowMat.SetShaderParameter("u_group_phase", groupPhase);
            _shadowMat.SetShaderParameter("u_warp_phase", warpPhase);
            _shadowMat.SetShaderParameter("u_shape_phase", shapePhase);
            _shadowMat.SetShaderParameter("u_lcl_asl_m", baseAsl);
            _shadowMat.SetShaderParameter("u_cloud_top_asl_m", cloudTopAsl);
            _shadowMat.SetShaderParameter("u_base_coverage", effectiveBaseCoverage);
            _shadowMat.SetShaderParameter("u_overcast_stratus", overcastStratus);
            _shadowMat.SetShaderParameter("u_storm_dark_t", stormDarkT);
            _shadowMat.SetShaderParameter("u_detail_phase", detailPhase);
            _shadowMat.SetShaderParameter("u_conv_count", convCount);
            _shadowMat.SetShaderParameter("u_conv_pos_rad", _convPosRad);
            _shadowMat.SetShaderParameter("u_conv_meta", _convMeta);
            _shadowMat.SetShaderParameter("u_conv_anvil", _convAnvil);
            _shadowMat.SetShaderParameter("u_front_plane", frontPlane);
            _shadowMat.SetShaderParameter("u_front_timing", frontTiming);
            _shadowMat.SetShaderParameter("u_cam_world_pos", camWorldPos);
            _shadowMat.SetShaderParameter("u_chinook_params", chinookParams);

            _shadowViewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
            _lastShadowOriginWorldX = shadowWorldOriginX;
            _lastShadowOriginWorldZ = shadowWorldOriginZ;
            _lastShadowSunDir = sunDirWorld;
            _shadowCooldownSec = ShadowRefreshIntervalSec;
        }
    }

    private float SampleBackgroundCloudCover(
        RockiesWeatherModel weather, Meter pxM, Meter pzM, Meter elevAslM, WorldTimeSeconds worldTime, int convCount)
    {
        // Ring of far-field samples (20 km) around the player; keep the sample farthest from every active convective cell.
        float best = 1.0f;
        float bestMinDist = -1.0f;
        for (int i = 0; i < 8; i++)
        {
            double a = i * (Math.PI / 4.0);
            double sx = pxM.Meters().ToDisplayDouble() + 20000.0 * Math.Cos(a);
            double sz = pzM.Meters().ToDisplayDouble() + 20000.0 * Math.Sin(a);
            float minDist = float.MaxValue;
            for (int c = 0; c < convCount; c++)
            {
                double dx = sx - _convCells[c].CenterXMeters.Meters().ToDisplayDouble();
                double dz = sz - _convCells[c].CenterZMeters.Meters().ToDisplayDouble();
                minDist = MathF.Min(minDist, (float)Math.Sqrt(dx * dx + dz * dz));
            }
            if (minDist > bestMinDist)
            {
                bestMinDist = minDist;
                RockiesWeatherSample s = weather.SampleAt(Meter.Create(sx), Meter.Create(sz), elevAslM, worldTime);
                best = (float)Math.Clamp(s.CloudCoverFrac.ToDisplayDouble(), 0.0, 1.0);
            }
        }
        return best;
    }

    private static Texture2D LoadSkyMap(string filename)
    {
        using var image = Image.LoadFromFile(ProjectSettings.GlobalizePath($"res://assets/astronomy/{filename}"));
        image.GenerateMipmaps();
        return ImageTexture.CreateFromImage(image);
    }

    private static void EnsureShaders()
    {
        if (s_skyShader == null)
            s_skyShader = ResourceLoader.Load<Shader>("res://Shaders/rockies_sky_clouds.gdshader");
        if (s_shadowShader == null)
            s_shadowShader = ResourceLoader.Load<Shader>("res://Shaders/cloud_shadow_map.gdshader");
    }

    private static void EnsureNoiseTextures(string bakedAssetsDir)
    {
        if (s_shapeTex != null && s_detailTex != null && s_blueNoiseTex != null)
            return;

        byte[] shapeBytes = null;
        byte[] detailBytes = null;
        byte[] blueBytes = null;

        // 1. Check baked Play assets directory first (zero generation cost in Play builds).
        if (!string.IsNullOrWhiteSpace(bakedAssetsDir))
        {
            string bakedFile = Path.Combine(bakedAssetsDir, NoiseCacheFileName);
            TryReadNoiseCache(bakedFile, out shapeBytes, out detailBytes, out blueBytes);
        }

        // 2. Fallback to persistent user cache.
        string userCachePath = ProjectSettings.GlobalizePath($"user://{NoiseCacheFileName}");
        if (shapeBytes == null)
            TryReadNoiseCache(userCachePath, out shapeBytes, out detailBytes, out blueBytes);

        // 3. Deterministic parallel generation on first run (~0.4 s) + persist binary cache.
        if (shapeBytes == null)
        {
            GenerateNoiseArrays(out shapeBytes, out detailBytes, out blueBytes);
            try
            {
                string dir = Path.GetDirectoryName(userCachePath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                WriteNoiseCache(userCachePath, shapeBytes, detailBytes, blueBytes);
            }
            catch
            {
                // Non-fatal: textures remain resident in memory even if cache path is read-only.
            }
        }

        // Cache the low-frequency value-noise lattice. The GPU interpolates eight corners in
        // one texture lookup per octave, including on the four secondary sun rays.
        const int latticeSize = 64;
        var lattice = new byte[latticeSize * latticeSize * latticeSize];
        for (int z = 0; z < latticeSize; z++)
        for (int y = 0; y < latticeSize; y++)
        for (int x = 0; x < latticeSize; x++)
        {
            int sx = x < latticeSize / 2 ? x : x - latticeSize;
            int sy = y < latticeSize / 2 ? y : y - latticeSize;
            int sz = z < latticeSize / 2 ? z : z - latticeSize;
            // Same hash as the procedural value-noise field, sampled at signed lattice nodes.
            static float Fract(float value) => value - MathF.Floor(value);
            var p = new Vector3(Fract(sx * 443.8975f), Fract(sy * 397.2973f), Fract(sz * 491.1871f));
            float dot = p.Dot(new Vector3(p.Y, p.X, p.Z) + Vector3.One * 19.19f);
            lattice[(z * latticeSize + y) * latticeSize + x] = ToByte(Fract(((p.X + dot) + (p.Y + dot)) * (p.Z + dot)));
        }
        s_cloudLattice = CreateVolumeTexture3D(lattice, latticeSize, Image.Format.R8, 1);
        s_shapeTex = CreateVolumeTexture3D(shapeBytes, ShapeVolumeSize, Image.Format.Rgba8, 4);
        s_detailTex = CreateVolumeTexture3D(detailBytes, DetailVolumeSize, Image.Format.Rgb8, 3);

        Image blueImg = Image.CreateFromData(BlueNoiseSize, BlueNoiseSize, false, Image.Format.Rg8, blueBytes);
        s_blueNoiseTex = ImageTexture.CreateFromImage(blueImg);
    }

    private static ImageTexture3D CreateVolumeTexture3D(byte[] raw, int size, Image.Format format, int channels)
    {
        var slices = new global::Godot.Collections.Array<Image>();
        byte[] cur = raw;
        int curSize = size;
        while (curSize >= 1)
        {
            int sliceByteLen = curSize * curSize * channels;
            var sliceBuf = new byte[sliceByteLen];
            for (int z = 0; z < curSize; z++)
            {
                Buffer.BlockCopy(cur, z * sliceByteLen, sliceBuf, 0, sliceByteLen);
                slices.Add(Image.CreateFromData(curSize, curSize, false, format, sliceBuf));
            }
            if (curSize == 1)
                break;

            int nextSize = curSize >> 1;
            var next = new byte[nextSize * nextSize * nextSize * channels];
            int curRowStride = curSize * channels;
            int curSliceStride = curSize * curRowStride;
            for (int nz = 0; nz < nextSize; nz++)
            {
                int z0 = nz * 2;
                int z1 = z0 + 1;
                for (int ny = 0; ny < nextSize; ny++)
                {
                    int y0 = ny * 2;
                    int y1 = y0 + 1;
                    for (int nx = 0; nx < nextSize; nx++)
                    {
                        int x0 = nx * 2;
                        int x1 = x0 + 1;
                        int dstOff = ((nz * nextSize + ny) * nextSize + nx) * channels;
                        int i000 = z0 * curSliceStride + y0 * curRowStride + x0 * channels;
                        int i100 = z0 * curSliceStride + y0 * curRowStride + x1 * channels;
                        int i010 = z0 * curSliceStride + y1 * curRowStride + x0 * channels;
                        int i110 = z0 * curSliceStride + y1 * curRowStride + x1 * channels;
                        int i001 = z1 * curSliceStride + y0 * curRowStride + x0 * channels;
                        int i101 = z1 * curSliceStride + y0 * curRowStride + x1 * channels;
                        int i011 = z1 * curSliceStride + y1 * curRowStride + x0 * channels;
                        int i111 = z1 * curSliceStride + y1 * curRowStride + x1 * channels;
                        for (int c = 0; c < channels; c++)
                        {
                            int sum = cur[i000 + c] + cur[i100 + c] + cur[i010 + c] + cur[i110 + c]
                                    + cur[i001 + c] + cur[i101 + c] + cur[i011 + c] + cur[i111 + c];
                            next[dstOff + c] = (byte)((sum + 4) >> 3);
                        }
                    }
                }
            }
            cur = next;
            curSize = nextSize;
        }
        var tex = new ImageTexture3D();
        Error err = tex.Create(format, size, size, size, useMipmaps: true, data: slices);
        if (err != Error.Ok)
            GD.PushError($"[RockiesSkyClouds3D] ImageTexture3D.Create({size}^3, useMipmaps: true) failed: {err}");
        return tex;
    }

    private static bool TryReadNoiseCache(string path, out byte[] shapeBytes, out byte[] detailBytes, out byte[] blueBytes)
    {
        shapeBytes = null;
        detailBytes = null;
        blueBytes = null;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return false;

        int expectedShape = ShapeVolumeSize * ShapeVolumeSize * ShapeVolumeSize * 4;
        int expectedDetail = DetailVolumeSize * DetailVolumeSize * DetailVolumeSize * 3;
        int expectedBlue = BlueNoiseSize * BlueNoiseSize * 2;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read);
            using var br = new BinaryReader(fs);
            uint magic = br.ReadUInt32();
            int version = br.ReadInt32();
            int sLen = br.ReadInt32();
            int dLen = br.ReadInt32();
            int bLen = br.ReadInt32();
            if (magic != CacheMagic || version != CacheFormatVersion
                || sLen != expectedShape || dLen != expectedDetail || bLen != expectedBlue)
                return false;

            shapeBytes = br.ReadBytes(sLen);
            detailBytes = br.ReadBytes(dLen);
            blueBytes = br.ReadBytes(bLen);
            return shapeBytes.Length == expectedShape && detailBytes.Length == expectedDetail && blueBytes.Length == expectedBlue;
        }
        catch
        {
            shapeBytes = null;
            detailBytes = null;
            blueBytes = null;
            return false;
        }
    }

    private static void WriteNoiseCache(string path, byte[] shapeBytes, byte[] detailBytes, byte[] blueBytes)
    {
        string tmpPath = $"{path}.{System.Environment.ProcessId}.tmp";
        using (var fs = new FileStream(tmpPath, FileMode.Create, System.IO.FileAccess.Write, FileShare.None))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write(CacheMagic);
            bw.Write(CacheFormatVersion);
            bw.Write(shapeBytes.Length);
            bw.Write(detailBytes.Length);
            bw.Write(blueBytes.Length);
            bw.Write(shapeBytes);
            bw.Write(detailBytes);
            bw.Write(blueBytes);
        }
        File.Move(tmpPath, path, overwrite: true);
    }

    /// <summary>
    /// Generates deterministic tileable 128^3 RGBA8 Perlin-Worley + 3-octave Worley FBM shape volume,
    /// 64^3 RGB8 3-octave Worley billow-erosion volume, and 128^2 RG8 golden-ratio blue noise.
    /// </summary>
    private static void GenerateNoiseArrays(out byte[] shapeBytes, out byte[] detailBytes, out byte[] blueBytes)
    {
        shapeBytes = new byte[ShapeVolumeSize * ShapeVolumeSize * ShapeVolumeSize * 4];
        detailBytes = new byte[DetailVolumeSize * DetailVolumeSize * DetailVolumeSize * 3];
        blueBytes = new byte[BlueNoiseSize * BlueNoiseSize * 2];

        byte[] localShape = shapeBytes;
        int shapeVoxels = ShapeVolumeSize * ShapeVolumeSize * ShapeVolumeSize;
        float[] perlinWorley = new float[shapeVoxels];
        Parallel.For(0, ShapeVolumeSize, z =>
        {
            float fz = (z + 0.5f) / ShapeVolumeSize;
            int zOff = z * ShapeVolumeSize * ShapeVolumeSize * 4;
            for (int y = 0; y < ShapeVolumeSize; y++)
            {
                float fy = (y + 0.5f) / ShapeVolumeSize;
                int rowOff = zOff + y * ShapeVolumeSize * 4;
                for (int x = 0; x < ShapeVolumeSize; x++)
                {
                    float fx = (x + 0.5f) / ShapeVolumeSize;
                    float perlin = TileablePerlinFbm3D(fx, fy, fz, baseFreq: 4, octaves: 5, seed: 101u);
                    float w0 = 1.0f - TileableWorley3D(fx, fy, fz, period: 4, seed: 211u);
                    float w1 = 1.0f - TileableWorley3D(fx, fy, fz, period: 8, seed: 307u);
                    float w2 = 1.0f - TileableWorley3D(fx, fy, fz, period: 16, seed: 401u);
                    float w3 = 1.0f - TileableWorley3D(fx, fy, fz, period: 32, seed: 503u);

                    // High-contrast Schneider Perlin-Worley channel packing:
                    // R = billowing Perlin-Worley cauliflower base (rank-normalized below), G/B/A = increasing-frequency Worley billow octaves.
                    float wFbm = 0.625f * w1 + 0.25f * w2 + 0.125f * w3;
                    float worleyBase = 0.52f * w0 + 0.48f * wFbm;
                    float pw = Remap01(perlin, (1.0f - worleyBase) * 0.70f, 1.0f);
                    perlinWorley[(z * ShapeVolumeSize + y) * ShapeVolumeSize + x] = pw * 0.55f + wFbm * 0.45f;
                    float gVal = w1 * 0.65f + w2 * 0.35f;
                    float bVal = w2 * 0.65f + w3 * 0.35f;
                    float aVal = w3;

                    int idx = rowOff + x * 4;
                    localShape[idx + 1] = ToByte(gVal);
                    localShape[idx + 2] = ToByte(bVal);
                    localShape[idx + 3] = ToByte(aVal);
                }
            }
        });

        // Rank (percentile) normalization: Perlin-Worley values pile up around 0.4 and never exceed ~0.78, so a raw
        // threshold of (1 - coverage) selects no volume at all for low coverage. Storing each voxel's percentile makes R
        // uniform on [0, 1], so a threshold of (1 - c) selects exactly the fraction c of the volume.
        RankNormalize(perlinWorley, out float[] percentile);
        for (int i = 0; i < shapeVoxels; i++)
            localShape[i * 4] = ToByte(percentile[i]);

        byte[] localDetail = detailBytes;
        Parallel.For(0, DetailVolumeSize, z =>
        {
            float fz = (z + 0.5f) / DetailVolumeSize;
            int zOff = z * DetailVolumeSize * DetailVolumeSize * 3;
            for (int y = 0; y < DetailVolumeSize; y++)
            {
                float fy = (y + 0.5f) / DetailVolumeSize;
                int rowOff = zOff + y * DetailVolumeSize * 3;
                for (int x = 0; x < DetailVolumeSize; x++)
                {
                    float fx = (x + 0.5f) / DetailVolumeSize;
                    float w0 = 1.0f - TileableWorley3D(fx, fy, fz, period: 8, seed: 613u);
                    float w1 = 1.0f - TileableWorley3D(fx, fy, fz, period: 16, seed: 719u);
                    float w2 = 1.0f - TileableWorley3D(fx, fy, fz, period: 32, seed: 821u);

                    int idx = rowOff + x * 3;
                    localDetail[idx + 0] = ToByte(w0);
                    localDetail[idx + 1] = ToByte(w1);
                    localDetail[idx + 2] = ToByte(w2);
                }
            }
        });

        // Spatially decorrelated 128x128 RG8 interleaved gradient / R2 low-discrepancy blue-noise dither.
        for (int y = 0; y < BlueNoiseSize; y++)
        {
            for (int x = 0; x < BlueNoiseSize; x++)
            {
                float ign = (52.9829189f * Fract(0.06711056f * x + 0.00583715f * y)) % 1.0f;
                float ign2 = (52.9829189f * Fract(0.06711056f * (x + 37) + 0.00583715f * (y + 73))) % 1.0f;
                int idx = (y * BlueNoiseSize + x) * 2;
                blueBytes[idx + 0] = ToByte(ign);
                blueBytes[idx + 1] = ToByte(ign2);
            }
        }
    }

    /// <summary>
    /// Maps every value to its empirical percentile in <paramref name="values"/> (equal values share the mean rank of their
    /// group), so the output is uniformly distributed on [0, 1]. Deterministic and independent of thread scheduling.
    /// </summary>
    internal static void RankNormalize(float[] values, out float[] percentile)
    {
        int n = values.Length;
        var order = new int[n];
        for (int i = 0; i < n; i++)
            order[i] = i;
        float[] keys = (float[])values.Clone();
        Array.Sort(keys, order);

        percentile = new float[n];
        int start = 0;
        while (start < n)
        {
            int end = start;
            while (end + 1 < n && keys[end + 1] == keys[start])
                end++;
            float rank = 0.5f * (start + end) / MathF.Max(n - 1, 1);
            for (int k = start; k <= end; k++)
                percentile[order[k]] = rank;
            start = end + 1;
        }
    }

    private static float TileableWorley3D(float u, float v, float w, int period, uint seed)
    {
        float px = u * period;
        float py = v * period;
        float pz = w * period;
        int ix = (int)MathF.Floor(px);
        int iy = (int)MathF.Floor(py);
        int iz = (int)MathF.Floor(pz);
        float fx = px - ix;
        float fy = py - iy;
        float fz = pz - iz;

        float minDistSq = 9.0f;
        for (int dz = -1; dz <= 1; dz++)
        {
            int cz = PositiveMod(iz + dz, period);
            for (int dy = -1; dy <= 1; dy++)
            {
                int cy = PositiveMod(iy + dy, period);
                for (int dx = -1; dx <= 1; dx++)
                {
                    int cx = PositiveMod(ix + dx, period);
                    uint h = Hash3(cx, cy, cz, seed);
                    float ox = (h & 0x3FFu) / 1024.0f;
                    float oy = ((h >> 10) & 0x3FFu) / 1024.0f;
                    float oz = ((h >> 20) & 0x3FFu) / 1024.0f;
                    float rx = dx + ox - fx;
                    float ry = dy + oy - fy;
                    float rz = dz + oz - fz;
                    float dSq = rx * rx + ry * ry + rz * rz;
                    if (dSq < minDistSq)
                        minDistSq = dSq;
                }
            }
        }
        return Math.Clamp(MathF.Sqrt(minDistSq), 0.0f, 1.0f);
    }

    private static float TileablePerlinFbm3D(float u, float v, float w, int baseFreq, int octaves, uint seed)
    {
        float sum = 0.0f;
        float amp = 0.5f;
        float norm = 0.0f;
        int freq = baseFreq;
        for (int o = 0; o < octaves; o++)
        {
            sum += amp * TileableValueNoise3D(u, v, w, freq, seed + (uint)o * 97u);
            norm += amp;
            amp *= 0.5f;
            freq *= 2;
        }
        return sum / MathF.Max(norm, 1e-5f);
    }

    private static float TileableValueNoise3D(float u, float v, float w, int period, uint seed)
    {
        float px = u * period;
        float py = v * period;
        float pz = w * period;
        int x0 = (int)MathF.Floor(px);
        int y0 = (int)MathF.Floor(py);
        int z0 = (int)MathF.Floor(pz);
        float fx = px - x0;
        float fy = py - y0;
        float fz = pz - z0;
        float sx = fx * fx * (3.0f - 2.0f * fx);
        float sy = fy * fy * (3.0f - 2.0f * fy);
        float sz = fz * fz * (3.0f - 2.0f * fz);

        int ix0 = PositiveMod(x0, period);
        int iy0 = PositiveMod(y0, period);
        int iz0 = PositiveMod(z0, period);
        int ix1 = PositiveMod(x0 + 1, period);
        int iy1 = PositiveMod(y0 + 1, period);
        int iz1 = PositiveMod(z0 + 1, period);

        float c000 = HashUnit(ix0, iy0, iz0, seed);
        float c100 = HashUnit(ix1, iy0, iz0, seed);
        float c010 = HashUnit(ix0, iy1, iz0, seed);
        float c110 = HashUnit(ix1, iy1, iz0, seed);
        float c001 = HashUnit(ix0, iy0, iz1, seed);
        float c101 = HashUnit(ix1, iy0, iz1, seed);
        float c011 = HashUnit(ix0, iy1, iz1, seed);
        float c111 = HashUnit(ix1, iy1, iz1, seed);

        float c00 = c000 + (c100 - c000) * sx;
        float c10 = c010 + (c110 - c010) * sx;
        float c01 = c001 + (c101 - c001) * sx;
        float c11 = c011 + (c111 - c011) * sx;
        float c0 = c00 + (c10 - c00) * sy;
        float c1 = c01 + (c11 - c01) * sy;
        return c0 + (c1 - c0) * sz;
    }

    private static uint Hash3(int x, int y, int z, uint seed)
    {
        uint h = seed ^ ((uint)x * 0x27D4EB2Du) ^ ((uint)y * 0x165667B1u) ^ ((uint)z * 0x9E3779B9u);
        h ^= h >> 16;
        h *= 0x85EBCA6Bu;
        h ^= h >> 13;
        h *= 0xC2B2AE35u;
        return h ^ (h >> 16);
    }

    private static float HashUnit(int x, int y, int z, uint seed)
        => (Hash3(x, y, z, seed) & 0xFFFFFFu) / 16777216.0f;

    private static int PositiveMod(int a, int m)
    {
        int r = a % m;
        return r < 0 ? r + m : r;
    }

    private static double WrapModulo(double v, double mod)
    {
        double r = v % mod;
        return r < 0.0 ? r + mod : r;
    }

    private static float Fract(float v) => v - MathF.Floor(v);

    private static float Remap01(float v, float lo, float hi)
        => Math.Clamp((v - lo) / MathF.Max(hi - lo, 1e-4f), 0.0f, 1.0f);

    private static byte ToByte(float v)
        => (byte)Math.Clamp((int)MathF.Round(Math.Clamp(v, 0.0f, 1.0f) * 255.0f), 0, 255);
}
