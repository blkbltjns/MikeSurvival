using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>Per-frame camera, wind, lighting, and sampling inputs for <see cref="Precipitation3D"/>.</summary>
public readonly record struct PrecipitationFrameInputs(
    PrecipitationDynamicsSample Precip,
    Vector3 CamScenePosMeters,
    Vector3 CamForward,
    double OriginXMeters,
    double OriginZMeters,
    float LocalWindXMps,
    float LocalWindZMps,
    float SynopticWindXMps,
    float SynopticWindZMps,
    Vector3 SunDir,
    Vector3 SunColor,
    Vector3 SkyZenith,
    Vector3 SkyHorizon,
    float FogDensityPerMeter,
    double DeltaSeconds,
    bool Paused,
    Func<double, double, Vector2> SampleSurfaceMeters,
    Action<double, double, double, List<Precipitation3D.PrecipObstacle>>? CollectObstacles,
    int SnowRevision);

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

    private readonly record struct PrecipTierConfig(
        string LayerName,
        int MaxInstances,
        Vector3 BoxSizeMeters,
        Vector2 UpperWindBlendRange,
        Vector2 FadeRangeMeters,
        Vector2 MinWidthPx,
        float MinCoverageAlpha,
        float MaxStretch,
        float AlphaMin,
        float AlphaSpan,
        float FwdBias,
        float CenterOffsetYMeters,
        float DensityAlphaBase,
        float DensityAlphaScale);

    private struct PrecipTier
    {
        public PrecipTierConfig Config;
        public MultiMeshInstance3D? Layer;
        public ShaderMaterial? Material;
    }

    private readonly record struct SharedPrecipUniforms(
        Vector3 CamScenePosMeters,
        Vector2 ContinuousOriginXzMeters,
        Vector2 LocalWindVelXzMps,
        Vector2 SynopticWindVelXzMps,
        Vector2 SurfaceOriginLocalXzMeters,
        float SnowFrac,
        float SnowFallSpeedMps,
        float RainFallSpeedMps,
        float FlakeDiameterMeters,
        float FlutterSpeedMps,
        float FlutterFreqHz,
        float TurbulenceSpeedMps,
        Vector3 SunDir,
        Vector3 SunColor,
        Vector3 SkyZenith,
        Vector3 SkyHorizon,
        float FogDensityPerMeter,
        float ForwardScatterG,
        float StormIntensity);

    private static readonly PrecipTierConfig[] TierConfigs =
    {
        new("PrecipNearLayer", NearMaxInstances, new Vector3(16.0f, 10.0f, 16.0f),
            new Vector2(0.0f, 0.0f), new Vector2(0.65f, 1.55f), new Vector2(2.8f, 2.0f),
            0.28f, 5.5f, 0.58f, 0.42f, 0.24f, 1.0f, 0.78f, 0.22f),
        new("PrecipMidLayer", MidMaxInstances, new Vector3(44.0f, 24.0f, 44.0f),
            new Vector2(0.0f, 0.50f), new Vector2(4.0f, 9.0f), new Vector2(2.4f, 1.8f),
            0.20f, 5.0f, 0.52f, 0.48f, 0.34f, 1.8f, 0.70f, 0.26f),
        new("PrecipFarLayer", FarMaxInstances, new Vector3(104.0f, 64.0f, 104.0f),
            new Vector2(0.0f, 0.75f), new Vector2(16.0f, 26.0f), new Vector2(2.0f, 1.6f),
            0.11f, 3.5f, 0.46f, 0.50f, 0.35f, 6.0f, 0.44f, 0.24f),
    };

    private static readonly Vector3 SpindriftBoxSizeMeters = new(36.0f, 5.5f, 36.0f);

    private const int SurfaceGridSize = 128;
    private const int CoarseSurfaceGridSize = 64;
    private const float SurfaceSpanMeters = 64.0f;
    private const float SurfaceRebuildMoveThresholdMeters = 2.5f;
    private const double SurfaceSlowRebuildIntervalSeconds = 0.35;
    private const float SurfaceSentinelYMeters = -10000.0f;

    // Exact LCM(16, 44, 104, 36) = 20592 m keeps all 3 precip tiers and spindrift continuous across origin rebases
    // while retaining sub-centimeter FP32 precision for shared world-space curl turbulence and spindrift motion.
    private const double SharedOriginWrapPeriodMeters = 20592.0;

    /// <summary>Solid obstacle / canopy wake footprint splatted onto the local 128x128 (0.5 m/texel) field.</summary>
    public readonly record struct PrecipObstacle(
        double WorldXMeters,
        double WorldZMeters,
        float BaseYMeters,
        float SolidRadiusMeters,
        float SolidHeightMeters,
        float CanopyRadiusMeters,
        float WakePorosityFrac,
        float OverheadLaiPeak);

    private const double SlipQuantumCount = 32.0;
    private const double AloftQuantumCount = 4.0;
    private const double WindWrapQuantumCount = SlipQuantumCount * AloftQuantumCount;
    private const double TwoPiRad = Math.PI * 2.0;
    private const double ShaderTimePeriodSeconds = TwoPiRad * 100.0;
    private const double SpindriftNoiseScrollRate = 0.65;
    private const double SpindriftNoiseScrollPeriod = 640.0;
    private const double FlutterSecondHarmonicRatio = 1.37;

    private readonly PrecipTier[] _tiers = new PrecipTier[3];
    private Shader _precipShader = null!;
    private Shader _spindriftShader = null!;
    private MultiMeshInstance3D? _spindriftLayer;
    private ShaderMaterial? _spindriftMaterial;

    private Image _surfaceImage = null!;
    private ImageTexture _surfaceTex = null!;
    private Image _windFieldImage = null!;
    private ImageTexture _windFieldTex = null!;

    private readonly float[] _coarseSurfaceRg = new float[(CoarseSurfaceGridSize + 1) * (CoarseSurfaceGridSize + 1) * 2];
    private readonly float[] _baseSurfaceRg = new float[SurfaceGridSize * SurfaceGridSize * 2];
    private readonly float[] _surfaceGrid = new float[SurfaceGridSize * SurfaceGridSize * 4];
    private readonly byte[] _surfaceBytes = new byte[SurfaceGridSize * SurfaceGridSize * 4 * sizeof(float)];
    private readonly float[] _windFieldGrid = new float[SurfaceGridSize * SurfaceGridSize * 4];
    private readonly byte[] _windFieldBytes = new byte[SurfaceGridSize * SurfaceGridSize * 4 * sizeof(float)];
    private readonly float[] _windRetentionGrid = new float[SurfaceGridSize * SurfaceGridSize];
    private readonly float[] _windDeflectCrossGrid = new float[SurfaceGridSize * SurfaceGridSize];
    private readonly float[] _windTransmittanceGrid = new float[SurfaceGridSize * SurfaceGridSize];
    private readonly List<PrecipObstacle> _cachedObstacles = new(256);

    private double _surfaceRebuildCooldownSeconds;
    private double _windFieldRebuildCooldownSeconds;
    private bool _surfaceHasSentinel;
    private bool _surfaceDirtyOnResume;
    private float _surfaceMinYMeters = float.NaN;
    private float _surfaceMaxYMeters = float.NaN;

    private bool _hasSurfaceOrigin;
    private double _surfaceOriginWorldXMeters;
    private double _surfaceOriginWorldZMeters;
    private double _lastSampledCamWorldXMeters;
    private double _lastSampledCamWorldZMeters;
    private int _lastSnowRevision = int.MinValue;
    private float _lastFieldWindXMps = float.NaN;
    private float _lastFieldWindZMps = float.NaN;

    private double _simTimeSeconds;
    private double _windOffsetXMeters;
    private double _windOffsetZMeters;
    private double _synopticWindOffsetXMeters;
    private double _synopticWindOffsetZMeters;
    private double _snowFallOffsetYMeters;
    private double _rainFallOffsetYMeters;
    private double _flutterPhaseRad;
    private double _flutterPhase2Rad;

    public Shader PrecipShader => _precipShader;
    public Shader SpindriftShader => _spindriftShader;
    public ShaderMaterial SpindriftMaterial => _spindriftMaterial!;

    public ShaderMaterial[] GetPrecipMaterials()
    {
        var mats = new ShaderMaterial[_tiers.Length];
        int count = 0;
        for (int i = 0; i < _tiers.Length; i++)
        {
            if (_tiers[i].Material != null)
                mats[count++] = _tiers[i].Material!;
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
                _precipShader, cfg.BoxSizeMeters, cfg.FadeRangeMeters, cfg.MinWidthPx, cfg.MinCoverageAlpha, cfg.MaxStretch);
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

        _spindriftMaterial = CreateSpindriftMaterial(_spindriftShader, SpindriftBoxSizeMeters);
        _spindriftLayer = CreateLayer("SpindriftLayer", SpindriftMaxInstances, _spindriftMaterial, rng, alphaMin: 0.65f, alphaSpan: 0.35f);
        AddChild(_spindriftLayer);
    }

    public override void _ExitTree()
    {
        for (int i = 0; i < _tiers.Length; i++)
            DisposeLayer(ref _tiers[i].Layer, ref _tiers[i].Material);
        DisposeLayer(ref _spindriftLayer, ref _spindriftMaterial);

        if (_surfaceTex != null && IsInstanceValid(_surfaceTex)) _surfaceTex.Dispose();
        if (_surfaceImage != null && IsInstanceValid(_surfaceImage)) _surfaceImage.Dispose();
        if (_windFieldTex != null && IsInstanceValid(_windFieldTex)) _windFieldTex.Dispose();
        if (_windFieldImage != null && IsInstanceValid(_windFieldImage)) _windFieldImage.Dispose();
        _surfaceTex = null!;
        _surfaceImage = null!;
        _windFieldTex = null!;
        _windFieldImage = null!;
    }

    private static void DisposeLayer(ref MultiMeshInstance3D? layer, ref ShaderMaterial? mat)
    {
        if (mat != null && IsInstanceValid(mat))
        {
            mat.SetShaderParameter("u_surface_height_tex", default(Variant));
            mat.SetShaderParameter("u_wind_field_tex", default(Variant));
        }
        if (layer != null && IsInstanceValid(layer))
        {
            MultiMesh? mm = layer.Multimesh;
            layer.Multimesh = null;
            if (mm != null && IsInstanceValid(mm))
            {
                Mesh? m = mm.Mesh;
                mm.Dispose();
                if (m != null && IsInstanceValid(m)) m.Dispose();
            }
        }
        if (mat != null && IsInstanceValid(mat))
            mat.Dispose();
        layer = null;
        mat = null;
    }

    private ShaderMaterial CreatePrecipMaterial(
        Shader shader,
        Vector3 boxSizeMeters,
        Vector2 nearFadeRangeMeters,
        Vector2 minWidthPx,
        float minCoverageAlpha,
        float maxStretch)
    {
        var mat = new ShaderMaterial { Shader = shader };
        mat.SetShaderParameter("u_box_size", boxSizeMeters);
        mat.SetShaderParameter("u_near_fade_range", nearFadeRangeMeters);
        mat.SetShaderParameter("u_min_width_px", minWidthPx);
        mat.SetShaderParameter("u_min_coverage_alpha", minCoverageAlpha);
        mat.SetShaderParameter("u_max_stretch", maxStretch);
        mat.SetShaderParameter("u_surface_height_tex", _surfaceTex);
        mat.SetShaderParameter("u_wind_field_tex", _windFieldTex);
        mat.SetShaderParameter("u_surface_span_m", SurfaceSpanMeters);
        return mat;
    }

    private ShaderMaterial CreateSpindriftMaterial(Shader shader, Vector3 boxSizeMeters)
    {
        var mat = new ShaderMaterial { Shader = shader };
        mat.SetShaderParameter("u_box_size", boxSizeMeters);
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
            CustomAabb = new Aabb(new Vector3(-64.0f, -32.0f, -64.0f), new Vector3(128.0f, 64.0f, 128.0f)),
            Visible = false,
        };
    }

    public void UpdatePrecipitation(in PrecipitationFrameInputs inputs)
    {
        if (_tiers[0].Layer == null || _spindriftLayer == null || _spindriftMaterial == null)
            return;

        PrecipitationDynamicsSample precip = inputs.Precip;
        float precipRateMmPerHour = (float)Math.Max(0.0, precip.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble());
        float blowingFrac = (float)Math.Clamp(precip.BlowingSnowIntensityFrac.ToDisplayDouble(), 0.0, 1.0);
        bool precipActive = precipRateMmPerHour > 0.01f;
        bool spindriftActive = blowingFrac > 0.01f;

        // Skip the 4,225-sample terrain scan and 512 KB GPU uploads completely during clear weather.
        if (!precipActive && !spindriftActive)
        {
            for (int i = 0; i < _tiers.Length; i++)
            {
                MultiMeshInstance3D? layer = _tiers[i].Layer;
                if (layer != null && layer.Visible)
                {
                    layer.Multimesh.VisibleInstanceCount = 0;
                    layer.Visible = false;
                }
            }
            if (_spindriftLayer.Visible)
            {
                _spindriftLayer.Multimesh.VisibleInstanceCount = 0;
                _spindriftLayer.Visible = false;
            }
            _surfaceDirtyOnResume = true;
            return;
        }

        double snowFracD = Math.Clamp(precip.SnowFrac.ToDisplayDouble(), 0.0, 1.0);
        double snowFallSpeedMpsD = Math.Max(0.25, precip.SnowFallSpeedMps.Mps().ToDisplayDouble());
        double rainFallSpeedMpsD = Math.Max(1.0, precip.RainFallSpeedMps.Mps().ToDisplayDouble());
        double flutterHzD = precip.FlutterFrequencyHz.Hz().ToDisplayDouble();
        if (!double.IsFinite(flutterHzD) || flutterHzD < 0.0)
            flutterHzD = 0.25;

        if (!inputs.Paused && inputs.DeltaSeconds > 0.0)
        {
            double dt = Math.Clamp(inputs.DeltaSeconds, 0.0, 0.1);
            _simTimeSeconds += dt;
            _windOffsetXMeters += inputs.LocalWindXMps * dt;
            _windOffsetZMeters += inputs.LocalWindZMps * dt;
            _synopticWindOffsetXMeters += inputs.SynopticWindXMps * dt;
            _synopticWindOffsetZMeters += inputs.SynopticWindZMps * dt;
            _snowFallOffsetYMeters += snowFallSpeedMpsD * dt;
            _rainFallOffsetYMeters += rainFallSpeedMpsD * dt;

            double flutterStepRad = TwoPiRad * Math.Max(flutterHzD, 0.25) * dt;
            _flutterPhaseRad = (_flutterPhaseRad + flutterStepRad) % TwoPiRad;
            _flutterPhase2Rad = (_flutterPhase2Rad + FlutterSecondHarmonicRatio * flutterStepRad) % TwoPiRad;
        }

        double camTrueWorldXMeters = inputs.CamScenePosMeters.X + inputs.OriginXMeters;
        double camTrueWorldZMeters = inputs.CamScenePosMeters.Z + inputs.OriginZMeters;
        UpdateSurfaceAndWindFieldsIfNeeded(
            camTrueWorldXMeters, camTrueWorldZMeters,
            inputs.LocalWindXMps, inputs.LocalWindZMps,
            inputs.SampleSurfaceMeters, inputs.CollectObstacles,
            inputs.SnowRevision, inputs.DeltaSeconds, inputs.Paused);

        Vector2 localWindVelXzMps = new(inputs.LocalWindXMps, inputs.LocalWindZMps);
        Vector2 synopticWindVelXzMps = new(inputs.SynopticWindXMps, inputs.SynopticWindZMps);
        Vector2 surfOriginLocalXzMeters = new(
            (float)(_surfaceOriginWorldXMeters - inputs.OriginXMeters),
            (float)(_surfaceOriginWorldZMeters - inputs.OriginZMeters));
        Vector2 continuousOriginXzMeters = new(
            (float)WrapPeriod(inputs.OriginXMeters, SharedOriginWrapPeriodMeters),
            (float)WrapPeriod(inputs.OriginZMeters, SharedOriginWrapPeriodMeters));

        Vector2 fwdXz = new(inputs.CamForward.X, inputs.CamForward.Z);
        float fwdLen = fwdXz.Length();
        Vector2 fwdDirXz = fwdLen > 1e-4f ? (fwdXz / fwdLen) : new Vector2(0.0f, -1.0f);

        float snowFrac = 0.0f;
        float countFrac = 0.0f;
        float flakeDiameterMeters = 0.0f;
        float flutterSpeedMps = 0.0f;
        float flutterFreqHz = 0.0f;
        float turbulenceSpeedMps = (float)Math.Max(0.0, precip.TurbulenceRmsSpeedMps.Mps().ToDisplayDouble());
        float forwardScatterG = (float)Math.Clamp(precip.ForwardScatterAsymmetry.ToDisplayDouble(), 0.0, 0.95);
        float stormIntensity = GodotMath.SmoothStep01(3.0f, 18.0f, precipRateMmPerHour);
        if (precipActive)
        {
            snowFrac = (float)snowFracD;
            double flakeDensity = Math.Max(0.0, precip.FlakeNumberDensityPerM3.PerM3().ToDisplayDouble());
            float snowNorm = (float)Math.Clamp(Math.Sqrt(flakeDensity / 3200.0) * 0.28, 0.0, 0.28);
            float rateNorm = (float)Math.Clamp(Math.Pow(precipRateMmPerHour / 6.8, 0.68), 0.0, 1.0);
            float synopticSpeedMps = MathF.Sqrt(inputs.SynopticWindXMps * inputs.SynopticWindXMps + inputs.SynopticWindZMps * inputs.SynopticWindZMps);
            float windBoost = snowFrac * Math.Clamp((synopticSpeedMps - 10.0f) / 10.0f, 0.0f, 0.26f);
            countFrac = Math.Clamp(MathF.Max(snowNorm, rateNorm) + windBoost, 0.0f, 1.0f);
            flakeDiameterMeters = (float)Math.Clamp(precip.MedianFlakeDiameterMeters.Meters().ToDisplayDouble(), 0.001, 0.018);
            flutterSpeedMps = (float)Math.Max(0.0, precip.FlutterSpeedMps.Mps().ToDisplayDouble());
            flutterFreqHz = (float)flutterHzD;
        }

        var shared = new SharedPrecipUniforms(
            inputs.CamScenePosMeters,
            continuousOriginXzMeters,
            localWindVelXzMps,
            synopticWindVelXzMps,
            surfOriginLocalXzMeters,
            snowFrac,
            (float)snowFallSpeedMpsD,
            (float)rainFallSpeedMpsD,
            flakeDiameterMeters,
            flutterSpeedMps,
            flutterFreqHz,
            turbulenceSpeedMps,
            inputs.SunDir,
            inputs.SunColor,
            inputs.SkyZenith,
            inputs.SkyHorizon,
            inputs.FogDensityPerMeter,
            forwardScatterG,
            stormIntensity);

        for (int i = 0; i < _tiers.Length; i++)
        {
            ref readonly PrecipTier tier = ref _tiers[i];
            if (tier.Layer == null || tier.Material == null)
                continue;
            PrecipTierConfig cfg = tier.Config;
            Vector3 boxCenter = new(
                inputs.CamScenePosMeters.X + fwdDirXz.X * (cfg.FwdBias * cfg.BoxSizeMeters.X),
                inputs.CamScenePosMeters.Y + cfg.CenterOffsetYMeters,
                inputs.CamScenePosMeters.Z + fwdDirXz.Y * (cfg.FwdBias * cfg.BoxSizeMeters.Z));
            tier.Layer.CustomAabb = new Aabb(boxCenter - cfg.BoxSizeMeters * 0.5f, cfg.BoxSizeMeters);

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

            float densityAlpha = Math.Clamp(
                cfg.DensityAlphaBase + cfg.DensityAlphaScale * countFrac,
                cfg.DensityAlphaBase,
                cfg.DensityAlphaBase + cfg.DensityAlphaScale);
            PushPrecipUniforms(tier.Material, cfg.BoxSizeMeters, boxCenter, cfg.UpperWindBlendRange, shared, densityAlpha);
        }

        if (!spindriftActive)
        {
            _spindriftLayer.Multimesh.VisibleInstanceCount = 0;
            _spindriftLayer.Visible = false;
        }
        else
        {
            float spindriftHeightMeters = (float)Math.Clamp(precip.SpindriftHeightMeters.Meters().ToDisplayDouble(), 0.2, 4.5);
            Vector3 spindriftBoxCenter = new(
                inputs.CamScenePosMeters.X + fwdDirXz.X * (0.32f * SpindriftBoxSizeMeters.X),
                inputs.CamScenePosMeters.Y,
                inputs.CamScenePosMeters.Z + fwdDirXz.Y * (0.32f * SpindriftBoxSizeMeters.Z));

            // Expand vertical AABB across local slope relief so steep mountain ridges never frustum-cull spindrift.
            float aabbMinY = float.IsFinite(_surfaceMinYMeters)
                ? MathF.Min(inputs.CamScenePosMeters.Y - 40.0f, _surfaceMinYMeters - 2.0f)
                : inputs.CamScenePosMeters.Y - 40.0f;
            float aabbMaxY = float.IsFinite(_surfaceMaxYMeters)
                ? MathF.Max(inputs.CamScenePosMeters.Y + 40.0f, _surfaceMaxYMeters + spindriftHeightMeters + 4.0f)
                : inputs.CamScenePosMeters.Y + 40.0f;
            Vector3 spindriftAabbPos = new(
                spindriftBoxCenter.X - SpindriftBoxSizeMeters.X * 0.5f,
                aabbMinY,
                spindriftBoxCenter.Z - SpindriftBoxSizeMeters.Z * 0.5f);
            Vector3 spindriftAabbSize = new(
                SpindriftBoxSizeMeters.X,
                MathF.Max(SpindriftBoxSizeMeters.Y, aabbMaxY - aabbMinY),
                SpindriftBoxSizeMeters.Z);
            _spindriftLayer.CustomAabb = new Aabb(spindriftAabbPos, spindriftAabbSize);

            float spinCountFrac = Math.Clamp(MathF.Pow(blowingFrac, 0.55f), 0.10f, 1.0f);
            int spinCount = Math.Clamp((int)(SpindriftMaxInstances * spinCountFrac), 1, SpindriftMaxInstances);
            _spindriftLayer.Multimesh.VisibleInstanceCount = spinCount;
            _spindriftLayer.Visible = true;

            _spindriftMaterial.SetShaderParameter("u_cam_scene_pos_m", shared.CamScenePosMeters);
            _spindriftMaterial.SetShaderParameter("u_box_center", spindriftBoxCenter);
            _spindriftMaterial.SetShaderParameter("u_origin_xz", shared.ContinuousOriginXzMeters);
            _spindriftMaterial.SetShaderParameter("u_time", (float)(_simTimeSeconds % ShaderTimePeriodSeconds));
            _spindriftMaterial.SetShaderParameter(
                "u_noise_scroll",
                (float)((_simTimeSeconds * SpindriftNoiseScrollRate) % SpindriftNoiseScrollPeriod));
            _spindriftMaterial.SetShaderParameter(
                "u_wind_offset_xz",
                new Vector2(
                    (float)WrapPeriod(_windOffsetXMeters, SlipQuantumCount * SpindriftBoxSizeMeters.X),
                    (float)WrapPeriod(_windOffsetZMeters, SlipQuantumCount * SpindriftBoxSizeMeters.Z)));
            _spindriftMaterial.SetShaderParameter("u_wind_vel_xz_mps", shared.LocalWindVelXzMps);
            _spindriftMaterial.SetShaderParameter("u_blowing_intensity", blowingFrac);
            _spindriftMaterial.SetShaderParameter("u_spindrift_height_m", spindriftHeightMeters);
            _spindriftMaterial.SetShaderParameter("u_turbulence_speed_mps", shared.TurbulenceSpeedMps);
            _spindriftMaterial.SetShaderParameter("u_sun_dir", shared.SunDir);
            _spindriftMaterial.SetShaderParameter("u_sun_color", shared.SunColor);
            _spindriftMaterial.SetShaderParameter("u_sky_zenith", shared.SkyZenith);
            _spindriftMaterial.SetShaderParameter("u_sky_horizon", shared.SkyHorizon);
            _spindriftMaterial.SetShaderParameter("u_fog_density", shared.FogDensityPerMeter);
            _spindriftMaterial.SetShaderParameter("u_forward_scatter_g", shared.ForwardScatterG);
            _spindriftMaterial.SetShaderParameter("u_surface_origin_xz", shared.SurfaceOriginLocalXzMeters);
        }
    }

    private static double WrapPeriod(double value, double period)
    {
        double r = value % period;
        return r < 0.0 ? r + period : r;
    }

    private void PushPrecipUniforms(
        ShaderMaterial mat,
        Vector3 boxSizeMeters,
        Vector3 boxCenter,
        Vector2 upperWindBlendRange,
        in SharedPrecipUniforms shared,
        float densityAlpha)
    {
        mat.SetShaderParameter("u_cam_scene_pos_m", shared.CamScenePosMeters);
        mat.SetShaderParameter("u_box_center", boxCenter);
        mat.SetShaderParameter("u_aloft_range", upperWindBlendRange);
        mat.SetShaderParameter("u_origin_xz", shared.ContinuousOriginXzMeters);
        mat.SetShaderParameter("u_time", (float)(_simTimeSeconds % ShaderTimePeriodSeconds));
        mat.SetShaderParameter(
            "u_wind_offset_xz",
            new Vector2(
                (float)WrapPeriod(_windOffsetXMeters, WindWrapQuantumCount * boxSizeMeters.X),
                (float)WrapPeriod(_windOffsetZMeters, WindWrapQuantumCount * boxSizeMeters.Z)));
        mat.SetShaderParameter(
            "u_synoptic_wind_offset_xz",
            new Vector2(
                (float)WrapPeriod(_synopticWindOffsetXMeters, WindWrapQuantumCount * boxSizeMeters.X),
                (float)WrapPeriod(_synopticWindOffsetZMeters, WindWrapQuantumCount * boxSizeMeters.Z)));
        mat.SetShaderParameter("u_wind_vel_xz_mps", shared.LocalWindVelXzMps);
        mat.SetShaderParameter("u_synoptic_wind_vel_xz", shared.SynopticWindVelXzMps);
        mat.SetShaderParameter("u_snow_fall_offset_y", (float)WrapPeriod(_snowFallOffsetYMeters, SlipQuantumCount * boxSizeMeters.Y));
        mat.SetShaderParameter("u_rain_fall_offset_y", (float)WrapPeriod(_rainFallOffsetYMeters, SlipQuantumCount * boxSizeMeters.Y));
        mat.SetShaderParameter("u_flutter_phase_rad", (float)_flutterPhaseRad);
        mat.SetShaderParameter("u_flutter_phase2_rad", (float)_flutterPhase2Rad);
        mat.SetShaderParameter("u_snow_fall_speed", shared.SnowFallSpeedMps);
        mat.SetShaderParameter("u_rain_fall_speed", shared.RainFallSpeedMps);
        mat.SetShaderParameter("u_snow_frac", shared.SnowFrac);
        mat.SetShaderParameter("u_flake_diameter_m", shared.FlakeDiameterMeters);
        mat.SetShaderParameter("u_flutter_speed_mps", shared.FlutterSpeedMps);
        mat.SetShaderParameter("u_flutter_freq_hz", shared.FlutterFreqHz);
        mat.SetShaderParameter("u_turbulence_speed_mps", shared.TurbulenceSpeedMps);
        mat.SetShaderParameter("u_sun_dir", shared.SunDir);
        mat.SetShaderParameter("u_sun_color", shared.SunColor);
        mat.SetShaderParameter("u_sky_zenith", shared.SkyZenith);
        mat.SetShaderParameter("u_sky_horizon", shared.SkyHorizon);
        mat.SetShaderParameter("u_fog_density", shared.FogDensityPerMeter);
        mat.SetShaderParameter("u_forward_scatter_g", shared.ForwardScatterG);
        mat.SetShaderParameter("u_density_alpha", densityAlpha);
        mat.SetShaderParameter("u_storm_intensity", shared.StormIntensity);
        mat.SetShaderParameter("u_surface_origin_xz", shared.SurfaceOriginLocalXzMeters);
    }

    private void UpdateSurfaceAndWindFieldsIfNeeded(
        double camTrueWorldXMeters,
        double camTrueWorldZMeters,
        float localWindXMps,
        float localWindZMps,
        Func<double, double, Vector2> sampleSurfaceMeters,
        Action<double, double, double, List<PrecipObstacle>>? collectObstacles,
        int snowRevision,
        double deltaSeconds,
        bool paused)
    {
        if (sampleSurfaceMeters == null)
            return;

        if (deltaSeconds > 0.0)
        {
            double clampedDt = Math.Min(deltaSeconds, 0.25);
            _surfaceRebuildCooldownSeconds = Math.Max(0.0, _surfaceRebuildCooldownSeconds - clampedDt);
            _windFieldRebuildCooldownSeconds = Math.Max(0.0, _windFieldRebuildCooldownSeconds - clampedDt);
        }

        double dx = camTrueWorldXMeters - _lastSampledCamWorldXMeters;
        double dz = camTrueWorldZMeters - _lastSampledCamWorldZMeters;
        bool movedEnough = !_hasSurfaceOrigin
            || _surfaceDirtyOnResume
            || (dx * dx + dz * dz) >= SurfaceRebuildMoveThresholdMeters * SurfaceRebuildMoveThresholdMeters;
        bool snowChanged = snowRevision != _lastSnowRevision;

        bool fullRebuildDue = movedEnough
            || (paused && snowChanged)
            || ((snowChanged || _surfaceHasSentinel) && _surfaceRebuildCooldownSeconds <= 0.0);

        float dwx = float.IsFinite(_lastFieldWindXMps) ? (localWindXMps - _lastFieldWindXMps) : 999.0f;
        float dwz = float.IsFinite(_lastFieldWindZMps) ? (localWindZMps - _lastFieldWindZMps) : 999.0f;
        bool windChanged = (dwx * dwx + dwz * dwz) >= 0.45f * 0.45f;
        bool windOnlyRebuildDue = !fullRebuildDue && _hasSurfaceOrigin && windChanged
            && (paused || _windFieldRebuildCooldownSeconds <= 0.0);

        if (!fullRebuildDue && !windOnlyRebuildDue)
            return;

        _surfaceDirtyOnResume = false;
        double halfSpan = SurfaceSpanMeters * 0.5;
        if (fullRebuildDue)
        {
            double originWorldX = Math.Floor(camTrueWorldXMeters - halfSpan);
            double originWorldZ = Math.Floor(camTrueWorldZMeters - halfSpan);
            const int coarseStride = CoarseSurfaceGridSize + 1;
            double coarseStepMeters = SurfaceSpanMeters / CoarseSurfaceGridSize;
            float minY = float.PositiveInfinity;
            float maxY = float.NegativeInfinity;

            for (int sz = 0; sz < coarseStride; sz++)
            {
                double wz = originWorldZ + sz * coarseStepMeters;
                int row = sz * coarseStride;
                for (int sx = 0; sx < coarseStride; sx++)
                {
                    double wx = originWorldX + sx * coarseStepMeters;
                    Vector2 sample = sampleSurfaceMeters(wx, wz);
                    bool valid = float.IsFinite(sample.X) && sample.X > -9000.0f;
                    int idx = (row + sx) * 2;
                    if (valid)
                    {
                        _coarseSurfaceRg[idx] = sample.X;
                        _coarseSurfaceRg[idx + 1] = float.IsFinite(sample.Y) ? Math.Max(0.0f, sample.Y) : 0.0f;
                        if (sample.X < minY) minY = sample.X;
                        if (sample.X > maxY) maxY = sample.X;
                    }
                    else
                    {
                        _coarseSurfaceRg[idx] = SurfaceSentinelYMeters;
                        _coarseSurfaceRg[idx + 1] = 0.0f;
                    }
                }
            }

            _surfaceMinYMeters = float.IsFinite(minY) ? minY : float.NaN;
            _surfaceMaxYMeters = float.IsFinite(maxY) ? maxY : float.NaN;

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
                        _baseSurfaceRg[dstIdx] = SurfaceSentinelYMeters;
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
            _surfaceRebuildCooldownSeconds = SurfaceSlowRebuildIntervalSeconds;
            _surfaceOriginWorldXMeters = originWorldX;
            _surfaceOriginWorldZMeters = originWorldZ;
            _lastSampledCamWorldXMeters = camTrueWorldXMeters;
            _lastSampledCamWorldZMeters = camTrueWorldZMeters;
            _lastSnowRevision = snowRevision;
        }

        SplatObstaclesAndWindField(localWindXMps, localWindZMps);
        _windFieldRebuildCooldownSeconds = SurfaceSlowRebuildIntervalSeconds;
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

        float windSpeedMps = MathF.Sqrt(localWindXMps * localWindXMps + localWindZMps * localWindZMps);
        bool hasWind = windSpeedMps > 0.25f;
        float ux = hasWind ? (localWindXMps / windSpeedMps) : 1.0f;
        float uz = hasWind ? (localWindZMps / windSpeedMps) : 0.0f;
        float lx = -uz;
        float lz = ux;

        float stepMeters = SurfaceSpanMeters / SurfaceGridSize;
        float invStep = 1.0f / stepMeters;
        double originX = _surfaceOriginWorldXMeters;
        double originZ = _surfaceOriginWorldZMeters;
        float impactWindScale = windSpeedMps > 2.0f ? Math.Clamp((windSpeedMps - 2.0f) / 10.0f, 0.0f, 1.0f) : 0.0f;

        for (int o = 0; o < _cachedObstacles.Count; o++)
        {
            PrecipObstacle obs = _cachedObstacles[o];
            float relX = (float)(obs.WorldXMeters - originX);
            float relZ = (float)(obs.WorldZMeters - originZ);
            float solidR = MathF.Max(0.18f, obs.SolidRadiusMeters);
            float solidTopY = obs.BaseYMeters + obs.SolidHeightMeters;
            float porosity = Math.Clamp(obs.WakePorosityFrac, 0.0f, 0.90f);

            SplatSolidShadow(relX, relZ, solidR, solidTopY, impactWindScale, ux, uz, lx, lz, stepMeters, invStep);
            if (obs.OverheadLaiPeak > 0.005f)
                SplatCanopyInterception(relX, relZ, solidR, obs.CanopyRadiusMeters, obs.OverheadLaiPeak, hasWind, windSpeedMps, ux, uz, stepMeters, invStep);
            if (hasWind)
                SplatAerodynamicWake(relX, relZ, solidR, obs.CanopyRadiusMeters, porosity, windSpeedMps, ux, uz, lx, lz, stepMeters, invStep);
        }

        float maxCrossSpeed = windSpeedMps * 0.75f;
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

    private static bool TryComputeGridBounds(
        float minX, float maxX, float minZ, float maxZ, float invStep,
        out int gxMin, out int gxMax, out int gzMin, out int gzMax)
    {
        if (maxX < 0.0f || minX >= SurfaceSpanMeters || maxZ < 0.0f || minZ >= SurfaceSpanMeters)
        {
            gxMin = gxMax = gzMin = gzMax = 0;
            return false;
        }
        gxMin = Math.Clamp((int)MathF.Floor(minX * invStep), 0, SurfaceGridSize - 1);
        gxMax = Math.Clamp((int)MathF.Ceiling(maxX * invStep), 0, SurfaceGridSize - 1);
        gzMin = Math.Clamp((int)MathF.Floor(minZ * invStep), 0, SurfaceGridSize - 1);
        gzMax = Math.Clamp((int)MathF.Ceiling(maxZ * invStep), 0, SurfaceGridSize - 1);
        return gxMin <= gxMax && gzMin <= gzMax;
    }

    private void SplatSolidShadow(
        float relX, float relZ, float solidR, float solidTopY, float impactWindScale,
        float ux, float uz, float lx, float lz, float stepMeters, float invStep)
    {
        float shadowLen = impactWindScale * Math.Clamp(solidR * 2.2f, 0.5f, 1.5f);
        float solidReach = solidR + 0.30f + shadowLen;
        if (!TryComputeGridBounds(relX - solidReach, relX + solidReach, relZ - solidReach, relZ + solidReach, invStep,
                out int sMinX, out int sMaxX, out int sMinZ, out int sMaxZ))
            return;

        float outerSolidR = solidR + 0.25f;
        float outerSolidR2 = outerSolidR * outerSolidR;
        for (int gz = sMinZ; gz <= sMaxZ; gz++)
        {
            float dz = (gz + 0.5f) * stepMeters - relZ;
            int row = gz * SurfaceGridSize;
            for (int gx = sMinX; gx <= sMaxX; gx++)
            {
                float dx = (gx + 0.5f) * stepMeters - relX;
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
                        _surfaceGrid[rgba + 2] = newH * newMask;
                        _surfaceGrid[rgba + 3] = newMask;
                    }
                }
            }
        }
    }

    private void SplatCanopyInterception(
        float relX, float relZ, float solidR, float canopyRadiusMeters, float overheadLaiPeak,
        bool hasWind, float windSpeedMps, float ux, float uz, float stepMeters, float invStep)
    {
        float crownR = MathF.Max(canopyRadiusMeters, solidR);
        float driftShift = hasWind ? Math.Clamp(windSpeedMps * 0.12f, 0.0f, 1.8f) : 0.0f;
        float cRelX = relX + ux * driftShift;
        float cRelZ = relZ + uz * driftShift;
        if (!TryComputeGridBounds(cRelX - crownR, cRelX + crownR, cRelZ - crownR, cRelZ + crownR, invStep,
                out int cMinX, out int cMaxX, out int cMinZ, out int cMaxZ))
            return;

        float crownR2 = crownR * crownR;
        float invCrownR2 = 1.0f / MathF.Max(crownR2, 0.04f);
        for (int gz = cMinZ; gz <= cMaxZ; gz++)
        {
            float dz = (gz + 0.5f) * stepMeters - cRelZ;
            int row = gz * SurfaceGridSize;
            for (int gx = cMinX; gx <= cMaxX; gx++)
            {
                float dx = (gx + 0.5f) * stepMeters - cRelX;
                float dist2 = dx * dx + dz * dz;
                if (dist2 >= crownR2)
                    continue;

                float laiLocal = overheadLaiPeak * MathF.Exp(-2.8f * (dist2 * invCrownR2));
                _windTransmittanceGrid[row + gx] *= MathF.Exp(-0.50f * laiLocal);
            }
        }
    }

    private void SplatAerodynamicWake(
        float relX, float relZ, float solidR, float canopyRadiusMeters, float porosity, float windSpeedMps,
        float ux, float uz, float lx, float lz, float stepMeters, float invStep)
    {
        float wObs = MathF.Max(solidR * 2.0f, canopyRadiusMeters * 1.45f);
        float rPot = MathF.Max(solidR * 1.35f, 0.45f);
        float wakeLen = Math.Clamp(wObs * 7.0f, 3.5f, 14.0f);
        float maxLat = 0.52f * wObs + 0.14f * wakeLen + 1.5f * rPot;
        float upwindPad = 2.4f * rPot;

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

        if (!TryComputeGridBounds(boxMinX, boxMaxX, boxMinZ, boxMaxZ, invStep,
                out int wMinX, out int wMaxX, out int wMinZ, out int wMaxZ))
            return;

        float rPot2 = rPot * rPot;
        float potOuter = rPot * 3.2f;
        float potOuter2 = potOuter * potOuter;
        float solidWakeLen = MathF.Min(wakeLen, solidR * 12.0f + 2.0f);
        float solidness = 1.0f - porosity;

        for (int gz = wMinZ; gz <= wMaxZ; gz++)
        {
            float dz = (gz + 0.5f) * stepMeters - relZ;
            int row = gz * SurfaceGridSize;
            for (int gx = wMinX; gx <= wMaxX; gx++)
            {
                float dx = (gx + 0.5f) * stepMeters - relX;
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
                        _windDeflectCrossGrid[cellIdx] += latPush * windSpeedMps;

                        if (absCross > 0.72f * rPot && MathF.Abs(along) < 1.25f * rPot)
                        {
                            float flankBoost = 0.22f * potEnv * (0.40f + 0.60f * solidness);
                            _windRetentionGrid[cellIdx] *= (1.0f + flankBoost);
                        }
                    }
                }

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
}
