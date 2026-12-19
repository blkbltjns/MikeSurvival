using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Renders live deterministic 3D forked cloud-to-ground lightning bolts driven by
/// <see cref="EcoLightningStrikeEvent"/> records from the Model:
/// - 6-sided HDR white-blue 3D plasma core tube reaching from storm cloud base down to ground impact.
/// - Fresnel-falloff additive electric-blue corona tube.
/// - Single Gaussian radial-falloff additive ground-impact flash billboard at the strike base.
/// - Ground/stump-anchored orange-white 3D spark streaks radiating upward from impact.
/// - Berger/Rakov multi-stroke return-stroke flicker and dual-height local OmniLight3D flash rig.
/// </summary>
public sealed partial class LightningVisuals3D : Node3D
{
    private static Shader? s_coreShader;
    private static Shader? s_coronaShader;
    private static Shader? s_glowShader;
    private static Shader? s_sparkShader;
    private static QuadMesh? s_groundQuad;

    private sealed class ActiveBolt
    {
        public MeshInstance3D MeshInst = null!;
        public ShaderMaterial CoreMaterial = null!;
        public ShaderMaterial CoronaMaterial = null!;
        public ShaderMaterial GlowMaterial = null!;
        public ShaderMaterial SparkMaterial = null!;
        public OmniLight3D FlashLight = null!;
        public OmniLight3D UpperFlashLight = null!;
        public double WorldXMeters;
        public double WorldZMeters;
        public float GroundYMeters;
        public float LclEntryAglMeters;
        public float LowLightHeightMeters;
        public float UpperLightHeightMeters;
        public float ElapsedSeconds;
        public float DurationSeconds;
        public float HoldSeconds;
        public float PeakIntensity;
        public float CurrentIntensity;
        public float DistanceAtten;
        public int SubStrokes;
        public float StrokePhaseSeed;
    }

    private readonly List<ActiveBolt> _bolts = new(4);
    private double _lastOriginXMeters = double.NaN;
    private double _lastOriginZMeters = double.NaN;

    /// <summary>Normalized instantaneous sky/sun/ambient flash boost in [0, 1] from active bolts.</summary>
    public float CurrentFlashBoost { get; private set; }

    public int ActiveBoltCount => _bolts.Count;

    public void SpawnBolt(
        EcoLightningStrikeEvent ev,
        double groundYMeters,
        double originXMeters,
        double originZMeters,
        double playerXMeters,
        double playerZMeters,
        float holdSeconds = 0.0f,
        float cloudBaseAglMeters = 0.0f)
    {
        EnsureSharedResources(
            out Shader coreShader,
            out Shader coronaShader,
            out Shader glowShader,
            out Shader sparkShader,
            out QuadMesh groundQuad);

        if (_bolts.Count > 0 && OriginChanged(originXMeters, originZMeters))
            RebaseActiveBolts(originXMeters, originZMeters);
        _lastOriginXMeters = originXMeters;
        _lastOriginZMeters = originZMeters;

        double wx = ev.WorldXMeters.Meters().ToDisplayDouble();
        double wz = ev.WorldZMeters.Meters().ToDisplayDouble();
        float groundY = (float)groundYMeters;
        float treeHeightMeters = MathF.Max(0.0f, (float)ev.StrikeHeightMeters.Meters().ToDisplayDouble());
        float impactOffsetY = treeHeightMeters > 1.5f ? Math.Clamp(treeHeightMeters * 0.62f, 2.2f, 11.0f) : 0.5f;
        ulong seed = ev.StrikeId != 0UL ? ev.StrikeId : 0x51F15EEDUL;

        double dx = wx - playerXMeters;
        double dz = wz - playerZMeters;
        double distMeters = Math.Sqrt(dx * dx + dz * dz);
        float distF = (float)distMeters;

        // World-space trajectory derives strictly from strike seed and physical cloud base (observer-independent).
        float effCloudBaseAgl = cloudBaseAglMeters > 250.0f ? cloudBaseAglMeters : 750.0f;
        float cloudSpanMeters = effCloudBaseAgl + 680.0f + (float)(NextUnit(ref seed) * 90.0);
        float peakKiloAmps = (float)ev.PeakCurrentKiloAmps.KiloAmps().ToDisplayDouble();
        float intensity = Math.Clamp((float)ev.FlashIntensityFrac.ToDisplayDouble(), 0.50f, 1.0f);

        // Screen-space minimum angular tube radius keeps distant ridge bolts from sub-pixel aliasing
        // without altering world-space bolt path, height, drift, or branch coordinates.
        float distCoreScale = 1.0f + Math.Clamp(distF / 380.0f, 0.0f, 3.4f);
        float baseCloseRadius = Math.Clamp(0.105f + 0.00095f * peakKiloAmps, 0.110f, 0.168f);
        float minAngularCoreRadius = MathF.Max(0.11f, distF * 0.0022f);
        float coreRadiusMeters = MathF.Max(baseCloseRadius, minAngularCoreRadius);

        // Deterministic strike-owned bark flashover azimuth around struck trees (independent of observer angle).
        bool hitTree = ev.HitTreeStableId != 0UL && treeHeightMeters > 1.5f;
        float barkAzimuthRad = (float)(NextUnit(ref seed) * Math.Tau);
        float barkDirX = MathF.Cos(barkAzimuthRad);
        float barkDirZ = MathF.Sin(barkAzimuthRad);

        var coreMat = new ShaderMaterial { Shader = coreShader };
        var coronaMat = new ShaderMaterial { Shader = coronaShader };
        var sparkMat = new ShaderMaterial { Shader = sparkShader };
        var glowMat = new ShaderMaterial { Shader = glowShader };

        ArrayMesh boltMesh = BuildForkedBoltMesh(
            cloudSpanMeters,
            treeHeightMeters,
            hitTree,
            barkDirX,
            barkDirZ,
            coreRadiusMeters,
            distCoreScale,
            distF,
            coreMat,
            coronaMat,
            sparkMat,
            ref seed);

        float lx = (float)(wx - originXMeters);
        float lz = (float)(wz - originZMeters);

        var meshInst = new MeshInstance3D
        {
            Name = $"LightningBolt_{ev.StrikeId:x}",
            Mesh = boltMesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Position = new Vector3(lx, groundY, lz),
        };

        // Gaussian ground-impact glow anchored at strike base (angular billboard scale only).
        float groundGlowScale = 1.0f + Math.Clamp(distF / 75.0f, 0.0f, 18.0f);
        float baseBarkShift = hitTree ? 0.40f : 0.0f;
        var groundGlow = new MeshInstance3D
        {
            Name = "GroundGlow",
            Mesh = groundQuad,
            MaterialOverride = glowMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Position = new Vector3(barkDirX * baseBarkShift, 0.55f * MathF.Min(groundGlowScale, 4.5f), barkDirZ * baseBarkShift),
            Scale = new Vector3(groundGlowScale, groundGlowScale, groundGlowScale),
        };
        meshInst.AddChild(groundGlow);
        AddChild(meshInst);

        // Dual-height electric blue-white OmniLight3D rig with observer-independent physical height and range.
        float lowLightHeightMeters = Math.Clamp(impactOffsetY * 0.72f, 4.2f, 6.2f);
        var flashLight = new OmniLight3D
        {
            LightColor = new Color(0.784f, 0.886f, 1.0f),
            OmniRange = 220.0f,
            OmniAttenuation = 1.45f,
            ShadowEnabled = false,
            Position = new Vector3(lx, groundY + lowLightHeightMeters, lz),
        };
        AddChild(flashLight);

        const float upperLightHeightMeters = 28.0f;
        var upperFlashLight = new OmniLight3D
        {
            LightColor = new Color(0.76f, 0.87f, 1.0f),
            OmniRange = 260.0f,
            OmniAttenuation = 1.35f,
            ShadowEnabled = false,
            Position = new Vector3(lx, groundY + upperLightHeightMeters, lz),
        };
        AddChild(upperFlashLight);

        float distAtten = (float)(1.0 / (1.0 + (distMeters / 780.0) * (distMeters / 780.0)));
        int subStrokes = 2 + (int)(NextHash(ref seed) % 3UL); // 2-4 Berger/Rakov return strokes
        float durationSeconds = 0.16f + 0.025f * subStrokes;

        var bolt = new ActiveBolt
        {
            MeshInst = meshInst,
            CoreMaterial = coreMat,
            CoronaMaterial = coronaMat,
            GlowMaterial = glowMat,
            SparkMaterial = sparkMat,
            FlashLight = flashLight,
            UpperFlashLight = upperFlashLight,
            WorldXMeters = wx,
            WorldZMeters = wz,
            GroundYMeters = groundY,
            LclEntryAglMeters = effCloudBaseAgl + 120.0f,
            LowLightHeightMeters = lowLightHeightMeters,
            UpperLightHeightMeters = upperLightHeightMeters,
            ElapsedSeconds = 0.0f,
            DurationSeconds = durationSeconds,
            HoldSeconds = MathF.Max(0.0f, holdSeconds),
            PeakIntensity = intensity,
            CurrentIntensity = intensity,
            DistanceAtten = distAtten,
            SubStrokes = subStrokes,
            StrokePhaseSeed = (float)NextUnit(ref seed),
        };
        ApplyBoltEmission(bolt, intensity, alpha: 1.0f, lightScale: 1.0f);
        _bolts.Add(bolt);
        CurrentFlashBoost = MathF.Max(CurrentFlashBoost, Math.Clamp(intensity * distAtten, 0.0f, 1.0f));
    }

    public void UpdateBolts(double deltaSeconds, double originXMeters, double originZMeters)
    {
        if (_bolts.Count == 0)
        {
            CurrentFlashBoost = 0.0f;
            _lastOriginXMeters = originXMeters;
            _lastOriginZMeters = originZMeters;
            return;
        }

        if (OriginChanged(originXMeters, originZMeters))
            RebaseActiveBolts(originXMeters, originZMeters);
        _lastOriginXMeters = originXMeters;
        _lastOriginZMeters = originZMeters;

        float dt = (float)Math.Max(0.0, deltaSeconds);
        float maxBoost = 0.0f;

        for (int i = _bolts.Count - 1; i >= 0; i--)
        {
            ActiveBolt b = _bolts[i];
            if (b.HoldSeconds > 0.0f)
            {
                b.HoldSeconds = MathF.Max(0.0f, b.HoldSeconds - dt);
                ApplyBoltEmission(b, b.PeakIntensity, alpha: 1.0f, lightScale: 1.0f);
                b.CurrentIntensity = b.PeakIntensity;
                maxBoost = MathF.Max(maxBoost, Math.Clamp(b.PeakIntensity * b.DistanceAtten, 0.0f, 1.0f));
                continue;
            }

            b.ElapsedSeconds += dt;
            if (b.ElapsedSeconds >= b.DurationSeconds)
            {
                DisposeBolt(b);
                _bolts.RemoveAt(i);
                continue;
            }

            float u = b.ElapsedSeconds / b.DurationSeconds;
            float flicker = EvaluateReturnStrokeEnvelope(u, b.SubStrokes, b.StrokePhaseSeed);
            float alpha = Math.Clamp(flicker, 0.0f, 1.0f);
            float effIntensity = b.PeakIntensity * (0.25f + 0.75f * flicker);
            ApplyBoltEmission(b, effIntensity, alpha, flicker);
            b.CurrentIntensity = effIntensity * alpha;
            maxBoost = MathF.Max(maxBoost, Math.Clamp(b.PeakIntensity * b.DistanceAtten * flicker, 0.0f, 1.0f));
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
            float cloudAslY = valleyDatumAslMeters + b.GroundYMeters + b.LclEntryAglMeters;
            destination[i] = new Vector4((float)b.WorldXMeters, cloudAslY, (float)b.WorldZMeters, Math.Clamp(b.CurrentIntensity, 0.0f, 1.25f));
        }
        return count;
    }

    public void Clear()
    {
        for (int i = 0; i < _bolts.Count; i++)
            DisposeBolt(_bolts[i]);
        _bolts.Clear();
        CurrentFlashBoost = 0.0f;
    }

    public override void _ExitTree()
    {
        Clear();
    }

    public static void ReleaseStaticResources()
    {
        if (s_groundQuad != null)
        {
            if (IsInstanceValid(s_groundQuad))
                s_groundQuad.Dispose();
            s_groundQuad = null;
        }
        s_coreShader = null;
        s_coronaShader = null;
        s_glowShader = null;
        s_sparkShader = null;
    }

    private bool OriginChanged(double originXMeters, double originZMeters)
        => !double.IsNaN(_lastOriginXMeters)
           && (Math.Abs(originXMeters - _lastOriginXMeters) > 1e-4 || Math.Abs(originZMeters - _lastOriginZMeters) > 1e-4);

    private void RebaseActiveBolts(double originXMeters, double originZMeters)
    {
        for (int i = 0; i < _bolts.Count; i++)
        {
            ActiveBolt b = _bolts[i];
            float lx = (float)(b.WorldXMeters - originXMeters);
            float lz = (float)(b.WorldZMeters - originZMeters);
            b.MeshInst.Position = new Vector3(lx, b.GroundYMeters, lz);
            b.FlashLight.Position = new Vector3(lx, b.GroundYMeters + b.LowLightHeightMeters, lz);
            b.UpperFlashLight.Position = new Vector3(lx, b.GroundYMeters + b.UpperLightHeightMeters, lz);
        }
    }

    private static void ApplyBoltEmission(ActiveBolt b, float intensity, float alpha, float lightScale)
    {
        b.CoreMaterial.SetShaderParameter("u_intensity", intensity);
        b.CoreMaterial.SetShaderParameter("u_alpha", alpha);
        b.CoronaMaterial.SetShaderParameter("u_intensity", intensity);
        b.CoronaMaterial.SetShaderParameter("u_alpha", alpha);
        b.GlowMaterial.SetShaderParameter("u_intensity", intensity);
        b.GlowMaterial.SetShaderParameter("u_alpha", alpha);
        b.SparkMaterial.SetShaderParameter("u_intensity", intensity);
        b.SparkMaterial.SetShaderParameter("u_alpha", alpha);
        b.FlashLight.LightEnergy = 104.0f * b.PeakIntensity * lightScale;
        b.UpperFlashLight.LightEnergy = 78.0f * b.PeakIntensity * lightScale;
    }

    private static void DisposeBolt(ActiveBolt b)
    {
        if (IsInstanceValid(b.MeshInst))
        {
            Mesh? mesh = b.MeshInst.Mesh;
            b.MeshInst.Mesh = null;
            if (mesh != null && IsInstanceValid(mesh))
                mesh.Dispose();
            b.MeshInst.QueueFree();
        }
        if (IsInstanceValid(b.CoreMaterial)) b.CoreMaterial.Dispose();
        if (IsInstanceValid(b.CoronaMaterial)) b.CoronaMaterial.Dispose();
        if (IsInstanceValid(b.GlowMaterial)) b.GlowMaterial.Dispose();
        if (IsInstanceValid(b.SparkMaterial)) b.SparkMaterial.Dispose();
        if (IsInstanceValid(b.FlashLight)) b.FlashLight.QueueFree();
        if (IsInstanceValid(b.UpperFlashLight)) b.UpperFlashLight.QueueFree();
    }

    private static void EnsureSharedResources(
        out Shader coreShader,
        out Shader coronaShader,
        out Shader glowShader,
        out Shader sparkShader,
        out QuadMesh groundQuad)
    {
        if (s_coreShader == null || !IsInstanceValid(s_coreShader))
            s_coreShader = GD.Load<Shader>("res://Shaders/lightning_core.gdshader");
        if (s_coronaShader == null || !IsInstanceValid(s_coronaShader))
            s_coronaShader = GD.Load<Shader>("res://Shaders/lightning_corona.gdshader");
        if (s_glowShader == null || !IsInstanceValid(s_glowShader))
            s_glowShader = GD.Load<Shader>("res://Shaders/lightning_glow.gdshader");
        if (s_sparkShader == null || !IsInstanceValid(s_sparkShader))
            s_sparkShader = GD.Load<Shader>("res://Shaders/lightning_spark.gdshader");
        if (s_groundQuad == null || !IsInstanceValid(s_groundQuad))
            s_groundQuad = new QuadMesh { Size = new Vector2(3.2f, 3.2f) };
        coreShader = s_coreShader;
        coronaShader = s_coronaShader;
        glowShader = s_glowShader;
        sparkShader = s_sparkShader;
        groundQuad = s_groundQuad;
    }

    private static float EvaluateReturnStrokeEnvelope(float u, int subStrokes, float seed)
    {
        const float PeakEndU = 0.24f;
        const float PeakEndValue = 1.0f - PeakEndU * 0.8f; // 0.808f
        if (u <= 0.0f)
            return 1.0f;
        if (u >= 1.0f)
            return 0.0f;
        if (u < PeakEndU)
            return Math.Clamp(1.0f - u * 0.8f, 0.65f, 1.0f);

        float du = u - PeakEndU;
        float env = MathF.Exp(-du * 3.8f);
        float strokeFreq = subStrokes * MathF.PI * 1.85f;
        float blendIn = Math.Clamp(du / 0.08f, 0.0f, 1.0f);
        float pulse = 0.5f + 0.5f * MathF.Cos(du * strokeFreq + seed * 1.4f * blendIn);
        float modulation = Mathf.Lerp(1.0f, 0.20f + 0.80f * (pulse * pulse), blendIn);
        return Math.Clamp(PeakEndValue * env * modulation, 0.0f, 1.0f);
    }

    private static ArrayMesh BuildForkedBoltMesh(
        float cloudSpanMeters,
        float treeHeightMeters,
        bool hitTree,
        float barkDirX,
        float barkDirZ,
        float coreRadiusMeters,
        float distCoreScale,
        float distToCamMeters,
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

        // Main return-stroke channel built purely from strike seed and cloud base (observer-independent geometry).
        float cloudDriftX = (float)((NextUnit(ref seed) - 0.5) * 48.0);
        float cloudDriftZ = (float)((NextUnit(ref seed) - 0.5) * 48.0);
        Vector3 groundAnchor = hitTree ? new Vector3(barkDirX * 0.35f, 0.0f, barkDirZ * 0.35f) : Vector3.Zero;
        Vector3 cloudAnchor = new Vector3(cloudDriftX, cloudSpanMeters, cloudDriftZ);
        Vector3[] mainPts = BuildFractalBoltPolyline(
            start: groundAnchor,
            end: cloudAnchor,
            octaves: 7,
            initialHorizDispMeters: 32.0f,
            decay: 0.63f,
            pinBottomFrac: 0.04f,
            ref seed);

        // Guide lower tree flashover along the struck tree's exterior wet-bark profile along the strike's own azimuth.
        if (hitTree && treeHeightMeters > 1.5f)
        {
            float crownTopY = treeHeightMeters * 1.15f;
            float sideX = -barkDirZ;
            float sideZ = barkDirX;
            for (int i = 1; i < mainPts.Length; i++)
            {
                float y = mainPts[i].Y;
                if (y > crownTopY * 1.35f)
                    continue;
                float uTree = Math.Clamp(y / MathF.Max(treeHeightMeters, 4.0f), 0.0f, 1.35f);
                float crownEnv = MathF.Sin(Math.Clamp(uTree / 1.35f, 0.0f, 1.0f) * MathF.PI);
                float crownRadiusM = Math.Clamp(treeHeightMeters * 0.115f * (1.0f - 0.55f * Math.Clamp(uTree, 0.0f, 1.0f)), 0.55f, 2.35f);
                float barkPush = (0.45f + crownRadiusM) * crownEnv;
                float lateralWiggle = ((i & 1) == 0 ? 1.0f : -1.0f) * 0.32f * crownEnv;
                Vector3 p = mainPts[i];
                float radialProj = p.X * barkDirX + p.Z * barkDirZ;
                float pullOutward = radialProj < barkPush ? (barkPush - radialProj) : 0.0f;
                mainPts[i] = new Vector3(
                    p.X + barkDirX * pullOutward + sideX * lateralWiggle,
                    y,
                    p.Z + barkDirZ * pullOutward + sideZ * lateralWiggle);
            }
        }

        AppendTubePolyline(mainPts, coreRadiusMeters * 1.12f, coreRadiusMeters * 1.45f, 6, coreVerts, coreNorms, coreUvs, coreIndices);
        AppendTubePolyline(mainPts, coreRadiusMeters * 3.30f, coreRadiusMeters * 4.30f, 6, coronaVerts, coronaNorms, coronaUvs, coronaIndices);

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
            float horizSpan = lowFork
                ? 10.0f + (float)(NextUnit(ref seed) * 15.0)
                : 26.0f + (float)(NextUnit(ref seed) * 38.0);
            float dropY = MathF.Min(start.Y * 0.72f, lowFork
                ? 11.0f + (float)(NextUnit(ref seed) * 18.0)
                : 42.0f + (float)(NextUnit(ref seed) * 78.0));
            Vector3 forkEnd = new Vector3(
                start.X + MathF.Cos(ang) * horizSpan,
                MathF.Max(1.4f, start.Y - dropY),
                start.Z + MathF.Sin(ang) * horizSpan);

            Vector3[] bPts = BuildFractalBoltPolyline(
                start: start,
                end: forkEnd,
                octaves: 4,
                initialHorizDispMeters: lowFork ? 4.0f : 9.0f,
                decay: 0.60f,
                pinBottomFrac: 0.0f,
                ref seed);

            float forkStartR = MathF.Max(coreRadiusMeters * 0.56f, distToCamMeters * 0.00145f);
            float forkEndR = MathF.Max(0.015f, distToCamMeters * 0.00058f);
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
                    initialHorizDispMeters: lowFork ? 2.2f : 4.8f,
                    decay: 0.60f,
                    pinBottomFrac: 0.0f,
                    ref seed);

                float subStartR = MathF.Max(forkStartR * 0.64f, distToCamMeters * 0.00105f);
                float subEndR = MathF.Max(0.012f, distToCamMeters * 0.00045f);
                AppendTubePolyline(subPts, subStartR, subEndR, 6, coreVerts, coreNorms, coreUvs, coreIndices);
                AppendTubePolyline(subPts, subStartR * 2.6f, subEndR * 2.2f, 6, coronaVerts, coronaNorms, coronaUvs, coronaIndices);
            }
        }

        Vector3 sparkOrigin = new Vector3(groundAnchor.X, 0.50f, groundAnchor.Z);
        AppendImpactSparks(sparkOrigin, 18, 1.5f, 4.6f, distCoreScale, sparkVerts, sparkNorms, sparkUvs, sparkIndices, ref seed);

        var mesh = new ArrayMesh();
        AddSurface(mesh, coreVerts, coreNorms, coreUvs, coreIndices, coreMat);
        AddSurface(mesh, coronaVerts, coronaNorms, coronaUvs, coronaIndices, coronaMat);
        AddSurface(mesh, sparkVerts, sparkNorms, sparkUvs, sparkIndices, sparkMat);
        return mesh;
    }

    private static Vector3[] BuildFractalBoltPolyline(
        Vector3 start,
        Vector3 end,
        int octaves,
        float initialHorizDispMeters,
        float decay,
        float pinBottomFrac,
        ref ulong seed)
    {
        int segCount = 1 << octaves;
        var pts = new Vector3[segCount + 1];
        pts[0] = start;
        pts[segCount] = end;

        float disp = initialHorizDispMeters;
        for (int level = 0; level < octaves; level++)
        {
            int step = segCount >> level;
            int half = step >> 1;
            for (int i = 0; i < segCount; i += step)
            {
                Vector3 a = pts[i];
                Vector3 b = pts[i + step];
                Vector3 mid = (a + b) * 0.5f;

                float gx = (float)((NextUnit(ref seed) * 2.0 - 1.0) * 0.65 + (NextUnit(ref seed) * 2.0 - 1.0) * 0.35);
                float gz = (float)((NextUnit(ref seed) * 2.0 - 1.0) * 0.65 + (NextUnit(ref seed) * 2.0 - 1.0) * 0.35);
                float segH = MathF.Abs(b.Y - a.Y);
                float gy = (float)((NextUnit(ref seed) - 0.5) * 0.24) * MathF.Min(disp, segH * 0.35f);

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
        float minLenMeters,
        float maxLenMeters,
        float distCoreScale,
        List<Vector3> verts,
        List<Vector3> norms,
        List<Vector2> uvs,
        List<int> indices,
        ref ulong seed)
    {
        float rStart = 0.036f * distCoreScale;
        float rEnd = 0.009f * distCoreScale;
        Span<Vector3> sparkPts = stackalloc Vector3[3];
        for (int s = 0; s < count; s++)
        {
            float az = (s / (float)count) * MathF.Tau + (float)(NextUnit(ref seed) * 0.45);
            float elev = 0.08f + (float)(NextUnit(ref seed) * 0.64);
            float len = minLenMeters + (float)(NextUnit(ref seed) * (maxLenMeters - minLenMeters));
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
            Vector3 end = startPt + d * len + new Vector3(0.0f, -0.45f, 0.0f);
            end.Y = MathF.Max(0.08f, end.Y);
            sparkPts[0] = startPt;
            sparkPts[1] = mid;
            sparkPts[2] = end;
            AppendTubePolyline(sparkPts, rStart, rEnd, 5, verts, norms, uvs, indices);
        }
    }

    private static void AppendTubePolyline(
        ReadOnlySpan<Vector3> pts,
        float startRadiusMeters,
        float endRadiusMeters,
        int sides,
        List<Vector3> verts,
        List<Vector3> norms,
        List<Vector2> uvs,
        List<int> indices)
    {
        if (pts.Length < 2 || sides < 3)
            return;

        Vector3 prevTangent = pts[1] - pts[0];
        prevTangent = prevTangent.LengthSquared() < 1e-6f ? Vector3.Up : prevTangent.Normalized();

        Vector3 refVec = MathF.Abs(prevTangent.Y) < 0.90f ? Vector3.Up : Vector3.Right;
        Vector3 frameU = prevTangent.Cross(refVec).Normalized();
        Vector3 frameV = prevTangent.Cross(frameU).Normalized();

        int ringStride = sides + 1;
        int baseVert = verts.Count;

        for (int i = 0; i < pts.Length; i++)
        {
            Vector3 tangent = i == 0
                ? pts[1] - pts[0]
                : (i == pts.Length - 1 ? pts[i] - pts[i - 1] : pts[i + 1] - pts[i - 1]);
            tangent = tangent.LengthSquared() < 1e-6f ? prevTangent : tangent.Normalized();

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
            float r = Mathf.Lerp(startRadiusMeters, endRadiusMeters, t);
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
        using var arrays = new global::Godot.Collections.Array();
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
