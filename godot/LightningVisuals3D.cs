using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Renders live deterministic 3D forked cloud-to-ground lightning bolts driven by
/// <see cref="EcoLightningStrikeEvent"/> records from the Model:
/// - Razor-sharp 6-sided HDR white-blue 3D plasma core tube reaching all the way from
///   storm cloud base down through the struck tree trunk to ground impact (groundY).
/// - Smooth Fresnel-falloff additive electric-blue corona tube (zero hard polygon edges).
/// - Smooth Gaussian radial-falloff additive impact flash billboards at trunk split &amp; ground.
/// - Thin hot orange-white 3D spark streaks radiating around the trunk split point.
/// - Berger/Rakov multi-stroke return-stroke flicker and tight local OmniLight3D rim flash.
/// </summary>
public sealed partial class LightningVisuals3D : Node3D
{
    private static Shader s_coreShader;
    private static Shader s_coronaShader;
    private static Shader s_glowShader;
    private static Shader s_sparkShader;
    private static QuadMesh s_impactQuad;
    private static QuadMesh s_groundQuad;

    private sealed class ActiveBolt
    {
        public MeshInstance3D MeshInst = null!;
        public ShaderMaterial CoreMaterial = null!;
        public ShaderMaterial CoronaMaterial = null!;
        public ShaderMaterial GlowMaterial = null!;
        public ShaderMaterial SparkMaterial = null!;
        public OmniLight3D FlashLight = null!;
        public double WorldX;
        public double WorldZ;
        public float GroundY;
        public float ImpactOffsetY;
        public float ElapsedSec;
        public float DurationSec;
        public float HoldSec;
        public float PeakIntensity;
        public float DistanceAtten;
        public int SubStrokes;
        public float StrokePhaseSeed;
    }

    private readonly List<ActiveBolt> _bolts = new List<ActiveBolt>(4);
    private double _lastOriginX = double.NaN;
    private double _lastOriginZ = double.NaN;

    /// <summary>Normalized instantaneous sky/sun/ambient flash boost in [0, 1] from active bolts.</summary>
    public float CurrentFlashBoost { get; private set; }

    public int ActiveBoltCount => _bolts.Count;

    public void SpawnBolt(
        EcoLightningStrikeEvent ev,
        double groundYMeters,
        double originX,
        double originZ,
        double playerX,
        double playerZ,
        float holdSec = 0.0f)
    {
        EnsureSharedResources();

        double wx = ev.WorldXMeters.Meters().ToDisplayDouble();
        double wz = ev.WorldZMeters.Meters().ToDisplayDouble();
        float groundY = (float)groundYMeters;
        float treeH = MathF.Max(0f, (float)ev.StrikeHeightMeters.Meters().ToDisplayDouble());
        // Trunk split / canopy entry point: mid-upper trunk on tree strikes, or 0.5 m on open-ground strikes.
        float impactOffsetY = treeH > 1.5f ? Math.Clamp(treeH * 0.62f, 2.2f, 11.0f) : 0.5f;
        ulong seed = ev.StrikeId != 0UL ? ev.StrikeId : 0x51F15EEDUL;

        float cloudSpanM = 270.0f + (float)(NextUnit(ref seed) * 70.0);
        float peakKa = (float)ev.PeakCurrentKiloAmps.ToDisplayDouble();
        float intensity = Math.Clamp((float)ev.FlashIntensityFrac.ToDisplayDouble(), 0.50f, 1.0f);
        // Razor-sharp 6-sided plasma channel core radius (0.065..0.11 m trunk, thin 0.025..0.045 m forks).
        float coreRadiusM = Math.Clamp(0.065f + 0.00075f * peakKa, 0.068f, 0.110f);

        var coreMat = new ShaderMaterial { Shader = s_coreShader };
        coreMat.SetShaderParameter("u_intensity", intensity);
        coreMat.SetShaderParameter("u_alpha", 1.0f);

        var coronaMat = new ShaderMaterial { Shader = s_coronaShader };
        coronaMat.SetShaderParameter("u_intensity", intensity);
        coronaMat.SetShaderParameter("u_alpha", 1.0f);

        var sparkMat = new ShaderMaterial { Shader = s_sparkShader };
        sparkMat.SetShaderParameter("u_intensity", intensity);
        sparkMat.SetShaderParameter("u_alpha", 1.0f);

        var glowMat = new ShaderMaterial { Shader = s_glowShader };
        glowMat.SetShaderParameter("u_intensity", intensity);
        glowMat.SetShaderParameter("u_alpha", 1.0f);

        ArrayMesh boltMesh = BuildForkedBoltMesh(
            cloudSpanM, impactOffsetY, coreRadiusM, coreMat, coronaMat, sparkMat, ref seed);

        float lx = (float)(wx - originX);
        float lz = (float)(wz - originZ);

        var mi = new MeshInstance3D
        {
            Name = $"LightningBolt_{ev.StrikeId:x}",
            Mesh = boltMesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Position = new Vector3(lx, groundY, lz),
        };

        // Smooth Gaussian radial-falloff additive impact flash billboards at trunk split and ground impact.
        var impactGlow = new MeshInstance3D
        {
            Name = "ImpactGlow",
            Mesh = s_impactQuad,
            MaterialOverride = glowMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Position = new Vector3(0f, impactOffsetY, 0f),
        };
        mi.AddChild(impactGlow);

        if (treeH > 1.5f)
        {
            var groundGlow = new MeshInstance3D
            {
                Name = "GroundGlow",
                Mesh = s_groundQuad,
                MaterialOverride = glowMat,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Position = new Vector3(0f, 0.55f, 0f),
            };
            mi.AddChild(groundGlow);
        }

        AddChild(mi);

        // Tight local high-contrast electric flash centered on the struck trunk so nearby trees catch
        // crisp blue-white rim light without washing distant mountains into flat grey fog.
        var flashLight = new OmniLight3D
        {
            LightColor = new Color(0.76f, 0.89f, 1.0f),
            LightEnergy = 24.0f * intensity,
            OmniRange = 85.0f,
            OmniAttenuation = 2.0f,
            ShadowEnabled = false,
            Position = new Vector3(lx, groundY + impactOffsetY + 1.5f, lz),
        };
        AddChild(flashLight);

        double dx = wx - playerX;
        double dz = wz - playerZ;
        double distM = Math.Sqrt(dx * dx + dz * dz);
        float distAtten = (float)(1.0 / (1.0 + (distM / 550.0) * (distM / 550.0)));
        int subStrokes = 2 + (int)(NextHash(ref seed) % 3UL); // 2-4 Berger/Rakov return strokes
        float duration = 0.14f + 0.025f * subStrokes;

        _bolts.Add(new ActiveBolt
        {
            MeshInst = mi,
            CoreMaterial = coreMat,
            CoronaMaterial = coronaMat,
            GlowMaterial = glowMat,
            SparkMaterial = sparkMat,
            FlashLight = flashLight,
            WorldX = wx,
            WorldZ = wz,
            GroundY = groundY,
            ImpactOffsetY = impactOffsetY,
            ElapsedSec = 0f,
            DurationSec = duration,
            HoldSec = MathF.Max(0f, holdSec),
            PeakIntensity = intensity,
            DistanceAtten = distAtten,
            SubStrokes = subStrokes,
            StrokePhaseSeed = (float)NextUnit(ref seed),
        });
        _lastOriginX = originX;
        _lastOriginZ = originZ;
        CurrentFlashBoost = MathF.Max(CurrentFlashBoost, Math.Clamp(intensity * distAtten, 0f, 1f));
    }

    public void UpdateBolts(double deltaSec, double originX, double originZ)
    {
        if (_bolts.Count == 0)
        {
            CurrentFlashBoost = 0f;
            return;
        }

        bool originChanged = !double.IsNaN(_lastOriginX)
            && (Math.Abs(originX - _lastOriginX) > 1e-4 || Math.Abs(originZ - _lastOriginZ) > 1e-4);
        _lastOriginX = originX;
        _lastOriginZ = originZ;

        float dt = (float)Math.Max(0.0, deltaSec);
        float maxBoost = 0f;

        for (int i = _bolts.Count - 1; i >= 0; i--)
        {
            ActiveBolt b = _bolts[i];
            if (originChanged)
            {
                float lx = (float)(b.WorldX - originX);
                float lz = (float)(b.WorldZ - originZ);
                b.MeshInst.Position = new Vector3(lx, b.GroundY, lz);
                b.FlashLight.Position = new Vector3(lx, b.GroundY + b.ImpactOffsetY + 1.5f, lz);
            }

            if (b.HoldSec > 0f)
            {
                b.HoldSec = MathF.Max(0f, b.HoldSec - dt);
                b.CoreMaterial.SetShaderParameter("u_intensity", b.PeakIntensity);
                b.CoreMaterial.SetShaderParameter("u_alpha", 1.0f);
                b.CoronaMaterial.SetShaderParameter("u_intensity", b.PeakIntensity);
                b.CoronaMaterial.SetShaderParameter("u_alpha", 1.0f);
                b.GlowMaterial.SetShaderParameter("u_intensity", b.PeakIntensity);
                b.GlowMaterial.SetShaderParameter("u_alpha", 1.0f);
                b.SparkMaterial.SetShaderParameter("u_intensity", b.PeakIntensity);
                b.SparkMaterial.SetShaderParameter("u_alpha", 1.0f);
                b.FlashLight.LightEnergy = 24.0f * b.PeakIntensity;
                maxBoost = MathF.Max(maxBoost, Math.Clamp(b.PeakIntensity * b.DistanceAtten, 0f, 1f));
                continue;
            }

            b.ElapsedSec += dt;
            if (b.ElapsedSec >= b.DurationSec)
            {
                b.MeshInst.QueueFree();
                b.FlashLight.QueueFree();
                _bolts.RemoveAt(i);
                continue;
            }

            float u = b.ElapsedSec / b.DurationSec;
            float flicker = EvaluateReturnStrokeEnvelope(u, b.SubStrokes, b.StrokePhaseSeed);
            float alpha = Math.Clamp(flicker, 0f, 1f);
            float effIntensity = b.PeakIntensity * (0.25f + 0.75f * flicker);
            b.CoreMaterial.SetShaderParameter("u_intensity", effIntensity);
            b.CoreMaterial.SetShaderParameter("u_alpha", alpha);
            b.CoronaMaterial.SetShaderParameter("u_intensity", effIntensity);
            b.CoronaMaterial.SetShaderParameter("u_alpha", alpha);
            b.GlowMaterial.SetShaderParameter("u_intensity", effIntensity);
            b.GlowMaterial.SetShaderParameter("u_alpha", alpha);
            b.SparkMaterial.SetShaderParameter("u_intensity", effIntensity);
            b.SparkMaterial.SetShaderParameter("u_alpha", alpha);
            b.FlashLight.LightEnergy = 24.0f * b.PeakIntensity * flicker;
            maxBoost = MathF.Max(maxBoost, Math.Clamp(b.PeakIntensity * b.DistanceAtten * flicker, 0f, 1f));
        }

        CurrentFlashBoost = maxBoost;
    }

    public void Clear()
    {
        for (int i = 0; i < _bolts.Count; i++)
        {
            _bolts[i].MeshInst.QueueFree();
            _bolts[i].FlashLight.QueueFree();
        }
        _bolts.Clear();
        CurrentFlashBoost = 0f;
    }

    private static void EnsureSharedResources()
    {
        if (s_coreShader == null)
        {
            s_coreShader = new Shader
            {
                Code = @"
shader_type spatial;
render_mode unshaded, fog_disabled, cull_disabled;

uniform float u_intensity = 1.0;
uniform float u_alpha = 1.0;

void fragment() {
    // Pure blinding HDR white-blue lightning plasma core (zero fog/ambient washout).
    ALBEDO = vec3(8.5, 9.6, 13.0) * max(0.35, u_intensity) * u_alpha;
    ALPHA = u_alpha;
}
"
            };
        }

        if (s_coronaShader == null)
        {
            s_coronaShader = new Shader
            {
                Code = @"
shader_type spatial;
render_mode unshaded, fog_disabled, blend_add, depth_draw_never, cull_back;

uniform float u_intensity = 1.0;
uniform float u_alpha = 1.0;

void fragment() {
    // Smooth Fresnel radial falloff: brightest along tube axis, mathematically 0.0 at silhouette edge (zero hard polygon edges).
    float ndv = clamp(abs(dot(normalize(NORMAL), normalize(VIEW))), 0.0, 1.0);
    float falloff = pow(ndv, 2.5);
    vec3 col = mix(vec3(0.28, 0.56, 1.45), vec3(1.4, 1.8, 2.8), pow(ndv, 4.0));
    ALBEDO = col * falloff * u_intensity * u_alpha * 1.9;
    ALPHA = clamp(falloff * u_alpha * 0.72, 0.0, 1.0);
}
"
            };
        }

        if (s_glowShader == null)
        {
            s_glowShader = new Shader
            {
                Code = @"
shader_type spatial;
render_mode unshaded, fog_disabled, blend_add, depth_draw_never, cull_disabled;

uniform float u_intensity = 1.0;
uniform float u_alpha = 1.0;

void vertex() {
    // Spherical camera-facing billboard centered on the impact point.
    MODELVIEW_MATRIX = VIEW_MATRIX * mat4(
        vec4(MAIN_CAM_INV_VIEW_MATRIX[0].xyz, 0.0),
        vec4(MAIN_CAM_INV_VIEW_MATRIX[1].xyz, 0.0),
        vec4(MAIN_CAM_INV_VIEW_MATRIX[2].xyz, 0.0),
        MODEL_MATRIX[3]
    );
}

void fragment() {
    vec2 p = UV * 2.0 - 1.0;
    float r2 = dot(p, p);
    float r = sqrt(r2);
    float edge_fade = smoothstep(1.0, 0.58, r);
    float g_core = exp(-r2 * 15.0);
    float g_halo = exp(-r2 * 5.2) * 0.42;
    float glow = (g_core + g_halo) * edge_fade;
    vec3 col = mix(vec3(0.35, 0.65, 1.55), vec3(5.8, 6.2, 7.2), g_core);
    ALBEDO = col * glow * u_intensity * u_alpha;
    ALPHA = clamp(glow * u_alpha, 0.0, 1.0);
}
"
            };
        }

        if (s_sparkShader == null)
        {
            s_sparkShader = new Shader
            {
                Code = @"
shader_type spatial;
render_mode unshaded, fog_disabled, blend_add, depth_draw_never, cull_disabled;

uniform float u_intensity = 1.0;
uniform float u_alpha = 1.0;

void fragment() {
    // Hot orange-white splinter/arc sparks radiating from the trunk strike point.
    float tip_fade = 1.0 - clamp(UV.y, 0.0, 1.0);
    vec3 col = mix(vec3(3.4, 1.4, 0.35), vec3(7.5, 6.4, 4.8), tip_fade * tip_fade);
    ALBEDO = col * u_intensity * u_alpha * (0.35 + 0.65 * tip_fade);
    ALPHA = clamp(tip_fade * u_alpha, 0.0, 1.0);
}
"
            };
        }

        if (s_impactQuad == null)
            s_impactQuad = new QuadMesh { Size = new Vector2(4.6f, 4.6f) };
        if (s_groundQuad == null)
            s_groundQuad = new QuadMesh { Size = new Vector2(2.8f, 2.8f) };
    }

    private static float EvaluateReturnStrokeEnvelope(float u, int subStrokes, float seed)
    {
        float env = MathF.Exp(-u * 3.8f);
        if (u < 0.24f)
            return Math.Clamp(1.0f - u * 0.8f, 0.65f, 1.0f);

        float strokeFreq = subStrokes * MathF.PI * 1.85f;
        float pulse = 0.5f + 0.5f * MathF.Cos((u - 0.24f) * strokeFreq + seed * 1.4f);
        float sharpPulse = pulse * pulse;
        return Math.Clamp(env * (0.20f + 0.95f * sharpPulse), 0f, 1f);
    }

    private static ArrayMesh BuildForkedBoltMesh(
        float cloudSpanM,
        float impactOffsetY,
        float coreRadiusM,
        ShaderMaterial coreMat,
        ShaderMaterial coronaMat,
        ShaderMaterial sparkMat,
        ref ulong seed)
    {
        var coreVerts = new List<Vector3>(4096);
        var coreNorms = new List<Vector3>(4096);
        var coreUvs = new List<Vector2>(4096);
        var coreIndices = new List<int>(12288);

        var coronaVerts = new List<Vector3>(4096);
        var coronaNorms = new List<Vector3>(4096);
        var coronaUvs = new List<Vector2>(4096);
        var coronaIndices = new List<int>(12288);

        var sparkVerts = new List<Vector3>(1024);
        var sparkNorms = new List<Vector3>(1024);
        var sparkUvs = new List<Vector2>(1024);
        var sparkIndices = new List<int>(3072);

        // Main jagged plasma channel extending all the way from ground impact (y = 0) up through
        // the struck trunk (y = impactOffsetY) into the storm cloud base (y = cloudSpanM).
        // Non-uniform vertical steps keep crisp ~1.5-2.8 m jagged kinks right inside the ground camera view.
        const int mainSegs = 28;
        var mainPts = new Vector3[mainSegs + 1];
        float cloudDriftX = (float)((NextUnit(ref seed) - 0.5) * 32.0);
        float cloudDriftZ = (float)((NextUnit(ref seed) - 0.5) * 32.0);

        mainPts[0] = Vector3.Zero;
        float curX = 0f;
        float curZ = 0f;
        for (int i = 1; i <= mainSegs; i++)
        {
            float u = (float)i / mainSegs;
            float hFrac = u * u * 0.78f + u * 0.22f;
            float y = cloudSpanM * hFrac;

            // Keep lower trunk segment (y <= impactOffsetY) tightly tracking the tree trunk with crisp 0.25-0.75 m kinks,
            // then open to clean 1.0-3.2 m stepped-leader zigzags aloft (never huge folded kinks).
            float kinkAmp = y <= impactOffsetY + 2.0f
                ? 0.45f
                : Mathf.Lerp(1.15f, 3.10f, u);
            float jx = (float)((NextUnit(ref seed) - 0.5) * 2.0) * kinkAmp;
            float jz = (float)((NextUnit(ref seed) - 0.5) * 2.0) * kinkAmp;
            curX = curX * 0.58f + jx;
            curZ = curZ * 0.58f + jz;

            // Gently pin near (0, impactOffsetY, 0) so the bolt visibly enters the struck trunk cleanly.
            float aboveImpact = MathF.Max(0f, y - impactOffsetY);
            float driftT = aboveImpact / MathF.Max(1.0f, cloudSpanM - impactOffsetY);
            float pinAtten = y < impactOffsetY ? (y / MathF.Max(0.5f, impactOffsetY)) * 0.35f : 1.0f;
            mainPts[i] = new Vector3(
                cloudDriftX * driftT + curX * pinAtten,
                y,
                cloudDriftZ * driftT + curZ * pinAtten);
        }

        // 6-sided continuous 3D plasma core + smooth Fresnel corona tube along main return-stroke channel.
        AppendTubePolyline(mainPts, coreRadiusM * 0.90f, coreRadiusM * 1.25f, 6, coreVerts, coreNorms, coreUvs, coreIndices);
        AppendTubePolyline(mainPts, coreRadiusM * 3.10f, coreRadiusM * 3.90f, 6, coronaVerts, coronaNorms, coronaUvs, coronaIndices);

        // 5 sharp downward-forking secondary leader branches (2 low-altitude forks visible inside the 10-42 m
        // ground-level camera frame, 3 higher aloft) + crisp needle-thin tertiary sub-forks.
        const int branchCount = 5;
        for (int b = 0; b < branchCount; b++)
        {
            int anchorIdx = b < 2
                ? 4 + b * 3 + (int)(NextHash(ref seed) % 2UL)
                : 11 + (int)(NextHash(ref seed) % (ulong)(mainSegs - 14));
            anchorIdx = Math.Clamp(anchorIdx, 3, mainSegs - 3);

            Vector3 start = mainPts[anchorIdx];
            float ang = (b * 1.32f) + (float)(NextUnit(ref seed) * 0.85);
            bool lowFork = b < 2;
            float horizSpan = lowFork
                ? 5.5f + (float)(NextUnit(ref seed) * 7.5)
                : 14.0f + (float)(NextUnit(ref seed) * 22.0);
            float dropY = MathF.Min(start.Y * 0.62f, lowFork
                ? 6.0f + (float)(NextUnit(ref seed) * 9.0)
                : 24.0f + (float)(NextUnit(ref seed) * 55.0));

            const int bSegs = 6;
            var bPts = new Vector3[bSegs + 1];
            bPts[0] = start;
            float bKink = lowFork ? 0.65f : 1.85f;
            for (int k = 1; k <= bSegs; k++)
            {
                float bt = (float)k / bSegs;
                float jx = (float)((NextUnit(ref seed) - 0.5) * 2.0) * bKink;
                float jz = (float)((NextUnit(ref seed) - 0.5) * 2.0) * bKink;
                bPts[k] = new Vector3(
                    start.X + MathF.Cos(ang) * horizSpan * bt + jx,
                    MathF.Max(1.2f, start.Y - dropY * bt),
                    start.Z + MathF.Sin(ang) * horizSpan * bt + jz);
            }

            float forkStartR = Math.Clamp(coreRadiusM * 0.44f, 0.028f, 0.046f);
            float forkEndR = 0.008f;
            AppendTubePolyline(bPts, forkStartR, forkEndR, 6, coreVerts, coreNorms, coreUvs, coreIndices);
            AppendTubePolyline(bPts, forkStartR * 3.1f, forkEndR * 2.8f, 6, coronaVerts, coronaNorms, coronaUvs, coronaIndices);

            if (b < 3)
            {
                Vector3 subStart = bPts[3];
                float subAng = ang + (b % 2 == 0 ? 0.72f : -0.72f);
                var subPts = new Vector3[4];
                subPts[0] = subStart;
                for (int k = 1; k <= 3; k++)
                {
                    float st = k / 3.0f;
                    subPts[k] = new Vector3(
                        subStart.X + MathF.Cos(subAng) * (horizSpan * 0.48f) * st + (float)((NextUnit(ref seed) - 0.5) * 0.8),
                        MathF.Max(1.0f, subStart.Y - dropY * 0.42f * st),
                        subStart.Z + MathF.Sin(subAng) * (horizSpan * 0.48f) * st + (float)((NextUnit(ref seed) - 0.5) * 0.8));
                }
                AppendTubePolyline(subPts, forkStartR * 0.58f, 0.006f, 6, coreVerts, coreNorms, coreUvs, coreIndices);
                AppendTubePolyline(subPts, forkStartR * 1.85f, 0.018f, 6, coronaVerts, coronaNorms, coronaUvs, coronaIndices);
            }
        }

        // Thin bright orange-white spark streaks radiating 1.5..4.0 m around the trunk split point.
        Vector3 impactCenter = new Vector3(0f, impactOffsetY, 0f);
        AppendImpactSparks(impactCenter, 12, 1.5f, 4.0f, sparkVerts, sparkNorms, sparkUvs, sparkIndices, ref seed);
        if (impactOffsetY > 1.8f)
            AppendImpactSparks(new Vector3(0f, 0.55f, 0f), 6, 1.0f, 2.4f, sparkVerts, sparkNorms, sparkUvs, sparkIndices, ref seed);

        var mesh = new ArrayMesh();
        AddSurface(mesh, coreVerts, coreNorms, coreUvs, coreIndices, coreMat);
        AddSurface(mesh, coronaVerts, coronaNorms, coronaUvs, coronaIndices, coronaMat);
        AddSurface(mesh, sparkVerts, sparkNorms, sparkUvs, sparkIndices, sparkMat);
        return mesh;
    }

    private static void AppendImpactSparks(
        Vector3 origin,
        int count,
        float minLenM,
        float maxLenM,
        List<Vector3> verts,
        List<Vector3> norms,
        List<Vector2> uvs,
        List<int> indices,
        ref ulong seed)
    {
        for (int s = 0; s < count; s++)
        {
            float az = (s / (float)count) * MathF.Tau + (float)(NextUnit(ref seed) * 0.45);
            float elev = -0.35f + (float)(NextUnit(ref seed) * 1.05);
            float len = minLenM + (float)(NextUnit(ref seed) * (maxLenM - minLenM));
            Vector3 d = new Vector3(
                MathF.Cos(az) * MathF.Cos(elev),
                MathF.Sin(elev),
                MathF.Sin(az) * MathF.Cos(elev)).Normalized();
            Vector3 mid = origin + d * (len * 0.52f) + new Vector3(
                (float)((NextUnit(ref seed) - 0.5) * 0.35),
                (float)((NextUnit(ref seed) - 0.5) * 0.25) - 0.12f,
                (float)((NextUnit(ref seed) - 0.5) * 0.35));
            Vector3 end = origin + d * len + new Vector3(0f, -0.32f, 0f);
            AppendTubePolyline(new[] { origin, mid, end }, 0.019f, 0.003f, 5, verts, norms, uvs, indices);
        }
    }

    /// <summary>
    /// Builds a smooth, continuous N-sided 3D tube along a polyline using parallel-transport
    /// ring frames so every bend stays cleanly cylindrical with outward normals for Fresnel shading.
    /// </summary>
    private static void AppendTubePolyline(
        Vector3[] pts,
        float startRadiusM,
        float endRadiusM,
        int sides,
        List<Vector3> verts,
        List<Vector3> norms,
        List<Vector2> uvs,
        List<int> indices)
    {
        if (pts.Length < 2 || sides < 3)
            return;

        Vector3 prevTangent = (pts[1] - pts[0]);
        if (prevTangent.LengthSquared() < 1e-6f)
            prevTangent = Vector3.Up;
        else
            prevTangent = prevTangent.Normalized();

        Vector3 refVec = MathF.Abs(prevTangent.Y) < 0.90f ? Vector3.Up : Vector3.Right;
        Vector3 frameU = prevTangent.Cross(refVec).Normalized();
        Vector3 frameV = prevTangent.Cross(frameU).Normalized();

        int ringStride = sides + 1;
        int baseVert = verts.Count;

        for (int i = 0; i < pts.Length; i++)
        {
            Vector3 tangent;
            if (i == 0)
                tangent = pts[1] - pts[0];
            else if (i == pts.Length - 1)
                tangent = pts[i] - pts[i - 1];
            else
                tangent = (pts[i + 1] - pts[i - 1]);

            if (tangent.LengthSquared() < 1e-6f)
                tangent = prevTangent;
            else
                tangent = tangent.Normalized();

            // Parallel-transport previous ring frame onto new tangent (avoids 180-degree twist flips).
            Vector3 projU = frameU - tangent * frameU.Dot(tangent);
            if (projU.LengthSquared() < 1e-5f)
            {
                Vector3 alt = MathF.Abs(tangent.Y) < 0.90f ? Vector3.Up : Vector3.Right;
                projU = tangent.Cross(alt);
            }
            frameU = projU.Normalized();
            frameV = tangent.Cross(frameU).Normalized();
            prevTangent = tangent;

            float t = (float)i / (pts.Length - 1);
            float r = Mathf.Lerp(startRadiusM, endRadiusM, t);
            Vector3 c = pts[i];

            for (int s = 0; s <= sides; s++)
            {
                float ang = (s / (float)sides) * MathF.Tau;
                Vector3 n = (frameU * MathF.Cos(ang) + frameV * MathF.Sin(ang)).Normalized();
                verts.Add(c + n * r);
                norms.Add(n);
                uvs.Add(new Vector2(s / (float)sides, t));
            }
        }

        for (int i = 0; i < pts.Length - 1; i++)
        {
            int r0 = baseVert + i * ringStride;
            int r1 = baseVert + (i + 1) * ringStride;
            for (int s = 0; s < sides; s++)
            {
                int a = r0 + s;
                int b = r0 + s + 1;
                int c = r1 + s;
                int d = r1 + s + 1;
                indices.Add(a);
                indices.Add(c);
                indices.Add(b);
                indices.Add(b);
                indices.Add(c);
                indices.Add(d);
            }
        }
    }

    private static void AddSurface(
        ArrayMesh mesh,
        List<Vector3> verts,
        List<Vector3> norms,
        List<Vector2> uvs,
        List<int> indices,
        Material mat)
    {
        if (indices.Count < 3)
            return;
        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = norms.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
        int surfIdx = mesh.GetSurfaceCount();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        mesh.SurfaceSetMaterial(surfIdx, mat);
    }

    private static ulong NextHash(ref ulong state)
    {
        state += 0x9E3779B97F4A7C15UL;
        ulong z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    private static double NextUnit(ref ulong state)
        => (NextHash(ref state) >> 11) * (1.0 / (1UL << 53));
}
