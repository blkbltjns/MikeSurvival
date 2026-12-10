using System;
using System.Collections.Generic;
using System.Diagnostics;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Live-tunable morphology and scatter knobs for <see cref="SnowChunks3D"/>.
/// </summary>
public sealed class SnowChunkTuning
{
    public bool Enabled { get; set; } = true;
    public float CountScale { get; set; } = 1.10f;
    public float SizeScale { get; set; } = 1.00f;
    public float SpreadScale { get; set; } = 0.95f;
    public float DownslopeSpreadScale { get; set; } = 1.40f;
    public float SlabChance { get; set; } = 0.25f;
    public float EmbedFrac { get; set; } = 0.48f;
    public float FluffyChunkScale { get; set; } = 0.0f;
}

/// <summary>
/// Renders real 3D crumbly fractured-aggregate snow clods, snowballs, and snow debris ejected around
/// footprints, postholes, and steep side-slope kick-step benches using a single instanced
/// <see cref="MultiMeshInstance3D"/> (1 draw call), plus a lightweight 1024x1024 R8 analytical
/// sun-ray projected ground shadow map (<see cref="ChunkShadowTexture"/>) aligned to Cascade 0.
/// </summary>
public sealed partial class SnowChunks3D : Node3D
{
    public const int MaxChunks = 8192;
    public const int ChunkShadowTexSize = 1024;
    private const float ChunkShadowSpanMeters = SnowTracks3D.NearSpanMeters;
    private const float ChunkShadowStepMeters = ChunkShadowSpanMeters / ChunkShadowTexSize;
    private const float ChunkShadowInvStepMeters = 1.0f / ChunkShadowStepMeters;
    private const double QueryRadiusMeters = 22.0;
    private const float DistanceTaperStartMeters = 7.0f;
    private const float DistanceTaperEndMeters = 13.5f;
    private const double ReCenterMoveThresholdMeters = 1.5;
    private const double MinRebuildIntervalSec = 0.15;
    private const float SunRebuildCosThreshold = 0.9993908f; // cos(2 deg)

    private struct ShadowEmitter
    {
        public double WorldX;
        public double WorldZ;
        public float RadiusMeters;
        public float ExposedHeightMeters;
        public float GxSlope;
        public float GzSlope;
    }

    private readonly MultiMesh _multiMesh;
    private readonly MultiMeshInstance3D _multiMeshInstance;
    private readonly List<SnowTrackStamp> _scratchStamps = new(512);
    private readonly Image _shadowImage;
    private readonly ImageTexture _shadowTexture;
    private readonly byte[] _shadowBytes = new byte[ChunkShadowTexSize * ChunkShadowTexSize];
    private readonly ShadowEmitter[] _shadowEmitters = new ShadowEmitter[MaxChunks];

    public Shader Shader { get; }
    public ShaderMaterial Material { get; }
    public SnowChunkTuning Tuning { get; } = new SnowChunkTuning();
    public ImageTexture ChunkShadowTexture => _shadowTexture;

    private bool _hasFocus;
    private double _lastFocusWorldXMeters;
    private double _lastFocusWorldZMeters;
    private bool _hasOrigin;
    private double _lastOriginXMeters;
    private double _lastOriginZMeters;
    private int _lastRevision = int.MinValue;
    private int _visibleChunkCount;
    private int _shadowEmitterCount;
    private bool _wasEnabled = true;
    private Vector3 _sunDirToLight = new Vector3(0.45f, 0.72f, 0.53f).Normalized();
    private Vector3 _lastBakedSunDir = new Vector3(0.45f, 0.72f, 0.53f).Normalized();
    private bool _hasBakedShadow;
    private bool _shadowLastUploadedEmpty = true;
    private bool _hasShadowDirtyRect;
    private int _prevShadowMinX;
    private int _prevShadowMaxX;
    private int _prevShadowMinZ;
    private int _prevShadowMaxZ;
    private double _lastRebuildTimeSec = double.NegativeInfinity;
    private bool _forceRebuildImmediate = true;
    private double _lastShadowOriginXMeters;
    private double _lastShadowOriginZMeters;

    public int VisibleChunkCount => _visibleChunkCount;

    public void SetSunDirection(Vector3 dirToSun)
    {
        if (dirToSun.LengthSquared() < 1e-6f)
            return;
        _sunDirToLight = dirToSun.Normalized();
    }

    public void SetEnabled(bool enabled)
    {
        Tuning.Enabled = enabled;
        _multiMeshInstance.Visible = enabled;
        if (!enabled)
        {
            _visibleChunkCount = 0;
            _shadowEmitterCount = 0;
            _multiMesh.VisibleInstanceCount = 0;
            ClearChunkShadowMapIfNeeded();
        }
        else if (!_wasEnabled)
        {
            ForceRebuild();
        }
        _wasEnabled = enabled;
    }

    public SnowChunks3D()
    {
        ArrayMesh chunkMesh = BuildSnowChunkMesh();
        var shader = new Shader
        {
            Code = @"
shader_type spatial;
render_mode blend_mix, depth_draw_opaque, cull_back, diffuse_burley, specular_schlick_ggx;

varying vec3 v_world_pos;
varying vec3 v_world_nrm;
varying float v_local_y;

vec3 hash13(float p) {
    vec3 p3 = fract(vec3(p) * vec3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.xxy + p3.yzz) * p3.zyx);
}

float hash31_chunk(vec3 p) {
    p = fract(p * vec3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yxz + 33.33);
    return fract((p.x + p.y) * p.z);
}

vec4 qnoise3_grad(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    vec3 du = 30.0 * f * f * (f * (f - 2.0) + 1.0);
    float a  = hash31_chunk(i + vec3(0.0, 0.0, 0.0));
    float b  = hash31_chunk(i + vec3(1.0, 0.0, 0.0));
    float c  = hash31_chunk(i + vec3(0.0, 1.0, 0.0));
    float d  = hash31_chunk(i + vec3(1.0, 1.0, 0.0));
    float e  = hash31_chunk(i + vec3(0.0, 0.0, 1.0));
    float f0 = hash31_chunk(i + vec3(1.0, 0.0, 1.0));
    float g  = hash31_chunk(i + vec3(0.0, 1.0, 1.0));
    float h  = hash31_chunk(i + vec3(1.0, 1.0, 1.0));
    float k0 = a;
    float k1 = b - a;
    float k2 = c - a;
    float k3 = e - a;
    float k4 = a - b - c + d;
    float k5 = a - c - e + g;
    float k6 = a - b - e + f0;
    float k7 = -a + b + c - d + e - f0 - g + h;
    float val = k0 + k1 * u.x + k2 * u.y + k3 * u.z
              + k4 * u.x * u.y + k5 * u.y * u.z + k6 * u.z * u.x
              + k7 * u.x * u.y * u.z;
    vec3 grad = du * vec3(
        k1 + k4 * u.y + k6 * u.z + k7 * u.y * u.z,
        k2 + k5 * u.z + k4 * u.x + k7 * u.z * u.x,
        k3 + k6 * u.x + k5 * u.y + k7 * u.x * u.y);
    return vec4(grad, val);
}

void vertex() {
    float seed = float(INSTANCE_ID) * 1.6180339;
    vec3 h1 = hash13(seed + 1.13);
    vec3 h2 = hash13(seed + 7.41);

    // Lightweight analytical 3-sin per-instance organic lobe swell + irregular aspect scale.
    vec3 squash = mix(vec3(0.74, 0.70, 0.74), vec3(1.26, 1.14, 1.26), h1);
    vec3 ph = h2 * 6.2831853;
    const vec3 k1 = vec3(4.3, 2.7, -3.5);
    const vec3 k2 = vec3(-3.1, 5.2, 4.1);
    const vec3 k3 = vec3(5.6, -4.4, 3.8);
    float t1 = dot(VERTEX, k1) + ph.x;
    float t2 = dot(VERTEX, k2) + ph.y;
    float t3 = dot(VERTEX, k3) + ph.z;
    float disp = 0.085 * sin(t1) + 0.068 * sin(t2) + 0.052 * sin(t3);
    vec3 grad_d = k1 * (0.085 * cos(t1)) + k2 * (0.068 * cos(t2)) + k3 * (0.052 * cos(t3));
    vec3 grad_tan = grad_d - NORMAL * dot(grad_d, NORMAL);
    float gl = length(grad_tan);
    if (gl > 0.55) {
        grad_tan *= (0.55 / gl);
    }

    vec3 p0 = (VERTEX + NORMAL * disp) * squash;
    vec3 def_nrm = normalize(normalize(NORMAL - grad_tan) / squash);

    VERTEX = p0;
    NORMAL = def_nrm;

    v_world_pos = (MODEL_MATRIX * vec4(p0, 1.0)).xyz;
    v_world_nrm = normalize(MODEL_NORMAL_MATRIX * def_nrm);
    v_local_y = p0.y;
}

void fragment() {
    vec4 g = qnoise3_grad(v_world_pos * 58.0 + vec3(2.3, 5.7, 9.1));
    float grain_3d = g.w;
    vec3 wn = normalize(v_world_nrm);
    vec3 g_tan = g.xyz - wn * dot(g.xyz, wn);
    vec3 g_scaled = g_tan * 0.16;
    float g_len = length(g_scaled);
    if (g_len > 0.28) {
        g_scaled *= (0.28 / g_len);
    }
    vec3 pert_wn = normalize(wn - g_scaled);

    // Subtle underside cavity bedding so every clod sits anchored inside the snow surface.
    float bed_t = smoothstep(-0.45, -0.05, v_local_y);
    float bed_ao = mix(0.86, 1.0, bed_t);
    float bed_alb = mix(0.92, 1.0, bed_t);

    NORMAL = normalize((VIEW_MATRIX * vec4(pert_wn, 0.0)).xyz);
    ALBEDO = vec3(0.84, 0.87, 0.91) * COLOR.rgb * (0.96 + 0.08 * grain_3d) * bed_alb;
    ROUGHNESS = 0.92;
    SPECULAR = 0.06;
    AO = bed_ao;
    AO_LIGHT_AFFECT = 0.18;
    BACKLIGHT = vec3(0.14, 0.18, 0.24);
}

void light() {
    // Exact Godot 4 Burley diffuse + BACKLIGHT + Schlick-GGX matching SnowDeformMesh3D & TerrainMaterial identically.
    float ndl = max(dot(NORMAL, LIGHT), 0.0);
    float ndv = max(dot(NORMAL, VIEW), 0.0);
    vec3 vh = VIEW + LIGHT;
    float vh_len = length(vh);
    vec3 h = vh_len > 0.0001 ? (vh / vh_len) : NORMAL;
    float ldh = max(dot(LIGHT, h), 0.0);
    float fd90_m1 = 2.0 * ldh * ldh * ROUGHNESS - 0.5;
    float omv = 1.0 - ndv;
    float omv5 = omv * omv * omv * omv * omv;
    float oml = 1.0 - ndl;
    float oml5 = oml * oml * oml * oml * oml;
    float fd_v = 1.0 + fd90_m1 * omv5;
    float fd_l = 1.0 + fd90_m1 * oml5;
    float diff_brdf = (1.0 / PI) * fd_v * fd_l * ndl;
    float back_ndl = max(dot(NORMAL, -LIGHT), 0.0);
    DIFFUSE_LIGHT += LIGHT_COLOR * ATTENUATION * (diff_brdf + BACKLIGHT * (back_ndl / PI));

    if (ndl > 0.0) {
        float ndh = max(dot(NORMAL, h), 0.0);
        float a = max(ROUGHNESS * ROUGHNESS, 0.002);
        float a2 = a * a;
        float d_denom = (ndh * a2 - ndh) * ndh + 1.0;
        float D = a2 / max(PI * d_denom * d_denom, 0.00001);
        float lambda_v = ndl * sqrt((-ndv * a2 + ndv) * ndv + a2);
        float lambda_l = ndv * sqrt((-ndl * a2 + ndl) * ndl + a2);
        float V = 0.5 / max(lambda_v + lambda_l, 0.0001);
        float f0 = 0.04 * SPECULAR_AMOUNT;
        float omh = 1.0 - ldh;
        float F = f0 + (1.0 - f0) * (omh * omh * omh * omh * omh);
        SPECULAR_LIGHT += LIGHT_COLOR * ATTENUATION * ndl * (D * V * F);
    }
}
",
        };
        Shader = shader;
        var material = new ShaderMaterial { Shader = shader };
        Material = material;
        chunkMesh.SurfaceSetMaterial(0, material);

        _multiMesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            Mesh = chunkMesh,
            InstanceCount = MaxChunks,
            VisibleInstanceCount = 0,
        };

        _shadowImage = Image.CreateEmpty(ChunkShadowTexSize, ChunkShadowTexSize, false, Image.Format.R8);
        _shadowImage.Fill(new Color(0f, 0f, 0f, 1f));
        _shadowTexture = ImageTexture.CreateFromImage(_shadowImage);

        _multiMeshInstance = new MultiMeshInstance3D
        {
            Name = "SnowChunksMultiMesh",
            Multimesh = _multiMesh,
            // Analytical ChunkShadowTexture renders crisp bias-free grounded directional shadows in SnowDeformMesh3D.light();
            // disabling hardware shadow-map casting on 1,500+ small MultiMesh clods eliminates redundant GPU shadow-pass cost.
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            CustomAabb = new Aabb(new Vector3(-64f, -64f, -64f), new Vector3(128f, 128f, 128f)),
        };
        AddChild(_multiMeshInstance);
    }

    public void ForceRebuild()
    {
        _hasFocus = false;
        _lastRevision = int.MinValue;
        _hasBakedShadow = false;
        _forceRebuildImmediate = true;
    }

    public void Update(
        SnowTrackField field,
        double focusWorldXMeters,
        double focusWorldZMeters,
        double originXMeters,
        double originZMeters,
        Func<double, double, double> sampleSurfaceYMeters,
        float snowFreshness = 0.85f,
        SnowTracks3D tracks3D = null,
        Func<double, double, float> sampleCanopyShade = null)
    {
        if (field == null || sampleSurfaceYMeters == null)
            return;

        _multiMeshInstance.Visible = Tuning.Enabled;
        if (!Tuning.Enabled)
        {
            _visibleChunkCount = 0;
            _shadowEmitterCount = 0;
            _multiMesh.VisibleInstanceCount = 0;
            ClearChunkShadowMapIfNeeded();
            _wasEnabled = false;
            return;
        }
        bool reenabled = !_wasEnabled;
        _wasEnabled = true;

        bool originChanged = !_hasOrigin
            || Math.Abs(originXMeters - _lastOriginXMeters) > 1e-4
            || Math.Abs(originZMeters - _lastOriginZMeters) > 1e-4;
        double dxFocus = focusWorldXMeters - _lastFocusWorldXMeters;
        double dzFocus = focusWorldZMeters - _lastFocusWorldZMeters;
        bool movedEnough = !_hasFocus
            || (dxFocus * dxFocus + dzFocus * dzFocus) >= ReCenterMoveThresholdMeters * ReCenterMoveThresholdMeters;
        int revision = field.Revision;
        bool revisionChanged = revision != _lastRevision;

        bool shadowOriginChanged = tracks3D != null && (!_hasBakedShadow
            || Math.Abs(tracks3D.NearOriginWorldXMeters - _lastShadowOriginXMeters) > 1e-4
            || Math.Abs(tracks3D.NearOriginWorldZMeters - _lastShadowOriginZMeters) > 1e-4);
        bool sunChanged = !_hasBakedShadow || _sunDirToLight.Dot(_lastBakedSunDir) < SunRebuildCosThreshold;

        double nowSec = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        if (!reenabled && !originChanged && !movedEnough && !revisionChanged)
        {
            if (tracks3D != null && (shadowOriginChanged || sunChanged)
                && (_forceRebuildImmediate || (nowSec - _lastRebuildTimeSec) >= MinRebuildIntervalSec))
            {
                RasterizeChunkShadows(tracks3D);
                _lastRebuildTimeSec = nowSec;
                _forceRebuildImmediate = false;
            }
            return;
        }

        if (!reenabled && !originChanged && !_forceRebuildImmediate
            && (nowSec - _lastRebuildTimeSec) < MinRebuildIntervalSec)
        {
            return;
        }

        _lastRebuildTimeSec = nowSec;
        _forceRebuildImmediate = false;

        _hasOrigin = true;
        _lastOriginXMeters = originXMeters;
        _lastOriginZMeters = originZMeters;
        _hasFocus = true;
        _lastFocusWorldXMeters = focusWorldXMeters;
        _lastFocusWorldZMeters = focusWorldZMeters;
        _lastRevision = revision;

        _multiMeshInstance.CustomAabb = new Aabb(
            new Vector3(
                (float)(focusWorldXMeters - originXMeters - 32.0),
                -200.0f,
                (float)(focusWorldZMeters - originZMeters - 32.0)),
            new Vector3(64.0f, 600.0f, 64.0f));

        if (field.ActiveTrackCount == 0)
        {
            _visibleChunkCount = 0;
            _shadowEmitterCount = 0;
            _multiMesh.VisibleInstanceCount = 0;
            ClearChunkShadowMapIfNeeded();
            return;
        }

        _scratchStamps.Clear();
        field.CopyNearby(
            Meter.Create(focusWorldXMeters),
            Meter.Create(focusWorldZMeters),
            Meter.Create(QueryRadiusMeters),
            _scratchStamps);

        if (_scratchStamps.Count == 0)
        {
            _visibleChunkCount = 0;
            _shadowEmitterCount = 0;
            _multiMesh.VisibleInstanceCount = 0;
            ClearChunkShadowMapIfNeeded();
            return;
        }

        float clampedFreshness = Math.Clamp(snowFreshness, 0.0f, 1.0f);
        float countScale = MathF.Max(0.0f, Tuning.CountScale);
        float tuneSizeScale = MathF.Max(0.05f, Tuning.SizeScale);
        float spreadScale = MathF.Max(0.15f, Tuning.SpreadScale);
        float downslopeSpreadScale = MathF.Max(0.15f, Tuning.DownslopeSpreadScale);
        float slabChance = Math.Clamp(Tuning.SlabChance, 0.0f, 1.0f);
        bool defaultSlabMode = MathF.Abs(slabChance - 0.25f) < 1e-4f;
        float embedFrac = Math.Clamp(Tuning.EmbedFrac, 0.0f, 0.85f);
        float fluffyChunkScale = MathF.Max(0.0f, Tuning.FluffyChunkScale);
        int chunkIdx = 0;

        for (int i = 0; i < _scratchStamps.Count && chunkIdx < MaxChunks; i++)
        {
            SnowTrackStamp stamp = _scratchStamps[i];
            float depthMeters = Math.Clamp((float)stamp.DepthMeters.Meters().ToDisplayDouble(), 0.0f, 1.10f);
            float rimMeters = Math.Clamp((float)stamp.WallRimHeightMeters.Meters().ToDisplayDouble(), 0.0f, 0.16f);
            float posthole = Math.Clamp((float)stamp.PostholeIntensityFrac.ToDisplayDouble(), 0.0f, 1.0f);
            if (rimMeters <= 0.006f || (depthMeters <= 0.08f && posthole <= 0.10f))
                continue;

            float densityKgPerM3 = Math.Clamp((float)stamp.SnowDensityKgPerM3.KgPerM3().ToDisplayDouble(), 50.0f, 650.0f);
            float fluffyT = 1.0f - SmoothStep01(160.0f, 300.0f, densityKgPerM3);
            bool isFluffyStamp = fluffyT > 0.55f;
            if (isFluffyStamp && fluffyChunkScale <= 0.001f)
                continue;

            float cohesiveChunkT = SmoothStep01(190.0f, 290.0f, densityKgPerM3)
                * (1.0f - SmoothStep01(380.0f, 480.0f, densityKgPerM3));
            float denseCleanT = SmoothStep01(380.0f, 480.0f, densityKgPerM3);
            float sharpness = Math.Clamp((float)stamp.EdgeSharpnessFrac.ToDisplayDouble(), 0.0f, 1.0f);
            float weatherScale = SmoothStep01(0.006f, 0.040f, rimMeters) * (0.45f + 0.55f * sharpness);
            if (weatherScale <= 0.02f)
                continue;

            double worldX = stamp.XMeters.Meters().ToDisplayDouble();
            double worldZ = stamp.ZMeters.Meters().ToDisplayDouble();

            double hXp = sampleSurfaceYMeters(worldX + 0.5, worldZ);
            double hXm = sampleSurfaceYMeters(worldX - 0.5, worldZ);
            double hZp = sampleSurfaceYMeters(worldX, worldZ + 0.5);
            double hZm = sampleSurfaceYMeters(worldX, worldZ - 0.5);
            float gxSlope = (double.IsFinite(hXp) && double.IsFinite(hXm)) ? Math.Clamp((float)(hXp - hXm), -1.0f, 1.0f) : 0.0f;
            float gzSlope = (double.IsFinite(hZp) && double.IsFinite(hZm)) ? Math.Clamp((float)(hZp - hZm), -1.0f, 1.0f) : 0.0f;
            float slopeMag = MathF.Sqrt(gxSlope * gxSlope + gzSlope * gzSlope);
            float downX = slopeMag > 0.01f ? -gxSlope / slopeMag : 0.0f;
            float downZ = slopeMag > 0.01f ? -gzSlope / slopeMag : 0.0f;
            float steepnessT = SmoothStep01(0.12f, 0.45f, slopeMag);
            bool isSteepSlope = !isFluffyStamp && steepnessT > 0.25f;

            uint stampHash = HashStampCoords(worldX, worldZ);
            float cohCount = 34.0f + (stampHash % 15u); // 34-48 multi-scale crumbs, clumps, and rim clods per step on cohesive snow
            float denseCount = isSteepSlope ? (24.0f + (stampHash % 13u)) : (14.0f + (stampHash % 9u)); // 24-36 tumbled chunks on steep side-slopes
            float regimeWeightSum = cohesiveChunkT + denseCleanT;
            float blendedCount;
            if (isFluffyStamp)
            {
                // ~10-16 soft rounded powder clumps & crumbs at default fluffyChunkScale=0.45 along outer powder shoulders.
                blendedCount = (22.0f + (stampHash % 14u)) * fluffyChunkScale;
            }
            else
            {
                blendedCount = regimeWeightSum > 1e-4f
                    ? (cohesiveChunkT * cohCount + denseCleanT * denseCount) / regimeWeightSum
                    : cohCount;
                if (isSteepSlope)
                    blendedCount = denseCount;
                blendedCount *= 1.0f - SmoothStep01(0.30f, 0.55f, fluffyT);
            }
            blendedCount *= countScale;
            int targetCount = Math.Max(0, (int)MathF.Round(blendedCount));
            if (targetCount == 0)
                continue;

            float lengthMeters = isSteepSlope
                ? 0.30f
                : Math.Clamp(Lerp(0.34f, 0.44f, SmoothStep01(0.08f, 0.58f, depthMeters)), 0.34f, 0.44f);
            float widthMeters = isSteepSlope
                ? 0.19f
                : Math.Clamp(Lerp(0.22f, 0.28f, SmoothStep01(0.08f, 0.58f, depthMeters)) * Lerp(1.0f, 0.90f, denseCleanT), 0.22f, 0.28f);
            float halfL = lengthMeters * 0.5f;
            float halfW = widthMeters * 0.5f;
            float pitOuter = Lerp(1.10f, 1.04f, denseCleanT * 0.75f);
            float uphillShiftMeters = 0.055f * SmoothStep01(0.18f, 0.45f, slopeMag);

            float yaw = (float)stamp.YawRadians.Radians().ToDisplayDouble();
            float sinY = MathF.Sin(yaw);
            float cosY = MathF.Cos(yaw);
            float fwdX = -sinY;
            float fwdZ = -cosY;
            float rightX = cosY;
            float rightZ = -sinY;
            float latSign = stamp.IsRightFoot ? 1.0f : -1.0f;

            bool useDownhillSpillMode = isSteepSlope;
            float benchDepthMeters = isSteepSlope ? MathF.Min(depthMeters, 0.22f) : depthMeters;
            float benchOutreachMeters = isSteepSlope
                ? MathF.Min(0.85f, benchDepthMeters / MathF.Max(0.25f, slopeMag * 0.90f))
                : 0.0f;
            Vector3 slopeNormal = new Vector3(-gxSlope, 1.0f, -gzSlope).Normalized();
            Vector3 refFwd = MathF.Abs(slopeNormal.Z) < 0.9f ? Vector3.Forward : Vector3.Right;
            Vector3 slopeTangent = refFwd.Cross(slopeNormal).Normalized();
            Vector3 slopeBitangent = slopeTangent.Cross(slopeNormal).Normalized();
            Basis slopeAlign = new Basis(slopeTangent, slopeNormal, slopeBitangent);

            for (int c = 0; c < targetCount && chunkIdx < MaxChunks; c++)
            {
                int clusterIdx = c / 3;
                uint clusterHash = MixHash(stampHash ^ (uint)(clusterIdx * 0x9E3779B9u + 0x517CC1B7u));
                uint ch = MixHash(stampHash ^ (uint)(c * 0x45D9F3Bu + 0x165667B1u));
                float uClusterAng = HashUnit(clusterHash);
                float uClusterDist = HashUnit(MixHash(clusterHash ^ 0x27D4EB2Fu));
                float uClusterAlong = HashUnit(MixHash(clusterHash ^ 0xA5A5A5A5u));
                float uClusterMode = HashUnit(MixHash(clusterHash ^ 0x7F4A7C15u));
                float uScaleMix = HashUnit(MixHash(ch ^ 0x7F4A7C15u));
                float uAng = HashUnit(MixHash(ch ^ 0x27D4EB2Fu));
                float uDist = HashUnit(MixHash(ch ^ 0x1B873593u));
                float uAlong = HashUnit(MixHash(ch ^ 0xA5A5A5A5u));
                float uSizeX = HashUnit(MixHash(ch ^ 0x85EBCA6Bu));
                float uSizeY = HashUnit(MixHash(ch ^ 0xC2B2AE35u));
                float uSizeZ = HashUnit(MixHash(ch ^ 0x9E3779B9u));
                float uRotX = HashUnit(MixHash(ch ^ 0x517CC1B7u));
                float uRotY = HashUnit(MixHash(ch ^ 0x3C6EF372u));
                float uRotZ = HashUnit(MixHash(ch ^ 0xBB67AE85u));
                float uCol = HashUnit(MixHash(ch ^ 0x6A09E667u));

                double chunkWorldX;
                double chunkWorldZ;
                float rawSizeX;
                float rawSizeY;
                float rawSizeZ;
                bool isBenchFloorCrumb = false;
                bool isRimClod = false;

                float uTier = HashUnit(MixHash(ch ^ 0x13579BDFu));

                if (useDownhillSpillMode)
                {
                    // Steep side-slopes (ref_07): 2-4 small kicked crumbs right along outer bench floor edge +
                    // gravity-sorted tumble fan (0.08-1.55 m downslope) of compacted snowballs, clumps, and rolling crumbs.
                    int benchCrumbCount = 2 + (int)(stampHash % 3u); // 2-4 per step
                    float tangX = -downZ;
                    float tangZ = downX;

                    if (c < benchCrumbCount)
                    {
                        isBenchFloorCrumb = true;
                        float tangOff = (uAlong - 0.5f) * 0.34f;
                        float dEdge = Lerp(0.06f, 0.16f, uDist);
                        chunkWorldX = worldX + downX * dEdge + tangX * tangOff;
                        chunkWorldZ = worldZ + downZ * dEdge + tangZ * tangOff;
                        float baseXZ = Lerp(0.030f, 0.052f, uScaleMix);
                        rawSizeX = baseXZ * Lerp(0.84f, 1.16f, uSizeX);
                        rawSizeZ = baseXZ * Lerp(0.84f, 1.16f, uSizeZ);
                        rawSizeY = Math.Clamp(0.5f * (rawSizeX + rawSizeZ) * Lerp(0.62f, 0.86f, uSizeY), 0.020f, 0.044f);
                    }
                    else
                    {
                        float bigCutoff = defaultSlabMode ? 0.20f : Math.Clamp(slabChance, 0.05f, 0.45f);
                        bool isBigBall = uTier < bigCutoff;
                        bool isSmallCrumb = !isBigBall && uTier >= (bigCutoff + (1.0f - bigCutoff) * 0.45f);

                        float minDownM = isBigBall ? 0.08f : (isSmallCrumb ? 0.24f : 0.14f);
                        float maxDownM = isBigBall
                            ? MathF.Min(0.85f, 0.56f * downslopeSpreadScale)
                            : (isSmallCrumb
                                ? MathF.Min(1.75f, 1.18f * downslopeSpreadScale)
                                : MathF.Min(1.30f, 0.88f * downslopeSpreadScale));

                        float clusterTang = Lerp(-0.52f, 0.52f, uClusterAlong) * spreadScale;
                        float clusterDown = Lerp(
                            minDownM,
                            MathF.Max(minDownM + 0.12f, maxDownM * 0.90f),
                            uClusterDist * uClusterDist * 0.32f + uClusterDist * 0.68f);
                        float tangJitter = clusterTang + (uAlong - 0.5f) * 0.34f * spreadScale;
                        float dDown = Math.Clamp(
                            clusterDown + (uDist - 0.5f) * 0.26f * downslopeSpreadScale,
                            0.08f,
                            MathF.Min(1.75f, MathF.Max(0.56f, maxDownM)));
                        chunkWorldX = worldX + downX * dDown + tangX * tangJitter;
                        chunkWorldZ = worldZ + downZ * dDown + tangZ * tangJitter;

                        if (isBigBall)
                        {
                            // 9-16 cm compacted rounded snowballs near the lip and mid-slope.
                            float ballXZ = Lerp(0.090f, 0.160f, uScaleMix);
                            rawSizeX = ballXZ * Lerp(0.88f, 1.14f, uSizeX);
                            rawSizeZ = ballXZ * Lerp(0.84f, 1.12f, uSizeZ);
                            rawSizeY = Math.Clamp(0.5f * (rawSizeX + rawSizeZ) * Lerp(0.68f, 0.90f, uSizeY), 0.058f, 0.128f);
                        }
                        else if (isSmallCrumb)
                        {
                            // 3-6 cm rolling snow crumbs fanning further downslope.
                            float baseXZ = Lerp(0.028f, 0.060f, uScaleMix);
                            rawSizeX = baseXZ * Lerp(0.84f, 1.16f, uSizeX);
                            rawSizeZ = baseXZ * Lerp(0.84f, 1.16f, uSizeZ);
                            rawSizeY = Math.Clamp(0.5f * (rawSizeX + rawSizeZ) * Lerp(0.68f, 0.92f, uSizeY), 0.020f, 0.052f);
                        }
                        else
                        {
                            // 5.5-9.5 cm medium rounded snow clumps across mid-apron.
                            float baseXZ = Lerp(0.055f, 0.095f, uScaleMix);
                            rawSizeX = baseXZ * Lerp(0.84f, 1.16f, uSizeX);
                            rawSizeZ = baseXZ * Lerp(0.82f, 1.16f, uSizeZ);
                            rawSizeY = Math.Clamp(0.5f * (rawSizeX + rawSizeZ) * Lerp(0.68f, 0.92f, uSizeY), 0.038f, 0.082f);
                        }
                    }
                }
                else if (isFluffyStamp)
                {
                    // Fluffy powder (ref_08): soft rounded deeply-embedded powder clumps & crumbs (3-11 cm)
                    // spilled strictly along the OUTER collapsed powder shoulder of each leg lane.
                    float anchorFwd = (uClusterAlong - 0.5f) * 0.72f + (uAlong - 0.5f) * 0.24f;
                    float outerLat = (0.44f + Lerp(0.04f, 0.54f, uClusterDist * 0.60f + uDist * 0.40f) * spreadScale) * latSign;
                    chunkWorldX = worldX + fwdX * anchorFwd + rightX * outerLat;
                    chunkWorldZ = worldZ + fwdZ * anchorFwd + rightZ * outerLat;

                    bool isFineFluffy = uTier < 0.55f;
                    float baseXZ = isFineFluffy
                        ? Lerp(0.030f, 0.062f, uScaleMix)
                        : Lerp(0.062f, 0.110f, uScaleMix);
                    rawSizeX = baseXZ * Lerp(0.86f, 1.14f, uSizeX);
                    rawSizeZ = baseXZ * Lerp(0.86f, 1.14f, uSizeZ);
                    rawSizeY = Math.Clamp(0.5f * (rawSizeX + rawSizeZ) * Lerp(0.64f, 0.86f, uSizeY), 0.022f, 0.088f);
                }
                else
                {
                    // Cohesive postholes (ref_04, ref_05): three realistic debris tiers:
                    // - 50% fine snow crumbs/granules (2.5-5.5 cm) across rims, bridges, exit zone & 0.05-0.75 m splatter apron,
                    // - 35% medium crumbly snow clumps (5.5-11.5 cm) piled in messy asymmetric clusters around rims & exit flanks,
                    // - 15% chunky broken snow clods (11-18 cm) deeply embedded right into raised rim collars.
                    float clodProb = defaultSlabMode ? 0.15f : Math.Clamp(slabChance * 0.75f, 0.05f, 0.30f);
                    bool isFineCrumble = uTier < 0.50f;
                    bool isChunkyClod = !isFineCrumble && uTier >= (1.0f - clodProb);
                    isRimClod = isChunkyClod;
                    bool dragShoulder = !isChunkyClod && uClusterMode < 0.36f;

                    if (dragShoulder)
                    {
                        float anchorFwd = Lerp(halfL * 0.42f, halfL * 1.65f * spreadScale, uClusterAlong);
                        float side = uClusterAng < 0.5f ? -1.0f : 1.0f;
                        float maxLat = isFineCrumble ? 0.40f : 0.23f;
                        float anchorLat = side * (halfW * 0.94f + Lerp(0.015f, maxLat, uClusterDist * uClusterDist * 0.55f + uDist * 0.45f) * spreadScale);
                        float cFwd = anchorFwd + (uAlong - 0.5f) * 0.14f * spreadScale;
                        float cLat = anchorLat + (uDist - 0.5f) * 0.09f * spreadScale;
                        chunkWorldX = worldX + fwdX * cFwd + rightX * (cLat * latSign);
                        chunkWorldZ = worldZ + fwdZ * cFwd + rightZ * (cLat * latSign);
                    }
                    else
                    {
                        float anchorAngle = (uClusterAng - 0.5f) * MathF.Tau;
                        if (isChunkyClod)
                            anchorAngle *= 0.78f;
                        float rimAngle = anchorAngle + (uAng - 0.5f) * (isFineCrumble ? 0.44f : 0.30f);
                        float radialClearance = MathF.Sqrt(
                            MathF.Pow(MathF.Cos(rimAngle) * halfL * pitOuter, 2.0f)
                            + MathF.Pow(MathF.Sin(rimAngle) * halfW * pitOuter, 2.0f));
                        float rimDist;
                        if (isChunkyClod)
                            rimDist = Lerp(0.008f, 0.09f, uClusterDist * 0.55f + uDist * 0.45f) * spreadScale;
                        else if (isFineCrumble)
                            rimDist = Lerp(0.015f, 0.42f, uClusterDist * uClusterDist * 0.55f + uDist * 0.45f) * spreadScale;
                        else
                            rimDist = Lerp(0.012f, 0.24f, uClusterDist * 0.60f + uDist * 0.40f) * spreadScale;
                        float rTotal = Math.Clamp(radialClearance + rimDist, 0.12f, MathF.Max(0.42f, 0.76f * spreadScale));
                        float cFwd = MathF.Cos(rimAngle) * rTotal;
                        float cRight = MathF.Sin(rimAngle) * rTotal;
                        chunkWorldX = worldX - downX * uphillShiftMeters + fwdX * cFwd + rightX * (cRight * latSign);
                        chunkWorldZ = worldZ - downZ * uphillShiftMeters + fwdZ * cFwd + rightZ * (cRight * latSign);
                    }

                    if (isChunkyClod)
                    {
                        // 11-18 cm chunky rounded snow clods deeply embedded into raised rim collars.
                        rawSizeX = Lerp(0.110f, 0.180f, uScaleMix);
                        rawSizeZ = Math.Clamp(rawSizeX * Lerp(0.72f, 0.96f, uSizeZ), 0.090f, 0.170f);
                        rawSizeY = Lerp(0.058f, 0.105f, uSizeY);
                    }
                    else if (isFineCrumble)
                    {
                        // 2.5-5.5 cm fine snow crumbs/granules.
                        float baseXZ = Lerp(0.025f, 0.055f, uScaleMix);
                        rawSizeX = baseXZ * Lerp(0.84f, 1.16f, uSizeX);
                        rawSizeZ = baseXZ * Lerp(0.84f, 1.16f, uSizeZ);
                        rawSizeY = Math.Clamp(baseXZ * Lerp(0.66f, 0.92f, uSizeY), 0.018f, 0.048f);
                    }
                    else
                    {
                        // 5.5-11.5 cm medium crumbly snow clumps.
                        float baseXZ = Lerp(0.055f, 0.115f, uScaleMix);
                        rawSizeX = Math.Clamp(baseXZ * Lerp(0.82f, 1.18f, uSizeX), 0.052f, 0.118f);
                        rawSizeZ = Math.Clamp(baseXZ * Lerp(0.80f, 1.18f, uSizeZ), 0.050f, 0.115f);
                        rawSizeY = Math.Clamp(0.5f * (rawSizeX + rawSizeZ) * Lerp(0.66f, 0.92f, uSizeY), 0.038f, 0.094f);
                    }
                }

                float floorDepthMeters = 0.0f;
                if (isBenchFloorCrumb)
                {
                    floorDepthMeters = tracks3D != null ? tracks3D.SampleNearDepthMeters(chunkWorldX, chunkWorldZ) : 0.0f;
                    if (floorDepthMeters <= 0.012f || floorDepthMeters >= 0.26f)
                        continue;
                }
                else
                {
                    // Relaxed pit drop-off exclusion (center > 0.025 m or +-0.035 m neighbor > 0.055 m) so clods sit right up
                    // along jagged broken rims and snow bridges without ever hovering inside an open deep pit.
                    if (IsOverPitDropoff(tracks3D, chunkWorldX, chunkWorldZ))
                        continue;

                    // Enforce radial clearance outside open pit center and strictly downhill (dotDown > 0.04 m) on steep slopes.
                    float relPitX = (float)(chunkWorldX - (worldX - downX * uphillShiftMeters));
                    float relPitZ = (float)(chunkWorldZ - (worldZ - downZ * uphillShiftMeters));
                    float dotDown = (float)(chunkWorldX - worldX) * downX + (float)(chunkWorldZ - worldZ) * downZ;
                    if (isSteepSlope && dotDown <= 0.04f)
                        continue;

                    float uFwdPit = relPitX * fwdX + relPitZ * fwdZ;
                    float uRightPit = (relPitX * rightX + relPitZ * rightZ) * latSign;
                    float nx = uRightPit / halfW;
                    float ny = uFwdPit / halfL;
                    float rNorm = MathF.Sqrt(nx * nx + ny * ny);
                    if (rNorm < pitOuter * 1.02f)
                    {
                        if (rNorm < 1e-4f)
                            continue;
                        float pushScale = (pitOuter * 1.05f) / rNorm;
                        float pushedRight = uRightPit * pushScale * latSign;
                        float pushedFwd = uFwdPit * pushScale;
                        chunkWorldX = worldX - downX * uphillShiftMeters + fwdX * pushedFwd + rightX * pushedRight;
                        chunkWorldZ = worldZ - downZ * uphillShiftMeters + fwdZ * pushedFwd + rightZ * pushedRight;
                        if (isSteepSlope && ((float)(chunkWorldX - worldX) * downX + (float)(chunkWorldZ - worldZ) * downZ) <= 0.04f)
                            continue;
                        if (IsOverPitDropoff(tracks3D, chunkWorldX, chunkWorldZ))
                            continue;
                    }
                }

                // Smooth focus distance taper: full scale within 0-11 m of focus, smoothly shrink to 0 across 11-18 m (skip >=18 m)
                // so far trails stay pure white-on-white recessed snow pockets with zero distant rubble strip.
                double dFocusX = chunkWorldX - focusWorldXMeters;
                double dFocusZ = chunkWorldZ - focusWorldZMeters;
                float focusDistM = MathF.Sqrt((float)(dFocusX * dFocusX + dFocusZ * dFocusZ));
                if (focusDistM >= DistanceTaperEndMeters)
                    continue;
                float distTaper = 1.0f - SmoothStep01(DistanceTaperStartMeters, DistanceTaperEndMeters, focusDistM);
                if (distTaper <= 0.02f)
                    continue;

                float rimLiftMeters = tracks3D != null ? tracks3D.SampleNearRimMeters(chunkWorldX, chunkWorldZ) : 0.0f;

                float sizeScale = (isSteepSlope ? 1.0f : Lerp(1.0f, 0.92f, denseCleanT))
                    * MathF.Max(0.88f, weatherScale)
                    * (0.94f + 0.06f * clampedFreshness)
                    * tuneSizeScale
                    * distTaper;
                float sizeX = rawSizeX * sizeScale;
                float sizeY = rawSizeY * sizeScale;
                float sizeZ = rawSizeZ * sizeScale;
                if (sizeX < 0.012f || sizeY < 0.010f || sizeZ < 0.012f)
                    continue;

                double surfY = sampleSurfaceYMeters(chunkWorldX, chunkWorldZ);
                if (!double.IsFinite(surfY))
                    continue;

                // Embed deeply into the displaced 3D snow surface (mesh spans [-0.5, +0.5] in Y) and align to slopeNormal.
                float effectiveEmbedFrac = embedFrac;
                if (isFluffyStamp)
                    effectiveEmbedFrac = Lerp(0.56f, 0.66f, uSizeY);
                else if (isRimClod)
                    effectiveEmbedFrac = Math.Clamp(MathF.Max(embedFrac, 0.50f) + 0.04f * uSizeY, 0.48f, 0.60f);
                else if (isSteepSlope)
                    effectiveEmbedFrac = Math.Clamp(MathF.Max(embedFrac, 0.46f), 0.0f, 0.85f);

                float posY = (float)surfY - floorDepthMeters + rimLiftMeters + sizeY * (0.5f - effectiveEmbedFrac);
                Basis yawSpin = new Basis(Vector3.Up, uRotY * MathF.Tau);
                Basis tinyTilt = Basis.FromEuler(new Vector3(
                    (uRotX - 0.5f) * 0.42f,
                    0.0f,
                    (uRotZ - 0.5f) * 0.42f));
                Basis rot = slopeAlign * yawSpin * tinyTilt;
                Basis basis = rot * Basis.FromScale(new Vector3(sizeX, sizeY, sizeZ));
                Vector3 localPos = new Vector3(
                    (float)(chunkWorldX - originXMeters),
                    posY,
                    (float)(chunkWorldZ - originZMeters));

                _multiMesh.SetInstanceTransform(chunkIdx, new Transform3D(basis, localPos));
                float colorTone = Lerp(0.97f, 1.00f, uCol);
                float canopyShade = sampleCanopyShade != null
                    ? Math.Clamp(sampleCanopyShade(chunkWorldX, chunkWorldZ), 0.0f, 1.0f)
                    : 0.0f;
                float shadeT = canopyShade * 0.72f;
                _multiMesh.SetInstanceColor(
                    chunkIdx,
                    new Color(
                        colorTone * Lerp(1.0f, 0.58f, shadeT),
                        colorTone * Lerp(1.0f, 0.65f, shadeT),
                        colorTone * Lerp(1.0f, 0.76f, shadeT)));
                _shadowEmitters[chunkIdx] = new ShadowEmitter
                {
                    WorldX = chunkWorldX,
                    WorldZ = chunkWorldZ,
                    RadiusMeters = 0.5f * MathF.Max(sizeX, sizeZ),
                    ExposedHeightMeters = MathF.Max(0.025f, sizeY * (1.0f - effectiveEmbedFrac * 0.55f)),
                    GxSlope = gxSlope,
                    GzSlope = gzSlope,
                };
                chunkIdx++;
            }
        }

        _visibleChunkCount = chunkIdx;
        _shadowEmitterCount = chunkIdx;
        _multiMesh.VisibleInstanceCount = _visibleChunkCount;
        if (tracks3D != null)
            RasterizeChunkShadows(tracks3D);
    }

    private void ClearChunkShadowMapIfNeeded()
    {
        if (_shadowLastUploadedEmpty)
            return;
        ClearPreviousShadowDirtyRect();
        _shadowImage.SetData(ChunkShadowTexSize, ChunkShadowTexSize, false, Image.Format.R8, _shadowBytes);
        _shadowTexture.Update(_shadowImage);
        _shadowLastUploadedEmpty = true;
        _hasBakedShadow = true;
    }

    private void ClearPreviousShadowDirtyRect()
    {
        if (!_hasShadowDirtyRect)
            return;
        int spanX = _prevShadowMaxX - _prevShadowMinX + 1;
        if (spanX > 0)
        {
            for (int gz = _prevShadowMinZ; gz <= _prevShadowMaxZ; gz++)
                Array.Clear(_shadowBytes, gz * ChunkShadowTexSize + _prevShadowMinX, spanX);
        }
        _hasShadowDirtyRect = false;
    }

    private void RasterizeChunkShadows(SnowTracks3D tracks3D)
    {
        if (tracks3D == null || _shadowEmitterCount <= 0)
        {
            ClearChunkShadowMapIfNeeded();
            return;
        }

        double originX = tracks3D.NearOriginWorldXMeters;
        double originZ = tracks3D.NearOriginWorldZMeters;
        Vector3 dirToSun = _sunDirToLight;
        float horizLen = MathF.Sqrt(dirToSun.X * dirToSun.X + dirToSun.Z * dirToSun.Z);
        float dirX = horizLen > 1e-4f ? -dirToSun.X / horizLen : -1.0f;
        float dirZ = horizLen > 1e-4f ? -dirToSun.Z / horizLen : 0.0f;

        ClearPreviousShadowDirtyRect();

        int dirtyMinX = ChunkShadowTexSize;
        int dirtyMinZ = ChunkShadowTexSize;
        int dirtyMaxX = -1;
        int dirtyMaxZ = -1;

        for (int i = 0; i < _shadowEmitterCount; i++)
        {
            ShadowEmitter em = _shadowEmitters[i];
            float relX = (float)(em.WorldX - originX);
            float relZ = (float)(em.WorldZ - originZ);
            if (relX < -0.6f || relX > ChunkShadowSpanMeters + 0.6f
                || relZ < -0.6f || relZ > ChunkShadowSpanMeters + 0.6f)
                continue;

            float r = em.RadiusMeters;
            float h = em.ExposedHeightMeters;
            // Real 3D sun-ray intersection against local slope plane (longer shadows cast downhill, shorter uphill).
            float effectiveSunSin = MathF.Max(0.24f, dirToSun.Y - em.GxSlope * dirToSun.X - em.GzSlope * dirToSun.Z);
            float projLen = horizLen > 1e-4f
                ? Math.Clamp((h * horizLen / effectiveSunSin) * 1.65f, 0.06f, 0.48f)
                : 0.0f;

            float rBase = MathF.Max(r * 0.95f, 0.018f);
            float rOuter = MathF.Max(r * 1.18f, 0.026f);
            float sizeGain = SmoothStep01(0.008f, 0.022f, r) * 0.30f + 0.70f;

            float endX = relX + dirX * projLen;
            float endZ = relZ + dirZ * projLen;
            float minXWorld = MathF.Min(relX, endX) - rOuter * 1.04f;
            float maxXWorld = MathF.Max(relX, endX) + rOuter * 1.04f;
            float minZWorld = MathF.Min(relZ, endZ) - rOuter * 1.04f;
            float maxZWorld = MathF.Max(relZ, endZ) + rOuter * 1.04f;

            int minX = Math.Clamp((int)MathF.Floor(minXWorld * ChunkShadowInvStepMeters), 0, ChunkShadowTexSize - 1);
            int maxX = Math.Clamp((int)MathF.Ceiling(maxXWorld * ChunkShadowInvStepMeters), 0, ChunkShadowTexSize - 1);
            int minZ = Math.Clamp((int)MathF.Floor(minZWorld * ChunkShadowInvStepMeters), 0, ChunkShadowTexSize - 1);
            int maxZ = Math.Clamp((int)MathF.Ceiling(maxZWorld * ChunkShadowInvStepMeters), 0, ChunkShadowTexSize - 1);
            if (minX > maxX || minZ > maxZ)
                continue;

            if (minX < dirtyMinX) dirtyMinX = minX;
            if (minZ < dirtyMinZ) dirtyMinZ = minZ;
            if (maxX > dirtyMaxX) dirtyMaxX = maxX;
            if (maxZ > dirtyMaxZ) dirtyMaxZ = maxZ;

            for (int gz = minZ; gz <= maxZ; gz++)
            {
                float pz = (gz + 0.5f) * ChunkShadowStepMeters;
                float vz = pz - relZ;
                int row = gz * ChunkShadowTexSize;
                for (int gx = minX; gx <= maxX; gx++)
                {
                    float px = (gx + 0.5f) * ChunkShadowStepMeters;
                    float vx = px - relX;

                    float along = vx * dirX + vz * dirZ;
                    float t = projLen > 1e-4f ? Math.Clamp(along / projLen, 0.0f, 1.0f) : 0.0f;
                    float dx = vx - dirX * (projLen * t);
                    float dz = vz - dirZ * (projLen * t);
                    float d = MathF.Sqrt(dx * dx + dz * dz);

                    float rHereOuter = rOuter * Lerp(1.02f, 0.86f, t);
                    if (d >= rHereOuter)
                        continue;

                    float rHereCore = MathF.Min(rHereOuter * 0.82f, rBase * Lerp(0.95f, 0.68f, t));
                    float radial = 1.0f - SmoothStep01(rHereCore, rHereOuter, d);
                    float alongFade = Lerp(1.0f, 0.82f, t * t);
                    float shadowVal = Math.Clamp(radial * alongFade * sizeGain, 0.0f, 1.0f);
                    int bVal = (int)(shadowVal * 255.0f + 0.5f);
                    if (bVal > 255) bVal = 255;
                    int idx = row + gx;
                    if (bVal > _shadowBytes[idx])
                        _shadowBytes[idx] = (byte)bVal;
                }
            }
        }

        if (dirtyMaxX >= dirtyMinX && dirtyMaxZ >= dirtyMinZ)
        {
            _prevShadowMinX = dirtyMinX;
            _prevShadowMaxX = dirtyMaxX;
            _prevShadowMinZ = dirtyMinZ;
            _prevShadowMaxZ = dirtyMaxZ;
            _hasShadowDirtyRect = true;
        }

        _shadowImage.SetData(ChunkShadowTexSize, ChunkShadowTexSize, false, Image.Format.R8, _shadowBytes);
        _shadowTexture.Update(_shadowImage);
        _lastBakedSunDir = dirToSun;
        _lastShadowOriginXMeters = originX;
        _lastShadowOriginZMeters = originZ;
        _hasBakedShadow = true;
        _shadowLastUploadedEmpty = false;
    }

    private static bool IsOverPitDropoff(SnowTracks3D tracks3D, double worldX, double worldZ)
    {
        if (tracks3D == null)
            return false;
        if (tracks3D.SampleNearDepthMeters(worldX, worldZ) > 0.025f)
            return true;
        const double MarginMeters = 0.035;
        if (tracks3D.SampleNearDepthMeters(worldX + MarginMeters, worldZ) > 0.055f) return true;
        if (tracks3D.SampleNearDepthMeters(worldX - MarginMeters, worldZ) > 0.055f) return true;
        if (tracks3D.SampleNearDepthMeters(worldX, worldZ + MarginMeters) > 0.055f) return true;
        if (tracks3D.SampleNearDepthMeters(worldX, worldZ - MarginMeters) > 0.055f) return true;
        return false;
    }

    private static ArrayMesh BuildSnowChunkMesh()
    {
        // Compact organic coalesced snow-clump mesh (8 lat x 12 lon = 168 triangles, 100% smooth interpolated vertex normals,
        // ZERO cleavage planes or triangular polygonal wedges).
        const int LatSegments = 8;
        const int LonSegments = 12;
        int ringVertCount = (LatSegments - 1) * LonSegments;
        int baseVertCount = 2 + ringVertCount;
        int southPoleIdx = baseVertCount - 1;

        var baseVerts = new Vector3[baseVertCount];
        var smoothNormals = new Vector3[baseVertCount];

        // Five irregular overlapping coalesced snow-aggregate lobes so the base mesh reads as a rough, crumbly broken snow clump.
        (Vector3 Dir, float Amp, float Exp)[] snowLobes =
        {
            (new Vector3( 0.72f,  0.34f,  0.60f).Normalized(), 0.21f, 2.6f),
            (new Vector3(-0.68f,  0.22f,  0.70f).Normalized(), 0.19f, 2.9f),
            (new Vector3( 0.16f, -0.28f, -0.95f).Normalized(), 0.22f, 2.7f),
            (new Vector3(-0.34f, -0.78f, -0.52f).Normalized(), 0.16f, 3.1f),
            (new Vector3( 0.24f,  0.84f, -0.48f).Normalized(), 0.17f, 3.4f),
        };

        Vector3 EvalClumpPoint(float theta, float phi)
        {
            float sinT = MathF.Sin(theta);
            float cosT = MathF.Cos(theta);
            Vector3 dir = new Vector3(sinT * MathF.Cos(phi), cosT, sinT * MathF.Sin(phi));

            float r = 0.78f;
            for (int l = 0; l < snowLobes.Length; l++)
            {
                float c = 0.5f + 0.5f * dir.Dot(snowLobes[l].Dir);
                r += snowLobes[l].Amp * MathF.Pow(c, snowLobes[l].Exp);
            }

            // Craggy crumbly snow-aggregate relief without any sharp polygonal creases or flat wedge planes.
            r += 0.058f * MathF.Sin(dir.X * 3.4f + dir.Z * 2.9f + 0.6f)
               + 0.048f * MathF.Cos(dir.Y * 4.7f - dir.X * 3.8f + 1.4f)
               + 0.036f * MathF.Sin(dir.Z * 6.8f + dir.Y * 5.9f - dir.X * 5.1f + 2.2f)
               + 0.024f * MathF.Cos(dir.X * 8.4f - dir.Z * 7.6f + dir.Y * 6.2f + 0.9f);
            return dir * MathF.Max(0.40f, r);
        }

        baseVerts[0] = EvalClumpPoint(0.0f, 0.0f);
        for (int lat = 1; lat < LatSegments; lat++)
        {
            float theta = lat * (MathF.PI / LatSegments);
            for (int lon = 0; lon < LonSegments; lon++)
            {
                float phi = lon * (MathF.Tau / LonSegments);
                int idx = 1 + (lat - 1) * LonSegments + lon;
                baseVerts[idx] = EvalClumpPoint(theta, phi);
            }
        }
        baseVerts[southPoleIdx] = EvalClumpPoint(MathF.PI, 0.0f);

        // Normalize mesh to span [-0.5, +0.5] along X, Y, Z.
        Vector3 minB = baseVerts[0];
        Vector3 maxB = baseVerts[0];
        for (int v = 1; v < baseVertCount; v++)
        {
            minB = new Vector3(MathF.Min(minB.X, baseVerts[v].X), MathF.Min(minB.Y, baseVerts[v].Y), MathF.Min(minB.Z, baseVerts[v].Z));
            maxB = new Vector3(MathF.Max(maxB.X, baseVerts[v].X), MathF.Max(maxB.Y, baseVerts[v].Y), MathF.Max(maxB.Z, baseVerts[v].Z));
        }
        Vector3 center = (minB + maxB) * 0.5f;
        float invSpanX = 1.0f / MathF.Max(0.1f, maxB.X - minB.X);
        float invSpanY = 1.0f / MathF.Max(0.1f, maxB.Y - minB.Y);
        float invSpanZ = 1.0f / MathF.Max(0.1f, maxB.Z - minB.Z);
        for (int v = 0; v < baseVertCount; v++)
        {
            Vector3 p = baseVerts[v] - center;
            baseVerts[v] = new Vector3(p.X * invSpanX, p.Y * invSpanY, p.Z * invSpanZ);
        }

        int triCount = 2 * LonSegments + (LatSegments - 2) * LonSegments * 2;
        var indices = new int[triCount * 3];
        int triIdx = 0;

        void RecordTri(int ia, int ib, int ic)
        {
            Vector3 a = baseVerts[ia];
            Vector3 b = baseVerts[ib];
            Vector3 c = baseVerts[ic];
            // Godot front faces use clockwise winding when viewed from outside: (c - a) x (b - a) points outward.
            Vector3 faceNormal = (c - a).Cross(b - a);
            if (faceNormal.Dot(a + b + c) < 0.0f)
            {
                (ib, ic) = (ic, ib);
                faceNormal = -faceNormal;
            }
            smoothNormals[ia] += faceNormal;
            smoothNormals[ib] += faceNormal;
            smoothNormals[ic] += faceNormal;

            int baseI = triIdx * 3;
            indices[baseI + 0] = ia;
            indices[baseI + 1] = ib;
            indices[baseI + 2] = ic;
            triIdx++;
        }

        for (int lon = 0; lon < LonSegments; lon++)
        {
            int lonNext = (lon + 1) % LonSegments;
            RecordTri(0, 1 + lonNext, 1 + lon);

            for (int lat = 1; lat < LatSegments - 1; lat++)
            {
                int rowA = 1 + (lat - 1) * LonSegments;
                int rowB = 1 + lat * LonSegments;
                int a0 = rowA + lon;
                int a1 = rowA + lonNext;
                int b0 = rowB + lon;
                int b1 = rowB + lonNext;
                RecordTri(a0, a1, b0);
                RecordTri(a1, b1, b0);
            }

            int lastRow = 1 + (LatSegments - 2) * LonSegments;
            RecordTri(southPoleIdx, lastRow + lon, lastRow + lonNext);
        }

        var colors = new Color[baseVertCount];
        for (int v = 0; v < baseVertCount; v++)
        {
            smoothNormals[v] = smoothNormals[v].LengthSquared() > 1e-8f ? smoothNormals[v].Normalized() : Vector3.Up;
            float ct = SmoothStep01(-0.5f, 0.18f, baseVerts[v].Y);
            float vTone = Lerp(0.96f, 1.00f, ct);
            colors[v] = new Color(vTone, vTone, vTone);
        }

        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = baseVerts;
        arrays[(int)Mesh.ArrayType.Normal] = smoothNormals;
        arrays[(int)Mesh.ArrayType.Color] = colors;
        arrays[(int)Mesh.ArrayType.Index] = indices;

        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    private static uint HashStampCoords(double wx, double wz)
    {
        int qx = (int)Math.Round(wx * 50.0);
        int qz = (int)Math.Round(wz * 50.0);
        unchecked
        {
            uint h = (uint)qx * 374761393u + (uint)qz * 668265263u + 0x9E3779B9u;
            return MixHash(h);
        }
    }

    private static uint MixHash(uint h)
    {
        unchecked
        {
            h ^= h >> 15;
            h *= 0x85EBCA6Bu;
            h ^= h >> 13;
            h *= 0xC2B2AE35u;
            h ^= h >> 16;
            return h;
        }
    }

    private static float HashUnit(uint h) => (h & 0x00FFFFFFu) / 16777216.0f;

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static float SmoothStep01(float edge0, float edge1, float x)
    {
        float denom = edge1 - edge0;
        if (MathF.Abs(denom) <= 1e-6f)
            return x >= edge1 ? 1.0f : 0.0f;
        float t = Math.Clamp((x - edge0) / denom, 0.0f, 1.0f);
        return t * t * (3.0f - 2.0f * t);
    }
}
