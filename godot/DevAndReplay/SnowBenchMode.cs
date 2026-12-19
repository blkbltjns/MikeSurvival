#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Live-tunable benchmark trail stamping parameters for <see cref="SnowBenchMode"/>.
/// </summary>
public sealed class BenchTrailConfig
{
    public double FluffyStrideMeters { get; set; } = 0.56;
    public double FluffyStanceHalfWidthMeters { get; set; } = 0.21;
    public double FluffyMinDepthMeters { get; set; } = 0.48;
    public double FluffyMaxDepthMeters { get; set; } = 0.64;
    public double CohesiveStrideMeters { get; set; } = 0.76;
    public double CohesiveStanceHalfWidthMeters { get; set; } = 0.24;
    public double CohesiveMinDepthMeters { get; set; } = 0.46;
    public double CohesiveMaxDepthMeters { get; set; } = 0.66;
    public double BenchStrideMeters { get; set; } = 0.48;
    public double BenchMinDepthMeters { get; set; } = 0.12;
    public double BenchMaxDepthMeters { get; set; } = 0.18;
    public bool BenchDoubleStamp { get; set; } = true;
    public double SeedOffset { get; set; }
}

internal sealed class BenchEnvPatch
{
    public double? Hour { get; init; }
    public float? Exposure { get; init; }
    public float? TonemapWhite { get; init; }
    public global::Godot.Environment.ToneMapper? TonemapMode { get; init; }
    public float? LightEnergy { get; init; }
    public Color? LightColor { get; init; }
    public global::Godot.Environment.AmbientSource? AmbientSource { get; init; }
    public float? AmbientSkyContribution { get; init; }
    public float? AmbientEnergy { get; init; }
    public Color? AmbientColor { get; init; }
    public float? SkyEnergy { get; init; }
    public float? ShadowBlur { get; init; }
    public float? ShadowBias { get; init; }
    public float? ShadowNormalBias { get; init; }
    public float? ShadowMaxDistanceMeters { get; init; }
    public bool? UseTaa { get; init; }
    public bool? ClodsEnabled { get; init; }
    public bool? DeformEnabled { get; init; }
    public bool? ShadowBlockEnabled { get; init; }
    public float? SnowFreshness { get; init; }
    public float? SnowMelt { get; init; }
    public float? SunDirectFrac { get; init; }
    public float? BillowAmplitudeMeters { get; init; }
}

internal readonly struct BenchRestampSummary
{
    public int ActiveTracks { get; }
    public int VisibleClods { get; }
    public SnowTrackVisualTuning TrackTuning { get; }
    public SnowClodTuning ClodTuning { get; }
    public BenchTrailConfig TrailConfig { get; }

    public BenchRestampSummary(
        int activeTracks,
        int visibleClods,
        SnowTrackVisualTuning trackTuning,
        SnowClodTuning clodTuning,
        BenchTrailConfig trailConfig)
    {
        ActiveTracks = activeTracks;
        VisibleClods = visibleClods;
        TrackTuning = trackTuning;
        ClodTuning = clodTuning;
        TrailConfig = trailConfig;
    }
}

/// <summary>
/// Fast-boot (~1 s) visual test bench enabled via <c>--snow-bench</c>.
/// Builds a single 160x160 m snow mesh (gentle 4% meadow transitioning into a 28 deg side-slope),
/// a cast shadow block, and pre-stamped trails across four snow densities (160, 310, 360, 440 kg/m3),
/// wired directly to <see cref="LiveDevBridge"/> for instant shader hot-swaps and multi-angle captures.
/// </summary>
public sealed class SnowBenchMode : IDisposable
{
    private enum BenchTrailStyle : byte
    {
        Straight = 0,
        Meander = 1,
        TightS = 2,
        SideSlope = 3,
    }

    private const int HalfSpanMeters = 80;
    private const float DefaultSnowFreshness = 0.85f;
    // Matches UnifiedWatershedConstants.SnowDensityKgPerM3 (310 kg/m3) snow depth mapping for u_snow_cover=0.95, drift=1.60 (~1.24 m).
    private static readonly float SnowDepthOffsetMeters =
        (0.24f * 1.60f) * (1000.0f / (float)UnifiedWatershedConstants.SnowDensityKgPerM3.KgPerM3().ToDisplayDouble());
    private const float SideSlopeTan28Deg = 0.53170943f;
    private const float MeadowSlopeZ = -0.04f;
    private const float CameraEyeHeightMeters = 1.65f;

    public WildernessAssets Assets { get; private set; } = null!;
    public SnowTrackField Tracks { get; } = new();
    public SnowTracks3D Tracks3D { get; } = new();
    public SnowDeformMesh3D DeformMesh3D { get; } = new();
    public SnowClods3D Clods3D { get; } = new();
    public BenchTrailConfig TrailConfig { get; } = new();

    private Node3D _host = null!;
    private Node3D _cameraYawRig = null!;
    private Node3D _cameraPitchRig = null!;
    private Camera3D _camera = null!;
    private DirectionalLight3D _sunLight = null!;
    private WorldEnvironment _worldEnv = null!;
    private ShaderMaterial _terrainMat = null!;
    private MeshInstance3D _benchTerrainInst = null!;
    private MeshInstance3D _shadowBlock = null!;
    private ShaderMaterial _skyShaderMaterial = null!;
    private ImageTexture3D _dummyCloudLatticeTex = null!;
    private ImageTexture3D _dummyCloudVolumeTex = null!;
    private ImageTexture _dummyBlackTex2D = null!;
    private bool _hasGlobalWindDirXZ;

    private double _camXMeters = -16.0;
    private double _camZMeters = 26.0;
    private float _yawRad;
    private float _pitchRad = Mathf.DegToRad(-14.0f);
    private float _sunHour = 14.5f;
    private float _benchBillowAmpMeters = 0.22f;
    private float _snowMelt = 0.15f;
    private float _sunDirectFrac = 0.88f;
    private bool _hasLightEnergyOverride;
    private float _lightEnergyOverride = 1.85f;
    private bool _hasLightColorOverride;
    private Color _lightColorOverride = new Color(1.0f, 0.97f, 0.92f);
    private bool _hasAmbientColorOverride;
    private bool _hasSkyEnergyOverride;
    private bool _draggingLook;
    private Vector2 _lastMousePos;
    private readonly Func<double, double, double> _sampleElevDelegate;
    private readonly SnowDeformMesh3D.SampleBaseSnowSurface _sampleDeformSurfaceDelegate;
    private Vector3 _lastSunDir = new Vector3(0.45f, 0.72f, 0.53f).Normalized();
    private bool _disposed;

    public double CameraXMeters => _camXMeters;
    public double CameraZMeters => _camZMeters;
    public float YawDeg => Mathf.RadToDeg(_yawRad);
    public float PitchDeg => Mathf.RadToDeg(_pitchRad);
    public float SunHour => _sunHour;

    public SnowBenchMode()
    {
        _sampleElevDelegate = SampleSurfaceYMeters;
        _sampleDeformSurfaceDelegate = SampleDeformBaseSurface;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _draggingLook = false;

        if (GodotObject.IsInstanceValid(DeformMesh3D))
            DeformMesh3D.ReleaseTerrain();
        if (GodotObject.IsInstanceValid(Clods3D))
            Clods3D.AttachTerrainMaterial(null);

        Assets?.ResetGlobalShaderUniforms();

        if (GodotObject.IsInstanceValid(_benchTerrainInst))
        {
            Mesh? benchMesh = _benchTerrainInst.Mesh;
            _benchTerrainInst.Mesh = null;
            if (benchMesh != null && GodotObject.IsInstanceValid(benchMesh))
                benchMesh.Dispose();
        }
        if (GodotObject.IsInstanceValid(_shadowBlock))
        {
            Mesh? boxMesh = _shadowBlock.Mesh;
            Material? boxMat = _shadowBlock.MaterialOverride;
            _shadowBlock.Mesh = null;
            _shadowBlock.MaterialOverride = null;
            if (boxMesh != null && GodotObject.IsInstanceValid(boxMesh))
                boxMesh.Dispose();
            if (boxMat != null && GodotObject.IsInstanceValid(boxMat))
                boxMat.Dispose();
        }

        if (GodotObject.IsInstanceValid(_worldEnv) && _worldEnv.Environment?.Sky != null)
            _worldEnv.Environment.Sky.SkyMaterial = null;
        if (_hasGlobalWindDirXZ)
        {
            RenderingServer.GlobalShaderParameterSet("u_wind_dir_xz", new Vector2(1.0f, 0.0f));
            _hasGlobalWindDirXZ = false;
        }
        if (_skyShaderMaterial != null && GodotObject.IsInstanceValid(_skyShaderMaterial))
        {
            _skyShaderMaterial.SetShaderParameter("u_cloud_lattice", default(Variant));
            _skyShaderMaterial.SetShaderParameter("u_cloud_shape_tex", default(Variant));
            _skyShaderMaterial.SetShaderParameter("u_cloud_detail_tex", default(Variant));
            _skyShaderMaterial.SetShaderParameter("u_star_catalog_tex", default(Variant));
            _skyShaderMaterial.SetShaderParameter("u_lunar_surface_tex", default(Variant));
            _skyShaderMaterial.SetShaderParameter("u_milky_way_tex", default(Variant));
            _skyShaderMaterial.Dispose();
        }
        if (_dummyCloudLatticeTex != null && GodotObject.IsInstanceValid(_dummyCloudLatticeTex))
            _dummyCloudLatticeTex.Dispose();
        if (_dummyCloudVolumeTex != null && GodotObject.IsInstanceValid(_dummyCloudVolumeTex))
            _dummyCloudVolumeTex.Dispose();
        if (_dummyBlackTex2D != null && GodotObject.IsInstanceValid(_dummyBlackTex2D))
            _dummyBlackTex2D.Dispose();
        _skyShaderMaterial = null!;
        _dummyCloudLatticeTex = null!;
        _dummyCloudVolumeTex = null!;
        _dummyBlackTex2D = null!;

        if (GodotObject.IsInstanceValid(DeformMesh3D) && !DeformMesh3D.IsInsideTree())
            DeformMesh3D.Free();
        if (GodotObject.IsInstanceValid(Clods3D) && !Clods3D.IsInsideTree())
            Clods3D.Free();

        Tracks3D?.Dispose();
        Assets?.Dispose();
    }

    public void OnFocusLost() => _draggingLook = false;

    private float ResolveSnowFreshness()
        => Tracks3D.Tuning.SnowFreshness >= 0.0f
            ? Math.Clamp(Tracks3D.Tuning.SnowFreshness, 0.0f, 1.0f)
            : DefaultSnowFreshness;

    private void UpdateShadowBlockPosition()
    {
        if (GodotObject.IsInstanceValid(_shadowBlock))
            _shadowBlock.Position = new Vector3(-7.0f, (float)SampleSurfaceYMeters(-7.0, -12.0) + 6.5f, -12.0f);
    }

    private void SampleDeformBaseSurface(
        double wx,
        double wz,
        out float surfaceYMeters,
        out float snowDepthMeters,
        out float canopyShade,
        out float slopeMask)
    {
        surfaceYMeters = (float)SampleSurfaceYMeters(wx, wz);
        snowDepthMeters = SnowDepthOffsetMeters;
        canopyShade = 0.0f;
        slopeMask = 1.0f;
    }

    public void Initialize(Node3D host, IReadOnlyDictionary<string, string?> args)
    {
        _host = host;
        Assets = WildernessAssets.LoadSnowBenchOnly();
        _terrainMat = Assets.TerrainMaterial;

        // Configure snow shader for deep (~1.24 m) clean winter snowpack across the bench.
        Tracks3D.Tuning.SnowFreshness = DefaultSnowFreshness;
        _terrainMat.SetShaderParameter("u_snow_lut_enabled", 0.0f);
        _terrainMat.SetShaderParameter("u_snow_cover", 0.95f);
        _terrainMat.SetShaderParameter("u_snow_melt", _snowMelt);
        _terrainMat.SetShaderParameter("u_snow_freshness", ResolveSnowFreshness());

        // Match Rockies prevailing winter-spring blowing-snow wind direction from Model SSOT (WNW 290 deg -> ESE 110 deg).
        _hasGlobalWindDirXZ = ProjectSettings.HasSetting("shader_globals/u_wind_dir_xz");
        if (_hasGlobalWindDirXZ)
        {
            RenderingServer.GlobalShaderParameterSet("u_wind_dir_xz", new Vector2(
                (float)SnowpackPhysics.PrevailingWinterWindDirXFrac.ToDisplayDouble(),
                (float)SnowpackPhysics.PrevailingWinterWindDirZFrac.ToDisplayDouble()));
        }

        Viewport vp = host.GetViewport();
        vp.UseTaa = true;
        vp.Msaa3D = Viewport.Msaa.Disabled;
        RenderingServer.DirectionalSoftShadowFilterSetQuality(RenderingServer.ShadowQuality.SoftUltra);
        BuildEnvironment(host);
        BuildBenchTerrainMesh(host);
        BuildShadowBlock(host);
        DeformMesh3D.Name = "SnowDeformMesh3D";
        host.AddChild(DeformMesh3D);
        DeformMesh3D.AttachAssets(Assets);
        Clods3D.Name = "SnowClods3D";
        host.AddChild(Clods3D);
        Clods3D.AttachAssets(Assets);
        Clods3D.AttachTerrainMaterial(_terrainMat);
        DeformMesh3D.BindClodShadowTexture(Clods3D.ClodShadowTexture);
        BuildCameraRig(host);
        StampBenchmarkTrails();

        if (args.TryGetValue("--yaw", out string? yawText)
            && !string.IsNullOrWhiteSpace(yawText)
            && float.TryParse(yawText, NumberStyles.Float, CultureInfo.InvariantCulture, out float yawDeg)
            && float.IsFinite(yawDeg))
        {
            _yawRad = Mathf.DegToRad(yawDeg);
        }
        if (args.TryGetValue("--hour", out string? hourText)
            && !string.IsNullOrWhiteSpace(hourText)
            && float.TryParse(hourText, NumberStyles.Float, CultureInfo.InvariantCulture, out float hour)
            && float.IsFinite(hour))
        {
            _sunHour = hour;
        }

        ApplySun(_sunHour);
        ApplyCameraAndTracks();
    }

    public double SampleBareYMeters(double wx, double wz)
    {
        double slopeRise = 0.0;
        if (wx > -2.0 && wx < 14.0)
        {
            double rampT = (wx + 2.0) * (1.0 / 16.0);
            double rampT2 = rampT * rampT;
            slopeRise = SideSlopeTan28Deg * 16.0 * (rampT2 * rampT2) * (2.5 - 3.0 * rampT + rampT2);
        }
        else if (wx >= 14.0)
        {
            slopeRise = SideSlopeTan28Deg * (wx - 6.0);
        }
        // Smooth non-periodic rotated 2D quintic value noise (2 octaves at 24 m and 11 m wavelengths)
        // for organic rolling alpine snow billows with zero parallel periodic striping.
        double u1 = (0.7986355 * wx - 0.6018150 * wz) * (1.0 / 24.0) + 4.3;
        double v1 = (0.6018150 * wx + 0.7986355 * wz) * (1.0 / 24.0) + 9.7;
        double u2 = (-0.3907311 * wx - 0.9205049 * wz) * (1.0 / 11.0) + 17.1;
        double v2 = (0.9205049 * wx - 0.3907311 * wz) * (1.0 / 11.0) - 12.4;
        double n1 = GodotMath.QuinticValueNoise2DDouble(u1, v1, 0x9E3779B9u) * 2.0 - 1.0;
        double n2 = GodotMath.QuinticValueNoise2DDouble(u2, v2, 0x9E3779B9u) * 2.0 - 1.0;
        double driftUndulation = _benchBillowAmpMeters * (0.68 * n1 + 0.32 * n2);
        return MeadowSlopeZ * wz + slopeRise + driftUndulation;
    }

    public double SampleSurfaceYMeters(double wx, double wz) => SampleBareYMeters(wx, wz) + SnowDepthOffsetMeters;

    public Vector3 LookForward()
    {
        float cosP = MathF.Cos(_pitchRad);
        return new Vector3(
            -MathF.Sin(_yawRad) * cosP,
            MathF.Sin(_pitchRad),
            -MathF.Cos(_yawRad) * cosP).Normalized();
    }

    public void Teleport(bool hasX, double x, bool hasZ, double z, bool hasYaw, float yawDeg, bool hasPitch, float pitchDeg)
    {
        if (hasX) _camXMeters = Math.Clamp(x, -75.0, 75.0);
        if (hasZ) _camZMeters = Math.Clamp(z, -75.0, 75.0);
        if (hasYaw) _yawRad = Mathf.DegToRad(yawDeg);
        if (hasPitch) _pitchRad = Mathf.Clamp(Mathf.DegToRad(pitchDeg), Mathf.DegToRad(-75.0f), Mathf.DegToRad(45.0f));
        ApplyCameraAndTracks();
    }

    public void SetHour(double hour)
    {
        _sunHour = (float)hour;
        _hasLightEnergyOverride = false;
        _hasLightColorOverride = false;
        _hasAmbientColorOverride = false;
        _hasSkyEnergyOverride = false;
        ApplySun(_sunHour);
        Clods3D.ForceRebuild();
        ApplyCameraAndTracks();
    }

    public void HandleInput(InputEvent ev)
    {
        if (ev is InputEventMouseButton mb && mb.ButtonIndex is MouseButton.Left or MouseButton.Right)
        {
            _draggingLook = mb.Pressed;
            _lastMousePos = mb.Position;
        }
        else if (ev is InputEventMouseMotion mm && _draggingLook)
        {
            Vector2 d = mm.Position - _lastMousePos;
            _lastMousePos = mm.Position;
            _yawRad -= d.X * 0.003f;
            _pitchRad = Mathf.Clamp(_pitchRad - d.Y * 0.003f, Mathf.DegToRad(-75.0f), Mathf.DegToRad(45.0f));
            ApplyCameraAndTracks();
        }
    }

    public void Tick(double deltaSec)
    {
        if (deltaSec <= 0.0)
            return;

        float moveSpeed = Input.IsKeyPressed(Key.Shift) ? 14.0f : 5.0f;
        float fwdIn = (Input.IsKeyPressed(Key.W) ? 1f : 0f) - (Input.IsKeyPressed(Key.S) ? 1f : 0f);
        float rightIn = (Input.IsKeyPressed(Key.D) ? 1f : 0f) - (Input.IsKeyPressed(Key.A) ? 1f : 0f);
        float turnIn = (Input.IsKeyPressed(Key.Q) ? 1f : 0f) - (Input.IsKeyPressed(Key.E) ? 1f : 0f);

        if (MathF.Abs(turnIn) > 0.01f)
            _yawRad += turnIn * 1.8f * (float)deltaSec;

        if (MathF.Abs(fwdIn) > 0.01f || MathF.Abs(rightIn) > 0.01f)
        {
            float fwdX = -MathF.Sin(_yawRad);
            float fwdZ = -MathF.Cos(_yawRad);
            float rightX = MathF.Cos(_yawRad);
            float rightZ = -MathF.Sin(_yawRad);
            double step = moveSpeed * deltaSec;
            _camXMeters = Math.Clamp(_camXMeters + (fwdX * fwdIn + rightX * rightIn) * step, -75.0, 75.0);
            _camZMeters = Math.Clamp(_camZMeters + (fwdZ * fwdIn + rightZ * rightIn) * step, -75.0, 75.0);
        }

        ApplyCameraAndTracks();
    }

    public void RefreshTracksNow()
    {
        Tracks3D.ForceRebuildAll();
        DeformMesh3D.ForceRebuild();
        Clods3D.ForceRebuild();
        ApplyCameraAndTracks();
    }

    public void RestampTrails()
    {
        Tracks.Clear();
        StampBenchmarkTrails();
        RefreshTracksNow();
    }

    internal BenchRestampSummary ApplyRestamp(
        Action<SnowTrackVisualTuning, SnowClodTuning, BenchTrailConfig> configure,
        bool? clodsEnabled)
    {
        configure(Tracks3D.Tuning, Clods3D.Tuning, TrailConfig);
        if (clodsEnabled.HasValue)
            Clods3D.SetEnabled(clodsEnabled.Value);
        RestampTrails();
        return new BenchRestampSummary(
            Tracks.ActiveTrackCount,
            Clods3D.VisibleClodCount,
            Tracks3D.Tuning,
            Clods3D.Tuning,
            TrailConfig);
    }

    public object GetEnvState()
    {
        global::Godot.Environment env = _worldEnv.Environment;
        float skyEnergy = _skyShaderMaterial != null
            ? (float)_skyShaderMaterial.GetShaderParameter("u_sky_energy_mult").AsDouble()
            : 1.0f;

        string tonemapName = env.TonemapMode switch
        {
            global::Godot.Environment.ToneMapper.Linear => "linear",
            global::Godot.Environment.ToneMapper.Reinhardt => "reinhardt",
            global::Godot.Environment.ToneMapper.Filmic => "filmic",
            global::Godot.Environment.ToneMapper.Aces => "aces",
            global::Godot.Environment.ToneMapper.Agx => "agx",
            _ => env.TonemapMode.ToString().ToLowerInvariant(),
        };

        string ambientSourceName = env.AmbientLightSource switch
        {
            global::Godot.Environment.AmbientSource.Sky => "sky",
            global::Godot.Environment.AmbientSource.Color => "color",
            global::Godot.Environment.AmbientSource.Bg => "bg",
            global::Godot.Environment.AmbientSource.Disabled => "disabled",
            _ => env.AmbientLightSource.ToString().ToLowerInvariant(),
        };

        Color lc = _sunLight.LightColor;
        Color ac = env.AmbientLightColor;

        return new
        {
            hour = _sunHour,
            exposure = env.TonemapExposure,
            tonemap_white = env.TonemapWhite,
            tonemap_mode = tonemapName,
            light_energy = _sunLight.LightEnergy,
            light_color = new[] { lc.R, lc.G, lc.B },
            ambient_source = ambientSourceName,
            ambient_sky_contrib = env.AmbientLightSkyContribution,
            ambient_energy = env.AmbientLightEnergy,
            ambient_color = new[] { ac.R, ac.G, ac.B },
            sky_energy = skyEnergy,
            shadow_blur = _sunLight.ShadowBlur,
            shadow_bias = _sunLight.ShadowBias,
            shadow_normal_bias = _sunLight.ShadowNormalBias,
            shadow_max_dist = _sunLight.DirectionalShadowMaxDistance,
            use_taa = _host.GetViewport().UseTaa,
            clods_enabled = Clods3D.Tuning.Enabled,
            deform_enabled = DeformMesh3D.Visible,
            shadow_block_enabled = _shadowBlock.Visible,
            snow_freshness = ResolveSnowFreshness(),
            snow_melt = _snowMelt,
            sun_direct_frac = _sunDirectFrac,
            billow_amp_m = _benchBillowAmpMeters,
        };
    }

    internal object ApplyEnvOverrides(BenchEnvPatch patch)
    {
        global::Godot.Environment env = _worldEnv.Environment;
        bool needClodRefresh = false;

        if (patch.Hour.HasValue)
        {
            _sunHour = (float)patch.Hour.Value;
            _hasLightEnergyOverride = false;
            _hasLightColorOverride = false;
            _hasAmbientColorOverride = false;
            _hasSkyEnergyOverride = false;
            ApplySun(_sunHour);
            needClodRefresh = true;
        }

        if (patch.Exposure.HasValue)
            env.TonemapExposure = MathF.Max(0.0f, patch.Exposure.Value);
        if (patch.TonemapWhite.HasValue)
            env.TonemapWhite = MathF.Max(0.1f, patch.TonemapWhite.Value);
        if (patch.TonemapMode.HasValue)
            env.TonemapMode = patch.TonemapMode.Value;

        if (patch.LightEnergy.HasValue)
        {
            _hasLightEnergyOverride = true;
            _lightEnergyOverride = MathF.Max(0.0f, patch.LightEnergy.Value);
            _sunLight.LightEnergy = _lightEnergyOverride;
        }
        if (patch.LightColor.HasValue)
        {
            _hasLightColorOverride = true;
            _lightColorOverride = patch.LightColor.Value;
            _sunLight.LightColor = _lightColorOverride;
        }

        if (patch.AmbientSource.HasValue)
            env.AmbientLightSource = patch.AmbientSource.Value;
        if (patch.AmbientSkyContribution.HasValue)
            env.AmbientLightSkyContribution = Math.Clamp(patch.AmbientSkyContribution.Value, 0.0f, 1.0f);
        if (patch.AmbientEnergy.HasValue)
            env.AmbientLightEnergy = MathF.Max(0.0f, patch.AmbientEnergy.Value);
        if (patch.AmbientColor.HasValue)
        {
            _hasAmbientColorOverride = true;
            env.AmbientLightColor = patch.AmbientColor.Value;
        }

        if (patch.SkyEnergy.HasValue)
        {
            _hasSkyEnergyOverride = true;
            float se = MathF.Max(0.0f, patch.SkyEnergy.Value);
            _skyShaderMaterial?.SetShaderParameter("u_sky_energy_mult", se);
        }

        if (patch.ShadowBlur.HasValue)
            _sunLight.ShadowBlur = MathF.Max(0.0f, patch.ShadowBlur.Value);
        if (patch.ShadowBias.HasValue)
            _sunLight.ShadowBias = patch.ShadowBias.Value;
        if (patch.ShadowNormalBias.HasValue)
            _sunLight.ShadowNormalBias = patch.ShadowNormalBias.Value;
        if (patch.ShadowMaxDistanceMeters.HasValue)
            _sunLight.DirectionalShadowMaxDistance = MathF.Max(5.0f, patch.ShadowMaxDistanceMeters.Value);

        if (patch.UseTaa.HasValue)
            _host.GetViewport().UseTaa = patch.UseTaa.Value;

        if (patch.ClodsEnabled.HasValue)
        {
            Clods3D.SetEnabled(patch.ClodsEnabled.Value);
            if (patch.ClodsEnabled.Value)
                needClodRefresh = true;
        }
        if (patch.DeformEnabled.HasValue)
            DeformMesh3D.Visible = patch.DeformEnabled.Value;
        if (patch.ShadowBlockEnabled.HasValue)
            _shadowBlock.Visible = patch.ShadowBlockEnabled.Value;

        if (patch.SnowFreshness.HasValue)
        {
            Tracks3D.Tuning.SnowFreshness = patch.SnowFreshness.Value < 0.0f
                ? -1.0f
                : Math.Clamp(patch.SnowFreshness.Value, 0.0f, 1.0f);
            _terrainMat.SetShaderParameter("u_snow_freshness", ResolveSnowFreshness());
            needClodRefresh = true;
        }
        if (patch.SnowMelt.HasValue)
        {
            _snowMelt = Math.Clamp(patch.SnowMelt.Value, 0.0f, 1.0f);
            _terrainMat.SetShaderParameter("u_snow_melt", _snowMelt);
        }
        if (patch.SunDirectFrac.HasValue)
        {
            _sunDirectFrac = Math.Clamp(patch.SunDirectFrac.Value, 0.0f, 1.0f);
            _terrainMat.SetShaderParameter("u_sun_direct_frac", _sunDirectFrac);
        }

        bool needSurfaceRebuild = false;
        if (patch.BillowAmplitudeMeters.HasValue)
        {
            float clampedAmp = Math.Clamp(patch.BillowAmplitudeMeters.Value, 0.0f, 1.5f);
            if (MathF.Abs(clampedAmp - _benchBillowAmpMeters) > 1e-5f)
            {
                _benchBillowAmpMeters = clampedAmp;
                needSurfaceRebuild = true;
            }
        }

        if (needSurfaceRebuild)
        {
            DeformMesh3D.ReleaseTerrain();
            Mesh? oldMesh = _benchTerrainInst.Mesh;
            _benchTerrainInst.Mesh = CreateBenchTerrainArrayMesh();
            if (oldMesh != null && GodotObject.IsInstanceValid(oldMesh))
                oldMesh.Dispose();
            UpdateShadowBlockPosition();
            RefreshTracksNow();
        }
        else
        {
            if (needClodRefresh)
                Clods3D.ForceRebuild();
            ApplyCameraAndTracks();
        }

        return GetEnvState();
    }

    private void ApplyCameraAndTracks()
    {
        double surfY = SampleSurfaceYMeters(_camXMeters, _camZMeters);
        _cameraYawRig.Position = new Vector3((float)_camXMeters, (float)surfY + CameraEyeHeightMeters, (float)_camZMeters);
        _cameraYawRig.Rotation = new Vector3(0f, _yawRad, 0f);
        _cameraPitchRig.Rotation = new Vector3(_pitchRad, 0f, 0f);

        float snowFreshness = ResolveSnowFreshness();
        _terrainMat.SetShaderParameter("u_snow_freshness", snowFreshness);

        // Center Cascade 0 (20 m) and 3D SnowDeformMesh3D (18 m) +4.5 m ahead of camera along view forward
        // so real 3D displaced snow extends 13.5 m (44 ft) straight ahead of the camera.
        double focusX = _camXMeters - MathF.Sin(_yawRad) * 4.5;
        double focusZ = _camZMeters - MathF.Cos(_yawRad) * 4.5;
        Tracks3D.Update(Tracks, focusX, focusZ, 0.0, 0.0, _terrainMat, _sampleElevDelegate);
        Clods3D.SetAtmosphere(_lastSunDir, _sunDirectFrac, snowFreshness);
        Clods3D.Update(Tracks, focusX, focusZ, 0.0, 0.0, _sampleElevDelegate, snowFreshness, Tracks3D);
        DeformMesh3D.SetAtmosphere(_lastSunDir, _sunDirectFrac, snowFreshness);
        DeformMesh3D.SetClodShadowEnabled(Clods3D.Tuning.Enabled);
        DeformMesh3D.Update(focusX, focusZ, 0.0, 0.0, Tracks3D, _terrainMat, _sampleDeformSurfaceDelegate, benchMesh: _benchTerrainInst);
    }

    private void ApplySun(float hour)
    {
        // Solar altitude tracks Rockies winter/spring elevation across midday (14.5 h) and golden hour (<= 7.5 h or >= 16.5 h).
        float solarAngleRad = ((hour - 12.0f) / 12.0f) * MathF.PI;
        float sunSin = Math.Clamp(0.62f * MathF.Cos(solarAngleRad) + 0.04f, 0.10f, 0.78f);
        float azimuthRad = Mathf.DegToRad(115.0f + (hour - 14.0f) * 14.0f);
        float horiz = MathF.Sqrt(MathF.Max(0.01f, 1.0f - sunSin * sunSin));
        Vector3 dirToSun = new Vector3(
            MathF.Sin(azimuthRad) * horiz,
            sunSin,
            MathF.Cos(azimuthRad) * horiz).Normalized();

        float goldenT = 1.0f - GodotMath.SmoothStep01(0.12f, 0.42f, sunSin);
        double sunElevDeg = Math.Asin(Math.Clamp(dirToSun.Y, -1.0f, 1.0f)) * (180.0 / Math.PI);
        Palette.Key look = Palette.AtSolarElevation(sunElevDeg);

        _lastSunDir = dirToSun;
        _sunLight.LookAtFromPosition(dirToSun * 50.0f, Vector3.Zero, Vector3.Up);
        float sunEnergy = _hasLightEnergyOverride
            ? _lightEnergyOverride
            : Mathf.Lerp(1.45f, 1.18f, goldenT); // [D] calibrated for AgX exposure 1.14 matching Main.Environment
        _sunLight.LightEnergy = sunEnergy;
        _sunLight.LightColor = _hasLightColorOverride
            ? _lightColorOverride
            : look.Light;
        if (_worldEnv?.Environment != null)
        {
            if (!_hasAmbientColorOverride)
                _worldEnv.Environment.AmbientLightColor = look.SkyMid;
            _worldEnv.Environment.AmbientLightEnergy = Mathf.Lerp(0.42f, 0.38f, goldenT); // [D] ~3:1 sun:ambient contrast
        }

        float skyEnergy = _hasSkyEnergyOverride && _skyShaderMaterial != null
            ? (float)_skyShaderMaterial.GetShaderParameter("u_sky_energy_mult").AsDouble()
            : Mathf.Lerp(0.90f, 0.95f, goldenT); // [D]
        if (_skyShaderMaterial != null)
        {
            static Vector3 ToLinearVec3(Color c)
            {
                Color lin = c.SrgbToLinear();
                return new Vector3(lin.R, lin.G, lin.B);
            }
            _skyShaderMaterial.SetShaderParameter("u_sun_dir", dirToSun);
            _skyShaderMaterial.SetShaderParameter("u_sun_color", ToLinearVec3(look.Light));
            _skyShaderMaterial.SetShaderParameter("u_sun_energy", sunEnergy);
            _skyShaderMaterial.SetShaderParameter("u_sky_top_tint", ToLinearVec3(look.SkyTop));
            _skyShaderMaterial.SetShaderParameter("u_sky_horizon_tint", ToLinearVec3(look.SkyHorizon));
            _skyShaderMaterial.SetShaderParameter("u_ground_horizon_col", ToLinearVec3(look.Haze));
            _skyShaderMaterial.SetShaderParameter("u_ground_bottom_col", ToLinearVec3(look.Haze.Darkened(0.45f)));
            _skyShaderMaterial.SetShaderParameter("u_fog_color", ToLinearVec3(look.Haze));
            _skyShaderMaterial.SetShaderParameter("u_sky_energy_mult", skyEnergy);
        }
        _terrainMat.SetShaderParameter("u_sun_dir", dirToSun);
        _terrainMat.SetShaderParameter("u_sun_direct_frac", _sunDirectFrac);
        float snowFreshness = ResolveSnowFreshness();
        DeformMesh3D.SetAtmosphere(dirToSun, _sunDirectFrac, snowFreshness);
        Clods3D.SetAtmosphere(dirToSun, _sunDirectFrac, snowFreshness);
    }

    private static ImageTexture3D CreateConstantTexture3D(Image.Format format, Color fill)
    {
        var slices = new global::Godot.Collections.Array<Image>();
        var created = new List<Image>(4);
        try
        {
            for (int z = 0; z < 4; z++)
            {
                Image img = Image.CreateEmpty(4, 4, false, format);
                img.Fill(fill);
                created.Add(img);
                slices.Add(img);
            }
            var tex3d = new ImageTexture3D();
            Error err = tex3d.Create(format, 4, 4, 4, false, slices);
            if (err != Error.Ok)
            {
                tex3d.Dispose();
                throw new InvalidOperationException($"SnowBenchMode: failed to create dummy 3D texture ({err}).");
            }
            return tex3d;
        }
        finally
        {
            foreach (Image img in created)
                img.Dispose();
        }
    }

    private void BuildEnvironment(Node3D host)
    {
        // Reuse the live game's atmospheric sky shader with constant 0.5 lattice (eval_high_cirrus=0) and zero-cost dummies
        // so sunny and golden bench captures share 1:1 Rayleigh/Mie/Chappuis sky physics without cloud-volume boot overhead.
        _dummyCloudLatticeTex = CreateConstantTexture3D(Image.Format.Rf, new Color(0.5f, 0.5f, 0.5f, 1.0f));
        _dummyCloudVolumeTex = CreateConstantTexture3D(Image.Format.Rgba8, new Color(0f, 0f, 0f, 0f));
        using (Image blackImg = Image.CreateEmpty(2, 2, false, Image.Format.Rgb8))
        {
            blackImg.Fill(Colors.Black);
            _dummyBlackTex2D = ImageTexture.CreateFromImage(blackImg);
        }

        Shader skyShader = ResourceLoader.Load<Shader>("res://Shaders/rockies_sky_clouds.gdshader");
        _skyShaderMaterial = new ShaderMaterial { Shader = skyShader };
        _skyShaderMaterial.SetShaderParameter("u_cloud_lattice", _dummyCloudLatticeTex);
        _skyShaderMaterial.SetShaderParameter("u_cloud_shape_tex", _dummyCloudVolumeTex);
        _skyShaderMaterial.SetShaderParameter("u_cloud_detail_tex", _dummyCloudVolumeTex);
        _skyShaderMaterial.SetShaderParameter("u_star_catalog_tex", _dummyBlackTex2D);
        _skyShaderMaterial.SetShaderParameter("u_lunar_surface_tex", _dummyBlackTex2D);
        _skyShaderMaterial.SetShaderParameter("u_milky_way_tex", _dummyBlackTex2D);
        _skyShaderMaterial.SetShaderParameter("u_pressure_ratio", 0.70f);
        _skyShaderMaterial.SetShaderParameter("u_clear_air_sigma", 0.000024f);
        _skyShaderMaterial.SetShaderParameter("u_fog_density", 0.000024f);
        _skyShaderMaterial.SetShaderParameter("u_base_coverage", 0.0f);
        _skyShaderMaterial.SetShaderParameter("u_overcast_stratus", 0.0f);
        _skyShaderMaterial.SetShaderParameter("u_storm_dark_t", 0.0f);
        _skyShaderMaterial.SetShaderParameter("u_rain_mist_t", 0.0f);
        _skyShaderMaterial.SetShaderParameter("u_front_plane", new Vector4(0f, 1f, 999999f, 0f));
        _skyShaderMaterial.SetShaderParameter("u_chinook_params", Vector4.Zero);
        _skyShaderMaterial.SetShaderParameter("u_storm_cell_count", 0);
        _skyShaderMaterial.SetShaderParameter("u_lightning_count", 0);
        _skyShaderMaterial.SetShaderParameter("u_star_limiting_mag", -4.0f);
        _skyShaderMaterial.SetShaderParameter("u_moon_dir", new Vector3(0f, -1f, 0f));
        _skyShaderMaterial.SetShaderParameter("u_ground_sky_factor", Vector4.Zero);
        _skyShaderMaterial.SetShaderParameter("u_sky_fill", new Vector4(0f, 0f, 0f, 1f));
        _skyShaderMaterial.SetShaderParameter("u_sky_energy_mult", 0.90f);

        Sky sky = new Sky { SkyMaterial = _skyShaderMaterial };

        var env = new global::Godot.Environment
        {
            BackgroundMode = global::Godot.Environment.BGMode.Sky,
            Sky = sky,
            TonemapMode = global::Godot.Environment.ToneMapper.Agx,
            TonemapExposure = 1.14f,
            TonemapWhite = 6.0f,
            SsaoEnabled = false,
            GlowEnabled = true,
            GlowBloom = 0.08f,
            GlowIntensity = 0.28f,
            GlowHdrThreshold = 1.18f,
            GlowStrength = 0.60f,
            AmbientLightSource = global::Godot.Environment.AmbientSource.Sky,
            AmbientLightSkyContribution = 0.50f,
            AmbientLightColor = new Color(0.48f, 0.66f, 0.96f),
            AmbientLightEnergy = 0.42f,
            FogEnabled = false,
        };
        _worldEnv = new WorldEnvironment { Environment = env };
        host.AddChild(_worldEnv);

        _sunLight = new DirectionalLight3D
        {
            ShadowEnabled = true,
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel4Splits,
            DirectionalShadowBlendSplits = true,
            DirectionalShadowMaxDistance = 70.0f,
            DirectionalShadowSplit1 = 0.14f,
            DirectionalShadowSplit2 = 0.34f,
            DirectionalShadowSplit3 = 0.58f,
            DirectionalShadowFadeStart = 0.85f,
            ShadowBias = 0.058f,
            ShadowNormalBias = 0.35f,
            DirectionalShadowPancakeSize = 24.0f,
            ShadowBlur = 1.6f,
        };
        host.AddChild(_sunLight);
    }

    private void BuildBenchTerrainMesh(Node3D host)
    {
        _benchTerrainInst = new MeshInstance3D
        {
            Name = "SnowBenchTerrain",
            Mesh = CreateBenchTerrainArrayMesh(),
            MaterialOverride = _terrainMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
        };
        host.AddChild(_benchTerrainInst);
    }

    private ArrayMesh CreateBenchTerrainArrayMesh()
    {
        const int sideVerts = HalfSpanMeters * 2 + 1;
        int totalVerts = sideVerts * sideVerts;
        int cells = HalfSpanMeters * 2;
        int totalIndices = cells * cells * 6;

        var verts = new Vector3[totalVerts];
        var normals = new Vector3[totalVerts];
        var tangents = new float[totalVerts * 4];
        var colors = new Color[totalVerts];
        var uvs = new Vector2[totalVerts];
        var uvs2 = new Vector2[totalVerts];
        var custom0 = new float[totalVerts * 4];
        var custom1 = new float[totalVerts * 4];
        var custom2 = new float[totalVerts * 4];
        var custom3 = new float[totalVerts * 4];
        var indices = new int[totalIndices];

        for (int iz = 0; iz < sideVerts; iz++)
        {
            double wz = -HalfSpanMeters + iz;
            for (int ix = 0; ix < sideVerts; ix++)
            {
                double wx = -HalfSpanMeters + ix;
                int idx = iz * sideVerts + ix;
                int idx4 = idx * 4;

                float y = (float)SampleBareYMeters(wx, wz);
                float hx = (float)(SampleBareYMeters(wx + 0.25, wz) - SampleBareYMeters(wx - 0.25, wz)) * 2.0f;
                float hz = (float)(SampleBareYMeters(wx, wz + 0.25) - SampleBareYMeters(wx, wz - 0.25)) * 2.0f;
                Vector3 nrm = new Vector3(-hx, 1.0f, -hz).Normalized();
                Vector3 tan = new Vector3(1.0f, hx, 0.0f).Normalized();

                verts[idx] = new Vector3((float)wx, y, (float)wz);
                normals[idx] = nrm;
                tangents[idx4 + 0] = tan.X;
                tangents[idx4 + 1] = tan.Y;
                tangents[idx4 + 2] = tan.Z;
                tangents[idx4 + 3] = -1.0f; // Matches TerrainStreamer3D bitangent along +V/+Z.

                // Layer 3 = snow (COLOR.a = 1.0).
                colors[idx] = new Color(0f, 0f, 0f, 1f);
                uvs[idx] = new Vector2((float)(wx / 8.0), (float)(wz / 8.0));
                uvs2[idx] = new Vector2(1.0f, 0.0f);

                // CUSTOM1 = (dist_water_m=6.0, canopy_deficit=0.0, berm_gain=0.0, emergent_drift_mult=1.60).
                custom1[idx4 + 0] = 6.0f;
                custom1[idx4 + 3] = 1.60f;
            }
        }

        int k = 0;
        for (int iz = 0; iz < cells; iz++)
        {
            for (int ix = 0; ix < cells; ix++)
            {
                int i00 = iz * sideVerts + ix;
                int i10 = i00 + 1;
                int i01 = i00 + sideVerts;
                int i11 = i01 + 1;
                indices[k++] = i00;
                indices[k++] = i10;
                indices[k++] = i11;
                indices[k++] = i00;
                indices[k++] = i11;
                indices[k++] = i01;
            }
        }

        return TerrainStreamer3D.BuildTerrainArrayMesh(
            verts, normals, tangents, colors, uvs, uvs2, custom0, custom1, custom2, custom3, indices);
    }

    private void BuildShadowBlock(Node3D host)
    {
        // Tall dark block on the right side of the meadow casting a crisp shadow across x in [-24, -8], z in [-24, 0].
        var mat = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.14f, 0.12f, 0.10f),
            Roughness = 0.92f,
        };
        _shadowBlock = new MeshInstance3D
        {
            Name = "BenchShadowBlock",
            Mesh = new BoxMesh { Size = new Vector3(3.0f, 14.0f, 24.0f) },
            MaterialOverride = mat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
        };
        UpdateShadowBlockPosition();
        host.AddChild(_shadowBlock);
    }

    private void BuildCameraRig(Node3D host)
    {
        _cameraYawRig = new Node3D { Name = "BenchCamYawRig" };
        host.AddChild(_cameraYawRig);
        _cameraPitchRig = new Node3D { Name = "BenchCamPitchRig" };
        _cameraYawRig.AddChild(_cameraPitchRig);
        _camera = new Camera3D
        {
            Projection = Camera3D.ProjectionType.Perspective,
            Fov = 62.0f,
            Near = 0.1f,
            Far = 1000.0f,
        };
        _cameraPitchRig.AddChild(_camera);
        _camera.MakeCurrent();
    }

    private void StampBenchmarkTrails()
    {
        // 1. 60 m (~200 ft) staggered deep posthole trail across meadow & cast shadow (310 kg/m3 spring cohesive snow).
        StampTrailLine(
            BenchTrailStyle.Meander,
            startX: -16.0,
            startZ: 25.0,
            endZ: -35.0,
            strideMeters: Math.Clamp(TrailConfig.CohesiveStrideMeters, 0.25, 1.50),
            stanceHalfWidthMeters: Math.Clamp(TrailConfig.CohesiveStanceHalfWidthMeters, 0.0, 0.45),
            minDepthMeters: Math.Clamp(TrailConfig.CohesiveMinDepthMeters, 0.02, 1.05),
            maxDepthMeters: Math.Clamp(TrailConfig.CohesiveMaxDepthMeters, 0.02, 1.05),
            densityKgPerM3: 310.0,
            doubleStamp: false);

        // 2. 25 m shallow morning-crust trail entering the cast shadow (360 kg/m3, depth 0.03-0.05 m).
        StampTrailLine(
            BenchTrailStyle.Straight,
            startX: -20.5,
            startZ: 5.0,
            endZ: -20.0,
            strideMeters: 0.62,
            stanceHalfWidthMeters: 0.10,
            minDepthMeters: 0.03,
            maxDepthMeters: 0.05,
            densityKgPerM3: 360.0,
            doubleStamp: false);

        // 3. 40 m fluffy low-density powder trench (160 kg/m3).
        StampTrailLine(
            BenchTrailStyle.TightS,
            startX: -28.0,
            startZ: 15.0,
            endZ: -25.0,
            strideMeters: Math.Clamp(TrailConfig.FluffyStrideMeters, 0.20, 1.20),
            stanceHalfWidthMeters: Math.Clamp(TrailConfig.FluffyStanceHalfWidthMeters, 0.0, 0.40),
            minDepthMeters: Math.Clamp(TrailConfig.FluffyMinDepthMeters, 0.05, 1.05),
            maxDepthMeters: Math.Clamp(TrailConfig.FluffyMaxDepthMeters, 0.05, 1.05),
            densityKgPerM3: 160.0,
            doubleStamp: false);

        // 4. 30 m side-slope kick-step bench traverse across 28 deg slope (440 kg/m3 dense snow).
        StampTrailLine(
            BenchTrailStyle.SideSlope,
            startX: 24.0,
            startZ: 15.0,
            endZ: -15.0,
            strideMeters: Math.Clamp(TrailConfig.BenchStrideMeters, 0.20, 1.20),
            stanceHalfWidthMeters: 0.04,
            minDepthMeters: Math.Clamp(TrailConfig.BenchMinDepthMeters, 0.04, 0.80),
            maxDepthMeters: Math.Clamp(TrailConfig.BenchMaxDepthMeters, 0.04, 0.80),
            densityKgPerM3: 440.0,
            doubleStamp: TrailConfig.BenchDoubleStamp);
    }

    private void StampTrailLine(
        BenchTrailStyle style,
        double startX,
        double startZ,
        double endZ,
        double strideMeters,
        double stanceHalfWidthMeters,
        double minDepthMeters,
        double maxDepthMeters,
        double densityKgPerM3,
        bool doubleStamp)
    {
        if (minDepthMeters > maxDepthMeters)
            (minDepthMeters, maxDepthMeters) = (maxDepthMeters, minDepthMeters);

        double totalDist = Math.Abs(startZ - endZ);
        double dirZ = endZ < startZ ? -1.0 : 1.0;
        double baseYawRad = dirZ < 0.0 ? 0.0 : Math.PI;
        double curZ = startZ;
        double curCenterX = startX;
        double prevStepMeters = strideMeters;
        double seed = startX * 13.7 + startZ * 5.3 + densityKgPerM3 * 0.11 + TrailConfig.SeedOffset;

        int i = 0;
        while ((dirZ < 0.0 ? curZ >= endZ : curZ <= endZ) && i < 256)
        {
            double s1 = Math.Sin(i * 12.9898 + seed) * 43758.5453;
            double jStride = (s1 - Math.Floor(s1)) * 2.0 - 1.0;
            double s2 = Math.Sin(i * 78.233 + seed * 1.7) * 29431.1923;
            double jLat = (s2 - Math.Floor(s2)) * 2.0 - 1.0;
            double s3 = Math.Sin(i * 39.421 + seed * 2.3) * 19741.8117;
            double jYaw = (s3 - Math.Floor(s3)) * 2.0 - 1.0;
            double s4 = Math.Sin(i * 93.117 + seed * 0.9) * 31847.6211;
            double jDepth = (s4 - Math.Floor(s4)) * 2.0 - 1.0;

            double progress = Math.Abs(curZ - startZ) / Math.Max(1.0, totalDist);
            double prevCenterX = curCenterX;
            if (style == BenchTrailStyle.TightS)
            {
                const double fluffyMeanderAmp = 0.95;
                curCenterX = startX
                           + fluffyMeanderAmp * Math.Sin(progress * Math.PI * 1.85)
                           + (fluffyMeanderAmp * 0.34) * (Math.Sin(progress * Math.PI * 3.9 + 0.55) - Math.Sin(0.55));
            }
            else
            {
                double meanderAmp = style switch
                {
                    BenchTrailStyle.SideSlope => 0.26,
                    BenchTrailStyle.Meander => 0.65,
                    _ => 0.42,
                };
                curCenterX = startX
                           + meanderAmp * Math.Sin(progress * Math.PI * 2.6)
                           + (meanderAmp * 0.24) * Math.Sin(progress * Math.PI * 5.2);
            }

            bool isFluffyTrail = densityKgPerM3 < 200.0;
            bool isBenchTrail = style == BenchTrailStyle.SideSlope;
            double strideJitterFrac = isFluffyTrail ? 0.30 : 0.20;
            double stepMeters = strideMeters * (1.0 + strideJitterFrac * jStride);
            double pathSlopeX = i == 0 ? 0.0 : (curCenterX - prevCenterX) / Math.Max(0.15, prevStepMeters);

            bool rightFoot = (i & 1) == 0;
            double latSign = rightFoot ? 1.0 : -1.0;
            double latJitterMeters = isFluffyTrail ? 0.090 : (isBenchTrail ? 0.060 : 0.045);
            double yawJitterDeg = isFluffyTrail ? 22.0 : (isBenchTrail ? 18.0 : 14.0);
            double depthJitterFrac = isFluffyTrail ? 0.24 : 0.20;
            double wx = curCenterX + latSign * stanceHalfWidthMeters + latJitterMeters * jLat;
            double wz = curZ;
            // Align boot heading with meandering trail tangent under SnowTrackStamp's (-sin(yaw), -cos(yaw)) forward convention.
            double yawRad = baseYawRad + pathSlopeX * dirZ * 0.65 + Mathf.DegToRad((float)(yawJitterDeg * jYaw));

            double baseFrac = 0.5 + 0.5 * Math.Sin(i * 1.31 + startX * 0.37);
            double baseDepthMeters = minDepthMeters + (maxDepthMeters - minDepthMeters) * baseFrac;
            double depthMeters = Math.Clamp(baseDepthMeters * (1.0 + depthJitterFrac * jDepth), minDepthMeters * 0.76, maxDepthMeters * 1.18);

            var density = DensityKgPerM3.KgPerM3(densityKgPerM3);
            var support = new SnowSupportSample(
                SnowDepthMeters: Meter.Create(SnowDepthOffsetMeters),
                BulkDensityKgPerM3: density,
                CompressiveStrengthKpa: PressureKpa.Kpa(25.0),
                BootSinkageMeters: Meter.Create(depthMeters),
                SnowTerrainMultiplier: TerrainMultiplier.Factor(Fraction.One),
                WeakZoneFrac: Fraction.Zero);

            Tracks.StampFootstep(
                Meter.Create(wx),
                Meter.Create(wz),
                AngleRad.Radians(yawRad),
                rightFoot,
                support,
                density,
                WorldSeconds.Seconds(i * 1.5));

            if (doubleStamp && (i % 3) == 0)
            {
                double s5 = Math.Sin(i * 51.731 + seed * 3.1) * 24619.3719;
                double jDoubleYaw = (s5 - Math.Floor(s5)) * 2.0 - 1.0;
                double alongShift = (0.04 + 0.03 * Math.Abs(jStride)) * (jStride >= 0.0 ? 1.0 : -1.0);
                double acrossShift = (0.04 + 0.03 * Math.Abs(jLat)) * (jLat >= 0.0 ? 1.0 : -1.0) * 0.65;
                Tracks.StampFootstep(
                    Meter.Create(wx + acrossShift),
                    Meter.Create(wz + dirZ * alongShift),
                    AngleRad.Radians(yawRad + Mathf.DegToRad((float)(10.0 * jDoubleYaw))),
                    rightFoot,
                    support,
                    density,
                    WorldSeconds.Seconds(i * 1.5 + 0.4));
            }

            prevStepMeters = stepMeters;
            curZ += dirZ * stepMeters;
            i++;
        }
    }
}
