using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Live-tunable benchmark trail stamping parameters for <see cref="SnowBenchMode"/>.
/// </summary>
public sealed class BenchTrailConfig
{
    public double FluffyStride { get; set; } = 0.56;
    public double FluffyStance { get; set; } = 0.21;
    public double FluffyMinDepth { get; set; } = 0.48;
    public double FluffyMaxDepth { get; set; } = 0.64;
    public double CohesiveStride { get; set; } = 0.76;
    public double CohesiveStance { get; set; } = 0.24;
    public double CohesiveMinDepth { get; set; } = 0.46;
    public double CohesiveMaxDepth { get; set; } = 0.66;
    public double BenchStride { get; set; } = 0.48;
    public double BenchMinDepth { get; set; } = 0.12;
    public double BenchMaxDepth { get; set; } = 0.18;
    public bool BenchDoubleStamp { get; set; } = true;
    public double SeedOffset { get; set; }
}

/// <summary>
/// Fast-boot (~1 s) visual test bench enabled via <c>--snow-bench</c>.
/// Builds a single 160x160 m snow mesh (gentle 4% meadow transitioning into a 28 deg side-slope),
/// a cast shadow block, and pre-stamped trails across three snow densities (160, 310, 360, 440 kg/m3),
/// wired directly to <see cref="LiveDevBridge"/> for instant shader hot-swaps and multi-angle captures.
/// </summary>
public sealed class SnowBenchMode
{
    private const int HalfSpanM = 80;
    // Matches UnifiedWatershedConstants.SnowDensityKgM3 (310 kg/m³) snow depth mapping for u_snow_cover=0.95, drift=1.60.
    private static readonly float SnowDepthOffsetM =
        (0.24f * 1.60f) * (1000.0f / (float)UnifiedWatershedConstants.SnowDensityKgM3.KgPerM3().ToDisplayDouble());
    private const float SideSlopeTan28Deg = 0.53170943f;
    private const float MeadowSlopeZ = -0.04f;
    private const float CameraEyeHeightM = 1.65f;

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
    private Material _skyMaterial = null!;

    private double _camXMeters = -16.0;
    private double _camZMeters = 26.0;
    private float _yawRad;
    private float _pitchRad = Mathf.DegToRad(-14.0f);
    private float _sunHour = 14.5f;
    private float _benchBillowAmpM = 0.22f;
    private float _snowMelt = 0.15f;
    private float _sunDirectFrac = 0.88f;
    private bool _hasLightEnergyOverride;
    private float _lightEnergyOverride = 1.85f;
    private bool _hasLightColorOverride;
    private Color _lightColorOverride = new Color(1.0f, 0.97f, 0.92f);
    private bool _draggingLook;
    private Vector2 _lastMousePos;
    private readonly Func<double, double, double> _sampleElevDelegate;
    private readonly SnowDeformMesh3D.SampleBaseSnowSurface _sampleDeformSurfaceDelegate;
    private Vector3 _lastSunDir = new Vector3(0.45f, 0.72f, 0.53f).Normalized();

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

    private void SampleDeformBaseSurface(
        double wx,
        double wz,
        out float surfaceYMeters,
        out float snowDepthMeters,
        out float canopyShade,
        out float slopeMask)
    {
        surfaceYMeters = (float)SampleSurfaceYMeters(wx, wz);
        snowDepthMeters = SnowDepthOffsetM;
        canopyShade = 0.0f;
        slopeMask = 1.0f;
    }

    public void Initialize(Node3D host, Dictionary<string, string> args)
    {
        _host = host;
        Assets = new WildernessAssets();
        Assets.LoadSnowBenchOnly();
        _terrainMat = Assets.TerrainMaterial;

        // Configure snow shader for deep (~0.96 m) clean winter snowpack across the bench.
        Tracks3D.Tuning.SnowFreshness = 0.85f;
        _terrainMat.SetShaderParameter("u_snow_lut_enabled", 0.0f);
        _terrainMat.SetShaderParameter("u_snow_cover", 0.95f);
        _terrainMat.SetShaderParameter("u_snow_melt", _snowMelt);
        _terrainMat.SetShaderParameter("u_snow_freshness", Tracks3D.Tuning.SnowFreshness);

        Viewport vp = host.GetViewport();
        vp.UseTaa = true;
        vp.Msaa3D = Viewport.Msaa.Disabled;
        RenderingServer.DirectionalSoftShadowFilterSetQuality(RenderingServer.ShadowQuality.SoftUltra);
        BuildEnvironment(host);
        BuildBenchTerrainMesh(host);
        BuildShadowBlock(host);
        DeformMesh3D.Name = "SnowDeformMesh3D";
        host.AddChild(DeformMesh3D);
        Assets.RegisterSnowDeformMaterial(DeformMesh3D.Material);
        Clods3D.Name = "SnowClods3D";
        host.AddChild(Clods3D);
        Assets.RegisterSnowClodsMaterial(Clods3D.Material);
        DeformMesh3D.BindClodShadowTexture(Clods3D.ClodShadowTexture);
        BuildCameraRig(host);
        StampBenchmarkTrails();

        if (args.TryGetValue("--yaw", out string yawText) && float.TryParse(yawText, out float yawDeg))
            _yawRad = Mathf.DegToRad(yawDeg);
        if (args.TryGetValue("--hour", out string hourText) && float.TryParse(hourText, out float hour))
            _sunHour = hour;

        ApplySun(_sunHour);
        ApplyCameraAndTracks();
    }

    public double SampleBareYMeters(double wx, double wz)
    {
        double slopeRise = 0.0;
        if (wx > 0.0 && wx < 10.0)
        {
            double t = wx * 0.1;
            slopeRise = SideSlopeTan28Deg * 10.0 * (t * t * t - 0.5 * t * t * t * t);
        }
        else if (wx >= 10.0)
        {
            slopeRise = SideSlopeTan28Deg * (wx - 5.0);
        }
        // Smooth non-periodic rotated 2D quintic value noise (2 octaves at 24 m and 11 m wavelengths)
        // for organic rolling alpine snow billows with zero parallel periodic striping.
        double u1 = (0.7986355 * wx - 0.6018150 * wz) * (1.0 / 24.0) + 4.3;
        double v1 = (0.6018150 * wx + 0.7986355 * wz) * (1.0 / 24.0) + 9.7;
        double u2 = (-0.3907311 * wx - 0.9205049 * wz) * (1.0 / 11.0) + 17.1;
        double v2 = ( 0.9205049 * wx - 0.3907311 * wz) * (1.0 / 11.0) - 12.4;
        double n1 = QuinticValueNoise2D(u1, v1) * 2.0 - 1.0;
        double n2 = QuinticValueNoise2D(u2, v2) * 2.0 - 1.0;
        double driftUndulation = _benchBillowAmpM * (0.68 * n1 + 0.32 * n2);
        return MeadowSlopeZ * wz + slopeRise + driftUndulation;
    }

    private static double Hash2D(int ix, int iz)
    {
        unchecked
        {
            uint h = (uint)ix * 374761393u + (uint)iz * 668265263u + 0x9E3779B9u;
            h ^= h >> 15;
            h *= 0x85EBCA6Bu;
            h ^= h >> 13;
            h *= 0xC2B2AE35u;
            h ^= h >> 16;
            return (h & 0x00FFFFFFu) * (1.0 / 16777216.0);
        }
    }

    private static double QuinticValueNoise2D(double x, double z)
    {
        int ix = (int)Math.Floor(x);
        int iz = (int)Math.Floor(z);
        double fx = x - ix;
        double fz = z - iz;
        double ux = fx * fx * fx * (fx * (fx * 6.0 - 15.0) + 10.0);
        double uz = fz * fz * fz * (fz * (fz * 6.0 - 15.0) + 10.0);
        double a = Hash2D(ix, iz);
        double b = Hash2D(ix + 1, iz);
        double c = Hash2D(ix, iz + 1);
        double d = Hash2D(ix + 1, iz + 1);
        double ab = a + (b - a) * ux;
        double cd = c + (d - c) * ux;
        return ab + (cd - ab) * uz;
    }

    public double SampleSurfaceYMeters(double wx, double wz) => SampleBareYMeters(wx, wz) + SnowDepthOffsetM;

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
        ApplySun(_sunHour);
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

    public object GetEnvState()
    {
        global::Godot.Environment env = _worldEnv.Environment;
        float skyEnergy = 1.0f;
        if (_skyMaterial is PanoramaSkyMaterial pano)
            skyEnergy = pano.EnergyMultiplier;
        else if (_skyMaterial is ProceduralSkyMaterial proc)
            skyEnergy = proc.EnergyMultiplier;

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

        float snowFreshness = Tracks3D.Tuning.SnowFreshness >= 0.0f
            ? Math.Clamp(Tracks3D.Tuning.SnowFreshness, 0.0f, 1.0f)
            : 0.85f;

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
            snow_freshness = snowFreshness,
            snow_melt = _snowMelt,
            sun_direct_frac = _sunDirectFrac,
            billow_amp_m = _benchBillowAmpM,
        };
    }

    public object ApplyEnvOverrides(JsonElement root)
    {
        global::Godot.Environment env = _worldEnv.Environment;

        if (TryGetDouble(root, "hour", out double hour))
        {
            _sunHour = (float)hour;
            _hasLightEnergyOverride = false;
            _hasLightColorOverride = false;
            ApplySun(_sunHour);
        }

        if (TryGetDouble(root, "exposure", out double exposure))
            env.TonemapExposure = (float)exposure;
        if (TryGetDouble(root, "tonemap_white", out double tmWhite))
            env.TonemapWhite = MathF.Max(0.1f, (float)tmWhite);

        if (TryGetString(root, "tonemap_mode", out string tmMode))
        {
            env.TonemapMode = tmMode.Trim().ToLowerInvariant() switch
            {
                "linear" => global::Godot.Environment.ToneMapper.Linear,
                "reinhardt" => global::Godot.Environment.ToneMapper.Reinhardt,
                "filmic" => global::Godot.Environment.ToneMapper.Filmic,
                "agx" => global::Godot.Environment.ToneMapper.Agx,
                _ => global::Godot.Environment.ToneMapper.Aces,
            };
        }

        if (TryGetDouble(root, "light_energy", out double lightEnergy))
        {
            _hasLightEnergyOverride = true;
            _lightEnergyOverride = (float)lightEnergy;
            _sunLight.LightEnergy = _lightEnergyOverride;
        }
        if (TryGetColorRgb(root, "light_color", out Color lightColor))
        {
            _hasLightColorOverride = true;
            _lightColorOverride = lightColor;
            _sunLight.LightColor = _lightColorOverride;
        }

        if (TryGetString(root, "ambient_source", out string ambSource))
        {
            env.AmbientLightSource = ambSource.Trim().ToLowerInvariant() switch
            {
                "color" => global::Godot.Environment.AmbientSource.Color,
                "bg" => global::Godot.Environment.AmbientSource.Bg,
                "disabled" => global::Godot.Environment.AmbientSource.Disabled,
                _ => global::Godot.Environment.AmbientSource.Sky,
            };
        }
        if (TryGetDouble(root, "ambient_sky_contrib", out double ambSky))
            env.AmbientLightSkyContribution = Math.Clamp((float)ambSky, 0.0f, 1.0f);
        if (TryGetDouble(root, "ambient_energy", out double ambEnergy))
            env.AmbientLightEnergy = MathF.Max(0.0f, (float)ambEnergy);
        if (TryGetColorRgb(root, "ambient_color", out Color ambColor))
            env.AmbientLightColor = ambColor;

        if (TryGetDouble(root, "sky_energy", out double skyEnergy))
        {
            float se = MathF.Max(0.0f, (float)skyEnergy);
            if (_skyMaterial is PanoramaSkyMaterial pano)
                pano.EnergyMultiplier = se;
            else if (_skyMaterial is ProceduralSkyMaterial proc)
                proc.EnergyMultiplier = se;
        }

        if (TryGetDouble(root, "shadow_blur", out double shadowBlur))
            _sunLight.ShadowBlur = MathF.Max(0.0f, (float)shadowBlur);
        if (TryGetDouble(root, "shadow_bias", out double shadowBias))
            _sunLight.ShadowBias = (float)shadowBias;
        if (TryGetDouble(root, "shadow_normal_bias", out double shadowNormalBias))
            _sunLight.ShadowNormalBias = (float)shadowNormalBias;
        if (TryGetDouble(root, "shadow_max_dist", out double shadowMaxDist))
            _sunLight.DirectionalShadowMaxDistance = MathF.Max(5.0f, (float)shadowMaxDist);

        if (TryGetBool(root, "use_taa", out bool useTaa))
            _host.GetViewport().UseTaa = useTaa;

        bool needClodRefresh = false;
        if (TryGetBool(root, "clods_enabled", out bool clodsEnabled))
        {
            Clods3D.SetEnabled(clodsEnabled);
            if (clodsEnabled)
                needClodRefresh = true;
        }
        if (TryGetBool(root, "deform_enabled", out bool deformEnabled))
            DeformMesh3D.Visible = deformEnabled;
        if (TryGetBool(root, "shadow_block_enabled", out bool shadowBlockEnabled))
            _shadowBlock.Visible = shadowBlockEnabled;

        if (TryGetDouble(root, "snow_freshness", out double snowFresh))
        {
            Tracks3D.Tuning.SnowFreshness = Math.Clamp((float)snowFresh, 0.0f, 1.0f);
            _terrainMat.SetShaderParameter("u_snow_freshness", Tracks3D.Tuning.SnowFreshness);
            needClodRefresh = true;
        }
        if (TryGetDouble(root, "snow_melt", out double snowMelt))
        {
            _snowMelt = Math.Clamp((float)snowMelt, 0.0f, 1.0f);
            _terrainMat.SetShaderParameter("u_snow_melt", _snowMelt);
        }
        if (TryGetDouble(root, "sun_direct_frac", out double sunDirect))
        {
            _sunDirectFrac = Math.Clamp((float)sunDirect, 0.0f, 1.0f);
            _terrainMat.SetShaderParameter("u_sun_direct_frac", _sunDirectFrac);
        }

        bool needSurfaceRebuild = false;
        if (TryGetDouble(root, "billow_amp_m", out double billowAmp))
        {
            float clampedAmp = Math.Clamp((float)billowAmp, 0.0f, 1.5f);
            if (MathF.Abs(clampedAmp - _benchBillowAmpM) > 1e-5f)
            {
                _benchBillowAmpM = clampedAmp;
                needSurfaceRebuild = true;
            }
        }

        if (needSurfaceRebuild)
        {
            _benchTerrainInst.Mesh = CreateBenchTerrainArrayMesh();
            _shadowBlock.Position = new Vector3(-7.0f, (float)SampleSurfaceYMeters(-7.0, -12.0) + 6.5f, -12.0f);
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

    private static bool TryGetDouble(JsonElement root, string name, out double value)
    {
        value = 0.0;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number)
        {
            value = el.GetDouble();
            return true;
        }
        return false;
    }

    private static bool TryGetBool(JsonElement root, string name, out bool value)
    {
        value = false;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out JsonElement el)
            && (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False))
        {
            value = el.GetBoolean();
            return true;
        }
        return false;
    }

    private static bool TryGetString(JsonElement root, string name, out string value)
    {
        value = "";
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String)
        {
            value = el.GetString() ?? "";
            return value.Length > 0;
        }
        return false;
    }

    private static bool TryGetColorRgb(JsonElement root, string name, out Color color)
    {
        color = Colors.White;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out JsonElement el)
            || el.ValueKind != JsonValueKind.Array || el.GetArrayLength() < 3)
            return false;
        float r = (float)el[0].GetDouble();
        float g = (float)el[1].GetDouble();
        float b = (float)el[2].GetDouble();
        float a = el.GetArrayLength() >= 4 ? (float)el[3].GetDouble() : 1.0f;
        color = new Color(r, g, b, a);
        return true;
    }

    private void ApplyCameraAndTracks()
    {
        double surfY = SampleSurfaceYMeters(_camXMeters, _camZMeters);
        _cameraYawRig.Position = new Vector3((float)_camXMeters, (float)surfY + CameraEyeHeightM, (float)_camZMeters);
        _cameraYawRig.Rotation = new Vector3(0f, _yawRad, 0f);
        _cameraPitchRig.Rotation = new Vector3(_pitchRad, 0f, 0f);

        float snowFreshness = Tracks3D.Tuning.SnowFreshness >= 0.0f
            ? Math.Clamp(Tracks3D.Tuning.SnowFreshness, 0.0f, 1.0f)
            : 0.85f;
        if (Tracks3D.Tuning.SnowFreshness >= 0.0f)
            _terrainMat.SetShaderParameter("u_snow_freshness", snowFreshness);

        // Center Cascade 0 (20 m) and 3D SnowDeformMesh3D (18 m) +4.5 m ahead of camera along view forward
        // so real 3D displaced snow extends 13.5 m (44 ft) straight ahead of the camera.
        double focusX = _camXMeters - MathF.Sin(_yawRad) * 4.5;
        double focusZ = _camZMeters - MathF.Cos(_yawRad) * 4.5;
        Tracks3D.Update(Tracks, focusX, focusZ, 0.0, 0.0, _terrainMat, _sampleElevDelegate);
        Clods3D.SetSunDirection(_lastSunDir);
        Clods3D.Update(Tracks, focusX, focusZ, 0.0, 0.0, _sampleElevDelegate, snowFreshness, Tracks3D);
        DeformMesh3D.SetAtmosphere(_lastSunDir, _sunDirectFrac, snowFreshness, _snowMelt);
        DeformMesh3D.SetClodShadowEnabled(Clods3D.Tuning.Enabled);
        DeformMesh3D.Update(focusX, focusZ, 0.0, 0.0, Tracks3D, _terrainMat, _sampleDeformSurfaceDelegate, benchMesh: _benchTerrainInst);
    }

    private void ApplySun(float hour)
    {
        // High clear Colorado winter/spring sun at hour=14.5 casting westward shadows across meadow.
        float solarAngleRad = ((hour - 12.0f) / 12.0f) * MathF.PI;
        float sunSin = Math.Clamp(0.55f * MathF.Cos(solarAngleRad * 0.65f) + 0.12f, 0.12f, 0.78f);
        float azimuthRad = Mathf.DegToRad(115.0f + (hour - 14.0f) * 14.0f);
        float horiz = MathF.Sqrt(MathF.Max(0.01f, 1.0f - sunSin * sunSin));
        Vector3 dirToSun = new Vector3(
            MathF.Sin(azimuthRad) * horiz,
            sunSin,
            MathF.Cos(azimuthRad) * horiz).Normalized();

        _lastSunDir = dirToSun;
        _sunLight.LookAtFromPosition(dirToSun * 50.0f, Vector3.Zero, Vector3.Up);
        _sunLight.LightEnergy = _hasLightEnergyOverride
            ? _lightEnergyOverride
            : 1.85f * Math.Clamp(sunSin / 0.62f, 0.35f, 1.15f);
        _sunLight.LightColor = _hasLightColorOverride
            ? _lightColorOverride
            : new Color(1.0f, 0.97f, 0.92f);
        _terrainMat.SetShaderParameter("u_sun_dir", dirToSun);
        _terrainMat.SetShaderParameter("u_sun_direct_frac", _sunDirectFrac);
        float snowFreshness = Tracks3D.Tuning.SnowFreshness >= 0.0f
            ? Math.Clamp(Tracks3D.Tuning.SnowFreshness, 0.0f, 1.0f)
            : 0.85f;
        DeformMesh3D.SetAtmosphere(dirToSun, _sunDirectFrac, snowFreshness, _snowMelt);
        Clods3D.SetSunDirection(dirToSun);
    }

    private void BuildEnvironment(Node3D host)
    {
        Sky sky;
        if (Assets.ClearSkyHdri != null)
        {
            var pano = new PanoramaSkyMaterial { Panorama = Assets.ClearSkyHdri, EnergyMultiplier = 1.15f };
            _skyMaterial = pano;
            sky = new Sky { SkyMaterial = pano };
        }
        else
        {
            var proc = new ProceduralSkyMaterial
            {
                SkyTopColor = new Color(0.11f, 0.28f, 0.62f),
                SkyHorizonColor = new Color(0.56f, 0.72f, 0.88f),
                GroundBottomColor = new Color(0.45f, 0.52f, 0.62f),
                GroundHorizonColor = new Color(0.56f, 0.72f, 0.88f),
                EnergyMultiplier = 1.15f,
            };
            _skyMaterial = proc;
            sky = new Sky { SkyMaterial = proc };
        }

        var env = new global::Godot.Environment
        {
            BackgroundMode = global::Godot.Environment.BGMode.Sky,
            Sky = sky,
            TonemapMode = global::Godot.Environment.ToneMapper.Agx,
            TonemapExposure = 0.70f,
            TonemapWhite = 6.0f,
            SsaoEnabled = false,
            AmbientLightSource = global::Godot.Environment.AmbientSource.Sky,
            AmbientLightSkyContribution = 0.50f,
            AmbientLightColor = new Color(0.44f, 0.67f, 0.98f),
            AmbientLightEnergy = 0.92f,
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
            ShadowNormalBias = 1.18f,
            DirectionalShadowPancakeSize = 24.0f,
            ShadowBlur = 1.05f,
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
        const int sideVerts = HalfSpanM * 2 + 1;
        int totalVerts = sideVerts * sideVerts;
        int cells = HalfSpanM * 2;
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
            double wz = -HalfSpanM + iz;
            for (int ix = 0; ix < sideVerts; ix++)
            {
                double wx = -HalfSpanM + ix;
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
                tangents[idx4 + 3] = 1.0f;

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

        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.Tangent] = tangents;
        arrays[(int)Mesh.ArrayType.Color] = colors;
        arrays[(int)Mesh.ArrayType.TexUV] = uvs;
        arrays[(int)Mesh.ArrayType.TexUV2] = uvs2;
        arrays[(int)Mesh.ArrayType.Custom0] = custom0;
        arrays[(int)Mesh.ArrayType.Custom1] = custom1;
        arrays[(int)Mesh.ArrayType.Custom2] = custom2;
        arrays[(int)Mesh.ArrayType.Custom3] = custom3;
        arrays[(int)Mesh.ArrayType.Index] = indices;

        Mesh.ArrayFormat formatFlags = (Mesh.ArrayFormat)(
            ((long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom0Shift)
            | (long)Mesh.ArrayFormat.FormatCustom0
            | ((long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom1Shift)
            | (long)Mesh.ArrayFormat.FormatCustom1
            | ((long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom2Shift)
            | (long)Mesh.ArrayFormat.FormatCustom2
            | ((long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom3Shift)
            | (long)Mesh.ArrayFormat.FormatCustom3);

        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, null, null, formatFlags);
        return mesh;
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
            Position = new Vector3(-7.0f, (float)SampleSurfaceYMeters(-7.0, -12.0) + 6.5f, -12.0f),
        };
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
            startX: -16.0,
            startZ: 25.0,
            endZ: -35.0,
            strideM: Math.Clamp(TrailConfig.CohesiveStride, 0.25, 1.50),
            stanceHalfWidthM: Math.Clamp(TrailConfig.CohesiveStance, 0.0, 0.45),
            minDepthM: Math.Clamp(TrailConfig.CohesiveMinDepth, 0.02, 1.05),
            maxDepthM: Math.Clamp(TrailConfig.CohesiveMaxDepth, 0.02, 1.05),
            densityKgPerM3: 310.0,
            doubleStamp: false);

        // 2. 25 m shallow morning-crust trail entering the cast shadow (360 kg/m3, depth 0.03-0.05 m).
        StampTrailLine(
            startX: -20.5,
            startZ: 5.0,
            endZ: -20.0,
            strideM: 0.62,
            stanceHalfWidthM: 0.10,
            minDepthM: 0.03,
            maxDepthM: 0.05,
            densityKgPerM3: 360.0,
            doubleStamp: false);

        // 3. 40 m fluffy low-density powder trench (160 kg/m3, ref_08).
        StampTrailLine(
            startX: -28.0,
            startZ: 15.0,
            endZ: -25.0,
            strideM: Math.Clamp(TrailConfig.FluffyStride, 0.20, 1.20),
            stanceHalfWidthM: Math.Clamp(TrailConfig.FluffyStance, 0.0, 0.40),
            minDepthM: Math.Clamp(TrailConfig.FluffyMinDepth, 0.05, 1.05),
            maxDepthM: Math.Clamp(TrailConfig.FluffyMaxDepth, 0.05, 1.05),
            densityKgPerM3: 160.0,
            doubleStamp: false);

        // 4. 30 m side-slope kick-step bench traverse across 28 deg slope (440 kg/m3 dense snow, ref_07).
        StampTrailLine(
            startX: 24.0,
            startZ: 15.0,
            endZ: -15.0,
            strideM: Math.Clamp(TrailConfig.BenchStride, 0.20, 1.20),
            stanceHalfWidthM: 0.04,
            minDepthM: Math.Clamp(TrailConfig.BenchMinDepth, 0.04, 0.80),
            maxDepthM: Math.Clamp(TrailConfig.BenchMaxDepth, 0.04, 0.80),
            densityKgPerM3: 440.0,
            doubleStamp: TrailConfig.BenchDoubleStamp);
    }

    private void StampTrailLine(
        double startX,
        double startZ,
        double endZ,
        double strideM,
        double stanceHalfWidthM,
        double minDepthM,
        double maxDepthM,
        double densityKgPerM3,
        bool doubleStamp)
    {
        double totalDist = Math.Abs(startZ - endZ);
        double dirZ = endZ < startZ ? -1.0 : 1.0;
        double baseYawRad = dirZ < 0.0 ? 0.0 : Math.PI;
        double curZ = startZ;
        double curCenterX = startX;
        double seed = startX * 13.7 + startZ * 5.3 + densityKgPerM3 * 0.11 + TrailConfig.SeedOffset;

        int i = 0;
        while ((dirZ < 0.0 ? curZ >= endZ : curZ <= endZ) && i < 256)
        {
            // Deterministic pseudo-randoms in [-1, 1] per step for natural stumbling postholing strides.
            double s1 = Math.Sin(i * 12.9898 + seed) * 43758.5453;
            double jStride = (s1 - Math.Floor(s1)) * 2.0 - 1.0;
            double s2 = Math.Sin(i * 78.233 + seed * 1.7) * 29431.1923;
            double jLat = (s2 - Math.Floor(s2)) * 2.0 - 1.0;
            double s3 = Math.Sin(i * 39.421 + seed * 2.3) * 19741.8117;
            double jYaw = (s3 - Math.Floor(s3)) * 2.0 - 1.0;
            double s4 = Math.Sin(i * 93.117 + seed * 0.9) * 31847.6211;
            double jDepth = (s4 - Math.Floor(s4)) * 2.0 - 1.0;

            // Organic gentle meandering path curvature anchored at startX (kept small on the 28-deg side-slope bench).
            double progress = Math.Abs(curZ - startZ) / Math.Max(1.0, totalDist);
            double prevCenterX = curCenterX;
            if (Math.Abs(startX - (-28.0)) < 1.0)
            {
                // Trail 3 (fluffy powder): wider asymmetric double-sine drift so the plowed trough curves naturally across the frame.
                const double fluffyMeanderAmp = 0.95;
                curCenterX = startX
                           + fluffyMeanderAmp * Math.Sin(progress * Math.PI * 1.85)
                           + (fluffyMeanderAmp * 0.34) * (Math.Sin(progress * Math.PI * 3.9 + 0.55) - Math.Sin(0.55));
            }
            else
            {
                double meanderAmp = startX > 5.0
                    ? 0.26
                    : (Math.Abs(startX - (-16.0)) < 1.0 ? 0.65 : 0.42);
                curCenterX = startX
                           + meanderAmp * Math.Sin(progress * Math.PI * 2.6)
                           + (meanderAmp * 0.24) * Math.Sin(progress * Math.PI * 5.2);
            }
            bool isFluffyTrail = densityKgPerM3 < 200.0;
            bool isBenchTrail = startX > 5.0;
            double strideJitterFrac = isFluffyTrail ? 0.30 : 0.20;
            double stepM = strideM * (1.0 + strideJitterFrac * jStride);
            double pathSlopeX = i == 0 ? 0.0 : (curCenterX - prevCenterX) / Math.Max(0.15, stepM);

            bool rightFoot = (i & 1) == 0;
            double latSign = rightFoot ? 1.0 : -1.0;
            double latJitterM = isFluffyTrail ? 0.090 : (isBenchTrail ? 0.060 : 0.045);
            double yawJitterDeg = isFluffyTrail ? 22.0 : (isBenchTrail ? 18.0 : 14.0);
            double depthJitterFrac = isFluffyTrail ? 0.24 : 0.20;
            double wx = curCenterX + latSign * stanceHalfWidthM + latJitterM * jLat;
            double wz = curZ;
            double yawRad = baseYawRad - pathSlopeX * dirZ * 0.65 + Mathf.DegToRad((float)(yawJitterDeg * jYaw));

            double baseFrac = 0.5 + 0.5 * Math.Sin(i * 1.31 + startX * 0.37);
            double baseDepthM = minDepthM + (maxDepthM - minDepthM) * baseFrac;
            double depthM = Math.Clamp(baseDepthM * (1.0 + depthJitterFrac * jDepth), minDepthM * 0.76, maxDepthM * 1.18);

            var support = new SnowSupportSample(
                SnowDepthMeters: Meter.Create(SnowDepthOffsetM),
                CompressiveStrengthKpa: PressureKpa.Kpa(25.0),
                BootSinkageMeters: Meter.Create(depthM),
                PandolfTerrainMultiplier: TerrainMultiplier.Fraction(Fraction.One),
                WeakZoneFrac: Fraction.Zero);

            Tracks.StampFootstep(
                Meter.Create(wx),
                Meter.Create(wz),
                AngleRad.Radians(yawRad),
                rightFoot,
                support,
                DensityKgPerM3.KgPerM3(densityKgPerM3),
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
                    DensityKgPerM3.KgPerM3(densityKgPerM3),
                    WorldSeconds.Seconds(i * 1.5 + 0.4));
            }

            curZ += dirZ * stepM;
            i++;
        }
    }
}
