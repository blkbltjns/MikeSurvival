using System;
using System.Collections.Generic;
using System.Diagnostics;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Live-tunable morphology and scatter knobs for <see cref="SnowClods3D"/>.
/// </summary>
public sealed class SnowClodTuning
{
    public bool Enabled { get; set; } = true;
    public float CountScale { get; set; } = 1.10f;
    public float SizeScale { get; set; } = 1.00f;
    public float SpreadScale { get; set; } = 0.95f;
    public float DownslopeSpreadScale { get; set; } = 1.40f;
    public float SlabChance { get; set; } = 0.20f;
    public float EmbedFrac { get; set; } = 0.48f;
    public float FluffyClodScale { get; set; } = 0.0f;
}

/// <summary>
/// Renders real 3D crumbly fractured-aggregate snow clods, snowballs, and snow debris ejected around
/// footprints, postholes, and steep side-slope kick-step benches using a single instanced
/// <see cref="MultiMeshInstance3D"/> (1 draw call), plus a lightweight 1024x1024 R8 analytical
/// sun-ray projected ground shadow map (<see cref="ClodShadowTexture"/>) aligned to Cascade 0.
/// </summary>
public sealed partial class SnowClods3D : Node3D
{
    public const int MaxClods = 8192;
    public const int ClodShadowTexSize = 1024;
    private const float ClodShadowSpanMeters = SnowTracks3D.NearSpanMeters;
    private const float ClodShadowStepMeters = ClodShadowSpanMeters / ClodShadowTexSize;
    private const float ClodShadowInvStepMeters = 1.0f / ClodShadowStepMeters;
    private const double QueryRadiusMeters = 15.5;
    private const float DistanceTaperStartMeters = 7.0f;
    private const float DistanceTaperEndMeters = 13.5f;
    private const double ReCenterMoveThresholdMeters = 1.5;
    private const double MinRebuildIntervalSeconds = 0.15;
    private const float SunRebuildCosThreshold = 0.9993908f; // cos(2 deg)

    private struct ShadowEmitter
    {
        public double WorldXMeters;
        public double WorldZMeters;
        public float RadiusMeters;
        public float ExposedHeightMeters;
        public float GxSlope;
        public float GzSlope;
    }

    private readonly struct StampContext
    {
        public readonly double WorldXMeters;
        public readonly double WorldZMeters;
        public readonly float GxSlope;
        public readonly float GzSlope;
        public readonly float DownX;
        public readonly float DownZ;
        public readonly float FwdX;
        public readonly float FwdZ;
        public readonly float RightX;
        public readonly float RightZ;
        public readonly float LatSign;
        public readonly float HalfLengthMeters;
        public readonly float HalfWidthMeters;
        public readonly float PitOuter;
        public readonly float UphillShiftMeters;
        public readonly float DenseCleanT;
        public readonly float WeatherScale;
        public readonly bool IsSteepSlope;
        public readonly bool IsFluffyStamp;
        public readonly uint StampHash;
        public readonly Basis SlopeAlign;

        public StampContext(
            double worldXMeters,
            double worldZMeters,
            float gxSlope,
            float gzSlope,
            float downX,
            float downZ,
            float fwdX,
            float fwdZ,
            float rightX,
            float rightZ,
            float latSign,
            float halfLengthMeters,
            float halfWidthMeters,
            float pitOuter,
            float uphillShiftMeters,
            float denseCleanT,
            float weatherScale,
            bool isSteepSlope,
            bool isFluffyStamp,
            uint stampHash,
            Basis slopeAlign)
        {
            WorldXMeters = worldXMeters;
            WorldZMeters = worldZMeters;
            GxSlope = gxSlope;
            GzSlope = gzSlope;
            DownX = downX;
            DownZ = downZ;
            FwdX = fwdX;
            FwdZ = fwdZ;
            RightX = rightX;
            RightZ = rightZ;
            LatSign = latSign;
            HalfLengthMeters = halfLengthMeters;
            HalfWidthMeters = halfWidthMeters;
            PitOuter = pitOuter;
            UphillShiftMeters = uphillShiftMeters;
            DenseCleanT = denseCleanT;
            WeatherScale = weatherScale;
            IsSteepSlope = isSteepSlope;
            IsFluffyStamp = isFluffyStamp;
            StampHash = stampHash;
            SlopeAlign = slopeAlign;
        }
    }

    private readonly struct ClodPlacement
    {
        public readonly double WorldXMeters;
        public readonly double WorldZMeters;
        public readonly float RawSizeXMeters;
        public readonly float RawSizeYMeters;
        public readonly float RawSizeZMeters;
        public readonly bool IsBenchFloorCrumb;
        public readonly bool IsRimClod;

        public ClodPlacement(
            double worldXMeters,
            double worldZMeters,
            float rawSizeXMeters,
            float rawSizeYMeters,
            float rawSizeZMeters,
            bool isBenchFloorCrumb,
            bool isRimClod)
        {
            WorldXMeters = worldXMeters;
            WorldZMeters = worldZMeters;
            RawSizeXMeters = rawSizeXMeters;
            RawSizeYMeters = rawSizeYMeters;
            RawSizeZMeters = rawSizeZMeters;
            IsBenchFloorCrumb = isBenchFloorCrumb;
            IsRimClod = isRimClod;
        }
    }

    private readonly MultiMesh _multiMesh;
    private readonly MultiMeshInstance3D _multiMeshInstance;
    private readonly List<SnowTrackStamp> _scratchStamps = new(512);
    private readonly Image _shadowImage;
    private readonly ImageTexture _shadowTexture;
    private readonly byte[] _shadowBytes = new byte[ClodShadowTexSize * ClodShadowTexSize];
    private readonly ShadowEmitter[] _shadowEmitters = new ShadowEmitter[MaxClods];

    public ShaderMaterial Material { get; }
    public SnowClodTuning Tuning { get; } = new SnowClodTuning();
    public ImageTexture ClodShadowTexture => _shadowTexture;

    private ShaderMaterial? _terrainMaterial;
    private bool _hasFocus;
    private double _lastFocusWorldXMeters;
    private double _lastFocusWorldZMeters;
    private bool _hasOrigin;
    private double _lastOriginXMeters;
    private double _lastOriginZMeters;
    private int _lastRevision = int.MinValue;
    private int _visibleClodCount;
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
    private double _lastRebuildTimeSeconds = double.NegativeInfinity;
    private bool _forceRebuildImmediate = true;
    private double _lastShadowOriginXMeters;
    private double _lastShadowOriginZMeters;

    public int VisibleClodCount => _visibleClodCount;

    public SnowClods3D()
    {
        ArrayMesh clodMesh = BuildSnowClodMesh();
        Shader shader = GD.Load<Shader>("res://Shaders/snow_clods.gdshader");
        Material = new ShaderMaterial { Shader = shader };
        Material.SetShaderParameter("u_snow_freshness", 0.85f);
        Material.SetShaderParameter("u_sun_dir", _sunDirToLight);
        Material.SetShaderParameter("u_sun_direct_frac", 0.88f);
        Material.SetShaderParameter("u_asl_datum_m", 2400.0f);
        Material.SetShaderParameter("u_world_origin_xz", Vector2.Zero);
        clodMesh.SurfaceSetMaterial(0, Material);

        _multiMesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            UseCustomData = true,
            Mesh = clodMesh,
            InstanceCount = MaxClods,
            VisibleInstanceCount = 0,
        };

        _shadowImage = Image.CreateEmpty(ClodShadowTexSize, ClodShadowTexSize, false, Image.Format.R8);
        _shadowImage.Fill(new Color(0f, 0f, 0f, 1f));
        _shadowTexture = ImageTexture.CreateFromImage(_shadowImage);

        _multiMeshInstance = new MultiMeshInstance3D
        {
            Name = "SnowClodsMultiMesh",
            Multimesh = _multiMesh,
            // Analytical ClodShadowTexture renders crisp bias-free grounded directional shadows;
            // disabling hardware shadow-map casting on 1,500+ small clods avoids redundant shadow-pass cost.
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            CustomAabb = new Aabb(new Vector3(-64f, -64f, -64f), new Vector3(128f, 128f, 128f)),
        };
        AddChild(_multiMeshInstance);
    }

    public void AttachAssets(WildernessAssets? assets)
    {
        assets?.RegisterSnowClodsMaterial(Material);
    }

    public void AttachTerrainMaterial(ShaderMaterial? terrainMaterial)
    {
        if (_terrainMaterial != null && IsInstanceValid(_terrainMaterial) && !ReferenceEquals(_terrainMaterial, terrainMaterial))
        {
            _terrainMaterial.SetShaderParameter("u_clod_shadow_enabled", 0.0f);
            _terrainMaterial.SetShaderParameter("u_clod_shadow_tex", default(Variant));
        }
        _terrainMaterial = terrainMaterial;
        SyncTerrainClodShadowBinding();
    }

    private void SyncTerrainClodShadowBinding()
    {
        if (_terrainMaterial == null || !IsInstanceValid(_terrainMaterial))
            return;
        bool active = Visible && Tuning.Enabled && _shadowEmitterCount > 0 && !_shadowLastUploadedEmpty;
        _terrainMaterial.SetShaderParameter("u_clod_shadow_tex", _shadowTexture);
        _terrainMaterial.SetShaderParameter("u_clod_shadow_enabled", active ? 1.0f : 0.0f);
    }

    public void SetSunDirection(Vector3 dirToSun)
    {
        if (dirToSun.LengthSquared() < 1e-6f)
            return;
        _sunDirToLight = dirToSun.Normalized();
        Material.SetShaderParameter("u_sun_dir", _sunDirToLight);
    }

    public void SetAtmosphere(Vector3 sunDir, float sunDirectFrac, float snowFreshness)
    {
        SetSunDirection(sunDir);
        Material.SetShaderParameter("u_sun_direct_frac", Math.Clamp(sunDirectFrac, 0.0f, 1.0f));
        Material.SetShaderParameter("u_snow_freshness", Math.Clamp(snowFreshness, 0.0f, 1.0f));
    }

    public void SetAslDatum(float valleyDatumAslMeters)
        => Material.SetShaderParameter("u_asl_datum_m", valleyDatumAslMeters);

    public void RebaseOrigin(double originXMeters, double originZMeters)
        => Material.SetShaderParameter("u_world_origin_xz", new Vector2((float)originXMeters, (float)originZMeters));

    public void SetEnabled(bool enabled)
    {
        Tuning.Enabled = enabled;
        _multiMeshInstance.Visible = enabled;
        if (!enabled)
        {
            _visibleClodCount = 0;
            _shadowEmitterCount = 0;
            _multiMesh.VisibleInstanceCount = 0;
            ClearClodShadowMapIfNeeded();
        }
        else if (!_wasEnabled)
        {
            ForceRebuild();
        }
        _wasEnabled = enabled;
        SyncTerrainClodShadowBinding();
    }

    public override void _ExitTree()
    {
        if (_terrainMaterial != null && IsInstanceValid(_terrainMaterial))
        {
            _terrainMaterial.SetShaderParameter("u_clod_shadow_enabled", 0.0f);
            _terrainMaterial.SetShaderParameter("u_clod_shadow_tex", default(Variant));
        }
        _terrainMaterial = null;

        if (IsInstanceValid(_multiMeshInstance))
            _multiMeshInstance.Multimesh = null;
        if (IsInstanceValid(_multiMesh))
        {
            Mesh? clodMesh = _multiMesh.Mesh;
            _multiMesh.Dispose();
            if (clodMesh != null && IsInstanceValid(clodMesh))
                clodMesh.Dispose();
        }
        if (IsInstanceValid(_shadowTexture))
            _shadowTexture.Dispose();
        if (IsInstanceValid(_shadowImage))
            _shadowImage.Dispose();
        if (IsInstanceValid(Material))
            Material.Dispose();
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
        SnowTracks3D? tracks3D = null,
        Func<double, double, float>? sampleCanopyShade = null)
    {
        if (field == null || sampleSurfaceYMeters == null)
            return;

        _multiMeshInstance.Visible = Tuning.Enabled;
        if (!Tuning.Enabled || !Visible)
        {
            _visibleClodCount = 0;
            _shadowEmitterCount = 0;
            _multiMesh.VisibleInstanceCount = 0;
            ClearClodShadowMapIfNeeded();
            _wasEnabled = Tuning.Enabled;
            SyncTerrainClodShadowBinding();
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

        double nowSeconds = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        if (!reenabled && !originChanged && !movedEnough && !revisionChanged)
        {
            if (tracks3D != null && (shadowOriginChanged || (sunChanged && (_forceRebuildImmediate || (nowSeconds - _lastRebuildTimeSeconds) >= MinRebuildIntervalSeconds))))
            {
                RasterizeClodShadows(tracks3D);
                if (!shadowOriginChanged)
                {
                    _lastRebuildTimeSeconds = nowSeconds;
                    _forceRebuildImmediate = false;
                }
            }
            SyncTerrainClodShadowBinding();
            return;
        }

        if (!reenabled && !originChanged && !shadowOriginChanged && !_forceRebuildImmediate
            && (nowSeconds - _lastRebuildTimeSeconds) < MinRebuildIntervalSeconds)
        {
            return;
        }

        _lastRebuildTimeSeconds = nowSeconds;
        _forceRebuildImmediate = false;

        _hasOrigin = true;
        _lastOriginXMeters = originXMeters;
        _lastOriginZMeters = originZMeters;
        if (originChanged)
            RebaseOrigin(originXMeters, originZMeters);
        _hasFocus = true;
        _lastFocusWorldXMeters = focusWorldXMeters;
        _lastFocusWorldZMeters = focusWorldZMeters;
        _lastRevision = revision;

        double focusSurfY = sampleSurfaceYMeters(focusWorldXMeters, focusWorldZMeters);
        float fallbackMinY = double.IsFinite(focusSurfY) ? (float)focusSurfY - 32.0f : -200.0f;
        _multiMeshInstance.CustomAabb = new Aabb(
            new Vector3(
                (float)(focusWorldXMeters - originXMeters - 32.0),
                fallbackMinY,
                (float)(focusWorldZMeters - originZMeters - 32.0)),
            new Vector3(64.0f, 64.0f, 64.0f));

        if (field.ActiveTrackCount == 0)
        {
            _visibleClodCount = 0;
            _shadowEmitterCount = 0;
            _multiMesh.VisibleInstanceCount = 0;
            ClearClodShadowMapIfNeeded();
            SyncTerrainClodShadowBinding();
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
            _visibleClodCount = 0;
            _shadowEmitterCount = 0;
            _multiMesh.VisibleInstanceCount = 0;
            ClearClodShadowMapIfNeeded();
            SyncTerrainClodShadowBinding();
            return;
        }

        float clampedFreshness = Math.Clamp(snowFreshness, 0.0f, 1.0f);
        float countScale = MathF.Max(0.0f, Tuning.CountScale);
        float tuneSizeScale = MathF.Max(0.05f, Tuning.SizeScale);
        float spreadScale = MathF.Max(0.15f, Tuning.SpreadScale);
        float downslopeSpreadScale = MathF.Max(0.15f, Tuning.DownslopeSpreadScale);
        float slabChance = Math.Clamp(Tuning.SlabChance, 0.0f, 1.0f);
        float embedFrac = Math.Clamp(Tuning.EmbedFrac, 0.0f, 0.85f);
        float fluffyClodScale = MathF.Max(0.0f, Tuning.FluffyClodScale);

        int clodIdx = 0;
        float minClodYMeters = float.PositiveInfinity;
        float maxClodYMeters = float.NegativeInfinity;

        for (int i = 0; i < _scratchStamps.Count && clodIdx < MaxClods; i++)
        {
            SnowTrackStamp stamp = _scratchStamps[i];
            float depthMeters = Math.Clamp((float)stamp.DepthMeters.Meters().ToDisplayDouble(), 0.0f, 1.10f);
            float rimMeters = Math.Clamp((float)stamp.RimHeightMeters.Meters().ToDisplayDouble(), 0.0f, 0.16f);
            float posthole = Math.Clamp((float)stamp.PostholeIntensityFrac.ToDisplayDouble(), 0.0f, 1.0f);
            if (rimMeters <= 0.006f || (depthMeters <= 0.08f && posthole <= 0.10f))
                continue;

            float densityKgPerM3 = Math.Clamp((float)stamp.SnowDensityKgPerM3.KgPerM3().ToDisplayDouble(), 50.0f, 650.0f);
            float fluffyT = 1.0f - GodotMath.SmoothStep01(160.0f, 300.0f, densityKgPerM3);
            bool isFluffyStamp = fluffyT > SnowTracks3D.FluffyRegimeCutoff;
            if (isFluffyStamp && fluffyClodScale <= 0.001f)
                continue;

            float cohesiveClodT = GodotMath.SmoothStep01(190.0f, 290.0f, densityKgPerM3)
                * (1.0f - GodotMath.SmoothStep01(380.0f, 480.0f, densityKgPerM3));
            float denseCleanT = GodotMath.SmoothStep01(380.0f, 480.0f, densityKgPerM3);
            float sharpness = Math.Clamp((float)stamp.EdgeSharpnessFrac.ToDisplayDouble(), 0.0f, 1.0f);
            float weatherScale = GodotMath.SmoothStep01(0.006f, 0.040f, rimMeters) * (0.45f + 0.55f * sharpness);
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
            float steepnessT = GodotMath.SmoothStep01(0.12f, 0.45f, slopeMag);
            bool isSteepSlope = !isFluffyStamp && steepnessT > 0.25f;

            uint stampHash = GodotMath.HashGridCoords2D((int)Math.Round(worldX * 50.0), (int)Math.Round(worldZ * 50.0), 0x9E3779B9u);
            float cohesiveCount = 34.0f + (stampHash % 15u);
            float denseCount = isSteepSlope ? (24.0f + (stampHash % 13u)) : (14.0f + (stampHash % 9u));
            float regimeWeightSum = cohesiveClodT + denseCleanT;
            float blendedCount;
            if (isFluffyStamp)
            {
                // Soft rounded powder clumps along outer powder shoulders when FluffyClodScale > 0.
                blendedCount = (22.0f + (stampHash % 14u)) * fluffyClodScale;
            }
            else
            {
                blendedCount = regimeWeightSum > 1e-4f
                    ? (cohesiveClodT * cohesiveCount + denseCleanT * denseCount) / regimeWeightSum
                    : cohesiveCount;
                if (isSteepSlope)
                    blendedCount = denseCount;
                blendedCount *= 1.0f - GodotMath.SmoothStep01(0.30f, 0.55f, fluffyT);
            }
            int targetCount = Math.Max(0, (int)MathF.Round(blendedCount * countScale));
            if (targetCount == 0)
                continue;

            float lengthMeters = isSteepSlope
                ? 0.30f
                : Math.Clamp(GodotMath.Lerp(0.34f, 0.44f, GodotMath.SmoothStep01(0.08f, 0.58f, depthMeters)), 0.34f, 0.44f);
            float widthMeters = isSteepSlope
                ? 0.19f
                : Math.Clamp(GodotMath.Lerp(0.22f, 0.28f, GodotMath.SmoothStep01(0.08f, 0.58f, depthMeters)) * GodotMath.Lerp(1.0f, 0.90f, denseCleanT), 0.22f, 0.28f);

            float yaw = (float)stamp.YawRadians.Radians().ToDisplayDouble();
            float sinY = MathF.Sin(yaw);
            float cosY = MathF.Cos(yaw);
            Vector3 slopeNormal = new Vector3(-gxSlope, 1.0f, -gzSlope).Normalized();
            Vector3 refFwd = MathF.Abs(slopeNormal.Z) < 0.9f ? Vector3.Forward : Vector3.Right;
            Vector3 slopeTangent = refFwd.Cross(slopeNormal).Normalized();
            Vector3 slopeBitangent = slopeTangent.Cross(slopeNormal).Normalized();

            var ctx = new StampContext(
                worldX, worldZ, gxSlope, gzSlope, downX, downZ,
                -sinY, -cosY, cosY, -sinY, stamp.IsRightFoot ? 1.0f : -1.0f,
                lengthMeters * 0.5f, widthMeters * 0.5f,
                GodotMath.Lerp(1.10f, 1.04f, denseCleanT * 0.75f),
                0.055f * GodotMath.SmoothStep01(0.18f, 0.45f, slopeMag),
                denseCleanT, weatherScale, isSteepSlope, isFluffyStamp, stampHash,
                new Basis(slopeTangent, slopeNormal, slopeBitangent));

            for (int c = 0; c < targetCount && clodIdx < MaxClods; c++)
            {
                int clusterIdx = c / 3;
                uint clusterHash = GodotMath.MixHash(stampHash ^ (uint)(clusterIdx * 0x9E3779B9u + 0x517CC1B7u));
                uint clodHash = GodotMath.MixHash(stampHash ^ (uint)(c * 0x45D9F3Bu + 0x165667B1u));

                ClodPlacement placement;
                if (isSteepSlope)
                    placement = PlaceSteepSlopeClod(in ctx, c, clusterHash, clodHash, spreadScale, downslopeSpreadScale, slabChance);
                else if (isFluffyStamp)
                    placement = PlaceFluffyPowderClod(in ctx, clusterHash, clodHash, spreadScale);
                else
                    placement = PlaceCohesivePostholeClod(in ctx, clusterHash, clodHash, spreadScale, slabChance);

                if (!TryResolvePitClearance(in ctx, placement, tracks3D, out double resolvedX, out double resolvedZ, out float floorDepthMeters))
                    continue;

                if (EmitClodInstance(
                    clodIdx, in ctx, placement, resolvedX, resolvedZ, floorDepthMeters,
                    clodHash, focusWorldXMeters, focusWorldZMeters, originXMeters, originZMeters,
                    clampedFreshness, tuneSizeScale, embedFrac,
                    sampleSurfaceYMeters, tracks3D, sampleCanopyShade,
                    ref minClodYMeters, ref maxClodYMeters))
                {
                    clodIdx++;
                }
            }
        }

        if (clodIdx > 0 && float.IsFinite(minClodYMeters) && float.IsFinite(maxClodYMeters))
        {
            float aabbMinY = minClodYMeters - 6.0f;
            float aabbHeight = MathF.Max(16.0f, (maxClodYMeters - minClodYMeters) + 12.0f);
            _multiMeshInstance.CustomAabb = new Aabb(
                new Vector3(
                    (float)(focusWorldXMeters - originXMeters - 32.0),
                    aabbMinY,
                    (float)(focusWorldZMeters - originZMeters - 32.0)),
                new Vector3(64.0f, aabbHeight, 64.0f));
        }

        _visibleClodCount = clodIdx;
        _shadowEmitterCount = clodIdx;
        _multiMesh.VisibleInstanceCount = _visibleClodCount;
        if (tracks3D != null)
            RasterizeClodShadows(tracks3D);
        SyncTerrainClodShadowBinding();
    }

    private static ClodPlacement PlaceSteepSlopeClod(
        in StampContext ctx,
        int clodIndex,
        uint clusterHash,
        uint clodHash,
        float spreadScale,
        float downslopeSpreadScale,
        float slabChance)
    {
        float clusterDistFrac = GodotMath.HashUnit(GodotMath.MixHash(clusterHash ^ 0x27D4EB2Fu));
        float clusterAlongFrac = GodotMath.HashUnit(GodotMath.MixHash(clusterHash ^ 0xA5A5A5A5u));
        float scaleMix = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x7F4A7C15u));
        float distRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x1B873593u));
        float alongRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0xA5A5A5A5u));
        float sizeXRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x85EBCA6Bu));
        float sizeYRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0xC2B2AE35u));
        float sizeZRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x9E3779B9u));
        float tierRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x13579BDFu));

        // 2-4 small kicked crumbs right along outer bench floor edge + gravity-sorted downslope tumble fan.
        int benchCrumbCount = 2 + (int)(ctx.StampHash % 3u);
        float tangX = -ctx.DownZ;
        float tangZ = ctx.DownX;

        if (clodIndex < benchCrumbCount)
        {
            float tangOff = (alongRoll - 0.5f) * 0.34f;
            float dEdge = GodotMath.Lerp(0.06f, 0.16f, distRoll);
            double x = ctx.WorldXMeters + ctx.DownX * dEdge + tangX * tangOff;
            double z = ctx.WorldZMeters + ctx.DownZ * dEdge + tangZ * tangOff;
            float baseXZ = GodotMath.Lerp(0.030f, 0.052f, scaleMix);
            float sx = baseXZ * GodotMath.Lerp(0.84f, 1.16f, sizeXRoll);
            float sz = baseXZ * GodotMath.Lerp(0.84f, 1.16f, sizeZRoll);
            float sy = Math.Clamp(0.5f * (sx + sz) * GodotMath.Lerp(0.62f, 0.86f, sizeYRoll), 0.020f, 0.044f);
            return new ClodPlacement(x, z, sx, sy, sz, isBenchFloorCrumb: true, isRimClod: false);
        }

        float bigCutoff = Math.Clamp(slabChance, 0.05f, 0.45f);
        bool isBigBall = tierRoll < bigCutoff;
        bool isSmallCrumb = !isBigBall && tierRoll >= (bigCutoff + (1.0f - bigCutoff) * 0.45f);

        float minDownMeters = isBigBall ? 0.08f : (isSmallCrumb ? 0.24f : 0.14f);
        float maxDownMeters = isBigBall
            ? MathF.Min(0.85f, 0.56f * downslopeSpreadScale)
            : (isSmallCrumb
                ? MathF.Min(1.75f, 1.18f * downslopeSpreadScale)
                : MathF.Min(1.30f, 0.88f * downslopeSpreadScale));

        float clusterTang = GodotMath.Lerp(-0.52f, 0.52f, clusterAlongFrac) * spreadScale;
        float clusterDown = GodotMath.Lerp(
            minDownMeters,
            MathF.Max(minDownMeters + 0.12f, maxDownMeters * 0.90f),
            clusterDistFrac * clusterDistFrac * 0.32f + clusterDistFrac * 0.68f);
        float tangJitter = clusterTang + (alongRoll - 0.5f) * 0.34f * spreadScale;
        float dDown = Math.Clamp(
            clusterDown + (distRoll - 0.5f) * 0.26f * downslopeSpreadScale,
            0.08f,
            MathF.Min(1.75f, MathF.Max(0.56f, maxDownMeters)));
        double wx = ctx.WorldXMeters + ctx.DownX * dDown + tangX * tangJitter;
        double wz = ctx.WorldZMeters + ctx.DownZ * dDown + tangZ * tangJitter;

        float rawX, rawY, rawZ;
        if (isBigBall)
        {
            float ballXZ = GodotMath.Lerp(0.090f, 0.160f, scaleMix);
            rawX = ballXZ * GodotMath.Lerp(0.88f, 1.14f, sizeXRoll);
            rawZ = ballXZ * GodotMath.Lerp(0.84f, 1.12f, sizeZRoll);
            rawY = Math.Clamp(0.5f * (rawX + rawZ) * GodotMath.Lerp(0.68f, 0.90f, sizeYRoll), 0.058f, 0.128f);
        }
        else if (isSmallCrumb)
        {
            float baseXZ = GodotMath.Lerp(0.028f, 0.060f, scaleMix);
            rawX = baseXZ * GodotMath.Lerp(0.84f, 1.16f, sizeXRoll);
            rawZ = baseXZ * GodotMath.Lerp(0.84f, 1.16f, sizeZRoll);
            rawY = Math.Clamp(0.5f * (rawX + rawZ) * GodotMath.Lerp(0.68f, 0.92f, sizeYRoll), 0.020f, 0.052f);
        }
        else
        {
            float baseXZ = GodotMath.Lerp(0.055f, 0.095f, scaleMix);
            rawX = baseXZ * GodotMath.Lerp(0.84f, 1.16f, sizeXRoll);
            rawZ = baseXZ * GodotMath.Lerp(0.82f, 1.16f, sizeZRoll);
            rawY = Math.Clamp(0.5f * (rawX + rawZ) * GodotMath.Lerp(0.68f, 0.92f, sizeYRoll), 0.038f, 0.082f);
        }
        return new ClodPlacement(wx, wz, rawX, rawY, rawZ, isBenchFloorCrumb: false, isRimClod: false);
    }

    private static ClodPlacement PlaceFluffyPowderClod(
        in StampContext ctx,
        uint clusterHash,
        uint clodHash,
        float spreadScale)
    {
        float clusterDistFrac = GodotMath.HashUnit(GodotMath.MixHash(clusterHash ^ 0x27D4EB2Fu));
        float clusterAlongFrac = GodotMath.HashUnit(GodotMath.MixHash(clusterHash ^ 0xA5A5A5A5u));
        float scaleMix = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x7F4A7C15u));
        float distRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x1B873593u));
        float alongRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0xA5A5A5A5u));
        float sizeXRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x85EBCA6Bu));
        float sizeYRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0xC2B2AE35u));
        float sizeZRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x9E3779B9u));
        float tierRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x13579BDFu));

        // Soft rounded powder clumps spilled strictly along the outer collapsed shoulder of each leg lane.
        float anchorFwd = (clusterAlongFrac - 0.5f) * 0.72f + (alongRoll - 0.5f) * 0.24f;
        float outerLat = (0.44f + GodotMath.Lerp(0.04f, 0.54f, clusterDistFrac * 0.60f + distRoll * 0.40f) * spreadScale) * ctx.LatSign;
        double wx = ctx.WorldXMeters + ctx.FwdX * anchorFwd + ctx.RightX * outerLat;
        double wz = ctx.WorldZMeters + ctx.FwdZ * anchorFwd + ctx.RightZ * outerLat;

        bool isFineFluffy = tierRoll < 0.55f;
        float baseXZ = isFineFluffy ? GodotMath.Lerp(0.030f, 0.062f, scaleMix) : GodotMath.Lerp(0.062f, 0.110f, scaleMix);
        float rawX = baseXZ * GodotMath.Lerp(0.86f, 1.14f, sizeXRoll);
        float rawZ = baseXZ * GodotMath.Lerp(0.86f, 1.14f, sizeZRoll);
        float rawY = Math.Clamp(0.5f * (rawX + rawZ) * GodotMath.Lerp(0.64f, 0.86f, sizeYRoll), 0.022f, 0.088f);
        return new ClodPlacement(wx, wz, rawX, rawY, rawZ, isBenchFloorCrumb: false, isRimClod: false);
    }

    private static ClodPlacement PlaceCohesivePostholeClod(
        in StampContext ctx,
        uint clusterHash,
        uint clodHash,
        float spreadScale,
        float slabChance)
    {
        float clusterAngleFrac = GodotMath.HashUnit(clusterHash);
        float clusterDistFrac = GodotMath.HashUnit(GodotMath.MixHash(clusterHash ^ 0x27D4EB2Fu));
        float clusterAlongFrac = GodotMath.HashUnit(GodotMath.MixHash(clusterHash ^ 0xA5A5A5A5u));
        float clusterModeFrac = GodotMath.HashUnit(GodotMath.MixHash(clusterHash ^ 0x7F4A7C15u));
        float scaleMix = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x7F4A7C15u));
        float angleRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x27D4EB2Fu));
        float distRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x1B873593u));
        float alongRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0xA5A5A5A5u));
        float sizeXRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x85EBCA6Bu));
        float sizeYRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0xC2B2AE35u));
        float sizeZRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x9E3779B9u));
        float tierRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x13579BDFu));

        float clodProb = Math.Clamp(slabChance * 0.75f, 0.05f, 0.30f);
        bool isFineCrumble = tierRoll < 0.50f;
        bool isCoarseClod = !isFineCrumble && tierRoll >= (1.0f - clodProb);
        bool dragShoulder = !isCoarseClod && clusterModeFrac < 0.36f;

        double wx, wz;
        if (dragShoulder)
        {
            float anchorFwd = GodotMath.Lerp(ctx.HalfLengthMeters * 0.42f, ctx.HalfLengthMeters * 1.65f * spreadScale, clusterAlongFrac);
            float side = clusterAngleFrac < 0.5f ? -1.0f : 1.0f;
            float maxLat = isFineCrumble ? 0.40f : 0.23f;
            float anchorLat = side * (ctx.HalfWidthMeters * 0.94f + GodotMath.Lerp(0.015f, maxLat, clusterDistFrac * clusterDistFrac * 0.55f + distRoll * 0.45f) * spreadScale);
            float cFwd = anchorFwd + (alongRoll - 0.5f) * 0.14f * spreadScale;
            float cLat = anchorLat + (distRoll - 0.5f) * 0.09f * spreadScale;
            wx = ctx.WorldXMeters + ctx.FwdX * cFwd + ctx.RightX * (cLat * ctx.LatSign);
            wz = ctx.WorldZMeters + ctx.FwdZ * cFwd + ctx.RightZ * (cLat * ctx.LatSign);
        }
        else
        {
            float anchorAngle = (clusterAngleFrac - 0.5f) * MathF.Tau;
            if (isCoarseClod)
                anchorAngle *= 0.78f;
            float rimAngle = anchorAngle + (angleRoll - 0.5f) * (isFineCrumble ? 0.44f : 0.30f);
            float radialClearance = MathF.Sqrt(
                MathF.Pow(MathF.Cos(rimAngle) * ctx.HalfLengthMeters * ctx.PitOuter, 2.0f)
                + MathF.Pow(MathF.Sin(rimAngle) * ctx.HalfWidthMeters * ctx.PitOuter, 2.0f));
            float rimDist = isCoarseClod
                ? GodotMath.Lerp(0.008f, 0.09f, clusterDistFrac * 0.55f + distRoll * 0.45f) * spreadScale
                : (isFineCrumble
                    ? GodotMath.Lerp(0.015f, 0.42f, clusterDistFrac * clusterDistFrac * 0.55f + distRoll * 0.45f) * spreadScale
                    : GodotMath.Lerp(0.012f, 0.24f, clusterDistFrac * 0.60f + distRoll * 0.40f) * spreadScale);
            float rTotal = Math.Clamp(radialClearance + rimDist, 0.12f, MathF.Max(0.42f, 0.76f * spreadScale));
            float cFwd = MathF.Cos(rimAngle) * rTotal;
            float cRight = MathF.Sin(rimAngle) * rTotal;
            wx = ctx.WorldXMeters - ctx.DownX * ctx.UphillShiftMeters + ctx.FwdX * cFwd + ctx.RightX * (cRight * ctx.LatSign);
            wz = ctx.WorldZMeters - ctx.DownZ * ctx.UphillShiftMeters + ctx.FwdZ * cFwd + ctx.RightZ * (cRight * ctx.LatSign);
        }

        float rawX, rawY, rawZ;
        if (isCoarseClod)
        {
            rawX = GodotMath.Lerp(0.110f, 0.180f, scaleMix);
            rawZ = Math.Clamp(rawX * GodotMath.Lerp(0.72f, 0.96f, sizeZRoll), 0.090f, 0.170f);
            rawY = GodotMath.Lerp(0.058f, 0.105f, sizeYRoll);
        }
        else if (isFineCrumble)
        {
            float baseXZ = GodotMath.Lerp(0.025f, 0.055f, scaleMix);
            rawX = baseXZ * GodotMath.Lerp(0.84f, 1.16f, sizeXRoll);
            rawZ = baseXZ * GodotMath.Lerp(0.84f, 1.16f, sizeZRoll);
            rawY = Math.Clamp(baseXZ * GodotMath.Lerp(0.66f, 0.92f, sizeYRoll), 0.018f, 0.048f);
        }
        else
        {
            float baseXZ = GodotMath.Lerp(0.055f, 0.115f, scaleMix);
            rawX = Math.Clamp(baseXZ * GodotMath.Lerp(0.82f, 1.18f, sizeXRoll), 0.052f, 0.118f);
            rawZ = Math.Clamp(baseXZ * GodotMath.Lerp(0.80f, 1.18f, sizeZRoll), 0.050f, 0.115f);
            rawY = Math.Clamp(0.5f * (rawX + rawZ) * GodotMath.Lerp(0.66f, 0.92f, sizeYRoll), 0.038f, 0.094f);
        }
        return new ClodPlacement(wx, wz, rawX, rawY, rawZ, isBenchFloorCrumb: false, isRimClod: isCoarseClod);
    }

    private static bool TryResolvePitClearance(
        in StampContext ctx,
        in ClodPlacement placement,
        SnowTracks3D? tracks3D,
        out double clodWorldXMeters,
        out double clodWorldZMeters,
        out float floorDepthMeters)
    {
        clodWorldXMeters = placement.WorldXMeters;
        clodWorldZMeters = placement.WorldZMeters;
        floorDepthMeters = 0.0f;

        if (placement.IsBenchFloorCrumb)
        {
            floorDepthMeters = tracks3D != null ? tracks3D.SampleNearDepthMeters(clodWorldXMeters, clodWorldZMeters) : 0.0f;
            return floorDepthMeters > 0.012f && floorDepthMeters < 0.26f;
        }

        if (IsOverPitDropoff(tracks3D, clodWorldXMeters, clodWorldZMeters))
            return false;

        float dotDown = (float)(clodWorldXMeters - ctx.WorldXMeters) * ctx.DownX + (float)(clodWorldZMeters - ctx.WorldZMeters) * ctx.DownZ;
        if (ctx.IsSteepSlope && dotDown <= 0.04f)
            return false;

        float relPitX = (float)(clodWorldXMeters - (ctx.WorldXMeters - ctx.DownX * ctx.UphillShiftMeters));
        float relPitZ = (float)(clodWorldZMeters - (ctx.WorldZMeters - ctx.DownZ * ctx.UphillShiftMeters));
        float uFwdPit = relPitX * ctx.FwdX + relPitZ * ctx.FwdZ;
        float uRightPit = (relPitX * ctx.RightX + relPitZ * ctx.RightZ) * ctx.LatSign;
        float nx = uRightPit / ctx.HalfWidthMeters;
        float ny = uFwdPit / ctx.HalfLengthMeters;
        float rNorm = MathF.Sqrt(nx * nx + ny * ny);
        if (rNorm < ctx.PitOuter * 1.02f)
        {
            if (rNorm < 1e-4f)
                return false;
            float pushScale = (ctx.PitOuter * 1.05f) / rNorm;
            float pushedRight = uRightPit * pushScale * ctx.LatSign;
            float pushedFwd = uFwdPit * pushScale;
            clodWorldXMeters = ctx.WorldXMeters - ctx.DownX * ctx.UphillShiftMeters + ctx.FwdX * pushedFwd + ctx.RightX * pushedRight;
            clodWorldZMeters = ctx.WorldZMeters - ctx.DownZ * ctx.UphillShiftMeters + ctx.FwdZ * pushedFwd + ctx.RightZ * pushedRight;
            if (ctx.IsSteepSlope && ((float)(clodWorldXMeters - ctx.WorldXMeters) * ctx.DownX + (float)(clodWorldZMeters - ctx.WorldZMeters) * ctx.DownZ) <= 0.04f)
                return false;
            if (IsOverPitDropoff(tracks3D, clodWorldXMeters, clodWorldZMeters))
                return false;
        }

        return true;
    }

    private bool EmitClodInstance(
        int clodIdx,
        in StampContext ctx,
        in ClodPlacement placement,
        double clodWorldXMeters,
        double clodWorldZMeters,
        float floorDepthMeters,
        uint clodHash,
        double focusWorldXMeters,
        double focusWorldZMeters,
        double originXMeters,
        double originZMeters,
        float clampedFreshness,
        float tuneSizeScale,
        float embedFrac,
        Func<double, double, double> sampleSurfaceYMeters,
        SnowTracks3D? tracks3D,
        Func<double, double, float>? sampleCanopyShade,
        ref float minClodYMeters,
        ref float maxClodYMeters)
    {
        // Full scale within DistanceTaperStartMeters (7 m), tapering smoothly to 0 at DistanceTaperEndMeters (13.5 m).
        double dFocusX = clodWorldXMeters - focusWorldXMeters;
        double dFocusZ = clodWorldZMeters - focusWorldZMeters;
        float focusDistMeters = MathF.Sqrt((float)(dFocusX * dFocusX + dFocusZ * dFocusZ));
        if (focusDistMeters >= DistanceTaperEndMeters)
            return false;
        float distTaper = 1.0f - GodotMath.SmoothStep01(DistanceTaperStartMeters, DistanceTaperEndMeters, focusDistMeters);
        if (distTaper <= 0.02f)
            return false;

        float rimLiftMeters = tracks3D != null ? tracks3D.SampleNearRimMeters(clodWorldXMeters, clodWorldZMeters) : 0.0f;
        float sizeScale = (ctx.IsSteepSlope ? 1.0f : GodotMath.Lerp(1.0f, 0.92f, ctx.DenseCleanT))
            * MathF.Max(0.88f, ctx.WeatherScale)
            * (0.94f + 0.06f * clampedFreshness)
            * tuneSizeScale
            * distTaper;
        float sizeX = placement.RawSizeXMeters * sizeScale;
        float sizeY = placement.RawSizeYMeters * sizeScale;
        float sizeZ = placement.RawSizeZMeters * sizeScale;
        if (sizeX < 0.012f || sizeY < 0.010f || sizeZ < 0.012f)
            return false;

        double surfY = sampleSurfaceYMeters(clodWorldXMeters, clodWorldZMeters);
        if (!double.IsFinite(surfY))
            return false;

        float sizeYRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0xC2B2AE35u));
        float rotXRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x517CC1B7u));
        float rotYRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x3C6EF372u));
        float rotZRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0xBB67AE85u));
        float toneRoll = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x6A09E667u));

        float effectiveEmbedFrac = embedFrac;
        if (ctx.IsFluffyStamp)
            effectiveEmbedFrac = GodotMath.Lerp(0.56f, 0.66f, sizeYRoll);
        else if (placement.IsRimClod)
            effectiveEmbedFrac = Math.Clamp(MathF.Max(embedFrac, 0.50f) + 0.04f * sizeYRoll, 0.48f, 0.60f);
        else if (ctx.IsSteepSlope)
            effectiveEmbedFrac = Math.Clamp(MathF.Max(embedFrac, 0.46f), 0.0f, 0.85f);

        float posYMeters = (float)surfY - floorDepthMeters + rimLiftMeters + sizeY * (0.5f - effectiveEmbedFrac);
        if (posYMeters < minClodYMeters) minClodYMeters = posYMeters;
        if (posYMeters > maxClodYMeters) maxClodYMeters = posYMeters;

        Basis yawSpin = new Basis(Vector3.Up, rotYRoll * MathF.Tau);
        Basis tinyTilt = Basis.FromEuler(new Vector3((rotXRoll - 0.5f) * 0.42f, 0.0f, (rotZRoll - 0.5f) * 0.42f));
        Basis basis = (ctx.SlopeAlign * yawSpin * tinyTilt) * Basis.FromScale(new Vector3(sizeX, sizeY, sizeZ));
        Vector3 localPos = new Vector3(
            (float)(clodWorldXMeters - originXMeters),
            posYMeters,
            (float)(clodWorldZMeters - originZMeters));

        _multiMesh.SetInstanceTransform(clodIdx, new Transform3D(basis, localPos));

        // Deterministic world-anchored custom data so clod lobe deformation and micro-grain stay
        // invariant across CopyNearby() repacks and 1 m recenter shifts (never driven by INSTANCE_ID).
        float seedA = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x243F6A88u));
        float seedB = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x85A308D3u));
        float lobeMix = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x13198A2Eu));
        float squash = GodotMath.HashUnit(GodotMath.MixHash(clodHash ^ 0x03707344u));
        _multiMesh.SetInstanceCustomData(clodIdx, new Color(seedA, seedB, lobeMix, squash));

        float colorTone = GodotMath.Lerp(0.97f, 1.00f, toneRoll);
        float canopyShade = sampleCanopyShade != null
            ? Math.Clamp(sampleCanopyShade(clodWorldXMeters, clodWorldZMeters), 0.0f, 1.0f)
            : 0.0f;
        float shadeT = canopyShade * 0.72f;
        _multiMesh.SetInstanceColor(
            clodIdx,
            new Color(
                colorTone * GodotMath.Lerp(1.0f, 0.58f, shadeT),
                colorTone * GodotMath.Lerp(1.0f, 0.65f, shadeT),
                colorTone * GodotMath.Lerp(1.0f, 0.76f, shadeT)));

        _shadowEmitters[clodIdx] = new ShadowEmitter
        {
            WorldXMeters = clodWorldXMeters,
            WorldZMeters = clodWorldZMeters,
            RadiusMeters = 0.5f * MathF.Max(sizeX, sizeZ),
            ExposedHeightMeters = MathF.Max(0.025f, sizeY * (1.0f - effectiveEmbedFrac * 0.55f)),
            GxSlope = ctx.GxSlope,
            GzSlope = ctx.GzSlope,
        };
        return true;
    }

    private void ClearClodShadowMapIfNeeded()
    {
        if (_shadowLastUploadedEmpty)
            return;
        ClearPreviousShadowDirtyRect();
        _shadowImage.SetData(ClodShadowTexSize, ClodShadowTexSize, false, Image.Format.R8, _shadowBytes);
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
                Array.Clear(_shadowBytes, gz * ClodShadowTexSize + _prevShadowMinX, spanX);
        }
        _hasShadowDirtyRect = false;
    }

    private void RasterizeClodShadows(SnowTracks3D? tracks3D)
    {
        if (tracks3D == null || _shadowEmitterCount <= 0)
        {
            ClearClodShadowMapIfNeeded();
            return;
        }

        double originX = tracks3D.NearOriginWorldXMeters;
        double originZ = tracks3D.NearOriginWorldZMeters;
        Vector3 dirToSun = _sunDirToLight;
        float horizLen = MathF.Sqrt(dirToSun.X * dirToSun.X + dirToSun.Z * dirToSun.Z);
        float dirX = horizLen > 1e-4f ? -dirToSun.X / horizLen : -1.0f;
        float dirZ = horizLen > 1e-4f ? -dirToSun.Z / horizLen : 0.0f;

        ClearPreviousShadowDirtyRect();

        int dirtyMinX = ClodShadowTexSize;
        int dirtyMinZ = ClodShadowTexSize;
        int dirtyMaxX = -1;
        int dirtyMaxZ = -1;

        for (int i = 0; i < _shadowEmitterCount; i++)
        {
            ShadowEmitter em = _shadowEmitters[i];
            float relX = (float)(em.WorldXMeters - originX);
            float relZ = (float)(em.WorldZMeters - originZ);
            if (relX < -0.6f || relX > ClodShadowSpanMeters + 0.6f
                || relZ < -0.6f || relZ > ClodShadowSpanMeters + 0.6f)
                continue;

            float r = em.RadiusMeters;
            float h = em.ExposedHeightMeters;
            float effectiveSunSin = MathF.Max(0.24f, dirToSun.Y - em.GxSlope * dirToSun.X - em.GzSlope * dirToSun.Z);
            float projLen = horizLen > 1e-4f
                ? Math.Clamp((h * horizLen / effectiveSunSin) * 1.65f, 0.06f, 0.48f)
                : 0.0f;

            float rBase = MathF.Max(r * 0.95f, 0.018f);
            float rOuter = MathF.Max(r * 1.18f, 0.026f);
            float sizeGain = GodotMath.SmoothStep01(0.008f, 0.022f, r) * 0.30f + 0.70f;

            float endX = relX + dirX * projLen;
            float endZ = relZ + dirZ * projLen;
            float minXWorld = MathF.Min(relX, endX) - rOuter * 1.04f;
            float maxXWorld = MathF.Max(relX, endX) + rOuter * 1.04f;
            float minZWorld = MathF.Min(relZ, endZ) - rOuter * 1.04f;
            float maxZWorld = MathF.Max(relZ, endZ) + rOuter * 1.04f;

            int rawMinX = (int)MathF.Floor(minXWorld * ClodShadowInvStepMeters);
            int rawMaxX = (int)MathF.Ceiling(maxXWorld * ClodShadowInvStepMeters);
            int rawMinZ = (int)MathF.Floor(minZWorld * ClodShadowInvStepMeters);
            int rawMaxZ = (int)MathF.Ceiling(maxZWorld * ClodShadowInvStepMeters);
            if (rawMaxX < 0 || rawMinX >= ClodShadowTexSize || rawMaxZ < 0 || rawMinZ >= ClodShadowTexSize)
                continue;

            int minX = Math.Max(0, rawMinX);
            int maxX = Math.Min(ClodShadowTexSize - 1, rawMaxX);
            int minZ = Math.Max(0, rawMinZ);
            int maxZ = Math.Min(ClodShadowTexSize - 1, rawMaxZ);

            if (minX < dirtyMinX) dirtyMinX = minX;
            if (minZ < dirtyMinZ) dirtyMinZ = minZ;
            if (maxX > dirtyMaxX) dirtyMaxX = maxX;
            if (maxZ > dirtyMaxZ) dirtyMaxZ = maxZ;

            for (int gz = minZ; gz <= maxZ; gz++)
            {
                float pz = (gz + 0.5f) * ClodShadowStepMeters;
                float vz = pz - relZ;
                int row = gz * ClodShadowTexSize;
                for (int gx = minX; gx <= maxX; gx++)
                {
                    float px = (gx + 0.5f) * ClodShadowStepMeters;
                    float vx = px - relX;

                    float along = vx * dirX + vz * dirZ;
                    float t = projLen > 1e-4f ? Math.Clamp(along / projLen, 0.0f, 1.0f) : 0.0f;
                    float dx = vx - dirX * (projLen * t);
                    float dz = vz - dirZ * (projLen * t);
                    float d = MathF.Sqrt(dx * dx + dz * dz);

                    float rHereOuter = rOuter * GodotMath.Lerp(1.02f, 0.86f, t);
                    if (d >= rHereOuter)
                        continue;

                    float rHereCore = MathF.Min(rHereOuter * 0.82f, rBase * GodotMath.Lerp(0.95f, 0.68f, t));
                    float radial = 1.0f - GodotMath.SmoothStep01(rHereCore, rHereOuter, d);
                    float alongFade = GodotMath.Lerp(1.0f, 0.82f, t * t);
                    byte bVal = GodotMath.UnitFloatToByte(radial * alongFade * sizeGain);
                    int idx = row + gx;
                    if (bVal > _shadowBytes[idx])
                        _shadowBytes[idx] = bVal;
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

        _shadowImage.SetData(ClodShadowTexSize, ClodShadowTexSize, false, Image.Format.R8, _shadowBytes);
        _shadowTexture.Update(_shadowImage);
        _lastBakedSunDir = dirToSun;
        _lastShadowOriginXMeters = originX;
        _lastShadowOriginZMeters = originZ;
        _hasBakedShadow = true;
        _shadowLastUploadedEmpty = false;
    }

    private static bool IsOverPitDropoff(SnowTracks3D? tracks3D, double worldXMeters, double worldZMeters)
    {
        if (tracks3D == null)
            return false;
        if (tracks3D.SampleNearDepthMeters(worldXMeters, worldZMeters) > 0.025f)
            return true;
        const double MarginMeters = 0.035;
        if (tracks3D.SampleNearDepthMeters(worldXMeters + MarginMeters, worldZMeters) > 0.055f) return true;
        if (tracks3D.SampleNearDepthMeters(worldXMeters - MarginMeters, worldZMeters) > 0.055f) return true;
        if (tracks3D.SampleNearDepthMeters(worldXMeters, worldZMeters + MarginMeters) > 0.055f) return true;
        if (tracks3D.SampleNearDepthMeters(worldXMeters, worldZMeters - MarginMeters) > 0.055f) return true;
        return false;
    }

    private static ArrayMesh BuildSnowClodMesh()
    {
        const int LatSegments = 8;
        const int LonSegments = 12;
        int ringVertCount = (LatSegments - 1) * LonSegments;
        int baseVertCount = 2 + ringVertCount;
        int southPoleIdx = baseVertCount - 1;

        var baseVerts = new Vector3[baseVertCount];
        var smoothNormals = new Vector3[baseVertCount];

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
                baseVerts[1 + (lat - 1) * LonSegments + lon] = EvalClumpPoint(theta, phi);
            }
        }
        baseVerts[southPoleIdx] = EvalClumpPoint(MathF.PI, 0.0f);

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
            float ct = GodotMath.SmoothStep01(-0.5f, 0.18f, baseVerts[v].Y);
            float vTone = GodotMath.Lerp(0.96f, 1.00f, ct);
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
}
