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
    private static QuadMesh s_groundQuad;

    private sealed class ActiveBolt
    {
        public MeshInstance3D MeshInst = null!;
        public ShaderMaterial CoreMaterial = null!;
        public ShaderMaterial CoronaMaterial = null!;
        public ShaderMaterial GlowMaterial = null!;
        public ShaderMaterial SparkMaterial = null!;
        public OmniLight3D FlashLight = null!;
        public OmniLight3D UpperFlashLight = null!;
        public double WorldX;
        public double WorldZ;
        public float GroundY;
        public float CloudSpanM;
        public float LclEntryAglM;
        public float ImpactOffsetY;
        public float LowLightHeightY;
        public float UpperLightHeightY;
        public float ElapsedSec;
        public float DurationSec;
        public float HoldSec;
        public float PeakIntensity;
        public float CurrentIntensity;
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
        float holdSec = 0.0f,
        float lclCloudBaseAglMeters = 0.0f)
    {
        EnsureSharedResources();

        double wx = ev.WorldXMeters.Meters().ToDisplayDouble();
        double wz = ev.WorldZMeters.Meters().ToDisplayDouble();
        float groundY = (float)groundYMeters;
        float treeH = MathF.Max(0f, (float)ev.StrikeHeightMeters.Meters().ToDisplayDouble());
        // Trunk split / canopy entry point: mid-upper trunk on tree strikes, or 0.5 m on open-ground strikes.
        float impactOffsetY = treeH > 1.5f ? Math.Clamp(treeH * 0.62f, 2.2f, 11.0f) : 0.5f;
        ulong seed = ev.StrikeId != 0UL ? ev.StrikeId : 0x51F15EEDUL;

        double dx = wx - playerX;
        double dz = wz - playerZ;
        double distM = Math.Sqrt(dx * dx + dz * dz);
        float distF = (float)distM;
        // Anchor bolt top deep into the live Espy LCL thunderhead interior (lcl + 680 m, scaling smoothly with
        // valley distance so even 1.15 km bolts at 16+ deg pitch NEVER stop abruptly below the upper cloud deck!).
        float effLclAgl = lclCloudBaseAglMeters > 250.0f ? lclCloudBaseAglMeters : 750.0f;
        float cloudSpanM = MathF.Max(effLclAgl + 680.0f, 680.0f + distF * 0.72f) + (float)(NextUnit(ref seed) * 90.0);
        float peakKa = (float)ev.PeakCurrentKiloAmps.ToDisplayDouble();
        float intensity = Math.Clamp((float)ev.FlashIntensityFrac.ToDisplayDouble(), 0.50f, 1.0f);
        // Angular-size minimum core radius guarantees 30,000 K bolts & forks never sub-pixel alias into
        // disconnected specks across 0.5-1.4 mi mountain valleys while close bolts stay razor-sharp.
        float distCoreScale = 1.0f + Math.Clamp(distF / 380.0f, 0.0f, 3.4f);
        float baseCloseR = Math.Clamp(0.105f + 0.00095f * peakKa, 0.110f, 0.168f);
        float minAngularCoreR = MathF.Max(0.11f, distF * 0.0022f);
        float coreRadiusM = MathF.Max(baseCloseR, minAngularCoreR);

        // Unit horizontal vector from strike toward observer so wet-bark tree flashover travels visibly down the
        // outer bark/crown exterior rather than hiding buried inside dense center pine needles.
        bool hitTree = ev.HitTreeStableId != 0UL && treeH > 1.5f;
        float toCamX = distF > 0.5f ? (float)(-dx / distM) : 0f;
        float toCamZ = distF > 0.5f ? (float)(-dz / distM) : 1f;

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
            cloudSpanM, treeH, hitTree, toCamX, toCamZ, coreRadiusM, distCoreScale, distF, coreMat, coronaMat, sparkMat, ref seed);

        float lx = (float)(wx - originX);
        float lz = (float)(wz - originZ);

        var mi = new MeshInstance3D
        {
            Name = $"LightningBolt_{ev.StrikeId:x}",
            Mesh = boltMesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Position = new Vector3(lx, groundY, lz),
        };

        // Crisp Gaussian ground/base impact flash strictly at ground/trunk base (scales angularly for distant ridge strikes).
        float groundGlowScale = 1.0f + Math.Clamp(distF / 75.0f, 0.0f, 18.0f);
        float baseBarkShift = hitTree ? 0.40f : 0.0f;
        var groundGlow = new MeshInstance3D
        {
            Name = "GroundGlow",
            Mesh = s_groundQuad,
            MaterialOverride = glowMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Position = new Vector3(toCamX * baseBarkShift, 0.55f * MathF.Min(groundGlowScale, 4.5f), toCamZ * baseBarkShift),
            Scale = new Vector3(groundGlowScale, groundGlowScale, groundGlowScale),
        };
        mi.AddChild(groundGlow);

        // Volumetric 3D cumulonimbus thunderheads handle upper in-cloud lightning glow directly via u_lightning_flashes
        // (zero flat additive billboard blowout over dark storm cloud folds).
        AddChild(mi);

        // Dual-height electric blue-white (#C8E2FF) OmniLight3D rig illuminating nearby trunks, ground, and upper canopy
        // (and scaling range smoothly across valleys for distant ridge flash bounce).
        float lowLightHeightY = Math.Clamp(impactOffsetY * 0.72f, 4.2f, 6.2f) + Math.Clamp(distF * 0.015f, 0f, 24.0f);
        float lightRangeBoost = Math.Clamp(distF * 0.45f, 0.0f, 700.0f);
        var flashLight = new OmniLight3D
        {
            LightColor = new Color(0.784f, 0.886f, 1.0f),
            LightEnergy = 104.0f * intensity,
            OmniRange = 165.0f + lightRangeBoost,
            OmniAttenuation = 1.45f,
            ShadowEnabled = false,
            Position = new Vector3(lx, groundY + lowLightHeightY, lz),
        };
        AddChild(flashLight);

        float upperLightHeightY = 26.0f + Math.Clamp(distF * 0.08f, 0f, 120.0f);
        var upperFlashLight = new OmniLight3D
        {
            LightColor = new Color(0.76f, 0.87f, 1.0f),
            LightEnergy = 78.0f * intensity,
            OmniRange = 190.0f + lightRangeBoost,
            OmniAttenuation = 1.35f,
            ShadowEnabled = false,
            Position = new Vector3(lx, groundY + upperLightHeightY, lz),
        };
        AddChild(upperFlashLight);

        float distAtten = (float)(1.0 / (1.0 + (distM / 780.0) * (distM / 780.0)));
        int subStrokes = 2 + (int)(NextHash(ref seed) % 3UL); // 2-4 Berger/Rakov return strokes
        float duration = 0.16f + 0.025f * subStrokes;

        _bolts.Add(new ActiveBolt
        {
            MeshInst = mi,
            CoreMaterial = coreMat,
            CoronaMaterial = coronaMat,
            GlowMaterial = glowMat,
            SparkMaterial = sparkMat,
            FlashLight = flashLight,
            UpperFlashLight = upperFlashLight,
            WorldX = wx,
            WorldZ = wz,
            GroundY = groundY,
            CloudSpanM = cloudSpanM,
            LclEntryAglM = effLclAgl + 120.0f,
            ImpactOffsetY = impactOffsetY,
            LowLightHeightY = lowLightHeightY,
            UpperLightHeightY = upperLightHeightY,
            ElapsedSec = 0f,
            DurationSec = duration,
            HoldSec = MathF.Max(0f, holdSec),
            PeakIntensity = intensity,
            CurrentIntensity = intensity,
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
                b.FlashLight.Position = new Vector3(lx, b.GroundY + b.LowLightHeightY, lz);
                b.UpperFlashLight.Position = new Vector3(lx, b.GroundY + b.UpperLightHeightY, lz);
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
                b.FlashLight.LightEnergy = 104.0f * b.PeakIntensity;
                b.UpperFlashLight.LightEnergy = 78.0f * b.PeakIntensity;
                b.CurrentIntensity = b.PeakIntensity;
                maxBoost = MathF.Max(maxBoost, Math.Clamp(b.PeakIntensity * b.DistanceAtten, 0f, 1f));
                continue;
            }

            b.ElapsedSec += dt;
            if (b.ElapsedSec >= b.DurationSec)
            {
                b.MeshInst.QueueFree();
                b.FlashLight.QueueFree();
                b.UpperFlashLight.QueueFree();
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
            b.FlashLight.LightEnergy = 104.0f * b.PeakIntensity * flicker;
            b.UpperFlashLight.LightEnergy = 78.0f * b.PeakIntensity * flicker;
            b.CurrentIntensity = effIntensity * alpha;
            maxBoost = MathF.Max(maxBoost, Math.Clamp(b.PeakIntensity * b.DistanceAtten * flicker, 0f, 1f));
        }

        CurrentFlashBoost = maxBoost;
    }

    /// <summary>
    /// Fills up to <paramref name="destination"/>.Length active flash points as
    /// <c>(worldX, cloudBaseAslMeters, worldZ, intensity)</c> for volumetric in-cloud illumination.
    /// </summary>
    public int FillActiveCloudFlashes(Span<Vector4> destination, float valleyDatumAslMeters)
    {
        int count = Math.Min(_bolts.Count, destination.Length);
        for (int i = 0; i < count; i++)
        {
            ActiveBolt b = _bolts[i];
            // Position flash bloom right at the bolt's cloud-base entry (LCL + 120 m) inside the dark thunderhead!
            float cloudAslY = valleyDatumAslMeters + b.GroundY + b.LclEntryAglM;
            destination[i] = new Vector4((float)b.WorldX, cloudAslY, (float)b.WorldZ, Math.Clamp(b.CurrentIntensity, 0f, 1.25f));
        }
        return count;
    }

    public void Clear()
    {
        for (int i = 0; i < _bolts.Count; i++)
        {
            _bolts[i].MeshInst.QueueFree();
            _bolts[i].FlashLight.QueueFree();
            _bolts[i].UpperFlashLight.QueueFree();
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
    // Pure blinding HDR 30,000 K white-blue lightning plasma core (fog_disabled: pierces rain & valley haze for miles).
    ALBEDO = vec3(11.0, 12.4, 16.5) * max(0.45, u_intensity) * u_alpha;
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
    float edge_fade = smoothstep(1.0, 0.50, r);
    float g_core = exp(-r2 * 18.0);
    float g_halo = exp(-r2 * 6.5) * 0.34;
    float glow = (g_core + g_halo) * edge_fade;
    vec3 col = mix(vec3(0.45, 0.72, 1.65), vec3(6.8, 7.2, 8.4), g_core);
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
    // Hot explosive orange-white splinter/arc sparks radiating from the strike point.
    float tip_fade = 1.0 - clamp(UV.y, 0.0, 1.0);
    vec3 col = mix(vec3(4.5, 1.85, 0.40), vec3(9.5, 8.2, 6.0), tip_fade * tip_fade);
    ALBEDO = col * u_intensity * u_alpha * (0.42 + 0.58 * tip_fade);
    ALPHA = clamp(tip_fade * u_alpha, 0.0, 1.0);
}
"
            };
        }

        if (s_groundQuad == null)
            s_groundQuad = new QuadMesh { Size = new Vector2(3.2f, 3.2f) };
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
        float treeHeightM,
        bool hitTree,
        float toCamX,
        float toCamZ,
        float coreRadiusM,
        float distCoreScale,
        float distToCamM,
        ShaderMaterial coreMat,
        ShaderMaterial coronaMat,
        ShaderMaterial sparkMat,
        ref ulong seed)
    {
        var coreVerts = new List<Vector3>(8192);
        var coreNorms = new List<Vector3>(8192);
        var coreUvs = new List<Vector2>(8192);
        var coreIndices = new List<int>(24576);

        var coronaVerts = new List<Vector3>(8192);
        var coronaNorms = new List<Vector3>(8192);
        var coronaUvs = new List<Vector2>(8192);
        var coronaIndices = new List<int>(24576);

        var sparkVerts = new List<Vector3>(1536);
        var sparkNorms = new List<Vector3>(1536);
        var sparkUvs = new List<Vector2>(1536);
        var sparkIndices = new List<int>(4608);

        // Main return-stroke channel built by 7-octave recursive midpoint-displacement fractal subdivision
        // (128 short segments, crisp multi-scale stepped-leader tortuosity all the way down to ground,
        // pinned strictly over the final 4% into ground/trunk base).
        float valleySpread = 1.0f + Math.Clamp(distToCamM / 800.0f, 0.0f, 1.8f);
        float cloudDriftX = (float)((NextUnit(ref seed) - 0.5) * 48.0) * valleySpread;
        float cloudDriftZ = (float)((NextUnit(ref seed) - 0.5) * 48.0) * valleySpread;
        Vector3 groundAnchor = hitTree ? new Vector3(toCamX * 0.35f, 0f, toCamZ * 0.35f) : Vector3.Zero;
        Vector3 cloudAnchor = new Vector3(cloudDriftX, cloudSpanM, cloudDriftZ);
        Vector3[] mainPts = BuildFractalBoltPolyline(
            start: groundAnchor,
            end: cloudAnchor,
            octaves: 7,
            initialHorizDispM: 32.0f * valleySpread,
            decay: 0.63f,
            pinBottomFrac: 0.04f,
            ref seed);

        // On tree strikes, guide the lower plasma channel visibly down the wet exterior bark/crown profile
        // (real bark flashover rather than hiding buried inside center conifer needles) while keeping crisp fractal bends.
        if (hitTree && treeHeightM > 1.5f)
        {
            float crownTopY = treeHeightM * 1.15f;
            float sideX = -toCamZ;
            float sideZ = toCamX;
            for (int i = 1; i < mainPts.Length; i++)
            {
                float y = mainPts[i].Y;
                if (y > crownTopY * 1.35f)
                    continue;
                // Smooth envelope peaking across the dense mid-crown (0.20..0.85 * treeH) and blending cleanly at base & apex.
                float uTree = Math.Clamp(y / MathF.Max(treeHeightM, 4.0f), 0.0f, 1.35f);
                float crownEnv = MathF.Sin(Math.Clamp(uTree / 1.35f, 0.0f, 1.0f) * MathF.PI);
                // Conifer crown is widest near lower-mid trunk (~1.6..2.2 m radius on a 20 m spruce) and narrows toward leader tip.
                float crownRadiusM = Math.Clamp(treeHeightM * 0.115f * (1.0f - 0.55f * Math.Clamp(uTree, 0f, 1f)), 0.55f, 2.35f);
                float barkPush = (0.45f + crownRadiusM) * crownEnv;
                // Preserve sharp side-to-side fractal kinks along the wet bark!
                float lateralWiggle = ((i & 1) == 0 ? 1.0f : -1.0f) * 0.32f * crownEnv;
                Vector3 p = mainPts[i];
                // Compress backward drift behind the trunk so the channel stays in front of the conifer needles.
                float depthBehind = p.X * toCamX + p.Z * toCamZ;
                float pullForward = depthBehind < barkPush ? (barkPush - depthBehind) : 0.0f;
                mainPts[i] = new Vector3(
                    p.X + toCamX * pullForward + sideX * lateralWiggle,
                    y,
                    p.Z + toCamZ * pullForward + sideZ * lateralWiggle);
            }
        }

        // 6-sided continuous 3D plasma core + smooth Fresnel corona tube along main return-stroke channel.
        AppendTubePolyline(mainPts, coreRadiusM * 1.12f, coreRadiusM * 1.45f, 6, coreVerts, coreNorms, coreUvs, coreIndices);
        AppendTubePolyline(mainPts, coreRadiusM * 3.30f, coreRadiusM * 4.30f, 6, coronaVerts, coronaNorms, coronaUvs, coronaIndices);

        // 7 natural downward-splitting leader forks (4 low/mid-altitude forks right inside ground camera view
        // + 3 upper cloud-base forks) with clear visual hierarchy (~0.56x main trunk at root) and distance-scaled
        // angular minimum tip radius so close tips taper to 0.015 m while distant ridge forks stay continuous tubes.
        const int branchCount = 7;
        for (int b = 0; b < branchCount; b++)
        {
            bool lowFork = b < 4;
            int anchorIdx = lowFork
                ? 4 + b * 5 + (int)(NextHash(ref seed) % 3UL)
                : 26 + (b - 4) * 18 + (int)(NextHash(ref seed) % 8UL);
            anchorIdx = Math.Clamp(anchorIdx, 3, mainPts.Length - 8);

            Vector3 start = mainPts[anchorIdx];
            float ang = (b * 1.62f) + (float)(NextUnit(ref seed) * 0.72);
            float horizSpan = (lowFork
                ? 10.0f + (float)(NextUnit(ref seed) * 15.0)
                : 26.0f + (float)(NextUnit(ref seed) * 38.0)) * valleySpread;
            float dropY = MathF.Min(start.Y * 0.72f, (lowFork
                ? 11.0f + (float)(NextUnit(ref seed) * 18.0)
                : 42.0f + (float)(NextUnit(ref seed) * 78.0)) * valleySpread);
            Vector3 forkEnd = new Vector3(
                start.X + MathF.Cos(ang) * horizSpan,
                MathF.Max(1.4f, start.Y - dropY),
                start.Z + MathF.Sin(ang) * horizSpan);

            Vector3[] bPts = BuildFractalBoltPolyline(
                start: start,
                end: forkEnd,
                octaves: 4,
                initialHorizDispM: (lowFork ? 4.0f : 9.0f) * valleySpread,
                decay: 0.60f,
                pinBottomFrac: 0.0f,
                ref seed);

            float forkStartR = MathF.Max(coreRadiusM * 0.56f, distToCamM * 0.00145f);
            float forkEndR = MathF.Max(0.015f, distToCamM * 0.00058f);
            AppendTubePolyline(bPts, forkStartR, forkEndR, 6, coreVerts, coreNorms, coreUvs, coreIndices);
            AppendTubePolyline(bPts, forkStartR * 3.0f, forkEndR * 2.5f, 6, coronaVerts, coronaNorms, coronaUvs, coronaIndices);

            if (b < 5)
            {
                Vector3 subStart = bPts[bPts.Length / 2];
                float subAng = ang + (b % 2 == 0 ? 0.72f : -0.72f);
                Vector3 subEnd = new Vector3(
                    subStart.X + MathF.Cos(subAng) * (horizSpan * 0.52f),
                    MathF.Max(1.0f, subStart.Y - dropY * 0.46f),
                    subStart.Z + MathF.Sin(subAng) * (horizSpan * 0.52f));
                Vector3[] subPts = BuildFractalBoltPolyline(
                    start: subStart,
                    end: subEnd,
                    octaves: 3,
                    initialHorizDispM: (lowFork ? 2.2f : 4.8f) * valleySpread,
                    decay: 0.60f,
                    pinBottomFrac: 0.0f,
                    ref seed);

                float subStartR = MathF.Max(forkStartR * 0.64f, distToCamM * 0.00105f);
                float subEndR = MathF.Max(0.012f, distToCamM * 0.00045f);
                AppendTubePolyline(subPts, subStartR, subEndR, 6, coreVerts, coreNorms, coreUvs, coreIndices);
                AppendTubePolyline(subPts, subStartR * 2.6f, subEndR * 2.2f, 6, coronaVerts, coronaNorms, coronaUvs, coronaIndices);
            }
        }

        // Bright explosive orange-white spark streaks strictly anchored at ground/stump impact (y = 0.25..1.10 m;
        // zero floating mid-air spark starbursts).
        Vector3 sparkOrigin = new Vector3(groundAnchor.X, 0.50f, groundAnchor.Z);
        AppendImpactSparks(sparkOrigin, 18, 1.5f, 4.6f, distCoreScale, sparkVerts, sparkNorms, sparkUvs, sparkIndices, ref seed);

        var mesh = new ArrayMesh();
        AddSurface(mesh, coreVerts, coreNorms, coreUvs, coreIndices, coreMat);
        AddSurface(mesh, coronaVerts, coronaNorms, coronaUvs, coronaIndices, coronaMat);
        AddSurface(mesh, sparkVerts, sparkNorms, sparkUvs, sparkIndices, sparkMat);
        return mesh;
    }

    /// <summary>
    /// Generates an organic fractal lightning polyline via recursive midpoint displacement
    /// (2^octaves segments, decreasing horizontal offset per octave) preserving sharp fractal
    /// bends all the way down to ground with bottom-pinning strictly over the final <paramref name="pinBottomFrac"/>.
    /// </summary>
    private static Vector3[] BuildFractalBoltPolyline(
        Vector3 start,
        Vector3 end,
        int octaves,
        float initialHorizDispM,
        float decay,
        float pinBottomFrac,
        ref ulong seed)
    {
        int segCount = 1 << octaves;
        var pts = new Vector3[segCount + 1];
        pts[0] = start;
        pts[segCount] = end;

        float disp = initialHorizDispM;
        for (int level = 0; level < octaves; level++)
        {
            int step = segCount >> level;
            int half = step >> 1;
            for (int i = 0; i < segCount; i += step)
            {
                Vector3 a = pts[i];
                Vector3 b = pts[i + step];
                Vector3 mid = (a + b) * 0.5f;

                // Sharp natural multi-scale stepped-leader displacement (zero mechanical sawtooth, crisp bends near ground).
                float gx = (float)((NextUnit(ref seed) * 2.0 - 1.0) * 0.65 + (NextUnit(ref seed) * 2.0 - 1.0) * 0.35);
                float gz = (float)((NextUnit(ref seed) * 2.0 - 1.0) * 0.65 + (NextUnit(ref seed) * 2.0 - 1.0) * 0.35);
                float segH = MathF.Abs(b.Y - a.Y);
                float gy = (float)((NextUnit(ref seed) - 0.5) * 0.24) * MathF.Min(disp, segH * 0.35f);

                // Pin strictly over the final 4% at ground contact (t < 0.04) so lower-40% trunk keeps crisp fractal bends!
                float pinScale = 1.0f;
                if (pinBottomFrac > 1e-4f)
                {
                    float fracFromBottom = (float)(i + half) / segCount;
                    if (fracFromBottom < pinBottomFrac)
                        pinScale = fracFromBottom / pinBottomFrac;
                }

                pts[i + half] = new Vector3(
                    mid.X + gx * disp * pinScale,
                    MathF.Max(0.12f, mid.Y + gy),
                    mid.Z + gz * disp * pinScale);
            }
            disp *= decay;
        }
        return pts;
    }

    private static void AppendImpactSparks(
        Vector3 origin,
        int count,
        float minLenM,
        float maxLenM,
        float distCoreScale,
        List<Vector3> verts,
        List<Vector3> norms,
        List<Vector2> uvs,
        List<int> indices,
        ref ulong seed)
    {
        float rStart = 0.036f * distCoreScale;
        float rEnd = 0.009f * distCoreScale;
        for (int s = 0; s < count; s++)
        {
            float az = (s / (float)count) * MathF.Tau + (float)(NextUnit(ref seed) * 0.45);
            // Ground/stump ejection arcs strictly upward/outward (0.08..0.72 rad) so sparks burst from ground, never hover.
            float elev = 0.08f + (float)(NextUnit(ref seed) * 0.64);
            float len = minLenM + (float)(NextUnit(ref seed) * (maxLenM - minLenM));
            Vector3 startPt = origin + new Vector3(
                (float)((NextUnit(ref seed) - 0.5) * 0.45),
                (float)((NextUnit(ref seed) - 0.3) * 0.45),
                (float)((NextUnit(ref seed) - 0.5) * 0.45));
            startPt.Y = Math.Clamp(startPt.Y, 0.20f, 1.15f);
            Vector3 d = new Vector3(
                MathF.Cos(az) * MathF.Cos(elev),
                MathF.Sin(elev),
                MathF.Sin(az) * MathF.Cos(elev)).Normalized();
            Vector3 mid = startPt + d * (len * 0.52f) + new Vector3(
                (float)((NextUnit(ref seed) - 0.5) * 0.28),
                (float)((NextUnit(ref seed) - 0.5) * 0.18) - 0.12f,
                (float)((NextUnit(ref seed) - 0.5) * 0.28));
            Vector3 end = startPt + d * len + new Vector3(0f, -0.45f, 0f);
            end.Y = MathF.Max(0.08f, end.Y);
            AppendTubePolyline(new[] { startPt, mid, end }, rStart, rEnd, 5, verts, norms, uvs, indices);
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
