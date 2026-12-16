using System;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// GPU Forward+ volumetric 3D precipitation (snowflakes, sleet, rain) and blowing-snow
/// spindrift renderer driven by <see cref="PrecipitationDynamicsSample"/>,
/// <see cref="RockiesWindField"/>, and <see cref="MicroShelterField"/>.
/// Zero per-particle CPU loops; all toroidal advection, flutter, curl turbulence,
/// slope-hugging spindrift, and velocity stretching execute in vertex shaders.
/// </summary>
public sealed partial class Precipitation3D : Node3D
{
    public const int NearMaxInstances = 65536;
    public const int MidMaxInstances = 81920;
    public const int FarMaxInstances = 49152;
    public const int SpindriftMaxInstances = 8192;

    private readonly struct PrecipTierConfig
    {
        public readonly string LayerName;
        public readonly int MaxInstances;
        public readonly Vector3 BoxSize;
        public readonly Vector2 AloftRange;
        public readonly Vector2 FadeRange;
        public readonly Vector2 MinWidthPx;
        public readonly float MinCoverageAlpha;
        public readonly float MaxStretch;
        public readonly float AlphaMin;
        public readonly float AlphaSpan;
        public readonly float FwdBias;
        public readonly float CenterOffsetY;
        public readonly float DensityAlphaBase;
        public readonly float DensityAlphaScale;

        public PrecipTierConfig(
            string layerName,
            int maxInstances,
            Vector3 boxSize,
            Vector2 aloftRange,
            Vector2 fadeRange,
            Vector2 minWidthPx,
            float minCoverageAlpha,
            float maxStretch,
            float alphaMin,
            float alphaSpan,
            float fwdBias,
            float centerOffsetY,
            float densityAlphaBase,
            float densityAlphaScale)
        {
            LayerName = layerName;
            MaxInstances = maxInstances;
            BoxSize = boxSize;
            AloftRange = aloftRange;
            FadeRange = fadeRange;
            MinWidthPx = minWidthPx;
            MinCoverageAlpha = minCoverageAlpha;
            MaxStretch = maxStretch;
            AlphaMin = alphaMin;
            AlphaSpan = alphaSpan;
            FwdBias = fwdBias;
            CenterOffsetY = centerOffsetY;
            DensityAlphaBase = densityAlphaBase;
            DensityAlphaScale = densityAlphaScale;
        }
    }

    private struct PrecipTier
    {
        public PrecipTierConfig Config;
        public MultiMeshInstance3D Layer;
        public ShaderMaterial Material;
    }

    // Near stays 100% in local canopy/surface wind; Mid/Far couple aloft synoptic wind only in upper bands.
    // Per-tier screen-space pixel floor, coverage floor, and max stretch keep Near crisp, Mid layered, and Far individual.
    private static readonly PrecipTierConfig[] TierConfigs =
    {
        new(
            layerName: "PrecipNearLayer",
            maxInstances: NearMaxInstances,
            boxSize: new Vector3(16.0f, 10.0f, 16.0f),
            aloftRange: new Vector2(0.0f, 0.0f),
            fadeRange: new Vector2(0.65f, 1.55f),
            minWidthPx: new Vector2(2.8f, 2.0f),
            minCoverageAlpha: 0.28f,
            maxStretch: 5.5f,
            alphaMin: 0.58f,
            alphaSpan: 0.42f,
            fwdBias: 0.24f,
            centerOffsetY: 1.0f,
            densityAlphaBase: 0.78f,
            densityAlphaScale: 0.22f),
        new(
            layerName: "PrecipMidLayer",
            maxInstances: MidMaxInstances,
            boxSize: new Vector3(44.0f, 24.0f, 44.0f),
            aloftRange: new Vector2(0.0f, 0.50f),
            fadeRange: new Vector2(4.0f, 9.0f),
            minWidthPx: new Vector2(2.4f, 1.8f),
            minCoverageAlpha: 0.20f,
            maxStretch: 5.0f,
            alphaMin: 0.52f,
            alphaSpan: 0.48f,
            fwdBias: 0.34f,
            centerOffsetY: 1.8f,
            densityAlphaBase: 0.70f,
            densityAlphaScale: 0.26f),
        new(
            layerName: "PrecipFarLayer",
            maxInstances: FarMaxInstances,
            boxSize: new Vector3(104.0f, 64.0f, 104.0f),
            aloftRange: new Vector2(0.0f, 0.75f),
            fadeRange: new Vector2(16.0f, 26.0f),
            minWidthPx: new Vector2(2.0f, 1.6f),
            minCoverageAlpha: 0.11f,
            maxStretch: 3.5f,
            alphaMin: 0.46f,
            alphaSpan: 0.50f,
            fwdBias: 0.35f,
            centerOffsetY: 6.0f,
            densityAlphaBase: 0.44f,
            densityAlphaScale: 0.24f),
    };

    private static readonly Vector3 SpindriftBoxSize = new(36.0f, 5.5f, 36.0f);

    private const int SurfaceGridSize = 128;
    private const int CoarseSurfaceGridSize = 64;
    private const float SurfaceSpanMeters = 64.0f;
    private const float SurfaceRebuildMoveThresholdM = 2.5f;
    private const double SurfaceSlowRebuildIntervalSec = 0.35;
    private const float SurfaceSentinelY = -10000.0f;

    /// <summary>Solid obstacle / canopy wake footprint splatted onto the local 128x128 (0.5 m/texel) field.</summary>
    public readonly struct PrecipObstacle
    {
        public readonly double WorldXMeters;
        public readonly double WorldZMeters;
        public readonly float BaseYMeters;
        public readonly float SolidRadiusMeters;
        public readonly float SolidHeightMeters;
        public readonly float CanopyRadiusMeters;
        public readonly float CanopyHeightMeters;
        public readonly float WakePorosityFrac;
        public readonly float OverheadLaiPeak;

        public PrecipObstacle(
            double worldXMeters,
            double worldZMeters,
            float baseYMeters,
            float solidRadiusMeters,
            float solidHeightMeters,
            float canopyRadiusMeters,
            float canopyHeightMeters,
            float wakePorosityFrac,
            float overheadLaiPeak)
        {
            WorldXMeters = worldXMeters;
            WorldZMeters = worldZMeters;
            BaseYMeters = baseYMeters;
            SolidRadiusMeters = solidRadiusMeters;
            SolidHeightMeters = solidHeightMeters;
            CanopyRadiusMeters = canopyRadiusMeters;
            CanopyHeightMeters = canopyHeightMeters;
            WakePorosityFrac = wakePorosityFrac;
            OverheadLaiPeak = overheadLaiPeak;
        }
    }

    // Per-instance slip is k/32 and aloft blend is m/4 (product is integer/128), so local and synoptic wind offsets
    // repeat identically after 128 * boxSize; fall-speed and spindrift multipliers are k/32 (repeat after 32 * boxSize).
    private const double SlipQuantumCount = 32.0;
    private const double AloftQuantumCount = 4.0;
    private const double WindWrapQuantumCount = SlipQuantumCount * AloftQuantumCount;
    private const double TwoPiRad = Math.PI * 2.0;
    // Every shader time constant is a multiple of 0.01 rad/s, so sin/cos arguments repeat exactly every 2*pi*100 s.
    private const double ShaderTimePeriodSec = TwoPiRad * 100.0;
    // Spindrift noise lattice is 64 cells wide; 640 s*0.65 scroll units is a whole period for both octaves.
    private const double SpindriftNoiseScrollRate = 0.65;
    private const double SpindriftNoiseScrollPeriod = 640.0;
    private const double FlutterSecondHarmonicRatio = 1.37;

    private readonly PrecipTier[] _tiers = new PrecipTier[3];
    private Shader _precipShader = null!;
    private Shader _spindriftShader = null!;
    private MultiMeshInstance3D _spindriftLayer = null!;
    private ShaderMaterial _spindriftMaterial = null!;

    private Image _surfaceImage = null!;
    private ImageTexture _surfaceTex = null!;
    private Image _windFieldImage = null!;
    private ImageTexture _windFieldTex = null!;

    // Coarse 65x65 (1.0 m) terrain+snow samples upsampled onto 128x128 (0.5 m/texel) before crisp 0.5 m obstacle splatting.
    private readonly float[] _coarseSurfaceRg = new float[(CoarseSurfaceGridSize + 1) * (CoarseSurfaceGridSize + 1) * 2];
    private readonly float[] _baseSurfaceRg = new float[SurfaceGridSize * SurfaceGridSize * 2];
    // Four floats per texel (Rgbaf): R = surface Y, G = snow depth (m), B = premultiplied solid height above surface (solidH * mask), A = solid/shadow mask [0..1].
    private readonly float[] _surfaceGrid = new float[SurfaceGridSize * SurfaceGridSize * 4];
    private readonly byte[] _surfaceBytes = new byte[SurfaceGridSize * SurfaceGridSize * 4 * sizeof(float)];
    // Four floats per texel (Rgbaf): R = disrupted vx (m/s), G = disrupted vz (m/s), B = wake turbulence [0..1], A = Beer-Lambert overhead canopy interception [0..1].
    private readonly float[] _windFieldGrid = new float[SurfaceGridSize * SurfaceGridSize * 4];
    private readonly byte[] _windFieldBytes = new byte[SurfaceGridSize * SurfaceGridSize * 4 * sizeof(float)];
    private readonly float[] _windRetentionGrid = new float[SurfaceGridSize * SurfaceGridSize];
    private readonly float[] _windDeflectCrossGrid = new float[SurfaceGridSize * SurfaceGridSize];
    private readonly float[] _windTransmittanceGrid = new float[SurfaceGridSize * SurfaceGridSize];
    private readonly System.Collections.Generic.List<PrecipObstacle> _cachedObstacles = new(256);

    private double _surfaceRebuildCooldownSec;
    private double _windFieldRebuildCooldownSec;
    private bool _surfaceHasSentinel;

    private bool _hasSurfaceOrigin;
    private double _surfaceOriginWorldX;
    private double _surfaceOriginWorldZ;
    private double _lastSampledCamWorldX;
    private double _lastSampledCamWorldZ;
    private int _lastSnowRevision = int.MinValue;
    private float _lastFieldWindXMps = float.NaN;
    private float _lastFieldWindZMps = float.NaN;

    private double _simTimeSec;
    private double _windOffsetX;
    private double _windOffsetZ;
    private double _synopticWindOffsetX;
    private double _synopticWindOffsetZ;
    private double _snowFallOffsetY;
    private double _rainFallOffsetY;
    private double _flutterPhaseRad;
    private double _flutterPhase2Rad;

    public int ActivePrecipInstances { get; private set; }
    public int ActiveSpindriftInstances { get; private set; }
    public Shader PrecipShader => _precipShader;
    public Shader SpindriftShader => _spindriftShader;
    public ShaderMaterial SpindriftMaterial => _spindriftMaterial;

    public ShaderMaterial[] GetPrecipMaterials()
    {
        var mats = new ShaderMaterial[_tiers.Length];
        int count = 0;
        for (int i = 0; i < _tiers.Length; i++)
        {
            if (_tiers[i].Material != null)
                mats[count++] = _tiers[i].Material;
        }
        if (count == mats.Length)
            return mats;
        var trimmed = new ShaderMaterial[count];
        Array.Copy(mats, trimmed, count);
        return trimmed;
    }

    public override void _Ready()
    {
        _surfaceImage = Image.CreateEmpty(SurfaceGridSize, SurfaceGridSize, false, Image.Format.Rgbaf);
        _surfaceTex = ImageTexture.CreateFromImage(_surfaceImage);
        _windFieldImage = Image.CreateEmpty(SurfaceGridSize, SurfaceGridSize, false, Image.Format.Rgbaf);
        _windFieldTex = ImageTexture.CreateFromImage(_windFieldImage);

        _precipShader = GD.Load<Shader>("res://Shaders/precipitation_3d.gdshader");
        _spindriftShader = GD.Load<Shader>("res://Shaders/spindrift_3d.gdshader");

        var rng = new Random(20260418);
        for (int i = 0; i < _tiers.Length; i++)
        {
            PrecipTierConfig cfg = TierConfigs[i];
            ShaderMaterial mat = CreatePrecipMaterial(
                _precipShader, cfg.BoxSize, cfg.FadeRange, cfg.MinWidthPx, cfg.MinCoverageAlpha, cfg.MaxStretch);
            MultiMeshInstance3D layer = CreateLayer(
                cfg.LayerName, cfg.MaxInstances, mat, rng, cfg.AlphaMin, cfg.AlphaSpan);
            _tiers[i] = new PrecipTier
            {
                Config = cfg,
                Material = mat,
                Layer = layer,
            };
            AddChild(layer);
        }

        _spindriftMaterial = CreateSpindriftMaterial(_spindriftShader, SpindriftBoxSize);
        _spindriftLayer = CreateLayer("SpindriftLayer", SpindriftMaxInstances, _spindriftMaterial, rng, alphaMin: 0.65f, alphaSpan: 0.35f);
        AddChild(_spindriftLayer);
    }

    private ShaderMaterial CreatePrecipMaterial(
        Shader shader,
        Vector3 boxSize,
        Vector2 nearFadeRange,
        Vector2 minWidthPx,
        float minCoverageAlpha,
        float maxStretch)
    {
        var mat = new ShaderMaterial { Shader = shader };
        mat.SetShaderParameter("u_box_size", boxSize);
        mat.SetShaderParameter("u_near_fade_range", nearFadeRange);
        mat.SetShaderParameter("u_min_width_px", minWidthPx);
        mat.SetShaderParameter("u_min_coverage_alpha", minCoverageAlpha);
        mat.SetShaderParameter("u_max_stretch", maxStretch);
        mat.SetShaderParameter("u_surface_height_tex", _surfaceTex);
        mat.SetShaderParameter("u_wind_field_tex", _windFieldTex);
        mat.SetShaderParameter("u_surface_span_m", SurfaceSpanMeters);
        return mat;
    }

    private ShaderMaterial CreateSpindriftMaterial(Shader shader, Vector3 boxSize)
    {
        var mat = new ShaderMaterial { Shader = shader };
        mat.SetShaderParameter("u_box_size", boxSize);
        mat.SetShaderParameter("u_surface_height_tex", _surfaceTex);
        mat.SetShaderParameter("u_wind_field_tex", _windFieldTex);
        mat.SetShaderParameter("u_surface_span_m", SurfaceSpanMeters);
        return mat;
    }

    private static MultiMeshInstance3D CreateLayer(
        string name,
        int instanceCount,
        ShaderMaterial material,
        Random rng,
        float alphaMin,
        float alphaSpan)
    {
        var quad = new QuadMesh
        {
            Size = new Vector2(1.0f, 1.0f),
            Material = material,
        };

        var multiMesh = new MultiMesh
        {
            Mesh = quad,
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = false,
            UseCustomData = true,
            InstanceCount = instanceCount,
            VisibleInstanceCount = 0,
        };

        for (int i = 0; i < instanceCount; i++)
        {
            float sx = (float)rng.NextDouble();
            float sy = (float)rng.NextDouble();
            float sz = (float)rng.NextDouble();
            multiMesh.SetInstanceTransform(i, new Transform3D(Basis.Identity, new Vector3(sx, sy, sz)));

            float sizeQ = (float)rng.NextDouble();
            float phaseRad = (float)(rng.NextDouble() * Math.PI * 2.0);
            float third = (float)rng.NextDouble();
            float fourth = alphaMin + alphaSpan * (float)rng.NextDouble();
            multiMesh.SetInstanceCustomData(i, new Color(sizeQ, phaseRad, third, fourth));
        }

        return new MultiMeshInstance3D
        {
            Name = name,
            Multimesh = multiMesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            CustomAabb = new Aabb(new Vector3(-64f, -32f, -64f), new Vector3(128f, 64f, 128f)),
            Visible = false,
        };
    }

    public void UpdatePrecipitation(
        PrecipitationDynamicsSample precip,
        Vector3 camWorldPos,
        Vector3 camForward,
        double originXMeters,
        double originZMeters,
        float localWindXMps,
        float localWindZMps,
        float synopticWindXMps,
        float synopticWindZMps,
        Vector3 sunDir,
        Vector3 sunColor,
        Vector3 skyZenith,
        Vector3 skyHorizon,
        float fogDensity,
        double deltaSec,
        bool paused,
        Func<double, double, Vector2> sampleSurfaceMeters,
        Action<double, double, double, System.Collections.Generic.List<PrecipObstacle>> collectObstacles = null!,
        int snowRevision = 0)
    {
        if (_tiers[0].Layer == null || _spindriftLayer == null)
            return;

        double snowFracD = Math.Clamp(precip.SnowFractionFrac.ToDisplayDouble(), 0.0, 1.0);
        double snowFallSpeedD = Math.Max(0.25, precip.SnowFallSpeedMps.Mps().ToDisplayDouble());
        double rainFallSpeedD = Math.Max(1.0, precip.RainFallSpeedMps.Mps().ToDisplayDouble());

        if (!paused && deltaSec > 0.0)
        {
            double dt = Math.Clamp(deltaSec, 0.0, 0.1);
            _simTimeSec += dt;
            _windOffsetX += localWindXMps * dt;
            _windOffsetZ += localWindZMps * dt;
            _synopticWindOffsetX += synopticWindXMps * dt;
            _synopticWindOffsetZ += synopticWindZMps * dt;
            _snowFallOffsetY += snowFallSpeedD * dt;
            _rainFallOffsetY += rainFallSpeedD * dt;

            double flutterHz = precip.FlutterFrequencyHz.Hz().ToDisplayDouble();
            if (!double.IsFinite(flutterHz))
                flutterHz = 0.25;
            double flutterStepRad = TwoPiRad * Math.Max(flutterHz, 0.25) * dt;
            _flutterPhaseRad = (_flutterPhaseRad + flutterStepRad) % TwoPiRad;
            _flutterPhase2Rad = (_flutterPhase2Rad + FlutterSecondHarmonicRatio * flutterStepRad) % TwoPiRad;
        }

        double camTrueWorldX = camWorldPos.X + originXMeters;
        double camTrueWorldZ = camWorldPos.Z + originZMeters;
        UpdateSurfaceAndWindFieldsIfNeeded(
            camTrueWorldX, camTrueWorldZ, localWindXMps, localWindZMps,
            sampleSurfaceMeters, collectObstacles, snowRevision, deltaSec, paused);

        Vector2 localWindVelXz = new(localWindXMps, localWindZMps);
        Vector2 synopticWindVelXz = new(synopticWindXMps, synopticWindZMps);
        Vector2 surfOriginLocalXz = new(
            (float)(_surfaceOriginWorldX - originXMeters),
            (float)(_surfaceOriginWorldZ - originZMeters));

        // Shift toroidal wrap boxes forward along horizontal camera look and slightly upward so particles pack
        // inside the camera frustum out to ~95 m while staying world-anchored (zero turn swimming).
        Vector2 fwdXz = new(camForward.X, camForward.Z);
        float fwdLen = fwdXz.Length();
        Vector2 fwdDirXz = fwdLen > 1e-4f ? (fwdXz / fwdLen) : new Vector2(0.0f, -1.0f);

        Vector3 spindriftBoxCenter = new(
            camWorldPos.X + fwdDirXz.X * (0.32f * SpindriftBoxSize.X),
            camWorldPos.Y,
            camWorldPos.Z + fwdDirXz.Y * (0.32f * SpindriftBoxSize.Z));

        float precipRate = (float)Math.Max(0.0, precip.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble());
        float blowingFrac = (float)Math.Clamp(precip.BlowingSnowIntensityFrac.ToDisplayDouble(), 0.0, 1.0);

        _spindriftLayer.CustomAabb = new Aabb(spindriftBoxCenter - SpindriftBoxSize * 0.5f, SpindriftBoxSize);

        bool precipActive = precipRate > 0.01f;
        float snowFrac = 0.0f;
        float countFrac = 0.0f;
        float snowFallSpeed = (float)snowFallSpeedD;
        float rainFallSpeed = (float)rainFallSpeedD;
        float flakeDiamM = 0.0f;
        float flutterSpeed = 0.0f;
        float flutterFreq = 0.0f;
        float turbRms = (float)Math.Max(0.0, precip.TurbulenceRmsSpeedMps.Mps().ToDisplayDouble());
        float hgG = (float)Math.Clamp(precip.HenyeyGreensteinGFrac.ToDisplayDouble(), 0.0, 0.95);
        if (precipActive)
        {
            snowFrac = (float)snowFracD;
            double flakeDensity = Math.Max(0.0, precip.FlakeNumberDensityPerM3.PerM3().ToDisplayDouble());
            float snowNorm = (float)Math.Clamp(Math.Sqrt(flakeDensity / 3200.0) * 0.28, 0.0, 0.28);
            float rateNorm = (float)Math.Clamp(Math.Pow(precipRate / 6.8, 0.68), 0.0, 1.0);
            float synopticSpeedMps = MathF.Sqrt(synopticWindXMps * synopticWindXMps + synopticWindZMps * synopticWindZMps);
            float windBoost = snowFrac * Math.Clamp((synopticSpeedMps - 10.0f) / 10.0f, 0.0f, 0.26f);
            // Overhead canopy interception is handled spatially per-texel via u_wind_field_tex.a (Beer-Lambert),
            // so standing under one tree never dims open clearings 50 m away.
            countFrac = Math.Clamp(MathF.Max(snowNorm, rateNorm) + windBoost, 0.0f, 1.0f);
            flakeDiamM = (float)Math.Clamp(precip.MedianFlakeDiameterMeters.Meters().ToDisplayDouble(), 0.001, 0.018);
            flutterSpeed = (float)Math.Max(0.0, precip.FlutterSpeedMps.Mps().ToDisplayDouble());
            flutterFreq = (float)Math.Max(0.0, precip.FlutterFrequencyHz.Hz().ToDisplayDouble());
        }

        int activePrecipTotal = 0;
        for (int i = 0; i < _tiers.Length; i++)
        {
            ref readonly PrecipTier tier = ref _tiers[i];
            PrecipTierConfig cfg = tier.Config;
            Vector3 boxCenter = new(
                camWorldPos.X + fwdDirXz.X * (cfg.FwdBias * cfg.BoxSize.X),
                camWorldPos.Y + cfg.CenterOffsetY,
                camWorldPos.Z + fwdDirXz.Y * (cfg.FwdBias * cfg.BoxSize.Z));
            // Keep each layer's CustomAabb centered on its actual wrap box so frustum culling never drops the volume.
            tier.Layer.CustomAabb = new Aabb(boxCenter - cfg.BoxSize * 0.5f, cfg.BoxSize);

            if (!precipActive)
            {
                tier.Layer.Multimesh.VisibleInstanceCount = 0;
                tier.Layer.Visible = false;
                continue;
            }

            int count = Math.Clamp((int)MathF.Round(cfg.MaxInstances * countFrac), 0, cfg.MaxInstances);
            if (count <= 0)
            {
                tier.Layer.Multimesh.VisibleInstanceCount = 0;
                tier.Layer.Visible = false;
                continue;
            }
            tier.Layer.Multimesh.VisibleInstanceCount = count;
            tier.Layer.Visible = true;
            activePrecipTotal += count;

            float densityAlpha = Math.Clamp(
                cfg.DensityAlphaBase + cfg.DensityAlphaScale * countFrac,
                cfg.DensityAlphaBase,
                cfg.DensityAlphaBase + cfg.DensityAlphaScale);
            // Modulo-wrap u_origin_xz by boxSize.xz in double precision before float cast (zero precision drift >16 km).
            Vector2 tierOriginXz = new(
                (float)WrapPeriod(originXMeters, cfg.BoxSize.X),
                (float)WrapPeriod(originZMeters, cfg.BoxSize.Z));
            PushPrecipUniforms(
                tier.Material, cfg.BoxSize, boxCenter, cfg.AloftRange, camWorldPos, tierOriginXz,
                localWindVelXz, synopticWindVelXz, surfOriginLocalXz,
                snowFrac, snowFallSpeed, rainFallSpeed, flakeDiamM, flutterSpeed, flutterFreq, turbRms,
                sunDir, sunColor, skyZenith, skyHorizon, fogDensity, hgG, densityAlpha);
        }
        ActivePrecipInstances = activePrecipTotal;

        if (blowingFrac <= 0.01f)
        {
            _spindriftLayer.Multimesh.VisibleInstanceCount = 0;
            _spindriftLayer.Visible = false;
            ActiveSpindriftInstances = 0;
        }
        else
        {
            float spinCountFrac = Math.Clamp(MathF.Pow(blowingFrac, 0.55f), 0.10f, 1.0f);
            int spinCount = Math.Clamp((int)(SpindriftMaxInstances * spinCountFrac), 1, SpindriftMaxInstances);
            _spindriftLayer.Multimesh.VisibleInstanceCount = spinCount;
            _spindriftLayer.Visible = true;
            ActiveSpindriftInstances = spinCount;

            float spindriftH = (float)Math.Clamp(precip.SpindriftHeightMeters.Meters().ToDisplayDouble(), 0.2, 4.5);

            Vector2 spindriftOriginXz = new(
                (float)WrapPeriod(originXMeters, SpindriftBoxSize.X),
                (float)WrapPeriod(originZMeters, SpindriftBoxSize.Z));
            _spindriftMaterial.SetShaderParameter("u_cam_world", camWorldPos);
            _spindriftMaterial.SetShaderParameter("u_box_center", spindriftBoxCenter);
            _spindriftMaterial.SetShaderParameter("u_origin_xz", spindriftOriginXz);
            _spindriftMaterial.SetShaderParameter("u_time", (float)(_simTimeSec % ShaderTimePeriodSec));
            _spindriftMaterial.SetShaderParameter(
                "u_noise_scroll",
                (float)((_simTimeSec * SpindriftNoiseScrollRate) % SpindriftNoiseScrollPeriod));
            _spindriftMaterial.SetShaderParameter(
                "u_wind_offset_xz",
                new Vector2(
                    (float)WrapPeriod(_windOffsetX, SlipQuantumCount * SpindriftBoxSize.X),
                    (float)WrapPeriod(_windOffsetZ, SlipQuantumCount * SpindriftBoxSize.Z)));
            _spindriftMaterial.SetShaderParameter("u_wind_vel_xz", localWindVelXz);
            _spindriftMaterial.SetShaderParameter("u_blowing_intensity", blowingFrac);
            _spindriftMaterial.SetShaderParameter("u_spindrift_height_m", spindriftH);
            _spindriftMaterial.SetShaderParameter("u_turb_rms_mps", turbRms);
            _spindriftMaterial.SetShaderParameter("u_sun_dir", sunDir);
            _spindriftMaterial.SetShaderParameter("u_sun_color", sunColor);
            _spindriftMaterial.SetShaderParameter("u_sky_zenith", skyZenith);
            _spindriftMaterial.SetShaderParameter("u_sky_horizon", skyHorizon);
            _spindriftMaterial.SetShaderParameter("u_fog_density", fogDensity);
            _spindriftMaterial.SetShaderParameter("u_hg_g", hgG);
            _spindriftMaterial.SetShaderParameter("u_surface_origin_xz", surfOriginLocalXz);
        }
    }

    private static double WrapPeriod(double value, double period)
    {
        double r = value % period;
        return r < 0.0 ? r + period : r;
    }

    private void PushPrecipUniforms(
        ShaderMaterial mat,
        Vector3 boxSize,
        Vector3 boxCenter,
        Vector2 aloftRange,
        Vector3 camWorldPos,
        Vector2 originXz,
        Vector2 localWindVelXz,
        Vector2 synopticWindVelXz,
        Vector2 surfOriginLocalXz,
        float snowFrac,
        float snowFallSpeed,
        float rainFallSpeed,
        float flakeDiamM,
        float flutterSpeed,
        float flutterFreq,
        float turbRms,
        Vector3 sunDir,
        Vector3 sunColor,
        Vector3 skyZenith,
        Vector3 skyHorizon,
        float fogDensity,
        float hgG,
        float densityAlpha)
    {
        mat.SetShaderParameter("u_cam_world", camWorldPos);
        mat.SetShaderParameter("u_box_center", boxCenter);
        mat.SetShaderParameter("u_aloft_range", aloftRange);
        mat.SetShaderParameter("u_origin_xz", originXz);
        mat.SetShaderParameter("u_time", (float)(_simTimeSec % ShaderTimePeriodSec));
        mat.SetShaderParameter(
            "u_wind_offset_xz",
            new Vector2(
                (float)WrapPeriod(_windOffsetX, WindWrapQuantumCount * boxSize.X),
                (float)WrapPeriod(_windOffsetZ, WindWrapQuantumCount * boxSize.Z)));
        mat.SetShaderParameter(
            "u_synoptic_wind_offset_xz",
            new Vector2(
                (float)WrapPeriod(_synopticWindOffsetX, WindWrapQuantumCount * boxSize.X),
                (float)WrapPeriod(_synopticWindOffsetZ, WindWrapQuantumCount * boxSize.Z)));
        mat.SetShaderParameter("u_wind_vel_xz", localWindVelXz);
        mat.SetShaderParameter("u_synoptic_wind_vel_xz", synopticWindVelXz);
        mat.SetShaderParameter("u_snow_fall_offset_y", (float)WrapPeriod(_snowFallOffsetY, SlipQuantumCount * boxSize.Y));
        mat.SetShaderParameter("u_rain_fall_offset_y", (float)WrapPeriod(_rainFallOffsetY, SlipQuantumCount * boxSize.Y));
        mat.SetShaderParameter("u_flutter_phase_rad", (float)_flutterPhaseRad);
        mat.SetShaderParameter("u_flutter_phase2_rad", (float)_flutterPhase2Rad);
        mat.SetShaderParameter("u_snow_fall_speed", snowFallSpeed);
        mat.SetShaderParameter("u_rain_fall_speed", rainFallSpeed);
        mat.SetShaderParameter("u_snow_frac", snowFrac);
        mat.SetShaderParameter("u_flake_diameter_m", flakeDiamM);
        mat.SetShaderParameter("u_flutter_speed_mps", flutterSpeed);
        mat.SetShaderParameter("u_flutter_freq_hz", flutterFreq);
        mat.SetShaderParameter("u_turb_rms_mps", turbRms);
        mat.SetShaderParameter("u_sun_dir", sunDir);
        mat.SetShaderParameter("u_sun_color", sunColor);
        mat.SetShaderParameter("u_sky_zenith", skyZenith);
        mat.SetShaderParameter("u_sky_horizon", skyHorizon);
        mat.SetShaderParameter("u_fog_density", fogDensity);
        mat.SetShaderParameter("u_hg_g", hgG);
        mat.SetShaderParameter("u_density_alpha", densityAlpha);
        mat.SetShaderParameter("u_surface_origin_xz", surfOriginLocalXz);
    }

    private void UpdateSurfaceAndWindFieldsIfNeeded(
        double camTrueWorldX,
        double camTrueWorldZ,
        float localWindXMps,
        float localWindZMps,
        Func<double, double, Vector2> sampleSurfaceMeters,
        Action<double, double, double, System.Collections.Generic.List<PrecipObstacle>> collectObstacles,
        int snowRevision,
        double deltaSec,
        bool paused)
    {
        if (sampleSurfaceMeters == null)
            return;

        if (deltaSec > 0.0)
        {
            double clampedDt = Math.Min(deltaSec, 0.25);
            _surfaceRebuildCooldownSec = Math.Max(0.0, _surfaceRebuildCooldownSec - clampedDt);
            _windFieldRebuildCooldownSec = Math.Max(0.0, _windFieldRebuildCooldownSec - clampedDt);
        }

        double dx = camTrueWorldX - _lastSampledCamWorldX;
        double dz = camTrueWorldZ - _lastSampledCamWorldZ;
        bool movedEnough = !_hasSurfaceOrigin
            || (dx * dx + dz * dz) >= SurfaceRebuildMoveThresholdM * SurfaceRebuildMoveThresholdM;
        bool snowChanged = snowRevision != _lastSnowRevision;

        // Snow melt/accumulation and cell streaming-in change the texture slowly; rebuild at most every 0.35 s.
        // Bypass the cooldown on snowChanged while paused so season toggles (F4) refresh immediately.
        bool fullRebuildDue = movedEnough
            || (paused && snowChanged)
            || ((snowChanged || _surfaceHasSentinel) && _surfaceRebuildCooldownSec <= 0.0);

        float dwx = float.IsFinite(_lastFieldWindXMps) ? (localWindXMps - _lastFieldWindXMps) : 999.0f;
        float dwz = float.IsFinite(_lastFieldWindZMps) ? (localWindZMps - _lastFieldWindZMps) : 999.0f;
        bool windChanged = (dwx * dwx + dwz * dwz) >= 0.45f * 0.45f;
        // Bypass wind cooldown while paused so switching weather presets (K) refreshes wakes immediately.
        bool windOnlyRebuildDue = !fullRebuildDue && _hasSurfaceOrigin && windChanged
            && (paused || _windFieldRebuildCooldownSec <= 0.0);

        if (!fullRebuildDue && !windOnlyRebuildDue)
            return;

        double halfSpan = SurfaceSpanMeters * 0.5;
        if (fullRebuildDue)
        {
            double originWorldX = Math.Floor(camTrueWorldX - halfSpan);
            double originWorldZ = Math.Floor(camTrueWorldZ - halfSpan);
            const int coarseStride = CoarseSurfaceGridSize + 1;
            double coarseStepM = SurfaceSpanMeters / CoarseSurfaceGridSize;

            for (int sz = 0; sz < coarseStride; sz++)
            {
                double wz = originWorldZ + sz * coarseStepM;
                int row = sz * coarseStride;
                for (int sx = 0; sx < coarseStride; sx++)
                {
                    double wx = originWorldX + sx * coarseStepM;
                    Vector2 sample = sampleSurfaceMeters(wx, wz);
                    bool valid = float.IsFinite(sample.X) && sample.X > -9000.0f;
                    int idx = (row + sx) * 2;
                    _coarseSurfaceRg[idx] = valid ? sample.X : SurfaceSentinelY;
                    _coarseSurfaceRg[idx + 1] = valid && float.IsFinite(sample.Y) ? Math.Max(0.0f, sample.Y) : 0.0f;
                }
            }

            bool hasSentinel = false;
            float invUpsample = (float)CoarseSurfaceGridSize / SurfaceGridSize;
            for (int gz = 0; gz < SurfaceGridSize; gz++)
            {
                float fz = (gz + 0.5f) * invUpsample;
                int iz0 = Math.Clamp((int)fz, 0, CoarseSurfaceGridSize - 1);
                float tz = fz - iz0;
                int r0 = iz0 * coarseStride;
                int r1 = (iz0 + 1) * coarseStride;
                int dstRow = gz * SurfaceGridSize;

                for (int gx = 0; gx < SurfaceGridSize; gx++)
                {
                    float fx = (gx + 0.5f) * invUpsample;
                    int ix0 = Math.Clamp((int)fx, 0, CoarseSurfaceGridSize - 1);
                    float tx = fx - ix0;

                    int k00 = (r0 + ix0) * 2;
                    int k10 = (r0 + ix0 + 1) * 2;
                    int k01 = (r1 + ix0) * 2;
                    int k11 = (r1 + ix0 + 1) * 2;

                    float y00 = _coarseSurfaceRg[k00];
                    float y10 = _coarseSurfaceRg[k10];
                    float y01 = _coarseSurfaceRg[k01];
                    float y11 = _coarseSurfaceRg[k11];

                    int dstIdx = (dstRow + gx) * 2;
                    if (y00 <= -9000.0f || y10 <= -9000.0f || y01 <= -9000.0f || y11 <= -9000.0f)
                    {
                        _baseSurfaceRg[dstIdx] = SurfaceSentinelY;
                        _baseSurfaceRg[dstIdx + 1] = 0.0f;
                        hasSentinel = true;
                    }
                    else
                    {
                        float omx = 1.0f - tx;
                        float omz = 1.0f - tz;
                        float w00 = omx * omz;
                        float w10 = tx * omz;
                        float w01 = omx * tz;
                        float w11 = tx * tz;
                        _baseSurfaceRg[dstIdx] = y00 * w00 + y10 * w10 + y01 * w01 + y11 * w11;
                        _baseSurfaceRg[dstIdx + 1] =
                            _coarseSurfaceRg[k00 + 1] * w00
                            + _coarseSurfaceRg[k10 + 1] * w10
                            + _coarseSurfaceRg[k01 + 1] * w01
                            + _coarseSurfaceRg[k11 + 1] * w11;
                    }
                }
            }

            _cachedObstacles.Clear();
            collectObstacles?.Invoke(originWorldX + halfSpan, originWorldZ + halfSpan, halfSpan, _cachedObstacles);

            _hasSurfaceOrigin = true;
            _surfaceHasSentinel = hasSentinel;
            _surfaceRebuildCooldownSec = SurfaceSlowRebuildIntervalSec;
            _surfaceOriginWorldX = originWorldX;
            _surfaceOriginWorldZ = originWorldZ;
            _lastSampledCamWorldX = camTrueWorldX;
            _lastSampledCamWorldZ = camTrueWorldZ;
            _lastSnowRevision = snowRevision;
        }

        SplatObstaclesAndWindField(localWindXMps, localWindZMps);
        _windFieldRebuildCooldownSec = SurfaceSlowRebuildIntervalSec;
        _lastFieldWindXMps = localWindXMps;
        _lastFieldWindZMps = localWindZMps;
    }

    private void SplatObstaclesAndWindField(float localWindXMps, float localWindZMps)
    {
        const int cellCount = SurfaceGridSize * SurfaceGridSize;
        for (int i = 0; i < cellCount; i++)
        {
            int rg = i * 2;
            int rgba = i * 4;
            _surfaceGrid[rgba] = _baseSurfaceRg[rg];
            _surfaceGrid[rgba + 1] = _baseSurfaceRg[rg + 1];
            _surfaceGrid[rgba + 2] = 0.0f;
            _surfaceGrid[rgba + 3] = 0.0f;

            _windFieldGrid[rgba] = localWindXMps;
            _windFieldGrid[rgba + 1] = localWindZMps;
            _windFieldGrid[rgba + 2] = 0.0f;
            _windFieldGrid[rgba + 3] = 0.0f;

            _windRetentionGrid[i] = 1.0f;
            _windDeflectCrossGrid[i] = 0.0f;
            _windTransmittanceGrid[i] = 1.0f;
        }

        float windSpeed = MathF.Sqrt(localWindXMps * localWindXMps + localWindZMps * localWindZMps);
        bool hasWind = windSpeed > 0.25f;
        float ux = hasWind ? (localWindXMps / windSpeed) : 1.0f;
        float uz = hasWind ? (localWindZMps / windSpeed) : 0.0f;
        float lx = -uz;
        float lz = ux;

        float stepM = SurfaceSpanMeters / SurfaceGridSize;
        float invStep = 1.0f / stepM;
        double originX = _surfaceOriginWorldX;
        double originZ = _surfaceOriginWorldZ;
        float impactWindScale = windSpeed > 2.0f ? Math.Clamp((windSpeed - 2.0f) / 10.0f, 0.0f, 1.0f) : 0.0f;

        for (int o = 0; o < _cachedObstacles.Count; o++)
        {
            PrecipObstacle obs = _cachedObstacles[o];
            float relX = (float)(obs.WorldXMeters - originX);
            float relZ = (float)(obs.WorldZMeters - originZ);
            float solidR = MathF.Max(0.18f, obs.SolidRadiusMeters);
            float solidTopY = obs.BaseYMeters + obs.SolidHeightMeters;
            float porosity = Math.Clamp(obs.WakePorosityFrac, 0.0f, 0.90f);

            // 1. Solid trunk/boulder interior + immediate downwind windward-impact shadow (u_surface_height_tex B, A).
            float shadowLen = impactWindScale * Math.Clamp(solidR * 2.2f, 0.5f, 1.5f);
            float solidReach = solidR + 0.30f + shadowLen;
            int sMinX = Math.Clamp((int)MathF.Floor((relX - solidReach) * invStep), 0, SurfaceGridSize - 1);
            int sMaxX = Math.Clamp((int)MathF.Ceiling((relX + solidReach) * invStep), 0, SurfaceGridSize - 1);
            int sMinZ = Math.Clamp((int)MathF.Floor((relZ - solidReach) * invStep), 0, SurfaceGridSize - 1);
            int sMaxZ = Math.Clamp((int)MathF.Ceiling((relZ + solidReach) * invStep), 0, SurfaceGridSize - 1);

            float outerSolidR = solidR + 0.25f;
            float outerSolidR2 = outerSolidR * outerSolidR;
            for (int gz = sMinZ; gz <= sMaxZ; gz++)
            {
                float dz = (gz + 0.5f) * stepM - relZ;
                int row = gz * SurfaceGridSize;
                for (int gx = sMinX; gx <= sMaxX; gx++)
                {
                    float dx = (gx + 0.5f) * stepM - relX;
                    float dist2 = dx * dx + dz * dz;
                    float mask = 0.0f;
                    if (dist2 <= outerSolidR2)
                    {
                        float dist = MathF.Sqrt(dist2);
                        mask = 1.0f - GodotMath.SmoothStep01(MathF.Max(0.05f, solidR - 0.10f), outerSolidR, dist);
                    }
                    if (shadowLen > 0.01f)
                    {
                        float along = dx * ux + dz * uz;
                        if (along > 0.0f && along < solidR + shadowLen)
                        {
                            float absCross = MathF.Abs(dx * lx + dz * lz);
                            if (absCross < solidR * 1.05f)
                            {
                                float sm = (1.0f - GodotMath.SmoothStep01(solidR * 0.45f, solidR + shadowLen, along))
                                    * (1.0f - GodotMath.SmoothStep01(solidR * 0.55f, solidR * 1.05f, absCross))
                                    * 0.85f;
                                if (sm > mask)
                                    mask = sm;
                            }
                        }
                    }

                    if (mask > 0.01f)
                    {
                        int rgba = (row + gx) * 4;
                        float surfY = _surfaceGrid[rgba];
                        if (surfY > -500.0f)
                        {
                            float obsAboveSurf = MathF.Max(0.0f, solidTopY - surfY);
                            float prevMask = _surfaceGrid[rgba + 3];
                            float prevH = prevMask > 0.001f ? (_surfaceGrid[rgba + 2] / prevMask) : 0.0f;
                            float newMask = MathF.Max(prevMask, mask);
                            float newH = MathF.Max(prevH, obsAboveSurf);
                            // Store premultiplied height (H * mask) so linear filtering never bleeds -10000 across trunk edges.
                            _surfaceGrid[rgba + 2] = newH * newMask;
                            _surfaceGrid[rgba + 3] = newMask;
                        }
                    }
                }
            }

            // 2. Hedstrom & Pomeroy (1998) Beer-Lambert overhead branch/needle interception (runs in calm & windy weather).
            // Rock overhangs are omitted here because solid_mask already blocks 0..solidTopY underneath their roof.
            if (obs.OverheadLaiPeak > 0.005f)
            {
                float crownR = MathF.Max(obs.CanopyRadiusMeters, solidR);
                float driftShift = hasWind ? Math.Clamp(windSpeed * 0.12f, 0.0f, 1.8f) : 0.0f;
                float cRelX = relX + ux * driftShift;
                float cRelZ = relZ + uz * driftShift;
                int cMinX = Math.Clamp((int)MathF.Floor((cRelX - crownR) * invStep), 0, SurfaceGridSize - 1);
                int cMaxX = Math.Clamp((int)MathF.Ceiling((cRelX + crownR) * invStep), 0, SurfaceGridSize - 1);
                int cMinZ = Math.Clamp((int)MathF.Floor((cRelZ - crownR) * invStep), 0, SurfaceGridSize - 1);
                int cMaxZ = Math.Clamp((int)MathF.Ceiling((cRelZ + crownR) * invStep), 0, SurfaceGridSize - 1);
                float crownR2 = crownR * crownR;
                float invCrownR2 = 1.0f / MathF.Max(crownR2, 0.04f);

                for (int gz = cMinZ; gz <= cMaxZ; gz++)
                {
                    float dz = (gz + 0.5f) * stepM - cRelZ;
                    int row = gz * SurfaceGridSize;
                    for (int gx = cMinX; gx <= cMaxX; gx++)
                    {
                        float dx = (gx + 0.5f) * stepM - cRelX;
                        float dist2 = dx * dx + dz * dz;
                        if (dist2 >= crownR2)
                            continue;

                        float laiLocal = obs.OverheadLaiPeak * MathF.Exp(-2.8f * (dist2 * invCrownR2));
                        float intercept = 1.0f - MathF.Exp(-0.50f * laiLocal);
                        _windTransmittanceGrid[row + gx] *= (1.0f - intercept);
                    }
                }
            }

            if (!hasWind)
                continue;

            // 3. Potential-flow streamline deflection + Schlichting/Tabler aerodynamic lee wake + eddy turbulence.
            float wObs = MathF.Max(solidR * 2.0f, obs.CanopyRadiusMeters * 1.45f);
            float rPot = MathF.Max(solidR * 1.35f, 0.45f);
            float wakeLen = Math.Clamp(wObs * 7.0f, 3.5f, 14.0f);
            float maxLat = 0.52f * wObs + 0.14f * wakeLen + 1.5f * rPot;
            float upwindPad = 2.4f * rPot;

            // Tight axis-aligned bounds of the oriented wake rectangle [ -upwindPad..wakeLen ] x [ -maxLat..maxLat ].
            float dxUp = -upwindPad * ux;
            float dzUp = -upwindPad * uz;
            float dxDn = wakeLen * ux;
            float dzDn = wakeLen * uz;
            float halfLatX = MathF.Abs(lx) * maxLat;
            float halfLatZ = MathF.Abs(lz) * maxLat;
            float boxMinX = relX + MathF.Min(dxUp, dxDn) - halfLatX;
            float boxMaxX = relX + MathF.Max(dxUp, dxDn) + halfLatX;
            float boxMinZ = relZ + MathF.Min(dzUp, dzDn) - halfLatZ;
            float boxMaxZ = relZ + MathF.Max(dzUp, dzDn) + halfLatZ;

            int wMinX = Math.Clamp((int)MathF.Floor(boxMinX * invStep), 0, SurfaceGridSize - 1);
            int wMaxX = Math.Clamp((int)MathF.Ceiling(boxMaxX * invStep), 0, SurfaceGridSize - 1);
            int wMinZ = Math.Clamp((int)MathF.Floor(boxMinZ * invStep), 0, SurfaceGridSize - 1);
            int wMaxZ = Math.Clamp((int)MathF.Ceiling(boxMaxZ * invStep), 0, SurfaceGridSize - 1);

            float rPot2 = rPot * rPot;
            float potOuter = rPot * 3.2f;
            float potOuter2 = potOuter * potOuter;
            float solidWakeLen = MathF.Min(wakeLen, solidR * 12.0f + 2.0f);
            float solidness = 1.0f - porosity;

            for (int gz = wMinZ; gz <= wMaxZ; gz++)
            {
                float dz = (gz + 0.5f) * stepM - relZ;
                int row = gz * SurfaceGridSize;
                for (int gx = wMinX; gx <= wMaxX; gx++)
                {
                    float dx = (gx + 0.5f) * stepM - relX;
                    float along = dx * ux + dz * uz;
                    if (along < -upwindPad || along > wakeLen)
                        continue;

                    float cross = dx * lx + dz * lz;
                    float absCross = MathF.Abs(cross);
                    if (absCross > maxLat)
                        continue;

                    int cellIdx = row + gx;
                    int rgba = cellIdx * 4;
                    float dist2 = dx * dx + dz * dz;

                    // Potential-flow lateral streamline bend around solid wood/rock + Hunt horseshoe flank speedup.
                    if (dist2 < potOuter2 && along < rPot * 2.0f)
                    {
                        float dist = MathF.Sqrt(dist2);
                        float potEnv = MathF.Min(1.0f, rPot2 / MathF.Max(dist2, rPot2 * 0.75f))
                            * (1.0f - GodotMath.SmoothStep01(rPot * 1.6f, potOuter, dist));
                        if (potEnv > 0.01f)
                        {
                            float signCross = cross >= 0.0f ? 1.0f : -1.0f;
                            float dirWeight = along < 0.25f * rPot ? 0.85f : -0.28f;
                            float latPush = signCross * dirWeight * potEnv * (0.50f + 0.50f * solidness);
                            _windDeflectCrossGrid[cellIdx] += latPush * windSpeed;

                            if (absCross > 0.72f * rPot && MathF.Abs(along) < 1.25f * rPot)
                            {
                                float flankBoost = 0.22f * potEnv * (0.40f + 0.60f * solidness);
                                _windRetentionGrid[cellIdx] *= (1.0f + flankBoost);
                            }
                        }
                    }

                    // Aerodynamic lee wake deficit & shear-layer lee-eddy turbulence downwind of obstacle.
                    if (along > -0.30f * rPot)
                    {
                        float lee = MathF.Max(0.0f, along);
                        float halfW = 0.52f * wObs + 0.14f * lee;
                        if (absCross < halfW * 1.35f)
                        {
                            float latEnv = 1.0f - GodotMath.SmoothStep01(0.32f * halfW, halfW * 1.35f, absCross);
                            float axialDecay = 1.0f - GodotMath.SmoothStep01(0.0f, wakeLen, lee);

                            float coreLat = 1.0f - GodotMath.SmoothStep01(0.45f * solidR, solidR * 1.45f + 0.12f * lee, absCross);
                            float solidDeficit = 0.80f * coreLat * (1.0f - GodotMath.SmoothStep01(0.0f, solidWakeLen, lee));
                            float canopyDeficit = (0.58f * (1.0f - 0.55f * porosity)) * latEnv * axialDecay;
                            float deficit = Math.Clamp(MathF.Max(solidDeficit, canopyDeficit), 0.0f, 0.85f);

                            _windRetentionGrid[cellIdx] *= (1.0f - deficit);

                            float turbPulse = (0.42f + 0.58f * GodotMath.SmoothStep01(0.0f, 0.25f * wakeLen, lee))
                                * axialDecay * latEnv * (0.65f + 0.35f * solidness);
                            _windFieldGrid[rgba + 2] = MathF.Min(1.0f, _windFieldGrid[rgba + 2] + turbPulse * 0.75f);
                        }
                    }
                }
            }
        }

        float maxCrossSpeed = windSpeed * 0.75f;
        for (int i = 0; i < cellCount; i++)
        {
            int rgba = i * 4;
            if (hasWind)
            {
                float ret = Math.Clamp(_windRetentionGrid[i], 0.15f, 1.30f);
                float crossV = Math.Clamp(_windDeflectCrossGrid[i], -maxCrossSpeed, maxCrossSpeed);
                _windFieldGrid[rgba] = localWindXMps * ret + lx * crossV;
                _windFieldGrid[rgba + 1] = localWindZMps * ret + lz * crossV;
            }
            _windFieldGrid[rgba + 3] = Math.Clamp(1.0f - _windTransmittanceGrid[i], 0.0f, 0.76f);
        }

        Buffer.BlockCopy(_surfaceGrid, 0, _surfaceBytes, 0, _surfaceBytes.Length);
        _surfaceImage.SetData(SurfaceGridSize, SurfaceGridSize, false, Image.Format.Rgbaf, _surfaceBytes);
        _surfaceTex.Update(_surfaceImage);

        Buffer.BlockCopy(_windFieldGrid, 0, _windFieldBytes, 0, _windFieldBytes.Length);
        _windFieldImage.SetData(SurfaceGridSize, SurfaceGridSize, false, Image.Format.Rgbaf, _windFieldBytes);
        _windFieldTex.Update(_windFieldImage);
    }
}
