using System;
using System.Collections.Generic;
using System.Diagnostics;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Live-tunable scalars for <see cref="SnowTracks3D"/> geometry and snow freshness,
/// exposed via <c>/snow_tracks/tune</c> on <see cref="LiveDevBridge"/>.
/// </summary>
public sealed class SnowTrackVisualTuning
{
    public float WarpAmp { get; set; } = 0.14f;
    public float DragLenScale { get; set; } = 1.0f;
    public float DragDepthScale { get; set; } = 1.0f;
    public float ClodCountScale { get; set; } = 1.0f;
    public float ClodHeightScale { get; set; } = 1.0f;
    public float ClodRadiusScale { get; set; } = 1.0f;
    public float FluffyWidthScale { get; set; } = 1.0f;
    public float FluffyRadiusM { get; set; } = 0.52f;
    public float FluffyWallInner { get; set; } = 0.30f;
    public float FluffyBermHeightM { get; set; } = 0.11f;
    public float FluffyBermWidthScale { get; set; } = 1.75f;
    public int FluffyBlurPasses { get; set; } = 6;
    public float FluffyEdgeWarpM { get; set; } = 0.40f;
    public float FluffyPocketDepthM { get; set; } = 0.0f;
    public float CohesiveWidthScale { get; set; } = 1.0f;
    public float CohesiveLengthScale { get; set; } = 1.0f;
    public float CohesiveWallInner { get; set; } = 0.62f;
    public float CohesiveRimHeightScale { get; set; } = 1.0f;
    public int CohesiveBlurPasses { get; set; } = 2;
    public float CohesiveEdgeNoise { get; set; } = 0.14f;
    public float CohesiveDragScale { get; set; } = 0.46f;
    public float BenchWallInner { get; set; } = 0.25f;
    public int BenchBlurPasses { get; set; } = 3;
    public float BenchPocketDepthM { get; set; } = 0.095f;
    public float BenchEdgeWarpM { get; set; } = 0.12f;
    public float BenchLipHeightScale { get; set; } = 1.0f;
    public float SideSlopeCutScale { get; set; } = 1.15f;
    public float SideSlopeOpenScale { get; set; } = 1.0f;
    public float SideSlopeSpillScale { get; set; } = 1.45f;
    public float SnowFreshness { get; set; } = -1.0f;
}

/// <summary>
/// Renders dynamic science-based 3D snow footprints, postholes, and side-slope kick-step benches
/// into a 2-cascade rolling world-anchored Rgbaf clipmap bound to the terrain snow shader:
/// - Cascade 0 (Near Hero 3D Mesh): 1024x1024 over 20x20 m (1.95 cm/texel), re-centered in 1.0 m steps.
/// - Cascade 1 (Far Trail Clipmap): 1024x1024 over 128x128 m (12.5 cm/texel), re-centered every 6.0 m.
/// </summary>
public sealed class SnowTracks3D
{
    public SnowTrackVisualTuning Tuning { get; } = new SnowTrackVisualTuning();
    public const int NearTextureSize = 1024;
    public const float NearSpanMeters = 20.0f;
    private const float NearStepMeters = NearSpanMeters / NearTextureSize; // 0.01953125 m (1.953 cm/texel)
    private const float NearInvStepMeters = 1.0f / NearStepMeters;
    private const float NearReCenterStepMeters = 1.0f;
    private const double NearReCenterHysteresisMeters = 0.72;
    private const float NearQueryRadiusMeters = 16.0f;

    public const int FarTextureSize = 1024;
    public const float FarSpanMeters = 128.0f;
    private const float FarStepMeters = FarSpanMeters / FarTextureSize; // 0.125 m (12.5 cm/texel)
    private const float FarInvStepMeters = 1.0f / FarStepMeters;
    private const float FarReCenterStepMeters = 6.0f;
    private const float FarQueryRadiusMeters = 92.0f;
    private const double FarThrottleIntervalSeconds = 0.85;

    // R = cavity depression depth (m), G = displaced rim height (m), B = edge sharpness [0..1], A = posthole intensity [0..1].
    private readonly Image _nearImage;
    private readonly ImageTexture _nearTexture;
    private readonly float[] _nearGrid = new float[NearTextureSize * NearTextureSize * 4];
    private readonly float[] _blurScratch = new float[NearTextureSize * NearTextureSize * 2];
    private readonly byte[] _nearBytes = new byte[NearTextureSize * NearTextureSize * 4 * sizeof(float)];
    private readonly List<SnowTrackStamp> _nearScratchStamps = new(512);
    private int[] _nearOrderIndices = new int[512];

    // Reusable per-stamp & dense-spline scratch buffers (zero steady-state GC).
    private const int TileSize = 32;
    private const int TileGridDim = NearTextureSize / TileSize; // 32x32 tiles over 1024x1024
    private const int SplineCoarseStride = 8; // 8 * 0.04 m = 0.32 m coarse search stride
    private const float SplineSampleSpacingMeters = 0.04f;

    private struct StampMeta
    {
        public double WorldX;
        public double WorldZ;
        public float DepthM;
        public float RimM;
        public float FluffyT;
        public float CohesiveClodT;
        public float DenseCleanT;
        public float Sharpness;
        public float Posthole;
        public float GxSlope;
        public float GzSlope;
        public float SlopeMag;
        public float DownX;
        public float DownZ;
        public float SteepnessT;
        public byte Regime; // 0 = cohesive, 1 = fluffy, 2 = side-slope
        public bool IsRightFoot;
    }

    private struct SplineSample
    {
        public float RelX;
        public float RelZ;
        public double WorldX;
        public double WorldZ;
        public double SurfY;
        public float TanX;
        public float TanZ;
        public float RightX;
        public float RightZ;
        public float GxSlope;
        public float GzSlope;
        public float SlopeMag;
        public float DownX;
        public float DownZ;
        public float SteepnessT;
        public float DepthM;
        public float Sharpness;
        public float Posthole;
        public float ArcLenM;
    }

    private StampMeta[] _nearMeta = new StampMeta[512];
    private int[] _nearNextLink = new int[512];
    private int[] _nearPrevLink = new int[512];
    private int[] _nearSameFootNextLink = new int[512];
    private int[] _nearSameFootPrevLink = new int[512];
    private bool[] _nearVisited = new bool[512];
    private double[] _nearSmoothX = new double[512];
    private double[] _nearSmoothZ = new double[512];
    private double[] _nearTmpX = new double[512];
    private double[] _nearTmpZ = new double[512];
    private float[] _nearSmoothD = new float[512];
    private float[] _nearTmpD = new float[512];
    private readonly List<int> _chainIndices = new(256);
    private readonly List<SplineSample> _splineSamples = new(1024);
    private readonly List<int>[] _tileCoarseSpans = new List<int>[TileGridDim * TileGridDim];
    private readonly List<int> _activeTiles = new(512);

    private readonly Image _farImage;
    private readonly ImageTexture _farTexture;
    private readonly float[] _farGrid = new float[FarTextureSize * FarTextureSize * 4];
    private readonly byte[] _farBytes = new byte[FarTextureSize * FarTextureSize * 4 * sizeof(float)];
    private readonly List<SnowTrackStamp> _farScratchStamps = new(2048);
    private int[] _farOrderIndices = new int[2048];

    private bool _materialBound;

    private bool _hasNearOrigin;
    private bool _nearLastUploadedEmpty = true;
    private double _nearOriginWorldXMeters;
    private double _nearOriginWorldZMeters;
    private double _nearLastCenterWorldXMeters;
    private double _nearLastCenterWorldZMeters;
    private int _nearLastRevision = int.MinValue;

    private bool _hasFarOrigin;
    private bool _farLastUploadedEmpty = true;
    private double _farOriginWorldXMeters;
    private double _farOriginWorldZMeters;
    private double _farLastCenterWorldXMeters;
    private double _farLastCenterWorldZMeters;
    private int _farLastRevision = int.MinValue;
    private double _farLastRebuildTimeSec = double.NegativeInfinity;

    public SnowTracks3D()
    {
        _nearImage = Image.CreateEmpty(NearTextureSize, NearTextureSize, false, Image.Format.Rgbaf);
        _nearTexture = ImageTexture.CreateFromImage(_nearImage);

        _farImage = Image.CreateEmpty(FarTextureSize, FarTextureSize, false, Image.Format.Rgbaf);
        _farTexture = ImageTexture.CreateFromImage(_farImage);

        for (int i = 0; i < _tileCoarseSpans.Length; i++)
            _tileCoarseSpans[i] = new List<int>(8);
    }

    public void ForceRebuildAll()
    {
        _nearLastRevision = int.MinValue;
        _farLastRevision = int.MinValue;
        _hasNearOrigin = false;
        _hasFarOrigin = false;
    }

    public ImageTexture NearTexture => _nearTexture;
    internal const int QuarterSide = (int)NearSpanMeters * 4;
    private readonly byte[] _support = new byte[QuarterSide * QuarterSide];
    internal uint NearRevision { get; private set; }
    public bool HasNearDeformation => _hasNearOrigin && !_nearLastUploadedEmpty && _hasSupport;
    private bool _hasSupport;

    internal bool HasQuarter(double x, double z)
    {
        int ix = (int)((x - _nearOriginWorldXMeters) * 4);
        int iz = (int)((z - _nearOriginWorldZMeters) * 4);
        return (uint)ix < QuarterSide && (uint)iz < QuarterSide && _support[iz * QuarterSide + ix] != 0;
    }

    // A texel centred at i + 1/2 influences coordinates (i - 1/2, i + 3/2).
    // Count only positive-area overlaps with a quarter-metre cell.
    private void ProjectTrackSupport()
    {
        NearRevision++;
        _hasSupport = false;
        Array.Clear(_support);
        const int denominator = 2 * NearTextureSize;
        for (int i = 0; i < _nearGrid.Length; i += 4)
        {
            if (_nearGrid[i] <= 0f && _nearGrid[i + 1] <= 0f) continue;
            _hasSupport = true;
            int x = i / 4 % NearTextureSize;
            int z = i / 4 / NearTextureSize;
            int west = Math.Max(0, ((2 * x - 1) * QuarterSide) / denominator);
            int north = Math.Max(0, ((2 * z - 1) * QuarterSide) / denominator);
            int east = Math.Min(QuarterSide - 1, ((2 * x + 3) * QuarterSide - 1) / denominator);
            int south = Math.Min(QuarterSide - 1, ((2 * z + 3) * QuarterSide - 1) / denominator);
            _support[north * QuarterSide + west] = _support[north * QuarterSide + east] = 1;
            _support[south * QuarterSide + west] = _support[south * QuarterSide + east] = 1;
        }
    }
    public double NearOriginWorldXMeters => _nearOriginWorldXMeters;
    public double NearOriginWorldZMeters => _nearOriginWorldZMeters;

    public float SampleNearDepthMeters(double worldX, double worldZ)
    {
        return SampleNearChannelMeters(worldX, worldZ, channelOffset: 0);
    }

    public float SampleNearRimMeters(double worldX, double worldZ)
    {
        return SampleNearChannelMeters(worldX, worldZ, channelOffset: 1);
    }

    private float SampleNearChannelMeters(double worldX, double worldZ, int channelOffset)
    {
        if (!_hasNearOrigin || _nearLastUploadedEmpty)
            return 0.0f;

        float tx = (float)((worldX - _nearOriginWorldXMeters) * NearInvStepMeters) - 0.5f;
        float tz = (float)((worldZ - _nearOriginWorldZMeters) * NearInvStepMeters) - 0.5f;
        if (tx < 0.0f || tx >= NearTextureSize - 1 || tz < 0.0f || tz >= NearTextureSize - 1)
            return 0.0f;

        int x0 = (int)MathF.Floor(tx);
        int z0 = (int)MathF.Floor(tz);
        float fx = tx - x0;
        float fz = tz - z0;
        int x1 = x0 + 1;
        int z1 = z0 + 1;

        float d00 = _nearGrid[(z0 * NearTextureSize + x0) * 4 + channelOffset];
        float d10 = _nearGrid[(z0 * NearTextureSize + x1) * 4 + channelOffset];
        float d01 = _nearGrid[(z1 * NearTextureSize + x0) * 4 + channelOffset];
        float d11 = _nearGrid[(z1 * NearTextureSize + x1) * 4 + channelOffset];
        return Lerp(Lerp(d00, d10, fx), Lerp(d01, d11, fx), fz);
    }

    public void Update(
        SnowTrackField tracks,
        double survivorWorldXMeters,
        double survivorWorldZMeters,
        double originXMeters,
        double originZMeters,
        ShaderMaterial terrainMaterial,
        Func<double, double, double> sampleElevationMeters = null)
    {
        if (tracks == null || terrainMaterial == null)
            return;

        if (!_materialBound)
        {
            terrainMaterial.SetShaderParameter("u_snow_track_tex", _nearTexture);
            terrainMaterial.SetShaderParameter("u_snow_track_span_m", NearSpanMeters);
            terrainMaterial.SetShaderParameter("u_snow_track_enabled", 1.0f);
            terrainMaterial.SetShaderParameter("u_snow_track_far_tex", _farTexture);
            terrainMaterial.SetShaderParameter("u_snow_track_far_span_m", FarSpanMeters);
            _materialBound = true;
        }

        int revision = tracks.Revision;

        // Cascade 0: Near 3D Displacement Window (20x20 m, 1024x1024), snapped in exact 1.0 m steps
        // matching SnowDeformMesh3D (18x18 m) with exact 1.0 m margin on all four sides.
        double nearDx = Math.Abs(survivorWorldXMeters - _nearLastCenterWorldXMeters);
        double nearDz = Math.Abs(survivorWorldZMeters - _nearLastCenterWorldZMeters);
        bool nearMovedEnough = !_hasNearOrigin || nearDx >= NearReCenterHysteresisMeters || nearDz >= NearReCenterHysteresisMeters;
        bool nearRevisionChanged = revision != _nearLastRevision;

        if (nearMovedEnough || nearRevisionChanged)
        {
            double nearHalfSpan = NearSpanMeters * 0.5;
            if (nearMovedEnough)
            {
                // Snap center to whole NearReCenterStepMeters (1.0 m) increments matching SnowDeformMesh3D.
                double snappedCenterX = Math.Round(survivorWorldXMeters / NearReCenterStepMeters) * NearReCenterStepMeters;
                double snappedCenterZ = Math.Round(survivorWorldZMeters / NearReCenterStepMeters) * NearReCenterStepMeters;
                _nearOriginWorldXMeters = snappedCenterX - nearHalfSpan;
                _nearOriginWorldZMeters = snappedCenterZ - nearHalfSpan;
                _nearLastCenterWorldXMeters = snappedCenterX;
                _nearLastCenterWorldZMeters = snappedCenterZ;
                _hasNearOrigin = true;
            }
            _nearLastRevision = revision;

            double nearBoxCenterX = _nearOriginWorldXMeters + nearHalfSpan;
            double nearBoxCenterZ = _nearOriginWorldZMeters + nearHalfSpan;
            _nearScratchStamps.Clear();
            if (tracks.ActiveTrackCount > 0)
            {
                tracks.CopyNearby(
                    Meter.Create(nearBoxCenterX),
                    Meter.Create(nearBoxCenterZ),
                    Meter.Create(NearQueryRadiusMeters),
                    _nearScratchStamps);
            }

            if (_nearScratchStamps.Count == 0)
            {
                if (!_nearLastUploadedEmpty)
                {
                    Array.Clear(_nearGrid, 0, _nearGrid.Length);
                    UploadNearTexture();
                    _nearLastUploadedEmpty = true;
                }
            }
            else
            {
                RebuildNearDeformationGrid(sampleElevationMeters);
                UploadNearTexture();
                _nearLastUploadedEmpty = false;
            }
        }

        // Cascade 1: Far Trail Clipmap (128x128 m, 1024x1024)
        double farDx = survivorWorldXMeters - _farLastCenterWorldXMeters;
        double farDz = survivorWorldZMeters - _farLastCenterWorldZMeters;
        bool farMovedEnough = !_hasFarOrigin
            || (farDx * farDx + farDz * farDz) >= FarReCenterStepMeters * FarReCenterStepMeters;
        bool farReset = tracks.ActiveTrackCount == 0 && !_farLastUploadedEmpty;
        bool farRevisionDirty = revision != _farLastRevision;
        double nowSec = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        bool farThrottleReady = farRevisionDirty
            && (nowSec - _farLastRebuildTimeSec) >= FarThrottleIntervalSeconds;

        if (farMovedEnough || farReset || farThrottleReady)
        {
            double farHalfSpan = FarSpanMeters * 0.5;
            if (farMovedEnough)
            {
                _farOriginWorldXMeters = Math.Floor((survivorWorldXMeters - farHalfSpan) * FarInvStepMeters) * FarStepMeters;
                _farOriginWorldZMeters = Math.Floor((survivorWorldZMeters - farHalfSpan) * FarInvStepMeters) * FarStepMeters;
                _farLastCenterWorldXMeters = survivorWorldXMeters;
                _farLastCenterWorldZMeters = survivorWorldZMeters;
                _hasFarOrigin = true;
            }
            _farLastRevision = revision;
            _farLastRebuildTimeSec = nowSec;

            double farBoxCenterX = _farOriginWorldXMeters + farHalfSpan;
            double farBoxCenterZ = _farOriginWorldZMeters + farHalfSpan;
            _farScratchStamps.Clear();
            if (tracks.ActiveTrackCount > 0)
            {
                tracks.CopyNearby(
                    Meter.Create(farBoxCenterX),
                    Meter.Create(farBoxCenterZ),
                    Meter.Create(FarQueryRadiusMeters),
                    _farScratchStamps);
            }

            if (_farScratchStamps.Count == 0)
            {
                if (!_farLastUploadedEmpty)
                {
                    Array.Clear(_farGrid, 0, _farGrid.Length);
                    UploadFarTexture();
                    _farLastUploadedEmpty = true;
                }
            }
            else
            {
                RebuildFarDeformationGrid(sampleElevationMeters);
                UploadFarTexture();
                _farLastUploadedEmpty = false;
            }
        }

        // Always update floating-origin local XZ so rebases never shift rendered footprints.
        terrainMaterial.SetShaderParameter(
            "u_snow_track_origin_xz",
            new Vector2(
                (float)(_nearOriginWorldXMeters - originXMeters),
                (float)(_nearOriginWorldZMeters - originZMeters)));
        terrainMaterial.SetShaderParameter(
            "u_snow_track_far_origin_xz",
            new Vector2(
                (float)(_farOriginWorldXMeters - originXMeters),
                (float)(_farOriginWorldZMeters - originZMeters)));
    }

    private void EnsureChainScratchCapacity(int count)
    {
        if (_nearMeta.Length >= count)
            return;
        int newCap = Math.Max(count, _nearMeta.Length * 2);
        _nearMeta = new StampMeta[newCap];
        _nearNextLink = new int[newCap];
        _nearPrevLink = new int[newCap];
        _nearSameFootNextLink = new int[newCap];
        _nearSameFootPrevLink = new int[newCap];
        _nearVisited = new bool[newCap];
        _nearSmoothX = new double[newCap];
        _nearSmoothZ = new double[newCap];
        _nearTmpX = new double[newCap];
        _nearTmpZ = new double[newCap];
        _nearSmoothD = new float[newCap];
        _nearTmpD = new float[newCap];
    }

    private void RebuildNearDeformationGrid(Func<double, double, double> sampleElevationMeters)
    {
        Array.Clear(_nearGrid, 0, _nearGrid.Length);

        double originX = _nearOriginWorldXMeters;
        double originZ = _nearOriginWorldZMeters;

        SortStampIndicesByTime(_nearScratchStamps, ref _nearOrderIndices);
        int nearCount = _nearScratchStamps.Count;
        if (nearCount == 0)
            return;

        EnsureChainScratchCapacity(nearCount);

        // Pre-classify every time-ordered stamp into cohesive (0), fluffy powder (1), or steep side-slope (2).
        for (int i = 0; i < nearCount; i++)
        {
            SnowTrackStamp stamp = _nearScratchStamps[_nearOrderIndices[i]];
            float depthM = Math.Clamp((float)stamp.DepthMeters.Meters().ToDisplayDouble(), 0.0f, 1.10f);
            float rimM = Math.Clamp((float)stamp.WallRimHeightMeters.Meters().ToDisplayDouble(), 0.0f, 0.16f);
            float densityKgPerM3 = Math.Clamp((float)stamp.SnowDensityKgPerM3.KgPerM3().ToDisplayDouble(), 50.0f, 650.0f);
            float fluffyT = 1.0f - SmoothStep01(160.0f, 300.0f, densityKgPerM3);
            float cohesiveClodT = SmoothStep01(190.0f, 290.0f, densityKgPerM3) * (1.0f - SmoothStep01(380.0f, 480.0f, densityKgPerM3));
            float denseCleanT = SmoothStep01(380.0f, 480.0f, densityKgPerM3);
            double worldX = stamp.XMeters.Meters().ToDisplayDouble();
            double worldZ = stamp.ZMeters.Meters().ToDisplayDouble();

            float gxSlope = 0.0f;
            float gzSlope = 0.0f;
            if (sampleElevationMeters != null)
            {
                double hXp = sampleElevationMeters(worldX + 0.5, worldZ);
                double hXm = sampleElevationMeters(worldX - 0.5, worldZ);
                double hZp = sampleElevationMeters(worldX, worldZ + 0.5);
                double hZm = sampleElevationMeters(worldX, worldZ - 0.5);
                gxSlope = Math.Clamp((float)(hXp - hXm), -1.0f, 1.0f);
                gzSlope = Math.Clamp((float)(hZp - hZm), -1.0f, 1.0f);
            }
            float slopeMag = MathF.Sqrt(gxSlope * gxSlope + gzSlope * gzSlope);
            float downX = slopeMag > 0.01f ? -gxSlope / slopeMag : 0.0f;
            float downZ = slopeMag > 0.01f ? -gzSlope / slopeMag : 0.0f;
            float steepnessT = SmoothStep01(0.12f, 0.45f, slopeMag);

            byte regime;
            if (fluffyT > 0.35f)
                regime = 1;
            else if (steepnessT > 0.25f)
                regime = 2;
            else
                regime = 0;

            float rawSharpness = Math.Clamp((float)stamp.EdgeSharpnessFrac.ToDisplayDouble(), 0.0f, 1.0f);
            float sharpness = Lerp(Lerp(rawSharpness, MathF.Min(rawSharpness, 0.18f), fluffyT * 0.95f), MathF.Max(rawSharpness, 0.88f), denseCleanT * 0.72f);

            _nearMeta[i] = new StampMeta
            {
                WorldX = worldX,
                WorldZ = worldZ,
                DepthM = depthM,
                RimM = rimM,
                FluffyT = fluffyT,
                CohesiveClodT = cohesiveClodT,
                DenseCleanT = denseCleanT,
                Sharpness = sharpness,
                Posthole = Math.Clamp((float)stamp.PostholeIntensityFrac.ToDisplayDouble(), 0.0f, 1.0f),
                GxSlope = gxSlope,
                GzSlope = gzSlope,
                SlopeMag = slopeMag,
                DownX = downX,
                DownZ = downZ,
                SteepnessT = steepnessT,
                Regime = regime,
                IsRightFoot = stamp.IsRightFoot,
            };
            _nearNextLink[i] = -1;
            _nearPrevLink[i] = -1;
            _nearSameFootNextLink[i] = -1;
            _nearSameFootPrevLink[i] = -1;
            _nearVisited[i] = false;
        }

        // Link consecutive same-trail, same-regime footsteps into ordered polylines (skipping <0.12 m double-stamp duplicates).
        for (int ia = 0; ia < nearCount; ia++)
        {
            StampMeta metaA = _nearMeta[ia];
            if (metaA.DepthM <= 0.002f && metaA.RimM <= 0.001f)
                continue;
            double tA = _nearScratchStamps[_nearOrderIndices[ia]].StampedAtWorldSeconds.Seconds().ToDisplayDouble();
            int bestIb = -1;
            float bestDist = float.MaxValue;
            for (int ib = ia + 1; ib < nearCount; ib++)
            {
                StampMeta metaB = _nearMeta[ib];
                if (metaB.Regime != metaA.Regime)
                    continue;
                if (metaB.DepthM <= 0.002f && metaB.RimM <= 0.001f)
                    continue;
                double dt = _nearScratchStamps[_nearOrderIndices[ib]].StampedAtWorldSeconds.Seconds().ToDisplayDouble() - tA;
                if (dt <= 0.05)
                    continue;
                if (dt >= 8.0)
                    break;
                float dxCand = (float)(metaB.WorldX - metaA.WorldX);
                float dzCand = (float)(metaB.WorldZ - metaA.WorldZ);
                float segLenCand = MathF.Sqrt(dxCand * dxCand + dzCand * dzCand);
                if (segLenCand > 0.12f && segLenCand < 1.35f && segLenCand < bestDist)
                {
                    bestDist = segLenCand;
                    bestIb = ib;
                }
            }
            if (bestIb >= 0 && _nearPrevLink[bestIb] < 0)
            {
                _nearNextLink[ia] = bestIb;
                _nearPrevLink[bestIb] = ia;
            }

            // Link consecutive SAME-FOOT steps (left -> next left, right -> next right) for cohesive shin/boot drag
            // and two-leg fluffy powder leg-plowed lanes (zero left-to-right diagonal zigzags).
            if (metaA.Regime == 0 || metaA.Regime == 1)
            {
                int bestSameIb = -1;
                float bestSameDist = float.MaxValue;
                for (int ib = ia + 1; ib < nearCount; ib++)
                {
                    StampMeta metaB = _nearMeta[ib];
                    if (metaB.Regime != metaA.Regime || metaB.IsRightFoot != metaA.IsRightFoot)
                        continue;
                    if (metaB.DepthM <= 0.002f && metaB.RimM <= 0.001f)
                        continue;
                    double dt = _nearScratchStamps[_nearOrderIndices[ib]].StampedAtWorldSeconds.Seconds().ToDisplayDouble() - tA;
                    if (dt <= 0.10)
                        continue;
                    if (dt > 14.0)
                        break;
                    float dxCand = (float)(metaB.WorldX - metaA.WorldX);
                    float dzCand = (float)(metaB.WorldZ - metaA.WorldZ);
                    float segLenCand = MathF.Sqrt(dxCand * dxCand + dzCand * dzCand);
                    if (segLenCand > 0.35f && segLenCand < 2.35f && segLenCand < bestSameDist)
                    {
                        bestSameDist = segLenCand;
                        bestSameIb = ib;
                    }
                }
                if (bestSameIb >= 0 && _nearSameFootPrevLink[bestSameIb] < 0)
                {
                    _nearSameFootNextLink[ia] = bestSameIb;
                    _nearSameFootPrevLink[bestSameIb] = ia;
                }
            }
        }

        bool hasFluffyDirty = false;
        int fluffyMinX = NearTextureSize, fluffyMinZ = NearTextureSize, fluffyMaxX = -1, fluffyMaxZ = -1;
        bool hasSlopeDirty = false;
        int slopeMinX = NearTextureSize, slopeMinZ = NearTextureSize, slopeMaxX = -1, slopeMaxZ = -1;
        bool hasCohesiveDirty = false;
        int cohesiveMinX = NearTextureSize, cohesiveMinZ = NearTextureSize, cohesiveMaxX = -1, cohesiveMaxZ = -1;

        // =========================================================================
        // PASS 1: Cohesive / Dense Postholes (regime == 0) + Toe-Drag Grooves
        // =========================================================================
        float cohLenScale = MathF.Max(0.4f, Tuning.CohesiveLengthScale);
        float cohWidScale = MathF.Max(0.4f, Tuning.CohesiveWidthScale);
        float cohDragScale = MathF.Max(0.0f, Tuning.CohesiveDragScale);
        float cohRimScale = MathF.Max(0.0f, Tuning.CohesiveRimHeightScale);

        for (int i = 0; i < nearCount; i++)
        {
            StampMeta meta = _nearMeta[i];
            if (meta.Regime != 0)
                continue;
            float depthM = meta.DepthM;
            float rimM = meta.RimM;
            if (depthM <= 0.002f && rimM <= 0.001f)
                continue;

            SnowTrackStamp stamp = _nearScratchStamps[_nearOrderIndices[i]];
            float fluffyT = meta.FluffyT;
            float cohesiveClodT = meta.CohesiveClodT;
            float denseCleanT = meta.DenseCleanT;
            double worldX = meta.WorldX;
            double worldZ = meta.WorldZ;
            float relX = (float)(worldX - originX);
            float relZ = (float)(worldZ - originZ);

            float gxSlope = meta.GxSlope;
            float gzSlope = meta.GzSlope;
            float slopeMag = meta.SlopeMag;
            float downX = meta.DownX;
            float downZ = meta.DownZ;
            float steepnessT = meta.SteepnessT;
            float uphillShiftM = 0.055f * SmoothStep01(0.18f, 0.45f, slopeMag);

            float lengthM = Math.Clamp(Lerp(0.34f, 0.44f, SmoothStep01(0.08f, 0.58f, depthM)) * cohLenScale, 0.14f, 0.90f);
            float widthM = Math.Clamp(Lerp(0.22f, 0.28f, SmoothStep01(0.08f, 0.58f, depthM)) * Lerp(1.0f, 0.90f, denseCleanT) * cohWidScale, 0.10f, 0.65f);
            float sharpness = meta.Sharpness;
            float posthole = meta.Posthole;

            float halfL = lengthM * 0.5f;
            float halfW = widthM * 0.5f;
            float invHalfL = 1.0f / halfL;
            float invHalfW = 1.0f / halfW;

            float yaw = (float)stamp.YawRadians.Radians().ToDisplayDouble();
            float sinY = MathF.Sin(yaw);
            float cosY = MathF.Cos(yaw);
            float fwdX = -sinY;
            float fwdZ = -cosY;
            float rightX = cosY;
            float rightZ = -sinY;
            float latSign = stamp.IsRightFoot ? 1.0f : -1.0f;

            float rimOuterNorm = 1.85f + 0.28f * posthole + 0.18f * (1.0f - sharpness);
            float jagBound = 1.24f;
            bool hasDragCut = cohDragScale > 0.001f && (posthole > 0.12f || depthM > 0.06f);
            float deepDragT = SmoothStep01(0.06f, 0.65f, depthM);
            float exitScale = (posthole > 0.15f || depthM > 0.10f) ? SmoothStep01(0.10f, 0.45f, depthM) : 0.0f;
            float baseDragLen = Lerp(0.16f, 0.40f, deepDragT) * Lerp(1.0f, 0.82f, denseCleanT);
            float dragLenM = hasDragCut ? baseDragLen * Tuning.DragLenScale * cohDragScale : 0.0f;
            float baseDragFrac = Lerp(0.14f, 0.22f, deepDragT) * Lerp(1.0f, 0.78f, denseCleanT);
            float dragDepthFrac = MathF.Min(Tuning.DragDepthScale <= 1.0f ? 0.75f : 0.85f, baseDragFrac * Tuning.DragDepthScale * cohDragScale);
            float dragStartFwdM = 0.48f * halfL;
            float dragEndFwdM = hasDragCut
                ? MathF.Max(halfL * 1.45f * Tuning.DragLenScale * cohDragScale, dragLenM)
                : 0.0f;
            float slopeCutScaleEff = Lerp(1.0f, Tuning.SideSlopeCutScale, steepnessT);
            float benchOutreachM = steepnessT > 0.15f
                ? MathF.Min(0.85f, (depthM / MathF.Max(0.25f, slopeMag * slopeCutScaleEff)) * steepnessT + 0.28f)
                : 0.0f;
            float maxNyFwd = hasDragCut
                ? MathF.Max(rimOuterNorm * jagBound, (dragEndFwdM + halfW * 0.8f) * invHalfL)
                : rimOuterNorm * jagBound;
            float extL = hasDragCut
                ? MathF.Max(halfL * rimOuterNorm * jagBound, dragEndFwdM + halfW * 0.8f) + uphillShiftM + NearStepMeters
                : halfL * rimOuterNorm * jagBound + uphillShiftM + NearStepMeters;
            float extW = MathF.Max(
                halfW * (rimOuterNorm * jagBound + 0.65f * fluffyT + 0.45f * steepnessT) + uphillShiftM,
                benchOutreachM + 0.12f) + NearStepMeters;
            float halfBoxX = MathF.Abs(fwdX) * extL + MathF.Abs(rightX) * extW;
            float halfBoxZ = MathF.Abs(fwdZ) * extL + MathF.Abs(rightZ) * extW;

            int minX = Math.Clamp((int)MathF.Floor((relX - halfBoxX) * NearInvStepMeters), 0, NearTextureSize - 1);
            int maxX = Math.Clamp((int)MathF.Ceiling((relX + halfBoxX) * NearInvStepMeters), 0, NearTextureSize - 1);
            int minZ = Math.Clamp((int)MathF.Floor((relZ - halfBoxZ) * NearInvStepMeters), 0, NearTextureSize - 1);
            int maxZ = Math.Clamp((int)MathF.Ceiling((relZ + halfBoxZ) * NearInvStepMeters), 0, NearTextureSize - 1);

            hasCohesiveDirty = true;
            if (minX < cohesiveMinX) cohesiveMinX = minX;
            if (minZ < cohesiveMinZ) cohesiveMinZ = minZ;
            if (maxX > cohesiveMaxX) cohesiveMaxX = maxX;
            if (maxZ > cohesiveMaxZ) cohesiveMaxZ = maxZ;

            float deepPostholeT = SmoothStep01(0.20f, 0.55f, posthole);
            float cohWallScale = Math.Clamp(Tuning.CohesiveWallInner, 0.08f, 0.92f) / 0.62f;
            float wallInner = Math.Clamp(Lerp(Lerp(0.46f, 0.62f, sharpness), Lerp(0.58f, 0.64f, sharpness), deepPostholeT) * cohWallScale, 0.08f, 0.94f);
            wallInner = Lerp(wallInner, MathF.Max(wallInner, Math.Clamp(0.68f * cohWallScale, 0.08f, 0.94f)), denseCleanT * 0.75f);

            float pitOuter = Lerp(1.08f + 0.12f * (1.0f - sharpness), 1.06f + 0.08f * (1.0f - sharpness), deepPostholeT);
            pitOuter = Lerp(pitOuter, 1.05f, denseCleanT * 0.75f);

            float minBevelNorm = (1.7f * NearStepMeters) / MathF.Max(0.06f, MathF.Min(halfL, halfW));
            wallInner = MathF.Min(wallInner, MathF.Max(0.04f, pitOuter - minBevelNorm));
            float rimPeak = 1.26f + 0.08f * posthole;
            float treadStrength = (1.0f - posthole) * sharpness;

            uint stampHashU = HashStampCoords(worldX, worldZ);
            float h1 = HashUnit(stampHashU ^ 0x9E3779B9u) * MathF.Tau;
            float h2 = HashUnit(stampHashU ^ 0x85EBCA6Bu) * MathF.Tau;
            float h3 = HashUnit(stampHashU ^ 0xC2B2AE35u) * MathF.Tau;
            float collarPatchStrength = SmoothStep01(0.15f, 0.50f, posthole) * (1.0f - fluffyT * 0.92f);
            float dragSpillStrength = SmoothStep01(0.14f, 0.45f, depthM) * (1.00f * cohesiveClodT + 0.20f * denseCleanT) * (1.0f - SmoothStep01(0.20f, 0.40f, fluffyT));
            float regimeWarp = Lerp(MathF.Max(0.0f, Tuning.CohesiveEdgeNoise), 0.03f, steepnessT);
            float warpScale = regimeWarp * (Tuning.WarpAmp / 0.14f) * (0.35f + 0.65f * posthole);
            float kSmoothMax = 0.045f;
            float rimSoftCapM = 0.128f * MathF.Max(1.0f, MathF.Min(1.28f, cohRimScale));

            for (int gz = minZ; gz <= maxZ; gz++)
            {
                float dz = (gz + 0.5f) * NearStepMeters - relZ;
                double worldTexelZ = originZ + (gz + 0.5) * NearStepMeters;
                int row = gz * NearTextureSize;
                for (int gx = minX; gx <= maxX; gx++)
                {
                    float dx = (gx + 0.5f) * NearStepMeters - relX;
                    double worldTexelX = originX + (gx + 0.5) * NearStepMeters;

                    float dotDown = dx * downX + dz * downZ;
                    float dxBench = dx + downX * uphillShiftM;
                    float dzBench = dz + downZ * uphillShiftM;
                    float uFwd = dxBench * fwdX + dzBench * fwdZ;
                    float uRight = (dxBench * rightX + dzBench * rightZ) * latSign;

                    float ny = uFwd * invHalfL;
                    float nx = uRight * invHalfW;
                    float maxAbsNxBound = rimOuterNorm * jagBound;
                    if (ny < -rimOuterNorm * jagBound || ny > maxNyFwd || MathF.Abs(nx) > maxAbsNxBound)
                        continue;

                    float nWarpX = warpScale > 1e-4f ? SampleFbmSigned(worldTexelX * 1.85, worldTexelZ * 1.85) : 0.0f;
                    float nWarpZ = warpScale > 1e-4f ? SampleFbmSigned(worldTexelX * 1.85 + 19.3, worldTexelZ * 1.85 - 11.7) : 0.0f;
                    float nxW = nx + nWarpX * warpScale;
                    float nyW = ny + nWarpZ * warpScale;

                    float archD = (nyW + 0.14f) / 0.30f;
                    float archPinch = 0.16f * MathF.Exp(-archD * archD);
                    float heelNarrow = 0.14f * SmoothStep01(0.0f, -0.75f, nyW);
                    float soleHalfW = Lerp(1.0f - archPinch - heelNarrow, 1.0f, MathF.Max(posthole * 0.78f, fluffyT * 0.90f));

                    float shiftD = (nyW + 0.12f) / 0.32f;
                    float centerShift = (0.10f * MathF.Exp(-shiftD * shiftD) - 0.05f * SmoothStep01(0.15f, 0.75f, nyW))
                        * (1.0f - MathF.Max(posthole * 0.80f, fluffyT * 0.90f));

                    float ex = (nxW - centerShift) / MathF.Max(0.35f, soleHalfW);
                    float ny2 = nyW * nyW;
                    float rEllipse = MathF.Sqrt(ex * ex + ny2 * ny2 * 0.35f + ny2 * 0.65f);
                    float axBlunt = MathF.Abs(ex);
                    float ayBlunt = MathF.Abs(nyW);
                    float rBlunt = MathF.Pow(axBlunt * axBlunt * axBlunt + ayBlunt * ayBlunt * ayBlunt, 1.0f / 3.0f);
                    float r = Lerp(rEllipse, rBlunt, posthole * (1.0f - fluffyT) * 0.72f);

                    float angle = MathF.Atan2(nyW, nxW);
                    float smoothMask = 1.0f - 0.85f * MathF.Max(fluffyT, steepnessT);
                    float mouthJag = MathF.Max(0.90f,
                        1.0f + posthole * smoothMask * (0.05f * MathF.Sin(2.0f * angle + h1) + 0.03f * MathF.Cos(3.0f * angle - h2)));
                    float rPit = r / mouthJag;

                    float slopeDeltaM = gxSlope * dx + gzSlope * dz;
                    float slopeRawCutM = depthM + slopeDeltaM * slopeCutScaleEff;
                    float benchCutM = MathF.Max(0.0f, slopeRawCutM);

                    float downhillOpen = (dotDown > -0.02f && steepnessT > 0.20f)
                        ? SmoothStep01(-0.02f, 0.08f, dotDown) * steepnessT * Tuning.SideSlopeOpenScale
                        : 0.0f;
                    float downhillOpenClamp = Math.Clamp(downhillOpen, 0.0f, 1.0f);
                    float wallInnerEff = wallInner * (1.0f - 0.58f * downhillOpenClamp);
                    float pitOuterEff = pitOuter + 0.92f * downhillOpenClamp;

                    float pitProfile = 0.0f;
                    float rimProfile = 0.0f;
                    if (rPit < rimOuterNorm)
                    {
                        pitProfile = 1.0f - SmoothStep01(wallInnerEff, pitOuterEff, rPit);
                        rimProfile = SmoothStep01(0.88f, rimPeak, rPit) * (1.0f - SmoothStep01(rimPeak, rimOuterNorm, rPit));
                    }
                    if (downhillOpenClamp > 0.001f && MathF.Abs(nyW) < 1.25f)
                    {
                        float longSpan = 1.0f - SmoothStep01(0.85f, 1.25f, MathF.Abs(nyW));
                        pitProfile = MathF.Max(pitProfile, Lerp(pitProfile, longSpan, downhillOpenClamp));
                    }

                    float exitProfile = 0.0f;
                    float dragLipM = 0.0f;
                    if (hasDragCut && uFwd > dragStartFwdM && uFwd < dragEndFwdM)
                    {
                        float dragT = Math.Clamp((uFwd - dragStartFwdM) / MathF.Max(0.05f, dragEndFwdM - dragStartFwdM), 0.0f, 1.0f);
                        float dragHalfW = Lerp(0.72f, 0.50f, dragT) - 0.06f * denseCleanT;
                        float dragMeander = 0.08f * MathF.Sin(dragT * 3.8f + h2) * dragT * (1.0f - steepnessT * 0.75f);
                        float dragAbsNx = MathF.Abs(nxW - centerShift - dragMeander) / MathF.Max(0.32f, dragHalfW);
                        if (dragAbsNx < 1.60f || downhillOpenClamp > 0.05f)
                        {
                            float fadeStart = Lerp(0.45f, 0.80f, steepnessT);
                            float exitSteep = (1.0f - SmoothStep01(0.0f, 0.38f, dragT)) * exitScale;
                            float dragChannel = dragDepthFrac * (1.0f - SmoothStep01(fadeStart, 1.0f, dragT)) * SmoothStep01(0.06f, 0.16f, depthM);
                            float dragLong = MathF.Max(exitSteep, dragChannel);
                            float dragWallInner = Lerp(0.40f, 0.52f, steepnessT);
                            float dragCross = dragAbsNx < 1.60f
                                ? 1.0f - SmoothStep01(dragWallInner, 1.08f, dragAbsNx)
                                : 0.0f;
                            if (downhillOpenClamp > 0.001f)
                                dragCross = MathF.Max(dragCross, downhillOpenClamp);
                            exitProfile = dragLong * dragCross;

                            if (dragAbsNx > 0.80f && dragAbsNx < 1.60f && dragSpillStrength > 0.01f)
                            {
                                float dragEdgeRidge = SmoothStep01(0.80f, 1.08f, dragAbsNx) * (1.0f - SmoothStep01(1.08f, 1.54f, dragAbsNx));
                                float dragSpillNoise = 0.55f + 0.30f * MathF.Sin(dragT * 7.5f + h3) + 0.15f * MathF.Cos(dragT * 12.0f - h1);
                                float spillAmp = Lerp(0.45f, 0.65f, cohesiveClodT);
                                dragLipM = rimM * spillAmp * dragEdgeRidge * SmoothStep01(0.30f, 0.72f, dragSpillNoise)
                                    * dragSpillStrength * (1.0f - SmoothStep01(0.74f, 1.0f, dragT));
                            }
                        }
                    }

                    float combinedPit = MathF.Max(pitProfile, exitProfile);
                    if (combinedPit <= 0.0005f && rimProfile <= 0.0005f && dragLipM <= 0.0005f)
                        continue;

                    rimProfile *= 1.0f - SmoothStep01(0.05f, 0.24f, exitProfile);

                    float collarNoise = 0.56f
                        + 0.26f * MathF.Sin(2.0f * angle + h2)
                        + 0.16f * MathF.Cos(3.0f * angle - h1)
                        + 0.10f * MathF.Sin(5.0f * angle + h3);
                    float collarGap = Lerp(1.0f, 0.35f + 0.65f * SmoothStep01(0.24f, 0.82f, collarNoise), collarPatchStrength);
                    float fwdExitBoost = 1.0f + 0.32f * SmoothStep01(0.0f, 0.85f, nyW) * posthole;
                    float baseCollarScale = Lerp(0.85f, 1.18f, collarPatchStrength) * fwdExitBoost;
                    baseCollarScale = Lerp(baseCollarScale, 0.25f, denseCleanT * 0.65f * (1.0f - steepnessT));

                    float archBridge = 0.12f * MathF.Exp(-archD * archD);
                    float treadMod = 1.0f + treadStrength * (0.06f * SmoothStep01(0.15f, 0.55f, MathF.Abs(nyW)) - archBridge);
                    float indentM = MathF.Min(1.10f, benchCutM * MathF.Max(pitProfile * treadMod, exitProfile));

                    float downhillLipBias = Lerp(1.0f, Tuning.SideSlopeSpillScale * SmoothStep01(0.0f, 0.12f, dotDown), steepnessT);
                    float cohesiveTargetRimM = MathF.Max(rimM * baseCollarScale, Math.Clamp(depthM * 0.19f, 0.072f, 0.125f) * collarPatchStrength);
                    float cohesiveLipM = MathF.Max(cohesiveTargetRimM * rimProfile * collarGap, dragLipM * 1.35f) * cohRimScale;
                    float lipM = MathF.Min(rimSoftCapM, cohesiveLipM * downhillLipBias);
                    if (indentM <= 0.0005f && lipM <= 0.0005f)
                        continue;

                    int rgba = (row + gx) * 4;
                    float prevR = _nearGrid[rgba];
                    float prevG = _nearGrid[rgba + 1];
                    float kSmooth = MathF.Min(kSmoothMax, 2.0f * MathF.Min(prevR, indentM));
                    float mergedR = kSmooth > 1e-5f
                        ? MathF.Min(1.10f, SmoothMax(prevR, indentM, kSmooth))
                        : MathF.Max(prevR, indentM);
                    float insidePit = SmoothStep01(0.004f, 0.025f, mergedR);
                    // Soft-cap overlapping rims between adjacent holes so rim intersections never double-spike.
                    float rawRim = prevG > 0.005f && lipM > 0.005f
                        ? MathF.Min(rimSoftCapM, SmoothMax(prevG, lipM, 0.022f) * 0.88f)
                        : MathF.Max(prevG, lipM);
                    float mergedG = rawRim * (1.0f - Math.Clamp(insidePit, 0.0f, 1.0f) * 0.92f);

                    _nearGrid[rgba] = mergedR;
                    _nearGrid[rgba + 1] = mergedG;
                    float edgeFactor = MathF.Max(combinedPit, rimProfile);
                    float newSharp = sharpness * SmoothStep01(0.01f, 0.12f, edgeFactor);
                    if (newSharp > _nearGrid[rgba + 2])
                        _nearGrid[rgba + 2] = newSharp;
                    float newPosthole = posthole * combinedPit;
                    if (newPosthole > _nearGrid[rgba + 3])
                        _nearGrid[rgba + 3] = newPosthole;
                }
            }
        }

        // Same-foot shin/boot drag groove connecting deep cohesive postholes (left -> next left, right -> next right).
        // Only carved when snow is deep enough (>= 0.16 m) for the lifted foot to drag through snow between same-foot steps.
        if (cohDragScale > 0.001f)
        {
            for (int ia = 0; ia < nearCount; ia++)
            {
                if (_nearMeta[ia].Regime != 0)
                    continue;
                int bestIb = _nearSameFootNextLink[ia];
                if (bestIb < 0 || _nearMeta[bestIb].Regime != 0)
                    continue;

                StampMeta metaA = _nearMeta[ia];
                StampMeta metaB = _nearMeta[bestIb];
                float avgDepth = 0.5f * (metaA.DepthM + metaB.DepthM);
                if (avgDepth < 0.16f)
                    continue;

                float avgRimM = 0.5f * (metaA.RimM + metaB.RimM);
                float avgSharpness = 0.5f * (metaA.Sharpness + metaB.Sharpness);
                float avgPosthole = 0.5f * (metaA.Posthole + metaB.Posthole);

                double midX = 0.5 * (metaA.WorldX + metaB.WorldX);
                double midZ = 0.5 * (metaA.WorldZ + metaB.WorldZ);
                float relAX = (float)(metaA.WorldX - originX);
                float relAZ = (float)(metaA.WorldZ - originZ);
                float relBX = (float)(metaB.WorldX - originX);
                float relBZ = (float)(metaB.WorldZ - originZ);
                float segDx = relBX - relAX;
                float segDz = relBZ - relAZ;
                float segLen = MathF.Sqrt(segDx * segDx + segDz * segDz);
                if (segLen <= 1e-4f)
                    continue;
                float segDirX = segDx / segLen;
                float segDirZ = segDz / segLen;
                float perpX = -segDirZ;
                float perpZ = segDirX;

                float capRadius = 0.09f;
                float capDepth = avgDepth * Lerp(0.14f, 0.22f, SmoothStep01(0.12f, 0.60f, avgDepth)) * cohDragScale;
                float wallInner = 0.30f;
                float pitOuter = 1.12f;
                float outerMargin = capRadius * 1.95f + NearStepMeters;
                float invCapRadius = 1.0f / capRadius;
                float kSmoothMax = 0.045f;

                int minX = Math.Clamp((int)MathF.Floor((MathF.Min(relAX, relBX) - outerMargin) * NearInvStepMeters), 0, NearTextureSize - 1);
                int maxX = Math.Clamp((int)MathF.Ceiling((MathF.Max(relAX, relBX) + outerMargin) * NearInvStepMeters), 0, NearTextureSize - 1);
                int minZ = Math.Clamp((int)MathF.Floor((MathF.Min(relAZ, relBZ) - outerMargin) * NearInvStepMeters), 0, NearTextureSize - 1);
                int maxZ = Math.Clamp((int)MathF.Ceiling((MathF.Max(relAZ, relBZ) + outerMargin) * NearInvStepMeters), 0, NearTextureSize - 1);

                hasCohesiveDirty = true;
                if (minX < cohesiveMinX) cohesiveMinX = minX;
                if (minZ < cohesiveMinZ) cohesiveMinZ = minZ;
                if (maxX > cohesiveMaxX) cohesiveMaxX = maxX;
                if (maxZ > cohesiveMaxZ) cohesiveMaxZ = maxZ;

                uint segHash = HashStampCoords(midX, midZ);
                float segPhase = HashUnit(segHash) * MathF.Tau;
                // Intermittent non-periodic drag breakup across steps so snow bridges stay intact instead of forming a continuous sled gutter.
                float segStrength = SmoothStep01(0.18f, 0.72f, HashUnit(segHash ^ 0x517CC1B7u));
                if (segStrength <= 0.02f)
                    continue;

                for (int gz = minZ; gz <= maxZ; gz++)
                {
                    float relPz = (gz + 0.5f) * NearStepMeters;
                    double worldTexelZ = originZ + (gz + 0.5) * NearStepMeters;
                    int row = gz * NearTextureSize;
                    for (int gx = minX; gx <= maxX; gx++)
                    {
                        float relPx = (gx + 0.5f) * NearStepMeters;
                        double worldTexelX = originX + (gx + 0.5) * NearStepMeters;

                        float px = relPx - relAX;
                        float pz = relPz - relAZ;
                        float alongM = px * segDirX + pz * segDirZ;
                        float tSeg = Math.Clamp(alongM / segLen, 0.0f, 1.0f);
                        float offX = relPx - (relAX + segDx * tSeg);
                        float offZ = relPz - (relAZ + segDz * tSeg);

                        float endFade = MathF.Sin(tSeg * MathF.PI);
                        float meanderM = 0.036f * MathF.Sin(tSeg * 4.7f + segPhase) * endFade;
                        float latDist = (offX * perpX + offZ * perpZ) - meanderM;
                        float alongOver = alongM < 0.0f ? -alongM : (alongM > segLen ? alongM - segLen : 0.0f);
                        float dist = MathF.Sqrt(latDist * latDist + alongOver * alongOver);
                        float rNorm = dist * invCapRadius;
                        if (rNorm > 1.85f)
                            continue;

                        float nBreak = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 0.95, 0.42, 0.19, 0.55f, 0.30f, 0.15f, 53.1 + segPhase);
                        float grooveBreak = segStrength * SmoothStep01(-0.18f, 0.44f, nBreak) * (0.35f + 0.65f * endFade);
                        if (grooveBreak <= 0.02f)
                            continue;
                        float pitProfile = rNorm < pitOuter ? (1.0f - SmoothStep01(wallInner, pitOuter, rNorm)) : 0.0f;
                        float indentM = capDepth * grooveBreak * pitProfile;
                        float rimProfile = 0.0f;
                        float lipM = 0.0f;
                        if (rNorm > 0.90f && rNorm < 1.80f && pitProfile < 0.35f && cohRimScale > 0.001f)
                        {
                            float edgeLip = SmoothStep01(0.90f, 1.24f, rNorm) * (1.0f - SmoothStep01(1.24f, 1.80f, rNorm));
                            float spillMod = 0.55f + 0.45f * MathF.Cos((float)worldTexelX * 10.5f - (float)worldTexelZ * 9.2f + segPhase);
                            rimProfile = edgeLip * spillMod;
                            lipM = MathF.Min(0.08f * MathF.Max(1.0f, cohRimScale), avgRimM * 0.52f * cohRimScale * rimProfile);
                        }
                        if (indentM <= 0.0005f && lipM <= 0.0005f)
                            continue;

                        int rgba = (row + gx) * 4;
                        float prevR = _nearGrid[rgba];
                        float prevG = _nearGrid[rgba + 1];
                        float kSmooth = MathF.Min(kSmoothMax, 2.0f * MathF.Min(prevR, indentM));
                        float mergedR = kSmooth > 1e-5f
                            ? MathF.Min(1.10f, SmoothMax(prevR, indentM, kSmooth))
                            : MathF.Max(prevR, indentM);
                        float insidePit = SmoothStep01(0.004f, 0.025f, mergedR);
                        float mergedG = MathF.Max(prevG, lipM) * (1.0f - Math.Clamp(insidePit, 0.0f, 1.0f) * 0.94f);

                        _nearGrid[rgba] = mergedR;
                        _nearGrid[rgba + 1] = mergedG;
                        float edgeFactor = MathF.Max(pitProfile, rimProfile);
                        float newSharp = avgSharpness * SmoothStep01(0.01f, 0.12f, edgeFactor) * 0.90f;
                        if (newSharp > _nearGrid[rgba + 2])
                            _nearGrid[rgba + 2] = newSharp;
                        float newPosthole = avgPosthole * pitProfile;
                        if (newPosthole > _nearGrid[rgba + 3])
                            _nearGrid[rgba + 3] = newPosthole;
                    }
                }
            }
        }

        if (hasCohesiveDirty)
        {
            ApplyCohesiveBridgePinchGuard(cohesiveMinX, cohesiveMinZ, cohesiveMaxX, cohesiveMaxZ);
            int cohPasses = Math.Clamp(Tuning.CohesiveBlurPasses, 0, 12);
            if (cohPasses > 0)
                BlurNearGridRG(cohesiveMinX, cohesiveMinZ, cohesiveMaxX, cohesiveMaxZ, 0.68f, 0.16f, 0.0f, passes: cohPasses);
        }

        // =========================================================================
        // PASS 2: Fluffy Powder Two-Leg Plowed Trench (left->left & right->right, ref_08)
        // =========================================================================
        RasterizeFluffyTwoLegTrench(
            nearCount,
            originX,
            originZ,
            ref hasFluffyDirty,
            ref fluffyMinX,
            ref fluffyMinZ,
            ref fluffyMaxX,
            ref fluffyMaxZ);

        // Push soft, broad asymmetric powder pillows outward along the OUTER sides of each fluffy trail ONLY
        // (suppressed wherever mergedR > 0.04 m so rims never pile up inside the shared trench between legs).
        Array.Clear(_nearVisited, 0, nearCount);
        for (int start = 0; start < nearCount; start++)
        {
            if (_nearVisited[start] || _nearMeta[start].Regime != 1)
                continue;
            if (_nearPrevLink[start] >= 0)
                continue;
            RasterizeFluffyOuterPillows(
                start,
                originX,
                originZ,
                ref hasFluffyDirty,
                ref fluffyMinX,
                ref fluffyMinZ,
                ref fluffyMaxX,
                ref fluffyMaxZ);
        }
        for (int start = 0; start < nearCount; start++)
        {
            if (_nearVisited[start] || _nearMeta[start].Regime != 1)
                continue;
            RasterizeFluffyOuterPillows(
                start,
                originX,
                originZ,
                ref hasFluffyDirty,
                ref fluffyMinX,
                ref fluffyMinZ,
                ref fluffyMaxX,
                ref fluffyMaxZ);
        }

        if (hasFluffyDirty)
        {
            ApplyFluffyInternalRidgeSlumpGuard(fluffyMinX, fluffyMinZ, fluffyMaxX, fluffyMaxZ);
            if (Tuning.FluffyPocketDepthM > 0.0005f)
            {
                StampFluffyPreBlurAlcoves(
                    nearCount,
                    originX,
                    originZ,
                    Tuning.FluffyPocketDepthM,
                    ref fluffyMinX,
                    ref fluffyMinZ,
                    ref fluffyMaxX,
                    ref fluffyMaxZ);
            }
            int fluffyPasses = Math.Clamp(Tuning.FluffyBlurPasses, 0, 12);
            if (fluffyPasses > 0)
                BlurNearGridRG(fluffyMinX, fluffyMinZ, fluffyMaxX, fluffyMaxZ, 0.375f, 0.25f, 0.0625f, passes: fluffyPasses);
        }

        // =========================================================================
        // PASS 3: Steep Side-Slope Continuous 0.04 m Spline Traverse Bench (ref_07)
        // =========================================================================
        Array.Clear(_nearVisited, 0, nearCount);
        for (int start = 0; start < nearCount; start++)
        {
            if (_nearVisited[start] || _nearMeta[start].Regime != 2)
                continue;
            if (_nearPrevLink[start] >= 0)
                continue;
            RasterizeSideSlopeSplineChain(
                start,
                originX,
                originZ,
                sampleElevationMeters,
                ref hasSlopeDirty,
                ref slopeMinX,
                ref slopeMinZ,
                ref slopeMaxX,
                ref slopeMaxZ);
        }
        for (int start = 0; start < nearCount; start++)
        {
            if (_nearVisited[start] || _nearMeta[start].Regime != 2)
                continue;
            RasterizeSideSlopeSplineChain(
                start,
                originX,
                originZ,
                sampleElevationMeters,
                ref hasSlopeDirty,
                ref slopeMinX,
                ref slopeMinZ,
                ref slopeMaxX,
                ref slopeMaxZ);
        }

        if (hasSlopeDirty)
        {
            int benchPasses = Math.Clamp(Tuning.BenchBlurPasses, 0, 12);
            if (benchPasses > 0)
                BlurNearGridRG(slopeMinX, slopeMinZ, slopeMaxX, slopeMaxZ, 0.375f, 0.25f, 0.0625f, passes: benchPasses);

            // Crisp cupped boot-sole footprints stamped gravity-level flat onto the walkable bench ledge (ref_07).
            if (Tuning.BenchPocketDepthM > 0.0005f)
            {
                StampSideSlopeBootTreads(nearCount, originX, originZ, ref slopeMinX, ref slopeMinZ, ref slopeMaxX, ref slopeMaxZ);
                BlurNearGridRG(slopeMinX, slopeMinZ, slopeMaxX, slopeMaxZ, 0.72f, 0.14f, 0.0f, passes: 1);
            }
        }
    }

    private void CollectAndSmoothChain(int startIdx, int xySmoothPasses, int depthSmoothPasses)
    {
        _chainIndices.Clear();
        int cur = startIdx;
        while (cur >= 0 && !_nearVisited[cur])
        {
            _nearVisited[cur] = true;
            _chainIndices.Add(cur);
            cur = _nearNextLink[cur];
        }

        int n = _chainIndices.Count;
        for (int k = 0; k < n; k++)
        {
            int idx = _chainIndices[k];
            _nearSmoothX[k] = _nearMeta[idx].WorldX;
            _nearSmoothZ[k] = _nearMeta[idx].WorldZ;
            _nearSmoothD[k] = _nearMeta[idx].DepthM;
        }

        if (n < 2)
            return;

        for (int pass = 0; pass < xySmoothPasses; pass++)
        {
            for (int k = 0; k < n; k++)
            {
                if (k > 0 && k < n - 1)
                {
                    _nearTmpX[k] = 0.25 * _nearSmoothX[k - 1] + 0.50 * _nearSmoothX[k] + 0.25 * _nearSmoothX[k + 1];
                    _nearTmpZ[k] = 0.25 * _nearSmoothZ[k - 1] + 0.50 * _nearSmoothZ[k] + 0.25 * _nearSmoothZ[k + 1];
                }
                else if (k == 0 && n >= 3)
                {
                    double midX = 0.5 * (_nearSmoothX[0] + _nearSmoothX[1]);
                    double midZ = 0.5 * (_nearSmoothZ[0] + _nearSmoothZ[1]);
                    double dirX = _nearSmoothX[2] - _nearSmoothX[0];
                    double dirZ = _nearSmoothZ[2] - _nearSmoothZ[0];
                    double dirLen = Math.Sqrt(dirX * dirX + dirZ * dirZ);
                    if (dirLen > 1e-4)
                    {
                        dirX /= dirLen;
                        dirZ /= dirLen;
                        double along = (_nearSmoothX[0] - midX) * dirX + (_nearSmoothZ[0] - midZ) * dirZ;
                        _nearTmpX[0] = midX + dirX * along;
                        _nearTmpZ[0] = midZ + dirZ * along;
                    }
                    else
                    {
                        _nearTmpX[0] = _nearSmoothX[0];
                        _nearTmpZ[0] = _nearSmoothZ[0];
                    }
                }
                else if (k == n - 1 && n >= 3)
                {
                    double midX = 0.5 * (_nearSmoothX[n - 2] + _nearSmoothX[n - 1]);
                    double midZ = 0.5 * (_nearSmoothZ[n - 2] + _nearSmoothZ[n - 1]);
                    double dirX = _nearSmoothX[n - 1] - _nearSmoothX[n - 3];
                    double dirZ = _nearSmoothZ[n - 1] - _nearSmoothZ[n - 3];
                    double dirLen = Math.Sqrt(dirX * dirX + dirZ * dirZ);
                    if (dirLen > 1e-4)
                    {
                        dirX /= dirLen;
                        dirZ /= dirLen;
                        double along = (_nearSmoothX[n - 1] - midX) * dirX + (_nearSmoothZ[n - 1] - midZ) * dirZ;
                        _nearTmpX[n - 1] = midX + dirX * along;
                        _nearTmpZ[n - 1] = midZ + dirZ * along;
                    }
                    else
                    {
                        _nearTmpX[n - 1] = _nearSmoothX[n - 1];
                        _nearTmpZ[n - 1] = _nearSmoothZ[n - 1];
                    }
                }
                else
                {
                    _nearTmpX[k] = _nearSmoothX[k];
                    _nearTmpZ[k] = _nearSmoothZ[k];
                }
            }
            Array.Copy(_nearTmpX, _nearSmoothX, n);
            Array.Copy(_nearTmpZ, _nearSmoothZ, n);
        }

        for (int pass = 0; pass < depthSmoothPasses; pass++)
        {
            for (int k = 0; k < n; k++)
            {
                if (k > 0 && k < n - 1)
                    _nearTmpD[k] = 0.25f * _nearSmoothD[k - 1] + 0.50f * _nearSmoothD[k] + 0.25f * _nearSmoothD[k + 1];
                else if (k == 0)
                    _nearTmpD[k] = 0.65f * _nearSmoothD[0] + 0.35f * _nearSmoothD[1];
                else
                    _nearTmpD[k] = 0.65f * _nearSmoothD[n - 1] + 0.35f * _nearSmoothD[n - 2];
            }
            Array.Copy(_nearTmpD, _nearSmoothD, n);
        }
    }

    private void BuildDenseCatmullRomSamples(
        List<SnowTrackStamp> stamps,
        int[] orderIndices,
        double originX,
        double originZ,
        Func<double, double, double> sampleElevationMeters,
        bool sampleSlopePerPoint,
        float sampleSpacingMeters = SplineSampleSpacingMeters)
    {
        _splineSamples.Clear();
        int n = _chainIndices.Count;
        if (n == 0)
            return;

        if (n == 1)
        {
            StampMeta m = _nearMeta[_chainIndices[0]];
            double surfY = sampleElevationMeters != null ? sampleElevationMeters(m.WorldX, m.WorldZ) : 0.0;
            SnowTrackStamp st = stamps[orderIndices[_chainIndices[0]]];
            float yaw = (float)st.YawRadians.Radians().ToDisplayDouble();
            float tx = -MathF.Sin(yaw);
            float tz = -MathF.Cos(yaw);
            _splineSamples.Add(new SplineSample
            {
                RelX = (float)(m.WorldX - originX),
                RelZ = (float)(m.WorldZ - originZ),
                WorldX = m.WorldX,
                WorldZ = m.WorldZ,
                SurfY = surfY,
                TanX = tx,
                TanZ = tz,
                RightX = -tz,
                RightZ = tx,
                GxSlope = m.GxSlope,
                GzSlope = m.GzSlope,
                SlopeMag = m.SlopeMag,
                DownX = m.DownX,
                DownZ = m.DownZ,
                SteepnessT = m.SteepnessT,
                DepthM = m.DepthM,
                Sharpness = m.Sharpness,
                Posthole = m.Posthole,
                ArcLenM = 0.0f,
            });
            return;
        }

        float arcLen = 0.0f;
        for (int seg = 0; seg < n - 1; seg++)
        {
            int i0 = Math.Max(0, seg - 1);
            int i1 = seg;
            int i2 = seg + 1;
            int i3 = Math.Min(n - 1, seg + 2);

            double x0 = _nearSmoothX[i0], z0 = _nearSmoothZ[i0];
            double x1 = _nearSmoothX[i1], z1 = _nearSmoothZ[i1];
            double x2 = _nearSmoothX[i2], z2 = _nearSmoothZ[i2];
            double x3 = _nearSmoothX[i3], z3 = _nearSmoothZ[i3];

            if (seg == 0)
            {
                x0 = 2.0 * x1 - x2;
                z0 = 2.0 * z1 - z2;
            }
            if (seg == n - 2)
            {
                x3 = 2.0 * x2 - x1;
                z3 = 2.0 * z2 - z1;
            }

            float chordLen = MathF.Sqrt((float)((x2 - x1) * (x2 - x1) + (z2 - z1) * (z2 - z1)));
            int steps = Math.Max(1, (int)MathF.Ceiling(chordLen / MathF.Max(0.02f, sampleSpacingMeters)));
            StampMeta m1 = _nearMeta[_chainIndices[i1]];
            StampMeta m2 = _nearMeta[_chainIndices[i2]];
            float d1 = _nearSmoothD[i1];
            float d2 = _nearSmoothD[i2];

            int endStep = seg == n - 2 ? steps : steps - 1;
            for (int s = 0; s <= endStep; s++)
            {
                float t = s / (float)steps;
                double wx = EvalCatmullRom(x0, x1, x2, x3, t);
                double wz = EvalCatmullRom(z0, z1, z2, z3, t);
                if (_splineSamples.Count > 0)
                {
                    SplineSample prev = _splineSamples[_splineSamples.Count - 1];
                    float ds = MathF.Sqrt((float)((wx - prev.WorldX) * (wx - prev.WorldX) + (wz - prev.WorldZ) * (wz - prev.WorldZ)));
                    arcLen += ds;
                }

                float gxSlope = Lerp(m1.GxSlope, m2.GxSlope, t);
                float gzSlope = Lerp(m1.GzSlope, m2.GzSlope, t);
                double surfY = 0.0;
                if (sampleSlopePerPoint && sampleElevationMeters != null)
                {
                    surfY = sampleElevationMeters(wx, wz);
                    double hXp = sampleElevationMeters(wx + 0.4, wz);
                    double hXm = sampleElevationMeters(wx - 0.4, wz);
                    double hZp = sampleElevationMeters(wx, wz + 0.4);
                    double hZm = sampleElevationMeters(wx, wz - 0.4);
                    gxSlope = Math.Clamp((float)((hXp - hXm) * 1.25), -1.0f, 1.0f);
                    gzSlope = Math.Clamp((float)((hZp - hZm) * 1.25), -1.0f, 1.0f);
                }
                float slopeMag = MathF.Sqrt(gxSlope * gxSlope + gzSlope * gzSlope);
                float downX = slopeMag > 0.01f ? -gxSlope / slopeMag : 0.0f;
                float downZ = slopeMag > 0.01f ? -gzSlope / slopeMag : 0.0f;
                float steepnessT = SmoothStep01(0.12f, 0.45f, slopeMag);

                _splineSamples.Add(new SplineSample
                {
                    RelX = (float)(wx - originX),
                    RelZ = (float)(wz - originZ),
                    WorldX = wx,
                    WorldZ = wz,
                    SurfY = surfY,
                    GxSlope = gxSlope,
                    GzSlope = gzSlope,
                    SlopeMag = slopeMag,
                    DownX = downX,
                    DownZ = downZ,
                    SteepnessT = steepnessT,
                    DepthM = Lerp(d1, d2, t),
                    Sharpness = Lerp(m1.Sharpness, m2.Sharpness, t),
                    Posthole = Lerp(m1.Posthole, m2.Posthole, t),
                    ArcLenM = arcLen,
                });
            }
        }

        // Compute smooth central-difference tangents along the dense 0.04 m polyline.
        int mCount = _splineSamples.Count;
        for (int k = 0; k < mCount; k++)
        {
            int kp = Math.Max(0, k - 1);
            int kn = Math.Min(mCount - 1, k + 1);
            float tx = _splineSamples[kn].RelX - _splineSamples[kp].RelX;
            float tz = _splineSamples[kn].RelZ - _splineSamples[kp].RelZ;
            float len = MathF.Sqrt(tx * tx + tz * tz);
            if (len > 1e-5f)
            {
                tx /= len;
                tz /= len;
            }
            else
            {
                tx = 0.0f;
                tz = -1.0f;
            }
            SplineSample smp = _splineSamples[k];
            smp.TanX = tx;
            smp.TanZ = tz;
            smp.RightX = -tz;
            smp.RightZ = tx;
            _splineSamples[k] = smp;
        }
    }

    private void BinSplineCoarseSpans(float maxReachM, float gridStepMeters = NearStepMeters, float sampleSpacingMeters = SplineSampleSpacingMeters)
    {
        for (int i = 0; i < _activeTiles.Count; i++)
            _tileCoarseSpans[_activeTiles[i]].Clear();
        _activeTiles.Clear();

        int mCount = _splineSamples.Count;
        if (mCount == 0)
            return;

        float tileReachM = maxReachM + SplineCoarseStride * sampleSpacingMeters * 0.65f + gridStepMeters;
        float invTileM = 1.0f / (TileSize * gridStepMeters);

        for (int c = 0; c < mCount; c += SplineCoarseStride)
        {
            int cEnd = Math.Min(mCount - 1, c + SplineCoarseStride);
            float minX = _splineSamples[c].RelX;
            float maxX = minX;
            float minZ = _splineSamples[c].RelZ;
            float maxZ = minZ;
            for (int k = c + 1; k <= cEnd; k++)
            {
                float rx = _splineSamples[k].RelX;
                float rz = _splineSamples[k].RelZ;
                if (rx < minX) minX = rx;
                if (rx > maxX) maxX = rx;
                if (rz < minZ) minZ = rz;
                if (rz > maxZ) maxZ = rz;
            }

            int tx0 = Math.Clamp((int)MathF.Floor((minX - tileReachM) * invTileM), 0, TileGridDim - 1);
            int tx1 = Math.Clamp((int)MathF.Floor((maxX + tileReachM) * invTileM), 0, TileGridDim - 1);
            int tz0 = Math.Clamp((int)MathF.Floor((minZ - tileReachM) * invTileM), 0, TileGridDim - 1);
            int tz1 = Math.Clamp((int)MathF.Floor((maxZ + tileReachM) * invTileM), 0, TileGridDim - 1);

            for (int tz = tz0; tz <= tz1; tz++)
            {
                int row = tz * TileGridDim;
                for (int tx = tx0; tx <= tx1; tx++)
                {
                    int tileIdx = row + tx;
                    List<int> list = _tileCoarseSpans[tileIdx];
                    if (list.Count == 0)
                        _activeTiles.Add(tileIdx);
                    list.Add(c);
                }
            }
        }
    }

    private bool FindClosestOnSpline(
        float relPx,
        float relPz,
        List<int> coarseSpans,
        float maxReachSq,
        out int bestSegIdx,
        out float bestSegT,
        out float bestDistSq,
        out float bestOffX,
        out float bestOffZ,
        out float endDistM)
    {
        int mCount = _splineSamples.Count;
        bestSegIdx = 0;
        bestSegT = 0.0f;
        bestDistSq = float.MaxValue;
        bestOffX = 0.0f;
        bestOffZ = 0.0f;
        endDistM = 0.0f;

        if (mCount == 1)
        {
            SplineSample s0 = _splineSamples[0];
            float ox = relPx - s0.RelX;
            float oz = relPz - s0.RelZ;
            float d2 = ox * ox + oz * oz;
            if (d2 > maxReachSq)
                return false;
            bestDistSq = d2;
            bestOffX = ox;
            bestOffZ = oz;
            endDistM = MathF.Sqrt(d2);
            return true;
        }

        int spanCount = coarseSpans.Count;
        for (int si = 0; si < spanCount; si++)
        {
            int cStart = coarseSpans[si];
            int cEnd = Math.Min(mCount - 2, cStart + SplineCoarseStride - 1);
            for (int k = cStart; k <= cEnd; k++)
            {
                SplineSample a = _splineSamples[k];
                SplineSample b = _splineSamples[k + 1];
                float dx = b.RelX - a.RelX;
                float dz = b.RelZ - a.RelZ;
                float lenSq = dx * dx + dz * dz;
                float px = relPx - a.RelX;
                float pz = relPz - a.RelZ;
                float t = lenSq > 1e-8f ? Math.Clamp((px * dx + pz * dz) / lenSq, 0.0f, 1.0f) : 0.0f;
                float ox = px - dx * t;
                float oz = pz - dz * t;
                float d2 = ox * ox + oz * oz;
                if (d2 < bestDistSq)
                {
                    bestDistSq = d2;
                    bestSegIdx = k;
                    bestSegT = t;
                    bestOffX = ox;
                    bestOffZ = oz;
                }
            }
        }

        if (bestDistSq > maxReachSq)
            return false;

        // Compute longitudinal overshoot past open spline start/end for clean rounded end-caps.
        if (bestSegIdx == 0 && bestSegT <= 0.0001f)
        {
            SplineSample s0 = _splineSamples[0];
            float back = -(bestOffX * s0.TanX + bestOffZ * s0.TanZ);
            if (back > 0.0f)
                endDistM = back;
        }
        else if (bestSegIdx == mCount - 2 && bestSegT >= 0.9999f)
        {
            SplineSample sEnd = _splineSamples[mCount - 1];
            float fwd = bestOffX * sEnd.TanX + bestOffZ * sEnd.TanZ;
            if (fwd > 0.0f)
                endDistM = fwd;
        }

        return true;
    }

    private void RasterizeFluffyTwoLegTrench(
        int nearCount,
        double originX,
        double originZ,
        ref bool hasDirty,
        ref int dirtyMinX,
        ref int dirtyMinZ,
        ref int dirtyMaxX,
        ref int dirtyMaxZ)
    {
        float bowlRadiusBase = Math.Clamp(Tuning.FluffyRadiusM * Tuning.FluffyWidthScale, 0.22f, 0.60f);
        float wallInnerBowl = Math.Clamp(Tuning.FluffyWallInner, 0.16f, 0.72f);
        const float pitOuterBowl = 1.32f;
        float fluffyWarpAmp = MathF.Max(0.0f, Tuning.FluffyEdgeWarpM);

        // 2A. Carve individual deep, wide, strongly asymmetric collapsing leg plunge bowls at each fluffy footstep
        // so NO two bowls read as circular or repeated molds (ref_08).
        for (int i = 0; i < nearCount; i++)
        {
            StampMeta meta = _nearMeta[i];
            if (meta.Regime != 1 || meta.DepthM <= 0.02f)
                continue;

            SnowTrackStamp stamp = _nearScratchStamps[_nearOrderIndices[i]];
            double worldX = meta.WorldX;
            double worldZ = meta.WorldZ;
            float relX = (float)(worldX - originX);
            float relZ = (float)(worldZ - originZ);

            float yaw = (float)stamp.YawRadians.Radians().ToDisplayDouble();
            float fwdX = -MathF.Sin(yaw);
            float fwdZ = -MathF.Cos(yaw);
            float rightX = MathF.Cos(yaw);
            float rightZ = -MathF.Sin(yaw);

            uint h = HashStampCoords(worldX, worldZ);
            float rW = bowlRadiusBase * Lerp(0.68f, 1.42f, HashUnit(h ^ 0x9E3779B9u));
            float rL = bowlRadiusBase * Lerp(0.95f, 1.55f, HashUnit(h ^ 0x85EBCA6Bu));
            float invRW = 1.0f / rW;
            float invRL = 1.0f / rL;
            float bowlDepthM = Math.Clamp(meta.DepthM * Lerp(0.76f, 1.24f, HashUnit(h ^ 0x517CC1B7u)), 0.08f, 0.95f);
            float sloughShiftM = (HashUnit(h ^ 0xC2B2AE35u) - 0.5f) * 0.24f; // +-0.12 m lateral slough asymmetry
            float asymSkew = (HashUnit(h ^ 0x3C6EF372u) - 0.5f) * 0.36f;

            float extL = rL * pitOuterBowl + fluffyWarpAmp * 1.45f + NearStepMeters;
            float extW = rW * pitOuterBowl * 1.22f + MathF.Abs(sloughShiftM) + fluffyWarpAmp * 1.45f + NearStepMeters;
            float halfBoxX = MathF.Abs(fwdX) * extL + MathF.Abs(rightX) * extW;
            float halfBoxZ = MathF.Abs(fwdZ) * extL + MathF.Abs(rightZ) * extW;

            int minX = Math.Clamp((int)MathF.Floor((relX - halfBoxX) * NearInvStepMeters), 0, NearTextureSize - 1);
            int maxX = Math.Clamp((int)MathF.Ceiling((relX + halfBoxX) * NearInvStepMeters), 0, NearTextureSize - 1);
            int minZ = Math.Clamp((int)MathF.Floor((relZ - halfBoxZ) * NearInvStepMeters), 0, NearTextureSize - 1);
            int maxZ = Math.Clamp((int)MathF.Ceiling((relZ + halfBoxZ) * NearInvStepMeters), 0, NearTextureSize - 1);

            for (int gz = minZ; gz <= maxZ; gz++)
            {
                float dz = (gz + 0.5f) * NearStepMeters - relZ;
                double worldTexelZ = originZ + (gz + 0.5) * NearStepMeters;
                int row = gz * NearTextureSize;
                for (int gx = minX; gx <= maxX; gx++)
                {
                    float dx = (gx + 0.5f) * NearStepMeters - relX;
                    double worldTexelX = originX + (gx + 0.5) * NearStepMeters;

                    float uFwd = dx * fwdX + dz * fwdZ;
                    float uRight = dx * rightX + dz * rightZ + sloughShiftM;

                    if (fluffyWarpAmp > 0.0001f)
                    {
                        float wX = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 2.4, 1.10, 0.52, 0.55f, 0.30f, 0.15f, 7.3);
                        float wZ = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 2.4, 1.10, 0.52, 0.55f, 0.30f, 0.15f, 31.9);
                        uRight += fluffyWarpAmp * 0.96f * wX;
                        uFwd += fluffyWarpAmp * 0.96f * wZ;
                    }

                    float sideScale = uRight >= 0.0f ? (1.0f + asymSkew) : (1.0f - asymSkew);
                    float nx = (uRight * invRW) / MathF.Max(0.65f, sideScale);
                    float ny = uFwd * invRL;
                    float rNorm = MathF.Sqrt(nx * nx + ny * ny);
                    if (rNorm >= pitOuterBowl)
                        continue;

                    float uT = 1.0f - SmoothStep01(wallInnerBowl, pitOuterBowl, rNorm);
                    float pitProfile = MathF.Pow(uT, 0.85f);
                    float depthMod = 1.0f + 0.14f * SampleMultiScaleFbm(worldTexelX, worldTexelZ, 2.2, 1.05, 0.48, 0.56f, 0.30f, 0.14f, 67.1);
                    float indentM = Math.Clamp(bowlDepthM * depthMod * pitProfile, 0.0f, 0.95f);
                    if (indentM <= 0.0005f)
                        continue;

                    int rgba = (row + gx) * 4;
                    float prevR = _nearGrid[rgba];
                    float kSmooth = MathF.Min(0.085f, 2.0f * MathF.Min(prevR, indentM));
                    float mergedR = kSmooth > 1e-5f
                        ? MathF.Min(0.95f, SmoothMax(prevR, indentM, kSmooth))
                        : MathF.Max(prevR, indentM);
                    _nearGrid[rgba] = mergedR;

                    float newSharp = meta.Sharpness * SmoothStep01(0.01f, 0.12f, pitProfile) * 0.16f;
                    if (newSharp > _nearGrid[rgba + 2])
                        _nearGrid[rgba + 2] = newSharp;
                    float newPosthole = meta.Posthole * pitProfile;
                    if (newPosthole > _nearGrid[rgba + 3])
                        _nearGrid[rgba + 3] = newPosthole;

                    hasDirty = true;
                    if (gx < dirtyMinX) dirtyMinX = gx;
                    if (gz < dirtyMinZ) dirtyMinZ = gz;
                    if (gx > dirtyMaxX) dirtyMaxX = gx;
                    if (gz > dirtyMaxZ) dirtyMaxZ = gz;
                }
            }
        }

        // 2B. Connect each fluffy footstep forward to the next SAME-FOOT stamp (left->left, right->right)
        // with an organically warped, irregular-collapse leg/shin channel so the center snow divider collapses
        // unevenly (tall soft snow bridge here, wide collapsed open bowl there — zero braided washboard!).
        float chanRadiusBase = Math.Clamp(bowlRadiusBase * 0.80f, 0.28f, 0.42f);
        float wallInnerChan = Math.Clamp(wallInnerBowl * 0.86f, 0.14f, 0.64f);
        const float pitOuterChan = 1.32f;

        for (int ia = 0; ia < nearCount; ia++)
        {
            StampMeta metaA = _nearMeta[ia];
            if (metaA.Regime != 1 || metaA.DepthM <= 0.04f)
                continue;
            int ib = _nearSameFootNextLink[ia];
            if (ib < 0 || _nearMeta[ib].Regime != 1)
                continue;

            StampMeta metaB = _nearMeta[ib];
            float relAX = (float)(metaA.WorldX - originX);
            float relAZ = (float)(metaA.WorldZ - originZ);
            float relBX = (float)(metaB.WorldX - originX);
            float relBZ = (float)(metaB.WorldZ - originZ);
            float segDx = relBX - relAX;
            float segDz = relBZ - relAZ;
            float segLen = MathF.Sqrt(segDx * segDx + segDz * segDz);
            if (segLen <= 1e-4f)
                continue;
            float segDirX = segDx / segLen;
            float segDirZ = segDz / segLen;
            float perpX = -segDirZ;
            float perpZ = segDirX;

            float avgSharp = 0.5f * (metaA.Sharpness + metaB.Sharpness);
            float avgPost = 0.5f * (metaA.Posthole + metaB.Posthole);
            float outerMargin = chanRadiusBase * 1.42f * pitOuterChan + fluffyWarpAmp * 1.45f + NearStepMeters;

            int minX = Math.Clamp((int)MathF.Floor((MathF.Min(relAX, relBX) - outerMargin) * NearInvStepMeters), 0, NearTextureSize - 1);
            int maxX = Math.Clamp((int)MathF.Ceiling((MathF.Max(relAX, relBX) + outerMargin) * NearInvStepMeters), 0, NearTextureSize - 1);
            int minZ = Math.Clamp((int)MathF.Floor((MathF.Min(relAZ, relBZ) - outerMargin) * NearInvStepMeters), 0, NearTextureSize - 1);
            int maxZ = Math.Clamp((int)MathF.Ceiling((MathF.Max(relAZ, relBZ) + outerMargin) * NearInvStepMeters), 0, NearTextureSize - 1);

            for (int gz = minZ; gz <= maxZ; gz++)
            {
                float relPz = (gz + 0.5f) * NearStepMeters;
                double worldTexelZ = originZ + (gz + 0.5) * NearStepMeters;
                int row = gz * NearTextureSize;
                for (int gx = minX; gx <= maxX; gx++)
                {
                    float relPx = (gx + 0.5f) * NearStepMeters;
                    double worldTexelX = originX + (gx + 0.5) * NearStepMeters;

                    float px = relPx - relAX;
                    float pz = relPz - relAZ;
                    float alongM = px * segDirX + pz * segDirZ;
                    float tSeg = Math.Clamp(alongM / segLen, 0.0f, 1.0f);
                    float offX = relPx - (relAX + segDx * tSeg);
                    float offZ = relPz - (relAZ + segDz * tSeg);

                    float latDist = offX * perpX + offZ * perpZ;
                    float alongOver = alongM < 0.0f ? -alongM : (alongM > segLen ? alongM - segLen : 0.0f);

                    // Broad non-periodic 2D domain warp + irregular center-bridge collapse modulation.
                    float nLatWarp = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 2.4, 1.10, 0.52, 0.56f, 0.30f, 0.14f, 19.4);
                    float nCollapse = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 2.6, 1.20, 0.55, 0.58f, 0.28f, 0.14f, 47.2);
                    float collapseT = SmoothStep01(-0.55f, 0.65f, nCollapse); // 0 = intact tall soft saddle, 1 = wide collapsed open bowl

                    float warpedLat = latDist + fluffyWarpAmp * 1.02f * nLatWarp;
                    float dist = MathF.Sqrt(warpedLat * warpedLat + alongOver * alongOver);
                    float localChanRadius = chanRadiusBase * Lerp(0.74f, 1.38f, collapseT);
                    float rNorm = dist / localChanRadius;
                    if (rNorm >= pitOuterChan)
                        continue;

                    float nDepth = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 2.4, 1.15, 0.52, 0.54f, 0.32f, 0.14f, 83.7);
                    float uT = 1.0f - SmoothStep01(wallInnerChan, pitOuterChan, rNorm);
                    float pitProfile = MathF.Pow(uT, 0.86f);
                    float interpDepth = Lerp(metaA.DepthM, metaB.DepthM, tSeg);
                    // Irregularly collapsed shin channel: shallow (~48%) where center saddle survives, deep (~90%) where collapsed.
                    float chanFrac = Math.Clamp(Lerp(0.48f, 0.90f, collapseT) + 0.08f * nDepth, 0.42f, 0.94f);
                    float indentM = Math.Clamp(interpDepth * chanFrac * pitProfile, 0.0f, 0.92f);
                    if (indentM <= 0.0005f)
                        continue;

                    int rgba = (row + gx) * 4;
                    float prevR = _nearGrid[rgba];
                    float kSmooth = MathF.Min(0.080f, 2.0f * MathF.Min(prevR, indentM));
                    float mergedR = kSmooth > 1e-5f
                        ? MathF.Min(0.95f, SmoothMax(prevR, indentM, kSmooth))
                        : MathF.Max(prevR, indentM);
                    _nearGrid[rgba] = mergedR;

                    float newSharp = avgSharp * SmoothStep01(0.01f, 0.12f, pitProfile) * 0.16f;
                    if (newSharp > _nearGrid[rgba + 2])
                        _nearGrid[rgba + 2] = newSharp;
                    float newPosthole = avgPost * pitProfile;
                    if (newPosthole > _nearGrid[rgba + 3])
                        _nearGrid[rgba + 3] = newPosthole;

                    hasDirty = true;
                    if (gx < dirtyMinX) dirtyMinX = gx;
                    if (gz < dirtyMinZ) dirtyMinZ = gz;
                    if (gx > dirtyMaxX) dirtyMaxX = gx;
                    if (gz > dirtyMaxZ) dirtyMaxZ = gz;
                }
            }
        }
    }

    private float EstimateChainStanceHalfWidthMeters()
    {
        int n = _chainIndices.Count;
        if (n < 3)
            return 0.21f;
        double sum = 0.0;
        for (int k = 0; k < n; k++)
        {
            StampMeta m = _nearMeta[_chainIndices[k]];
            double dx = m.WorldX - _nearSmoothX[k];
            double dz = m.WorldZ - _nearSmoothZ[k];
            sum += Math.Sqrt(dx * dx + dz * dz);
        }
        return Math.Clamp((float)(sum / n), 0.0f, 0.35f);
    }

    private void RasterizeFluffyOuterPillows(
        int startIdx,
        double originX,
        double originZ,
        ref bool hasDirty,
        ref int dirtyMinX,
        ref int dirtyMinZ,
        ref int dirtyMaxX,
        ref int dirtyMaxZ)
    {
        float fluffyBermHeightM = MathF.Max(0.0f, Tuning.FluffyBermHeightM);
        if (fluffyBermHeightM <= 0.0005f)
            return;

        CollectAndSmoothChain(startIdx, xySmoothPasses: 8, depthSmoothPasses: 4);
        float stanceHalfW = EstimateChainStanceHalfWidthMeters();
        BuildDenseCatmullRomSamples(_nearScratchStamps, _nearOrderIndices, originX, originZ, sampleElevationMeters: null, sampleSlopePerPoint: false);
        int mCount = _splineSamples.Count;
        if (mCount == 0)
            return;

        float bowlRadius = Math.Clamp(Tuning.FluffyRadiusM * Tuning.FluffyWidthScale, 0.22f, 0.60f);
        float fluffyWarpAmp = MathF.Max(0.0f, Tuning.FluffyEdgeWarpM);
        float fluffyBermWScale = MathF.Max(0.25f, Tuning.FluffyBermWidthScale);

        float shoulderStartM = stanceHalfW + bowlRadius * 0.80f;
        float maxShoulderWidthM = Math.Clamp(0.84f * fluffyBermWScale * 1.32f, 0.70f, 2.00f);
        float maxReachM = shoulderStartM + maxShoulderWidthM + fluffyWarpAmp * 1.45f + NearStepMeters;
        float maxReachSq = maxReachM * maxReachM;

        BinSplineCoarseSpans(maxReachM);
        if (_activeTiles.Count == 0)
            return;

        for (int ti = 0; ti < _activeTiles.Count; ti++)
        {
            int tileIdx = _activeTiles[ti];
            List<int> spans = _tileCoarseSpans[tileIdx];
            int tx = tileIdx % TileGridDim;
            int tz = tileIdx / TileGridDim;
            int gx0 = tx * TileSize;
            int gz0 = tz * TileSize;
            int gx1 = Math.Min(NearTextureSize - 1, gx0 + TileSize - 1);
            int gz1 = Math.Min(NearTextureSize - 1, gz0 + TileSize - 1);

            for (int gz = gz0; gz <= gz1; gz++)
            {
                float relPz = (gz + 0.5f) * NearStepMeters;
                double worldTexelZ = originZ + (gz + 0.5) * NearStepMeters;
                int row = gz * NearTextureSize;

                for (int gx = gx0; gx <= gx1; gx++)
                {
                    int rgba = (row + gx) * 4;
                    float mergedR = _nearGrid[rgba];
                    // Never pile a rim inside the shared trench between legs (smoothly suppress wherever mergedR > 0.04 m).
                    if (mergedR >= 0.085f)
                        continue;

                    float relPx = (gx + 0.5f) * NearStepMeters;
                    if (!FindClosestOnSpline(relPx, relPz, spans, maxReachSq, out int segIdx, out float segT, out float distSq, out float offX, out float offZ, out float endDistM))
                        continue;

                    SplineSample sa = _splineSamples[segIdx];
                    SplineSample sb = segIdx + 1 < mCount ? _splineSamples[segIdx + 1] : sa;
                    // Side-asymmetric sampling offset so left and right displaced powder drifts NEVER mirror each other.
                    float signedSide = offX * sa.RightX + offZ * sa.RightZ;
                    double sideShift = signedSide >= 0.0f ? 193.7 : 0.0;

                    double worldTexelX = originX + (gx + 0.5) * NearStepMeters;
                    float dist = MathF.Sqrt(distSq);
                    float nEdge = SampleMultiScaleFbm(worldTexelX + sideShift, worldTexelZ - sideShift * 0.6, 2.8, 1.35, 0.65, 0.56f, 0.30f, 0.14f, 0.0);
                    float warpedDist = MathF.Max(0.0f, dist + fluffyWarpAmp * 1.12f * nEdge);
                    if (warpedDist <= shoulderStartM)
                        continue;

                    float nPillow = SampleMultiScaleFbm(worldTexelX + sideShift, worldTexelZ - sideShift * 0.7, 2.8, 1.30, 0.62, 0.58f, 0.28f, 0.14f, 41.7);
                    float nPillowW = SampleMultiScaleFbm(worldTexelX + sideShift * 0.5, worldTexelZ + sideShift * 0.4, 2.6, 1.25, 0.60, 0.58f, 0.28f, 0.14f, 73.1);
                    float shoulderWidthM = Math.Clamp(0.84f * fluffyBermWScale * (0.72f + 0.56f * (nPillowW * 0.5f + 0.5f)), 0.65f, 1.85f);
                    float shoulderEndM = shoulderStartM + shoulderWidthM;
                    if (warpedDist >= shoulderEndM)
                        continue;

                    float baseDepth = Math.Clamp(Lerp(sa.DepthM, sb.DepthM, segT), 0.08f, 0.85f);

                    float shoulderPeakM = shoulderStartM + shoulderWidthM * 0.34f;
                    float rise = SmoothStep01(shoulderStartM, shoulderPeakM, warpedDist);
                    float fall = 1.0f - SmoothStep01(shoulderPeakM, shoulderEndM, warpedDist);
                    float endCapFade = 1.0f - SmoothStep01(0.18f, 0.68f, endDistM);
                    float trenchSuppress = 1.0f - SmoothStep01(0.015f, 0.065f, mergedR);
                    // Discontinuous billowing snow drifts (0.15x..1.40x) so shoulders never read as uniform extruded tubes.
                    float pillowHeightMod = Lerp(0.15f, 1.40f, SmoothStep01(-0.55f, 0.65f, nPillow));
                    float rimProfile = rise * fall * endCapFade * trenchSuppress;
                    float bankTargetM = fluffyBermHeightM * 1.15f * Math.Clamp(baseDepth / 0.52f, 0.65f, 1.25f);
                    float lipM = MathF.Min(0.24f, bankTargetM * rimProfile * pillowHeightMod);
                    if (lipM <= 0.0005f)
                        continue;

                    if (lipM > _nearGrid[rgba + 1])
                        _nearGrid[rgba + 1] = lipM;

                    hasDirty = true;
                    if (gx < dirtyMinX) dirtyMinX = gx;
                    if (gz < dirtyMinZ) dirtyMinZ = gz;
                    if (gx > dirtyMaxX) dirtyMaxX = gx;
                    if (gz > dirtyMaxZ) dirtyMaxZ = gz;
                }
            }
        }
    }

    private void StampFluffyPreBlurAlcoves(
        int nearCount,
        double originX,
        double originZ,
        float pocketDepthM,
        ref int dirtyMinX,
        ref int dirtyMinZ,
        ref int dirtyMaxX,
        ref int dirtyMaxZ)
    {
        float warpAmp = MathF.Max(0.0f, Tuning.FluffyEdgeWarpM) * 0.45f;

        for (int i = 0; i < nearCount; i++)
        {
            StampMeta meta = _nearMeta[i];
            if (meta.Regime != 1 || meta.DepthM <= 0.05f)
                continue;

            SnowTrackStamp stamp = _nearScratchStamps[_nearOrderIndices[i]];
            double worldX = meta.WorldX;
            double worldZ = meta.WorldZ;

            // Pull alternating knee/thigh alcove slightly inward toward smoothed trail axis so it sloughs smoothly into the trough.
            int p = _nearPrevLink[i];
            int n = _nearNextLink[i];
            if (p >= 0 && n >= 0)
            {
                double midX = 0.5 * (_nearMeta[p].WorldX + _nearMeta[n].WorldX);
                double midZ = 0.5 * (_nearMeta[p].WorldZ + _nearMeta[n].WorldZ);
                worldX = worldX * 0.72 + midX * 0.28;
                worldZ = worldZ * 0.72 + midZ * 0.28;
            }

            float relX = (float)(worldX - originX);
            float relZ = (float)(worldZ - originZ);

            float yaw = (float)stamp.YawRadians.Radians().ToDisplayDouble();
            float sinY = MathF.Sin(yaw);
            float cosY = MathF.Cos(yaw);
            float fwdX = -sinY;
            float fwdZ = -cosY;
            float rightX = cosY;
            float rightZ = -sinY;

            uint stampHash = HashStampCoords(meta.WorldX, meta.WorldZ);
            float uDepth = HashUnit(stampHash ^ 0x517CC1B7u);
            float uR = Lerp(0.86f, 1.16f, HashUnit(stampHash ^ 0x9E3779B9u));
            float uL = Lerp(0.88f, 1.18f, HashUnit(stampHash ^ 0x85EBCA6Bu));
            // Broad, very soft knee/thigh slough alcove (~0.28-0.36 m radius) that blends into creamy powder during blur.
            float halfW = 0.30f * uR;
            float halfL = 0.35f * uL;
            float invHalfW = 1.0f / halfW;
            float invHalfL = 1.0f / halfL;
            float extraM = pocketDepthM * Lerp(0.68f, 1.28f, uDepth);

            float extL = halfL * 1.40f + warpAmp + NearStepMeters;
            float extW = halfW * 1.40f + warpAmp + NearStepMeters;
            float halfBoxX = MathF.Abs(fwdX) * extL + MathF.Abs(rightX) * extW;
            float halfBoxZ = MathF.Abs(fwdZ) * extL + MathF.Abs(rightZ) * extW;

            int minX = Math.Clamp((int)MathF.Floor((relX - halfBoxX) * NearInvStepMeters), 0, NearTextureSize - 1);
            int maxX = Math.Clamp((int)MathF.Ceiling((relX + halfBoxX) * NearInvStepMeters), 0, NearTextureSize - 1);
            int minZ = Math.Clamp((int)MathF.Floor((relZ - halfBoxZ) * NearInvStepMeters), 0, NearTextureSize - 1);
            int maxZ = Math.Clamp((int)MathF.Ceiling((relZ + halfBoxZ) * NearInvStepMeters), 0, NearTextureSize - 1);

            if (minX < dirtyMinX) dirtyMinX = minX;
            if (minZ < dirtyMinZ) dirtyMinZ = minZ;
            if (maxX > dirtyMaxX) dirtyMaxX = maxX;
            if (maxZ > dirtyMaxZ) dirtyMaxZ = maxZ;

            float maxAlcoveDepthM = MathF.Min(0.95f, meta.DepthM * 1.22f);

            for (int gz = minZ; gz <= maxZ; gz++)
            {
                float dz = (gz + 0.5f) * NearStepMeters - relZ;
                double worldTexelZ = originZ + (gz + 0.5) * NearStepMeters;
                int row = gz * NearTextureSize;
                for (int gx = minX; gx <= maxX; gx++)
                {
                    float dx = (gx + 0.5f) * NearStepMeters - relX;
                    double worldTexelX = originX + (gx + 0.5) * NearStepMeters;
                    float uFwd = dx * fwdX + dz * fwdZ;
                    float uRight = dx * rightX + dz * rightZ;

                    if (warpAmp > 0.0001f)
                    {
                        uRight += warpAmp * SampleMultiScaleFbm(worldTexelX, worldTexelZ, 1.4, 0.65, 0.32, 0.55f, 0.30f, 0.15f, 5.1);
                        uFwd += warpAmp * SampleMultiScaleFbm(worldTexelX, worldTexelZ, 1.4, 0.65, 0.32, 0.55f, 0.30f, 0.15f, 29.7);
                    }

                    float nx = uRight * invHalfW;
                    float ny = uFwd * invHalfL;
                    float r = MathF.Sqrt(nx * nx + ny * ny);
                    if (r >= 1.35f)
                        continue;

                    int rgba = (row + gx) * 4;
                    float prevR = _nearGrid[rgba];
                    if (prevR <= 0.03f)
                        continue;

                    float alcoveProfile = 1.0f - SmoothStep01(0.06f, 1.35f, r);
                    alcoveProfile = alcoveProfile * MathF.Sqrt(alcoveProfile); // wide soft sloughed bowl
                    float floorMask = SmoothStep01(0.03f, 0.18f, prevR);
                    float targetR = MathF.Min(maxAlcoveDepthM, prevR + extraM * alcoveProfile * floorMask);
                    if (targetR > prevR)
                    {
                        _nearGrid[rgba] = targetR;
                        _nearGrid[rgba + 1] *= 1.0f - alcoveProfile * floorMask * 0.70f;
                    }
                }
            }
        }
    }

    private void RasterizeSideSlopeSplineChain(
        int startIdx,
        double originX,
        double originZ,
        Func<double, double, double> sampleElevationMeters,
        ref bool hasDirty,
        ref int dirtyMinX,
        ref int dirtyMinZ,
        ref int dirtyMaxX,
        ref int dirtyMaxZ)
    {
        CollectAndSmoothChain(startIdx, xySmoothPasses: 3, depthSmoothPasses: 2);
        BuildDenseCatmullRomSamples(_nearScratchStamps, _nearOrderIndices, originX, originZ, sampleElevationMeters, sampleSlopePerPoint: true);
        int mCount = _splineSamples.Count;
        if (mCount == 0)
            return;

        float benchWallInner = Math.Clamp(Tuning.BenchWallInner, 0.04f, 0.85f);
        float benchWarpAmp = MathF.Max(0.0f, Tuning.BenchEdgeWarpM);
        float benchLipScale = MathF.Max(0.0f, Tuning.BenchLipHeightScale);
        float wallFootM = 0.14f + 0.22f * benchWallInner;
        float wallRunM = Lerp(0.36f, 0.14f, SmoothStep01(0.10f, 0.50f, benchWallInner));
        float wallCrestM = wallFootM + wallRunM;

        // Compute conservative max reach (uphill cut wall + fracture warp vs downhill daylight lip + 0.95 m slumped snow apron).
        float maxBenchDepthM = 0.28f;
        float minSlopeMag = 0.25f;
        for (int k = 0; k < mCount; k++)
        {
            if (_splineSamples[k].DepthM > maxBenchDepthM)
                maxBenchDepthM = _splineSamples[k].DepthM;
            if (_splineSamples[k].SlopeMag > 0.10f && _splineSamples[k].SlopeMag < minSlopeMag)
                minSlopeMag = _splineSamples[k].SlopeMag;
        }
        float maxDownhillReachM = MathF.Min(2.15f, (MathF.Min(0.38f, maxBenchDepthM) / MathF.Max(0.22f, minSlopeMag)) + 1.50f);
        float maxUphillReachM = wallCrestM + benchWarpAmp * 1.45f + 0.15f;
        float maxReachM = MathF.Max(maxUphillReachM, maxDownhillReachM) + NearStepMeters;
        float maxReachSq = maxReachM * maxReachM;

        BinSplineCoarseSpans(maxReachM);
        if (_activeTiles.Count == 0)
            return;

        for (int ti = 0; ti < _activeTiles.Count; ti++)
        {
            int tileIdx = _activeTiles[ti];
            List<int> spans = _tileCoarseSpans[tileIdx];
            int tx = tileIdx % TileGridDim;
            int tz = tileIdx / TileGridDim;
            int gx0 = tx * TileSize;
            int gz0 = tz * TileSize;
            int gx1 = Math.Min(NearTextureSize - 1, gx0 + TileSize - 1);
            int gz1 = Math.Min(NearTextureSize - 1, gz0 + TileSize - 1);

            for (int gz = gz0; gz <= gz1; gz++)
            {
                float relPz = (gz + 0.5f) * NearStepMeters;
                double worldTexelZ = originZ + (gz + 0.5) * NearStepMeters;
                int row = gz * NearTextureSize;

                for (int gx = gx0; gx <= gx1; gx++)
                {
                    float relPx = (gx + 0.5f) * NearStepMeters;
                    if (!FindClosestOnSpline(relPx, relPz, spans, maxReachSq, out int segIdx, out float segT, out _, out float offX, out float offZ, out float endDistM))
                        continue;

                    double worldTexelX = originX + (gx + 0.5) * NearStepMeters;

                    SplineSample sa = _splineSamples[segIdx];
                    SplineSample sb = segIdx + 1 < mCount ? _splineSamples[segIdx + 1] : sa;
                    float gxSlope = Lerp(sa.GxSlope, sb.GxSlope, segT);
                    float gzSlope = Lerp(sa.GzSlope, sb.GzSlope, segT);
                    float slopeMag = MathF.Sqrt(gxSlope * gxSlope + gzSlope * gzSlope);
                    float downX = slopeMag > 0.01f ? -gxSlope / slopeMag : sa.DownX;
                    float downZ = slopeMag > 0.01f ? -gzSlope / slopeMag : sa.DownZ;
                    float steepnessT = SmoothStep01(0.12f, 0.45f, slopeMag);

                    double centerX = sa.WorldX + (sb.WorldX - sa.WorldX) * segT;
                    double centerZ = sa.WorldZ + (sb.WorldZ - sa.WorldZ) * segT;
                    float benchDepthM = Math.Clamp(Lerp(sa.DepthM, sb.DepthM, segT), 0.08f, 0.36f);
                    float interpSharp = Lerp(sa.Sharpness, sb.Sharpness, segT);
                    float interpPost = Lerp(sa.Posthole, sb.Posthole, segT);

                    // Gravity-level bench elevation modulated by +-0.03 m organic low-freq undulation (hand-kicked, never CAD-flat).
                    float floorUndulM = 0.03f * SampleMultiScaleFbm(centerX, centerZ, 2.2, 0.95, 0.45, 0.60f, 0.28f, 0.12f, 31.4);
                    // localSurfY - benchY = (centerSurfY + slopeDeltaM) - (centerSurfY - benchDepthM + floorUndulM)
                    float slopeDeltaM = gxSlope * offX + gzSlope * offZ;
                    float rawCutM = benchDepthM - floorUndulM + slopeDeltaM;
                    float dotDown = offX * downX + offZ * downZ;
                    float uphillDist = -dotDown;

                    float endMask = 1.0f - SmoothStep01(0.06f, 0.46f, endDistM);
                    if (endMask <= 0.001f)
                        continue;

                    // Multi-scale 2D shear-plane fracture noise (0.9 m + 0.38 m + 0.18 m plus 2.0 m slab slump) on uphill cut wall.
                    float uphillW = 1.0f - SmoothStep01(-0.04f, 0.10f, dotDown);
                    float shearWarpM = 0.0f;
                    if (benchWarpAmp > 0.0001f && uphillW > 0.001f)
                    {
                        float slabSlump = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 2.0, 0.90, 0.38, 0.42f, 0.38f, 0.20f, 11.7);
                        float crestJag = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 0.90, 0.38, 0.18, 0.50f, 0.32f, 0.18f, 53.9);
                        shearWarpM = benchWarpAmp * (0.55f * slabSlump + 0.45f * crestJag) * uphillW;
                    }

                    float warpedUphillDist = uphillDist + shearWarpM;
                    float uphillMask = warpedUphillDist < wallCrestM
                        ? (1.0f - SmoothStep01(wallFootM, wallCrestM, warpedUphillDist))
                        : 0.0f;

                    float pitProfile = uphillMask * endMask;
                    float indentM = rawCutM > 0.0f && pitProfile > 0.0005f
                        ? MathF.Min(0.68f, rawCutM * pitProfile)
                        : 0.0f;

                    // Continuous rolled downhill packed snow lip + soft organic slumped snow apron (0.15-0.95 m downslope, ref_07).
                    float rimProfile = 0.0f;
                    float lipM = 0.0f;
                    if (dotDown > 0.04f && benchLipScale > 0.001f)
                    {
                        float lipNoise = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 1.8, 0.95, 0.50, 0.55f, 0.30f, 0.15f, 91.2);
                        float daylightCoord = rawCutM + 0.055f * lipNoise;
                        float daylightBerm = SmoothStep01(0.06f, -0.05f, daylightCoord) * (1.0f - SmoothStep01(-0.07f, -0.38f, daylightCoord));
                        float apronFade = SmoothStep01(0.04f, 0.15f, dotDown) * endMask;
                        float lipHeightMod = 0.72f + 0.52f * (lipNoise * 0.5f + 0.5f);
                        rimProfile = daylightBerm * apronFade;
                        float targetLipM = Math.Clamp(benchDepthM * 0.48f, 0.065f, 0.115f) * benchLipScale;
                        lipM = MathF.Min(0.18f, targetLipM * rimProfile * lipHeightMod * steepnessT);

                        // Downhill slumped snow apron + elongated powdery tumble/roll smear streaks (0.15-1.45 m downslope, ref_07)
                        // so tumbled snow clods sit over faint 1-3 cm downhill slide grooves and slumped snow mounds.
                        float benchDaylightM = MathF.Max(0.08f, (benchDepthM - floorUndulM) / MathF.Max(0.22f, slopeMag));
                        float distPastLipM = dotDown - benchDaylightM;
                        if (distPastLipM > 0.02f && distPastLipM < 1.45f)
                        {
                            float slumpEnv = SmoothStep01(0.02f, 0.22f, distPastLipM) * (1.0f - SmoothStep01(0.68f, 1.38f, distPastLipM));
                            float slumpFbm = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 1.4, 0.65, 0.32, 0.52f, 0.32f, 0.16f, 137.5);
                            float moundT = SmoothStep01(-0.55f, 0.75f, slumpFbm);
                            float slumpHeightM = Lerp(0.015f, 0.052f, moundT) * slumpEnv * endMask * steepnessT * MathF.Min(1.15f, benchLipScale);
                            if (slumpHeightM > 0.0005f)
                            {
                                lipM = MathF.Min(0.18f, SmoothMax(lipM, slumpHeightM, 0.012f));
                                rimProfile = MathF.Max(rimProfile, slumpEnv * endMask * (0.35f + 0.65f * moundT));
                            }

                            // Elongated downhill powdery tumble/roll smear grooves (1-3 cm deep streaks running down the fall line).
                            float arcLen = Lerp(sa.ArcLenM, sb.ArcLenM, segT);
                            float smearEnv = SmoothStep01(0.04f, 0.18f, distPastLipM) * (1.0f - SmoothStep01(0.82f, 1.42f, distPastLipM));
                            float meander = 0.09f * SampleFbmSigned(arcLen * 1.4 + 4.1, distPastLipM * 1.2 - 3.7);
                            float streakA = SampleFbmSigned((arcLen + meander) * 4.8 + 11.3, distPastLipM * 0.85 + 2.7);
                            float streakB = SampleFbmSigned((arcLen - meander * 0.7) * 9.5 - 7.9, distPastLipM * 1.35 + 19.4);
                            float streakVal = streakA * 0.65f + streakB * 0.35f;
                            float grooveT = SmoothStep01(0.18f, 0.72f, streakVal);
                            float grooveM = 0.026f * grooveT * smearEnv * endMask * steepnessT;
                            if (grooveM > indentM)
                            {
                                indentM = grooveM;
                                pitProfile = MathF.Max(pitProfile, grooveT * smearEnv * endMask * 0.55f);
                            }
                            else if (streakVal < -0.15f)
                            {
                                float ridgeT = SmoothStep01(-0.15f, -0.68f, streakVal);
                                float smearMoundM = 0.024f * ridgeT * smearEnv * endMask * steepnessT * MathF.Min(1.15f, benchLipScale);
                                lipM = MathF.Min(0.18f, SmoothMax(lipM, smearMoundM, 0.008f));
                                rimProfile = MathF.Max(rimProfile, ridgeT * smearEnv * endMask * 0.45f);
                            }
                        }
                    }

                    if (indentM <= 0.0005f && lipM <= 0.0005f)
                        continue;

                    int rgba = (row + gx) * 4;
                    float prevR = _nearGrid[rgba];
                    float prevG = _nearGrid[rgba + 1];
                    float mergedR = MathF.Max(prevR, indentM);
                    float insidePit = SmoothStep01(0.006f, 0.032f, mergedR);
                    float mergedG = MathF.Max(prevG, lipM) * (1.0f - insidePit * 0.94f);

                    _nearGrid[rgba] = mergedR;
                    _nearGrid[rgba + 1] = mergedG;
                    float edgeFactor = MathF.Max(pitProfile, rimProfile);
                    float newSharp = MathF.Max(interpSharp, 0.76f) * SmoothStep01(0.01f, 0.12f, edgeFactor);
                    if (newSharp > _nearGrid[rgba + 2])
                        _nearGrid[rgba + 2] = newSharp;
                    float newPosthole = interpPost * pitProfile * 0.45f;
                    if (newPosthole > _nearGrid[rgba + 3])
                        _nearGrid[rgba + 3] = newPosthole;

                    hasDirty = true;
                    if (gx < dirtyMinX) dirtyMinX = gx;
                    if (gz < dirtyMinZ) dirtyMinZ = gz;
                    if (gx > dirtyMaxX) dirtyMaxX = gx;
                    if (gz > dirtyMaxZ) dirtyMaxZ = gz;
                }
            }
        }
    }

    private void StampSideSlopeBootTreads(
        int nearCount,
        double originX,
        double originZ,
        ref int dirtyMinX,
        ref int dirtyMinZ,
        ref int dirtyMaxX,
        ref int dirtyMaxZ)
    {
        // Crisp cupped boot-sole footprints stamped gravity-level flat onto the walkable bench ledge (0.075-0.115 m deep, ref_07),
        // with rounded toe box, arched waist, cupped heel, subtle transverse tread lugs, and a 2-3 cm downhill/toe collar.
        const float SoleHalfL = 0.155f; // ~0.31 m total boot length
        const float ForefootHalfW = 0.068f; // ~0.136 m forefoot width (~0.095 m arch, ~0.110 m heel)
        float baseTreadDepthM = Math.Clamp(Tuning.BenchPocketDepthM, 0.0f, 0.16f);
        if (baseTreadDepthM <= 0.0005f)
            return;

        for (int i = 0; i < nearCount; i++)
        {
            StampMeta meta = _nearMeta[i];
            if (meta.Regime != 2 || meta.DepthM <= 0.02f)
                continue;

            SnowTrackStamp stamp = _nearScratchStamps[_nearOrderIndices[i]];
            double worldX = meta.WorldX;
            double worldZ = meta.WorldZ;

            // Align boot along the traverse spline heading (preserving double-stamp yaw jitter on unlinked duplicates).
            float fwdX;
            float fwdZ;
            int p = _nearPrevLink[i];
            int n = _nearNextLink[i];
            if (p >= 0 && n >= 0)
            {
                float tx = (float)(_nearMeta[n].WorldX - _nearMeta[p].WorldX);
                float tz = (float)(_nearMeta[n].WorldZ - _nearMeta[p].WorldZ);
                float len = MathF.Sqrt(tx * tx + tz * tz);
                if (len > 1e-4f)
                {
                    fwdX = tx / len;
                    fwdZ = tz / len;
                }
                else
                {
                    float yaw = (float)stamp.YawRadians.Radians().ToDisplayDouble();
                    fwdX = -MathF.Sin(yaw);
                    fwdZ = -MathF.Cos(yaw);
                }
            }
            else
            {
                float yaw = (float)stamp.YawRadians.Radians().ToDisplayDouble();
                fwdX = -MathF.Sin(yaw);
                fwdZ = -MathF.Cos(yaw);
            }

            uint stampHash = HashStampCoords(worldX, worldZ);
            float uDepth = HashUnit(stampHash ^ 0x517CC1B7u);
            float latSign = stamp.IsRightFoot ? 1.0f : -1.0f;
            float uLatShift = (HashUnit(stampHash ^ 0x9E3779B9u) - 0.5f) * 0.095f + latSign * 0.024f;
            float uYawJitter = (p >= 0 && n >= 0)
                ? (HashUnit(stampHash ^ 0x3C6EF372u) - 0.5f) * 0.45f // +-13 deg organic kicked-in boot turn
                : 0.0f; // double-stamp already carries explicit yaw offset
            float cosJ = MathF.Cos(uYawJitter);
            float sinJ = MathF.Sin(uYawJitter);
            float jFwdX = fwdX * cosJ - fwdZ * sinJ;
            float jFwdZ = fwdX * sinJ + fwdZ * cosJ;
            fwdX = jFwdX;
            fwdZ = jFwdZ;
            float rightX = -fwdZ;
            float rightZ = fwdX;

            float relX = (float)(worldX - originX);
            float relZ = (float)(worldZ - originZ);
            float downX = meta.DownX;
            float downZ = meta.DownZ;
            float gxSlope = meta.GxSlope;
            float gzSlope = meta.GzSlope;
            float benchDepthM = Math.Clamp(meta.DepthM, 0.08f, 0.36f);

            float pHalfW = ForefootHalfW * Lerp(0.94f, 1.08f, HashUnit(stampHash ^ 0x85EBCA6Bu));
            float pHalfL = SoleHalfL * Lerp(0.94f, 1.06f, HashUnit(stampHash ^ 0xC2B2AE35u));
            float invPHalfW = 1.0f / pHalfW;
            float invPHalfL = 1.0f / pHalfL;
            float treadExtraM = baseTreadDepthM * Lerp(0.84f, 1.16f, uDepth) * meta.SteepnessT;

            float extL = pHalfL * 1.65f + NearStepMeters;
            float extW = pHalfW * 1.75f + NearStepMeters;
            float halfBoxX = MathF.Abs(fwdX) * extL + MathF.Abs(rightX) * extW;
            float halfBoxZ = MathF.Abs(fwdZ) * extL + MathF.Abs(rightZ) * extW;

            int minX = Math.Clamp((int)MathF.Floor((relX - halfBoxX) * NearInvStepMeters), 0, NearTextureSize - 1);
            int maxX = Math.Clamp((int)MathF.Ceiling((relX + halfBoxX) * NearInvStepMeters), 0, NearTextureSize - 1);
            int minZ = Math.Clamp((int)MathF.Floor((relZ - halfBoxZ) * NearInvStepMeters), 0, NearTextureSize - 1);
            int maxZ = Math.Clamp((int)MathF.Ceiling((relZ + halfBoxZ) * NearInvStepMeters), 0, NearTextureSize - 1);

            if (minX < dirtyMinX) dirtyMinX = minX;
            if (minZ < dirtyMinZ) dirtyMinZ = minZ;
            if (maxX > dirtyMaxX) dirtyMaxX = maxX;
            if (maxZ > dirtyMaxZ) dirtyMaxZ = maxZ;

            for (int gz = minZ; gz <= maxZ; gz++)
            {
                float dz = (gz + 0.5f) * NearStepMeters - relZ;
                double worldTexelZ = originZ + (gz + 0.5) * NearStepMeters;
                int row = gz * NearTextureSize;
                for (int gx = minX; gx <= maxX; gx++)
                {
                    float dx = (gx + 0.5f) * NearStepMeters - relX;

                    // Protect the steep uphill cut wall while letting kick-steps sit naturally on the flat ledge
                    // and gently notch the very base/toe of the uphill bank (zero accordion scallops up the wall).
                    float dotDown = dx * downX + dz * downZ;
                    float wallGuard = SmoothStep01(-0.21f, -0.07f, dotDown);
                    if (wallGuard <= 0.005f)
                        continue;

                    double worldTexelX = originX + (gx + 0.5) * NearStepMeters;
                    float wobble = 0.017f * SampleFbmSigned(worldTexelX * 5.2, worldTexelZ * 5.2);
                    float uFwd = dx * fwdX + dz * fwdZ + wobble * 0.65f;
                    float uRight = (dx * rightX + dz * rightZ + uLatShift + wobble) * latSign;
                    float nx = uRight * invPHalfW;
                    float ny = uFwd * invPHalfL;
                    if (MathF.Abs(ny) > 1.55f || MathF.Abs(nx) > 1.65f)
                        continue;

                    // Anatomical boot-sole silhouette: rounded toe box, arched waist (~0.095 m), cupped heel (~0.11 m).
                    float archD = (ny + 0.12f) / 0.28f;
                    float archPinch = 0.30f * MathF.Exp(-archD * archD);
                    float heelTaper = 0.185f * SmoothStep01(-0.10f, -0.58f, ny);
                    float toeTaper = 0.14f * SmoothStep01(0.58f, 1.02f, ny);
                    float soleHalfWNorm = MathF.Max(0.45f, 1.0f - archPinch - heelTaper - toeTaper);

                    float shiftD = (ny + 0.12f) / 0.32f;
                    float centerShift = 0.08f * MathF.Exp(-shiftD * shiftD) - 0.04f * SmoothStep01(0.18f, 0.85f, ny);
                    float ex = (nx - centerShift) / soleHalfWNorm;
                    float ny2 = ny * ny;
                    float rSole = MathF.Sqrt(ex * ex + ny2 * (0.68f + 0.32f * ny2));
                    if (rSole >= 1.52f)
                        continue;

                    int rgba = (row + gx) * 4;
                    float prevR = _nearGrid[rgba];
                    if (prevR <= 0.020f)
                        continue;

                    float floorGuard = SmoothStep01(0.020f, 0.065f, prevR);
                    float soleProfile = rSole < 1.06f ? (1.0f - SmoothStep01(0.66f, 1.04f, rSole)) : 0.0f;

                    if (soleProfile > 0.002f)
                    {
                        // Subtle transverse boot-tread lug ripples + cupped forefoot/heel pocket vs slightly higher arch bridge.
                        float lugRipple = 0.075f * MathF.Sin(ny * 16.0f) * (1.0f - SmoothStep01(0.72f, 0.96f, rSole));
                        float cupMod = 1.0f - 0.10f * MathF.Exp(-archD * archD) + 0.06f * SmoothStep01(0.20f, 0.65f, MathF.Abs(ny)) + lugRipple;

                        float slopeDeltaM = gxSlope * dx + gzSlope * dz;
                        float maxDaylightCutM = MathF.Max(0.0f, benchDepthM + 0.04f + treadExtraM * 1.12f + slopeDeltaM);
                        float treadWeight = soleProfile * wallGuard * floorGuard;
                        float targetR = MathF.Min(maxDaylightCutM, prevR + treadExtraM * cupMod * treadWeight);
                        if (targetR > prevR)
                        {
                            _nearGrid[rgba] = MathF.Min(0.74f, targetR);
                            _nearGrid[rgba + 1] *= 1.0f - treadWeight * 0.78f;
                            float crispEdge = 0.90f * treadWeight;
                            if (crispEdge > _nearGrid[rgba + 2])
                                _nearGrid[rgba + 2] = crispEdge;
                        }
                    }

                    // Rougher irregular kicked-in compacted snow collar / toe-kick mounds along downhill & front boot rims.
                    if (rSole > 0.90f && rSole < 1.58f && soleProfile < 0.28f)
                    {
                        float collarProf = SmoothStep01(0.90f, 1.15f, rSole) * (1.0f - SmoothStep01(1.15f, 1.58f, rSole));
                        float downFrontBias = MathF.Max(SmoothStep01(-0.02f, 0.10f, dotDown), SmoothStep01(0.10f, 0.85f, ny) * 0.85f);
                        float collarFbm = SampleFbmSigned(worldTexelX * 6.5 + 13.1, worldTexelZ * 6.5 - 7.4);
                        float collarJag = 0.42f + 0.78f * SmoothStep01(-0.45f, 0.55f, collarFbm);
                        float collarM = 0.036f * collarProf * collarJag * (0.35f + 0.65f * downFrontBias) * wallGuard * floorGuard;
                        if (collarM > _nearGrid[rgba + 1])
                            _nearGrid[rgba + 1] = collarM;
                        float collarSharp = 0.88f * collarProf * wallGuard * floorGuard;
                        if (collarSharp > _nearGrid[rgba + 2])
                            _nearGrid[rgba + 2] = collarSharp;
                    }
                }
            }

            // Light trampled scuff/churn overlap connecting consecutive bench prints (2-4 cm uneven trampled snow floor, ref_07).
            if (n >= 0 && _nearMeta[n].Regime == 2)
            {
                StampMeta nextMeta = _nearMeta[n];
                float relBX = (float)(nextMeta.WorldX - originX);
                float relBZ = (float)(nextMeta.WorldZ - originZ);
                float segDx = relBX - relX;
                float segDz = relBZ - relZ;
                float segLen = MathF.Sqrt(segDx * segDx + segDz * segDz);
                if (segLen > 0.05f && segLen < 1.25f)
                {
                    float segDirX = segDx / segLen;
                    float segDirZ = segDz / segLen;
                    float perpX = -segDirZ;
                    float perpZ = segDirX;
                    const float scuffHalfW = 0.135f;
                    float scuffMargin = scuffHalfW + NearStepMeters;
                    int sMinX = Math.Clamp((int)MathF.Floor((MathF.Min(relX, relBX) - scuffMargin) * NearInvStepMeters), 0, NearTextureSize - 1);
                    int sMaxX = Math.Clamp((int)MathF.Ceiling((MathF.Max(relX, relBX) + scuffMargin) * NearInvStepMeters), 0, NearTextureSize - 1);
                    int sMinZ = Math.Clamp((int)MathF.Floor((MathF.Min(relZ, relBZ) - scuffMargin) * NearInvStepMeters), 0, NearTextureSize - 1);
                    int sMaxZ = Math.Clamp((int)MathF.Ceiling((MathF.Max(relZ, relBZ) + scuffMargin) * NearInvStepMeters), 0, NearTextureSize - 1);
                    if (sMinX < dirtyMinX) dirtyMinX = sMinX;
                    if (sMinZ < dirtyMinZ) dirtyMinZ = sMinZ;
                    if (sMaxX > dirtyMaxX) dirtyMaxX = sMaxX;
                    if (sMaxZ > dirtyMaxZ) dirtyMaxZ = sMaxZ;

                    for (int gz = sMinZ; gz <= sMaxZ; gz++)
                    {
                        float relPz = (gz + 0.5f) * NearStepMeters;
                        double worldTexelZ = originZ + (gz + 0.5) * NearStepMeters;
                        int row = gz * NearTextureSize;
                        for (int gx = sMinX; gx <= sMaxX; gx++)
                        {
                            float relPx = (gx + 0.5f) * NearStepMeters;
                            float px = relPx - relX;
                            float pz = relPz - relZ;
                            float alongM = px * segDirX + pz * segDirZ;
                            if (alongM < -0.04f || alongM > segLen + 0.04f)
                                continue;
                            float tSeg = Math.Clamp(alongM / segLen, 0.0f, 1.0f);
                            float offX = relPx - (relX + segDx * tSeg);
                            float offZ = relPz - (relZ + segDz * tSeg);
                            float latDist = MathF.Abs(offX * perpX + offZ * perpZ);
                            if (latDist >= scuffHalfW)
                                continue;

                            float dotDownS = offX * downX + offZ * downZ;
                            float wallGuardS = SmoothStep01(-0.18f, -0.05f, dotDownS);
                            if (wallGuardS <= 0.005f)
                                continue;

                            int rgba = (row + gx) * 4;
                            float prevR = _nearGrid[rgba];
                            if (prevR <= 0.025f)
                                continue;

                            double worldTexelX = originX + (gx + 0.5) * NearStepMeters;
                            float churn = SampleFbmSigned(worldTexelX * 7.8 + 4.3, worldTexelZ * 7.8 - 9.1);
                            float acrossProf = 1.0f - SmoothStep01(0.35f, 1.0f, latDist / scuffHalfW);
                            float floorGuardS = SmoothStep01(0.025f, 0.070f, prevR);
                            float scuffDepthM = Lerp(0.018f, 0.038f, churn * 0.5f + 0.5f) * acrossProf * wallGuardS * floorGuardS;
                            float maxBenchScuffM = MathF.Min(0.74f, benchDepthM + 0.04f + treadExtraM * 0.52f);
                            float targetR = MathF.Min(maxBenchScuffM, prevR + scuffDepthM);
                            if (targetR > prevR)
                            {
                                _nearGrid[rgba] = targetR;
                                _nearGrid[rgba + 1] *= 1.0f - acrossProf * wallGuardS * 0.35f;
                                float scuffSharp = 0.65f * acrossProf * wallGuardS * floorGuardS;
                                if (scuffSharp > _nearGrid[rgba + 2])
                                    _nearGrid[rgba + 2] = scuffSharp;
                            }
                        }
                    }
                }
            }
        }
    }

    private void ApplyFluffyInternalRidgeSlumpGuard(int minX, int minZ, int maxX, int maxZ)
    {
        // Real dry powder collapses at its angle of repose: wherever a narrow snow ridge sits inside the fluffy
        // trench flanked on opposite sides by deep leg bowls, gently slump its peak downward so no knife-thin
        // pinched ridge survives inside the trough, while outer shoulders (bowl on one side only) stay untouched.
        int x0 = Math.Clamp(minX, 0, NearTextureSize - 1);
        int x1 = Math.Clamp(maxX, 0, NearTextureSize - 1);
        int z0 = Math.Clamp(minZ, 0, NearTextureSize - 1);
        int z1 = Math.Clamp(maxZ, 0, NearTextureSize - 1);

        const int rNear = 6;  // ~12 cm
        const int rMid = 12;  // ~23 cm

        for (int gz = z0; gz <= z1; gz++)
        {
            int row = gz * NearTextureSize;
            int zNPos = Math.Min(NearTextureSize - 1, gz + rNear) * NearTextureSize;
            int zNNeg = Math.Max(0, gz - rNear) * NearTextureSize;
            int zMPos = Math.Min(NearTextureSize - 1, gz + rMid) * NearTextureSize;
            int zMNeg = Math.Max(0, gz - rMid) * NearTextureSize;

            for (int gx = x0; gx <= x1; gx++)
            {
                int rgba = (row + gx) * 4;
                float r = _nearGrid[rgba];
                float g = _nearGrid[rgba + 1];

                int xNPos = Math.Min(NearTextureSize - 1, gx + rNear);
                int xNNeg = Math.Max(0, gx - rNear);
                int xMPos = Math.Min(NearTextureSize - 1, gx + rMid);
                int xMNeg = Math.Max(0, gx - rMid);

                float oppNX = MathF.Min(_nearGrid[(row + xNPos) * 4], _nearGrid[(row + xNNeg) * 4]);
                float oppNZ = MathF.Min(_nearGrid[(zNPos + gx) * 4], _nearGrid[(zNNeg + gx) * 4]);
                float oppND1 = MathF.Min(_nearGrid[(zNPos + xNPos) * 4], _nearGrid[(zNNeg + xNNeg) * 4]);
                float oppND2 = MathF.Min(_nearGrid[(zNPos + xNNeg) * 4], _nearGrid[(zNNeg + xNPos) * 4]);

                float oppMX = MathF.Min(_nearGrid[(row + xMPos) * 4], _nearGrid[(row + xMNeg) * 4]);
                float oppMZ = MathF.Min(_nearGrid[(zMPos + gx) * 4], _nearGrid[(zMNeg + gx) * 4]);
                float oppMD1 = MathF.Min(_nearGrid[(zMPos + xMPos) * 4], _nearGrid[(zMNeg + xMNeg) * 4]);
                float oppMD2 = MathF.Min(_nearGrid[(zMPos + xMNeg) * 4], _nearGrid[(zMNeg + xMPos) * 4]);

                float maxOpp = MathF.Max(
                    MathF.Max(MathF.Max(oppNX, oppNZ), MathF.Max(oppND1, oppND2)),
                    MathF.Max(MathF.Max(oppMX, oppMZ), MathF.Max(oppMD1, oppMD2)) * 0.90f);

                float outR = r;
                float outG = g;
                if (maxOpp > 0.14f && r < maxOpp - 0.04f)
                {
                    float slumpT = SmoothStep01(0.14f, 0.38f, maxOpp) * SmoothStep01(0.04f, 0.28f, maxOpp - r);
                    float targetR = MathF.Max(r, maxOpp * 0.80f);
                    outR = Lerp(r, targetR, slumpT * 0.72f);
                    outG = g * (1.0f - slumpT * 0.85f);
                }

                int sIdx = (row + gx) * 2;
                _blurScratch[sIdx] = outR;
                _blurScratch[sIdx + 1] = outG;
            }
        }

        for (int gz = z0; gz <= z1; gz++)
        {
            int row = gz * NearTextureSize;
            for (int gx = x0; gx <= x1; gx++)
            {
                int sIdx = (row + gx) * 2;
                int rgba = (row + gx) * 4;
                _nearGrid[rgba] = _blurScratch[sIdx];
                _nearGrid[rgba + 1] = _blurScratch[sIdx + 1];
            }
        }
    }

    private void ApplyCohesiveBridgePinchGuard(int minX, int minZ, int maxX, int maxZ)
    {
        // Where a narrow snow bridge sits between two adjacent cohesive postholes, opposite sides both have deep pits.
        // Damp and soft-cap G there so bridges stay natural fractured crests instead of pinching into thin vertical spikes,
        // while outer perimeter collars (pit on one side, flat snow on the opposite side) remain untouched.
        int x0 = Math.Clamp(minX, 0, NearTextureSize - 1);
        int x1 = Math.Clamp(maxX, 0, NearTextureSize - 1);
        int z0 = Math.Clamp(minZ, 0, NearTextureSize - 1);
        int z1 = Math.Clamp(maxZ, 0, NearTextureSize - 1);

        const int rNear = 5; // ~10 cm
        const int rFar = 9;  // ~18 cm

        for (int gz = z0; gz <= z1; gz++)
        {
            int row = gz * NearTextureSize;
            int zNPos = Math.Min(NearTextureSize - 1, gz + rNear) * NearTextureSize;
            int zNNeg = Math.Max(0, gz - rNear) * NearTextureSize;
            int zFPos = Math.Min(NearTextureSize - 1, gz + rFar) * NearTextureSize;
            int zFNeg = Math.Max(0, gz - rFar) * NearTextureSize;

            for (int gx = x0; gx <= x1; gx++)
            {
                int rgba = (row + gx) * 4;
                float g = _nearGrid[rgba + 1];
                if (g <= 0.015f)
                    continue;

                int xNPos = Math.Min(NearTextureSize - 1, gx + rNear);
                int xNNeg = Math.Max(0, gx - rNear);
                int xFPos = Math.Min(NearTextureSize - 1, gx + rFar);
                int xFNeg = Math.Max(0, gx - rFar);

                float oppNearX = MathF.Min(_nearGrid[(row + xNPos) * 4], _nearGrid[(row + xNNeg) * 4]);
                float oppNearZ = MathF.Min(_nearGrid[(zNPos + gx) * 4], _nearGrid[(zNNeg + gx) * 4]);
                float oppNearD1 = MathF.Min(_nearGrid[(zNPos + xNPos) * 4], _nearGrid[(zNNeg + xNNeg) * 4]);
                float oppNearD2 = MathF.Min(_nearGrid[(zNPos + xNNeg) * 4], _nearGrid[(zNNeg + xNPos) * 4]);

                float oppFarX = MathF.Min(_nearGrid[(row + xFPos) * 4], _nearGrid[(row + xFNeg) * 4]);
                float oppFarZ = MathF.Min(_nearGrid[(zFPos + gx) * 4], _nearGrid[(zFNeg + gx) * 4]);
                float oppFarD1 = MathF.Min(_nearGrid[(zFPos + xFPos) * 4], _nearGrid[(zFNeg + xFNeg) * 4]);
                float oppFarD2 = MathF.Min(_nearGrid[(zFPos + xFNeg) * 4], _nearGrid[(zFNeg + xFPos) * 4]);

                float maxOpp = MathF.Max(
                    MathF.Max(MathF.Max(oppNearX, oppNearZ), MathF.Max(oppNearD1, oppNearD2)),
                    MathF.Max(MathF.Max(oppFarX, oppFarZ), MathF.Max(oppFarD1, oppFarD2)) * 0.85f);

                if (maxOpp > 0.035f)
                {
                    float pinchT = SmoothStep01(0.035f, 0.24f, maxOpp);
                    float damped = g * Lerp(1.0f, 0.30f, pinchT);
                    float capM = Lerp(0.145f, 0.042f, pinchT);
                    _nearGrid[rgba + 1] = MathF.Min(damped, capM);
                }
            }
        }
    }

    private static double EvalCatmullRom(double p0, double p1, double p2, double p3, float t)
    {
        double td = t;
        double t2 = td * td;
        double t3 = t2 * td;
        return 0.5 * (
            (2.0 * p1)
            + (-p0 + p2) * td
            + (2.0 * p0 - 5.0 * p1 + 4.0 * p2 - p3) * t2
            + (-p0 + 3.0 * p1 - 3.0 * p2 + p3) * t3);
    }

    /// <summary>Non-periodic rotated 3-octave quintic fBM with explicit physical wavelengths in meters, returning [-1, 1].</summary>
    private static float SampleMultiScaleFbm(
        double worldX,
        double worldZ,
        double wl1,
        double wl2,
        double wl3,
        float w1,
        float w2,
        float w3,
        double seedOffset)
    {
        double f1 = 1.0 / wl1;
        double x1 = (0.7986355 * worldX - 0.6018150 * worldZ) * f1 + 11.3 + seedOffset;
        double z1 = (0.6018150 * worldX + 0.7986355 * worldZ) * f1 + 7.1 - seedOffset * 0.73;
        float n1 = QuinticValueNoise2D(x1, z1) * 2.0f - 1.0f;

        double f2 = 1.0 / wl2;
        double x2 = (-0.3907311 * worldX - 0.9205049 * worldZ) * f2 + 23.7 - seedOffset * 1.19;
        double z2 = ( 0.9205049 * worldX - 0.3907311 * worldZ) * f2 - 15.4 + seedOffset * 0.57;
        float n2 = QuinticValueNoise2D(x2, z2) * 2.0f - 1.0f;

        double f3 = 1.0 / wl3;
        double x3 = (0.9455186 * worldX - 0.3255682 * worldZ) * f3 - 31.1 + seedOffset * 0.41;
        double z3 = (0.3255682 * worldX + 0.9455186 * worldZ) * f3 + 19.8 + seedOffset * 1.37;
        float n3 = QuinticValueNoise2D(x3, z3) * 2.0f - 1.0f;

        return n1 * w1 + n2 * w2 + n3 * w3;
    }

    private void BlurNearGridRG(int minX, int minZ, int maxX, int maxZ, float w0, float w1, float w2, int passes)
    {
        int radius = w2 > 0.0f ? 2 : 1;
        int pad = radius * passes + 1;
        int x0 = Math.Clamp(minX - pad, 0, NearTextureSize - 1);
        int x1 = Math.Clamp(maxX + pad, 0, NearTextureSize - 1);
        int z0 = Math.Clamp(minZ - pad, 0, NearTextureSize - 1);
        int z1 = Math.Clamp(maxZ + pad, 0, NearTextureSize - 1);

        for (int p = 0; p < passes; p++)
        {
            for (int gz = z0; gz <= z1; gz++)
            {
                int row = gz * NearTextureSize;
                for (int gx = x0; gx <= x1; gx++)
                {
                    int cIdx = (row + gx) * 4;
                    float sumR = _nearGrid[cIdx] * w0;
                    float sumG = _nearGrid[cIdx + 1] * w0;

                    int xm1 = Math.Max(x0, gx - 1);
                    int xp1 = Math.Min(x1, gx + 1);
                    sumR += (_nearGrid[(row + xm1) * 4] + _nearGrid[(row + xp1) * 4]) * w1;
                    sumG += (_nearGrid[(row + xm1) * 4 + 1] + _nearGrid[(row + xp1) * 4 + 1]) * w1;

                    if (w2 > 0.0f)
                    {
                        int xm2 = Math.Max(x0, gx - 2);
                        int xp2 = Math.Min(x1, gx + 2);
                        sumR += (_nearGrid[(row + xm2) * 4] + _nearGrid[(row + xp2) * 4]) * w2;
                        sumG += (_nearGrid[(row + xm2) * 4 + 1] + _nearGrid[(row + xp2) * 4 + 1]) * w2;
                    }

                    int sIdx = (row + gx) * 2;
                    _blurScratch[sIdx] = sumR;
                    _blurScratch[sIdx + 1] = sumG;
                }
            }

            for (int gz = z0; gz <= z1; gz++)
            {
                int row = gz * NearTextureSize;
                int rowM1 = Math.Max(z0, gz - 1) * NearTextureSize;
                int rowP1 = Math.Min(z1, gz + 1) * NearTextureSize;
                int rowM2 = Math.Max(z0, gz - 2) * NearTextureSize;
                int rowP2 = Math.Min(z1, gz + 2) * NearTextureSize;

                for (int gx = x0; gx <= x1; gx++)
                {
                    int sIdx = (row + gx) * 2;
                    float sumR = _blurScratch[sIdx] * w0;
                    float sumG = _blurScratch[sIdx + 1] * w0;

                    sumR += (_blurScratch[(rowM1 + gx) * 2] + _blurScratch[(rowP1 + gx) * 2]) * w1;
                    sumG += (_blurScratch[(rowM1 + gx) * 2 + 1] + _blurScratch[(rowP1 + gx) * 2 + 1]) * w1;

                    if (w2 > 0.0f)
                    {
                        sumR += (_blurScratch[(rowM2 + gx) * 2] + _blurScratch[(rowP2 + gx) * 2]) * w2;
                        sumG += (_blurScratch[(rowM2 + gx) * 2 + 1] + _blurScratch[(rowP2 + gx) * 2 + 1]) * w2;
                    }

                    int dIdx = (row + gx) * 4;
                    _nearGrid[dIdx] = sumR;
                    _nearGrid[dIdx + 1] = sumG;
                }
            }
        }
    }

    private void RebuildFarDeformationGrid(Func<double, double, double> sampleElevationMeters)
    {
        Array.Clear(_farGrid, 0, _farGrid.Length);

        double originX = _farOriginWorldXMeters;
        double originZ = _farOriginWorldZMeters;

        SortStampIndicesByTime(_farScratchStamps, ref _farOrderIndices);
        int farCount = _farScratchStamps.Count;
        if (farCount == 0)
            return;

        EnsureChainScratchCapacity(farCount);

        // Pre-classify every time-ordered stamp into cohesive (0), fluffy powder (1), or steep side-slope (2).
        for (int i = 0; i < farCount; i++)
        {
            SnowTrackStamp stamp = _farScratchStamps[_farOrderIndices[i]];
            float depthM = Math.Clamp((float)stamp.DepthMeters.Meters().ToDisplayDouble(), 0.0f, 1.10f);
            float rimM = Math.Clamp((float)stamp.WallRimHeightMeters.Meters().ToDisplayDouble(), 0.0f, 0.16f);
            float densityKgPerM3 = Math.Clamp((float)stamp.SnowDensityKgPerM3.KgPerM3().ToDisplayDouble(), 50.0f, 650.0f);
            float fluffyT = 1.0f - SmoothStep01(160.0f, 300.0f, densityKgPerM3);
            float cohesiveClodT = SmoothStep01(190.0f, 290.0f, densityKgPerM3) * (1.0f - SmoothStep01(380.0f, 480.0f, densityKgPerM3));
            float denseCleanT = SmoothStep01(380.0f, 480.0f, densityKgPerM3);
            double worldX = stamp.XMeters.Meters().ToDisplayDouble();
            double worldZ = stamp.ZMeters.Meters().ToDisplayDouble();

            float gxSlope = 0.0f;
            float gzSlope = 0.0f;
            if (sampleElevationMeters != null)
            {
                double hXp = sampleElevationMeters(worldX + 0.5, worldZ);
                double hXm = sampleElevationMeters(worldX - 0.5, worldZ);
                double hZp = sampleElevationMeters(worldX, worldZ + 0.5);
                double hZm = sampleElevationMeters(worldX, worldZ - 0.5);
                gxSlope = Math.Clamp((float)(hXp - hXm), -1.0f, 1.0f);
                gzSlope = Math.Clamp((float)(hZp - hZm), -1.0f, 1.0f);
            }
            float slopeMag = MathF.Sqrt(gxSlope * gxSlope + gzSlope * gzSlope);
            float downX = slopeMag > 0.01f ? -gxSlope / slopeMag : 0.0f;
            float downZ = slopeMag > 0.01f ? -gzSlope / slopeMag : 0.0f;
            float steepnessT = SmoothStep01(0.12f, 0.45f, slopeMag);

            byte regime;
            if (fluffyT > 0.35f)
                regime = 1;
            else if (steepnessT > 0.25f)
                regime = 2;
            else
                regime = 0;

            float rawSharpness = Math.Clamp((float)stamp.EdgeSharpnessFrac.ToDisplayDouble(), 0.0f, 1.0f);
            float sharpness = Lerp(Lerp(rawSharpness, MathF.Min(rawSharpness, 0.18f), fluffyT * 0.95f), MathF.Max(rawSharpness, 0.88f), denseCleanT * 0.72f);

            _nearMeta[i] = new StampMeta
            {
                WorldX = worldX,
                WorldZ = worldZ,
                DepthM = depthM,
                RimM = rimM,
                FluffyT = fluffyT,
                CohesiveClodT = cohesiveClodT,
                DenseCleanT = denseCleanT,
                Sharpness = sharpness,
                Posthole = Math.Clamp((float)stamp.PostholeIntensityFrac.ToDisplayDouble(), 0.0f, 1.0f),
                GxSlope = gxSlope,
                GzSlope = gzSlope,
                SlopeMag = slopeMag,
                DownX = downX,
                DownZ = downZ,
                SteepnessT = steepnessT,
                Regime = regime,
                IsRightFoot = stamp.IsRightFoot,
            };
            _nearNextLink[i] = -1;
            _nearPrevLink[i] = -1;
            _nearSameFootNextLink[i] = -1;
            _nearSameFootPrevLink[i] = -1;
            _nearVisited[i] = false;
        }

        // Link consecutive same-trail, same-regime footsteps into ordered polylines.
        for (int ia = 0; ia < farCount; ia++)
        {
            StampMeta metaA = _nearMeta[ia];
            if (metaA.DepthM <= 0.002f && metaA.RimM <= 0.001f)
                continue;
            double tA = _farScratchStamps[_farOrderIndices[ia]].StampedAtWorldSeconds.Seconds().ToDisplayDouble();
            int bestIb = -1;
            float bestDist = float.MaxValue;
            for (int ib = ia + 1; ib < farCount; ib++)
            {
                StampMeta metaB = _nearMeta[ib];
                if (metaB.Regime != metaA.Regime)
                    continue;
                if (metaB.DepthM <= 0.002f && metaB.RimM <= 0.001f)
                    continue;
                double dt = _farScratchStamps[_farOrderIndices[ib]].StampedAtWorldSeconds.Seconds().ToDisplayDouble() - tA;
                if (dt <= 0.05)
                    continue;
                if (dt >= 8.0)
                    break;
                float dxCand = (float)(metaB.WorldX - metaA.WorldX);
                float dzCand = (float)(metaB.WorldZ - metaA.WorldZ);
                float segLenCand = MathF.Sqrt(dxCand * dxCand + dzCand * dzCand);
                if (segLenCand > 0.12f && segLenCand < 1.35f && segLenCand < bestDist)
                {
                    bestDist = segLenCand;
                    bestIb = ib;
                }
            }
            if (bestIb >= 0 && _nearPrevLink[bestIb] < 0)
            {
                _nearNextLink[ia] = bestIb;
                _nearPrevLink[bestIb] = ia;
            }

            if (metaA.Regime == 0)
            {
                int bestSameIb = -1;
                float bestSameDist = float.MaxValue;
                for (int ib = ia + 1; ib < farCount; ib++)
                {
                    StampMeta metaB = _nearMeta[ib];
                    if (metaB.Regime != 0 || metaB.IsRightFoot != metaA.IsRightFoot)
                        continue;
                    if (metaB.DepthM <= 0.002f && metaB.RimM <= 0.001f)
                        continue;
                    double dt = _farScratchStamps[_farOrderIndices[ib]].StampedAtWorldSeconds.Seconds().ToDisplayDouble() - tA;
                    if (dt <= 0.10)
                        continue;
                    if (dt > 14.0)
                        break;
                    float dxCand = (float)(metaB.WorldX - metaA.WorldX);
                    float dzCand = (float)(metaB.WorldZ - metaA.WorldZ);
                    float segLenCand = MathF.Sqrt(dxCand * dxCand + dzCand * dzCand);
                    if (segLenCand > 0.35f && segLenCand < 2.35f && segLenCand < bestSameDist)
                    {
                        bestSameDist = segLenCand;
                        bestSameIb = ib;
                    }
                }
                if (bestSameIb >= 0 && _nearSameFootPrevLink[bestSameIb] < 0)
                {
                    _nearSameFootNextLink[ia] = bestSameIb;
                    _nearSameFootPrevLink[bestSameIb] = ia;
                }
            }
        }

        // =========================================================================
        // FAR PASS 1: Cohesive / Dense Postholes (regime == 0) — discrete pockets + subtle drag capsules
        // =========================================================================
        for (int i = 0; i < farCount; i++)
        {
            StampMeta meta = _nearMeta[i];
            if (meta.Regime != 0)
                continue;
            float depthM = meta.DepthM;
            float rimM = meta.RimM;
            if (depthM <= 0.002f && rimM <= 0.001f)
                continue;

            SnowTrackStamp stamp = _farScratchStamps[_farOrderIndices[i]];
            float denseCleanT = meta.DenseCleanT;
            float lengthM = Math.Clamp((float)stamp.LengthMeters.Meters().ToDisplayDouble(), 0.27f, 0.40f);
            float widthM = Math.Clamp((float)stamp.WidthMeters.Meters().ToDisplayDouble(), 0.12f, 0.19f);
            float sharpness = meta.Sharpness;
            float posthole = meta.Posthole;

            float yaw = (float)stamp.YawRadians.Radians().ToDisplayDouble();
            float sinY = MathF.Sin(yaw);
            float cosY = MathF.Cos(yaw);
            float fwdX = -sinY;
            float fwdZ = -cosY;
            float rightX = cosY;
            float rightZ = -sinY;
            float latSign = stamp.IsRightFoot ? 1.0f : -1.0f;

            float relX = (float)(meta.WorldX - originX);
            float relZ = (float)(meta.WorldZ - originZ);

            float gxSlope = meta.GxSlope;
            float gzSlope = meta.GzSlope;
            float slopeMag = meta.SlopeMag;
            float downX = meta.DownX;
            float downZ = meta.DownZ;
            float steepnessT = meta.SteepnessT;
            float uphillShiftM = 0.055f * SmoothStep01(0.18f, 0.45f, slopeMag);

            widthM = Math.Clamp(widthM * Lerp(1.0f, 0.92f, denseCleanT), 0.12f, 0.42f);
            float halfL = lengthM * 0.5f;
            float halfW = widthM * 0.5f;
            float farHalfL = MathF.Max(halfL * 1.18f, 0.20f);
            float farHalfW = MathF.Max(halfW * 1.38f, 0.14f);
            float invFarHalfL = 1.0f / farHalfL;
            float invFarHalfW = 1.0f / farHalfW;

            bool hasDragCut = posthole > 0.12f || depthM > 0.06f;
            float deepDragT = SmoothStep01(0.06f, 0.68f, depthM);
            float exitScale = (posthole > 0.15f || depthM > 0.10f) ? SmoothStep01(0.10f, 0.45f, depthM) : 0.0f;
            float baseDragLen = Lerp(0.16f, 0.68f, deepDragT) * Lerp(1.0f, 0.85f, denseCleanT);
            float dragLenM = hasDragCut ? baseDragLen * Tuning.DragLenScale : 0.0f;
            float baseDragFrac = Lerp(0.10f, 0.42f, deepDragT) * Lerp(1.0f, 0.80f, denseCleanT);
            float dragDepthFrac = MathF.Min(Tuning.DragDepthScale <= 1.0f ? 0.80f : 0.95f, baseDragFrac * Tuning.DragDepthScale);
            float dragStartFwdM = 0.48f * farHalfL;
            float dragEndFwdM = hasDragCut
                ? MathF.Max(farHalfL * 1.85f * Tuning.DragLenScale, dragLenM)
                : 0.0f;

            float farOuterNorm = 1.48f + 0.45f * steepnessT;
            float slopeCutScaleEff = Lerp(1.0f, Tuning.SideSlopeCutScale, steepnessT);
            float extL = hasDragCut
                ? MathF.Max(farHalfL * farOuterNorm, dragEndFwdM + farHalfW * 0.8f) + uphillShiftM + FarStepMeters
                : farHalfL * farOuterNorm + uphillShiftM + FarStepMeters;
            float extW = farHalfW * (farOuterNorm + 0.45f * steepnessT) + uphillShiftM + FarStepMeters;
            float halfBoxX = MathF.Abs(fwdX) * extL + MathF.Abs(rightX) * extW;
            float halfBoxZ = MathF.Abs(fwdZ) * extL + MathF.Abs(rightZ) * extW;

            int minX = Math.Clamp((int)MathF.Floor((relX - halfBoxX) * FarInvStepMeters), 0, FarTextureSize - 1);
            int maxX = Math.Clamp((int)MathF.Ceiling((relX + halfBoxX) * FarInvStepMeters), 0, FarTextureSize - 1);
            int minZ = Math.Clamp((int)MathF.Floor((relZ - halfBoxZ) * FarInvStepMeters), 0, FarTextureSize - 1);
            int maxZ = Math.Clamp((int)MathF.Ceiling((relZ + halfBoxZ) * FarInvStepMeters), 0, FarTextureSize - 1);

            float wallInner = 0.38f;
            float pitOuter = 1.08f;
            const float farKSmoothMax = 0.045f;

            for (int gz = minZ; gz <= maxZ; gz++)
            {
                float dz = (gz + 0.5f) * FarStepMeters - relZ;
                int row = gz * FarTextureSize;
                for (int gx = minX; gx <= maxX; gx++)
                {
                    float dx = (gx + 0.5f) * FarStepMeters - relX;
                    float dotDown = dx * downX + dz * downZ;
                    float dxBench = dx + downX * uphillShiftM;
                    float dzBench = dz + downZ * uphillShiftM;
                    float uFwd = dxBench * fwdX + dzBench * fwdZ;
                    float uRight = (dxBench * rightX + dzBench * rightZ) * latSign;

                    float ny = uFwd * invFarHalfL;
                    float nx = uRight * invFarHalfW;
                    float r = MathF.Sqrt(nx * nx + ny * ny);

                    float slopeDeltaM = gxSlope * dx + gzSlope * dz;
                    float benchCutM = MathF.Max(0.0f, depthM + slopeDeltaM * slopeCutScaleEff);

                    float pitProfile = r < farOuterNorm ? (1.0f - SmoothStep01(wallInner, pitOuter, r)) : 0.0f;
                    float rimProfile = r < farOuterNorm
                        ? SmoothStep01(0.88f, 1.14f, r) * (1.0f - SmoothStep01(1.14f, farOuterNorm, r))
                        : 0.0f;

                    float exitProfile = 0.0f;
                    if (hasDragCut && uFwd > dragStartFwdM && uFwd < dragEndFwdM)
                    {
                        float dragT = Math.Clamp((uFwd - dragStartFwdM) / MathF.Max(0.05f, dragEndFwdM - dragStartFwdM), 0.0f, 1.0f);
                        float dragHalfW = Lerp(0.92f, 0.68f, dragT) - 0.06f * denseCleanT;
                        float dragAbsNx = MathF.Abs(nx) / MathF.Max(0.32f, dragHalfW);
                        if (dragAbsNx < 1.60f)
                        {
                            float exitSteep = (1.0f - SmoothStep01(0.0f, 0.38f, dragT)) * exitScale;
                            float dragChannel = dragDepthFrac * (1.0f - SmoothStep01(0.45f, 1.0f, dragT)) * SmoothStep01(0.06f, 0.16f, depthM);
                            float dragLong = MathF.Max(exitSteep, dragChannel);
                            float dragCross = 1.0f - SmoothStep01(0.40f, 1.08f, dragAbsNx);
                            exitProfile = dragLong * dragCross;
                        }
                    }

                    float combinedPit = MathF.Max(pitProfile, exitProfile);
                    if (combinedPit <= 0.0005f && rimProfile <= 0.0005f)
                        continue;

                    rimProfile *= 1.0f - SmoothStep01(0.05f, 0.24f, exitProfile);

                    float indentM = MathF.Min(1.10f, benchCutM * combinedPit);
                    float downhillLipBias = Lerp(1.0f, Tuning.SideSlopeSpillScale * SmoothStep01(0.0f, 0.12f, dotDown), steepnessT);
                    float lipM = MathF.Min(0.16f, rimM * rimProfile * 0.76f * downhillLipBias);
                    if (indentM <= 0.0005f && lipM <= 0.0005f)
                        continue;

                    int rgba = (row + gx) * 4;
                    float prevR = _farGrid[rgba];
                    float prevG = _farGrid[rgba + 1];
                    float kSmooth = MathF.Min(farKSmoothMax, 2.0f * MathF.Min(prevR, indentM));
                    float mergedR = kSmooth > 1e-5f
                        ? MathF.Min(1.10f, SmoothMax(prevR, indentM, kSmooth))
                        : MathF.Max(prevR, indentM);
                    float insidePit = SmoothStep01(0.004f, 0.025f, mergedR);
                    float mergedG = MathF.Max(prevG, lipM) * (1.0f - Math.Clamp(insidePit, 0.0f, 1.0f) * 0.92f);

                    _farGrid[rgba] = mergedR;
                    _farGrid[rgba + 1] = mergedG;
                    float edgeFactor = MathF.Max(combinedPit, rimProfile);
                    float newSharp = sharpness * edgeFactor;
                    if (newSharp > _farGrid[rgba + 2])
                        _farGrid[rgba + 2] = newSharp;
                    float newPosthole = posthole * combinedPit;
                    if (newPosthole > _farGrid[rgba + 3])
                        _farGrid[rgba + 3] = newPosthole;
                }
            }
        }

        // Same-foot connecting shin/boot drag capsule for deep cohesive stamps ONLY (regime == 0, >= 0.16 m) in Cascade 1.
        float cohFarDragScale = MathF.Max(0.0f, Tuning.CohesiveDragScale);
        if (cohFarDragScale > 0.001f)
        {
            for (int ia = 0; ia < farCount; ia++)
            {
                if (_nearMeta[ia].Regime != 0)
                    continue;
                int ib = _nearSameFootNextLink[ia];
                if (ib < 0 || _nearMeta[ib].Regime != 0)
                    continue;

                StampMeta metaA = _nearMeta[ia];
                StampMeta metaB = _nearMeta[ib];
                float avgDepth = 0.5f * (metaA.DepthM + metaB.DepthM);
                if (avgDepth < 0.16f)
                    continue;

                float avgSharpness = 0.5f * (metaA.Sharpness + metaB.Sharpness);
                float avgPosthole = 0.5f * (metaA.Posthole + metaB.Posthole);

                float relAX = (float)(metaA.WorldX - originX);
                float relAZ = (float)(metaA.WorldZ - originZ);
                float relBX = (float)(metaB.WorldX - originX);
                float relBZ = (float)(metaB.WorldZ - originZ);
                float segDx = relBX - relAX;
                float segDz = relBZ - relAZ;
                float segLen = MathF.Sqrt(segDx * segDx + segDz * segDz);
                if (segLen <= 0.35f || segLen >= 2.35f)
                    continue;
                float segDirX = segDx / segLen;
                float segDirZ = segDz / segLen;

                const float capRadius = 0.13f;
                float capDepth = avgDepth * Lerp(0.16f, 0.24f, SmoothStep01(0.16f, 0.60f, avgDepth)) * cohFarDragScale;
                const float wallInner = 0.34f;
                const float pitOuter = 1.15f;
                float outerMargin = capRadius * 1.65f + FarStepMeters;
                const float invCapRadius = 1.0f / capRadius;
                const float kSmoothMax = 0.045f;

                int minX = Math.Clamp((int)MathF.Floor((MathF.Min(relAX, relBX) - outerMargin) * FarInvStepMeters), 0, FarTextureSize - 1);
                int maxX = Math.Clamp((int)MathF.Ceiling((MathF.Max(relAX, relBX) + outerMargin) * FarInvStepMeters), 0, FarTextureSize - 1);
                int minZ = Math.Clamp((int)MathF.Floor((MathF.Min(relAZ, relBZ) - outerMargin) * FarInvStepMeters), 0, FarTextureSize - 1);
                int maxZ = Math.Clamp((int)MathF.Ceiling((MathF.Max(relAZ, relBZ) + outerMargin) * FarInvStepMeters), 0, FarTextureSize - 1);

                for (int gz = minZ; gz <= maxZ; gz++)
                {
                    float relPz = (gz + 0.5f) * FarStepMeters;
                    int row = gz * FarTextureSize;
                    for (int gx = minX; gx <= maxX; gx++)
                    {
                        float relPx = (gx + 0.5f) * FarStepMeters;
                        float px = relPx - relAX;
                        float pz = relPz - relAZ;
                        float alongM = px * segDirX + pz * segDirZ;
                        float tSeg = Math.Clamp(alongM / segLen, 0.0f, 1.0f);
                        float offX = relPx - (relAX + segDx * tSeg);
                        float offZ = relPz - (relAZ + segDz * tSeg);

                        float rNorm = MathF.Sqrt(offX * offX + offZ * offZ) * invCapRadius;
                        if (rNorm > 1.55f)
                            continue;
                        float pitProfile = rNorm < pitOuter ? (1.0f - SmoothStep01(wallInner, pitOuter, rNorm)) : 0.0f;
                        float indentM = capDepth * pitProfile;
                        if (indentM <= 0.0005f)
                            continue;

                        int rgba = (row + gx) * 4;
                        float prevR = _farGrid[rgba];
                        float prevG = _farGrid[rgba + 1];
                        float kSmooth = MathF.Min(kSmoothMax, 2.0f * MathF.Min(prevR, indentM));
                        float mergedR = kSmooth > 1e-5f
                            ? MathF.Min(1.10f, SmoothMax(prevR, indentM, kSmooth))
                            : MathF.Max(prevR, indentM);
                        float insidePit = SmoothStep01(0.004f, 0.025f, mergedR);
                        float mergedG = prevG * (1.0f - Math.Clamp(insidePit, 0.0f, 1.0f) * 0.94f);

                        _farGrid[rgba] = mergedR;
                        _farGrid[rgba + 1] = mergedG;
                        float newSharp = avgSharpness * pitProfile * 0.65f;
                        if (newSharp > _farGrid[rgba + 2])
                            _farGrid[rgba + 2] = newSharp;
                        float newPosthole = avgPosthole * pitProfile;
                        if (newPosthole > _farGrid[rgba + 3])
                            _farGrid[rgba + 3] = newPosthole;
                    }
                }
            }
        }

        // =========================================================================
        // FAR PASS 2: Fluffy Powder Continuous Smoothed 0.25 m Spline Trough (zero washboard bars!)
        // =========================================================================
        bool hasFarFluffyDirty = false;
        int farFluffyMinX = FarTextureSize, farFluffyMinZ = FarTextureSize, farFluffyMaxX = -1, farFluffyMaxZ = -1;
        Array.Clear(_nearVisited, 0, farCount);
        for (int start = 0; start < farCount; start++)
        {
            if (_nearVisited[start] || _nearMeta[start].Regime != 1 || _nearPrevLink[start] >= 0)
                continue;
            RasterizeFarFluffySplineChain(
                start,
                originX,
                originZ,
                ref hasFarFluffyDirty,
                ref farFluffyMinX,
                ref farFluffyMinZ,
                ref farFluffyMaxX,
                ref farFluffyMaxZ);
        }
        for (int start = 0; start < farCount; start++)
        {
            if (_nearVisited[start] || _nearMeta[start].Regime != 1)
                continue;
            RasterizeFarFluffySplineChain(
                start,
                originX,
                originZ,
                ref hasFarFluffyDirty,
                ref farFluffyMinX,
                ref farFluffyMinZ,
                ref farFluffyMaxX,
                ref farFluffyMaxZ);
        }
        if (hasFarFluffyDirty)
        {
            BlurFarGridRG(farFluffyMinX, farFluffyMinZ, farFluffyMaxX, farFluffyMaxZ, 0.50f, 0.25f, passes: 1);
        }

        // =========================================================================
        // FAR PASS 3: Steep Side-Slope Continuous Smoothed 0.25 m Spline Traverse Bench (zero distant dots!)
        // =========================================================================
        Array.Clear(_nearVisited, 0, farCount);
        for (int start = 0; start < farCount; start++)
        {
            if (_nearVisited[start] || _nearMeta[start].Regime != 2 || _nearPrevLink[start] >= 0)
                continue;
            RasterizeFarSideSlopeSplineChain(start, originX, originZ, sampleElevationMeters);
        }
        for (int start = 0; start < farCount; start++)
        {
            if (_nearVisited[start] || _nearMeta[start].Regime != 2)
                continue;
            RasterizeFarSideSlopeSplineChain(start, originX, originZ, sampleElevationMeters);
        }
    }

    private void RasterizeFarFluffySplineChain(
        int startIdx,
        double originX,
        double originZ,
        ref bool hasDirty,
        ref int dirtyMinX,
        ref int dirtyMinZ,
        ref int dirtyMaxX,
        ref int dirtyMaxZ)
    {
        const float FarSampleSpacingM = 0.25f;
        CollectAndSmoothChain(startIdx, xySmoothPasses: 8, depthSmoothPasses: 4);
        float stanceHalfW = EstimateChainStanceHalfWidthMeters();
        BuildDenseCatmullRomSamples(_farScratchStamps, _farOrderIndices, originX, originZ, sampleElevationMeters: null, sampleSlopePerPoint: false, sampleSpacingMeters: FarSampleSpacingM);
        int mCount = _splineSamples.Count;
        if (mCount == 0)
            return;

        // Match full outer two-leg trench half-width cleanly in Cascade 1 so there is zero 13.5 m seam and zero distant washboard.
        float bowlRadius = Math.Clamp(Tuning.FluffyRadiusM * Tuning.FluffyWidthScale, 0.22f, 0.60f);
        float capRadius = stanceHalfW * 0.92f + bowlRadius;
        float invCapRadius = 1.0f / capRadius;
        float wallInner = Math.Clamp(Tuning.FluffyWallInner, 0.16f, 0.72f);
        const float pitOuter = 1.32f;
        float fluffyWarpAmp = MathF.Max(0.0f, Tuning.FluffyEdgeWarpM);
        float fluffyBermWScale = MathF.Max(0.25f, Tuning.FluffyBermWidthScale);
        float fluffyBermHeightM = MathF.Max(0.0f, Tuning.FluffyBermHeightM);

        float maxShoulderWidthM = Math.Clamp(0.66f * fluffyBermWScale * 1.25f, 0.42f, 1.65f);
        float shoulderStartM = stanceHalfW + bowlRadius * 0.85f;
        float maxReachM = MathF.Max(capRadius * pitOuter, shoulderStartM + maxShoulderWidthM) + fluffyWarpAmp * 1.35f + FarStepMeters;
        float maxReachSq = maxReachM * maxReachM;

        BinSplineCoarseSpans(maxReachM, FarStepMeters, FarSampleSpacingM);
        if (_activeTiles.Count == 0)
            return;

        for (int ti = 0; ti < _activeTiles.Count; ti++)
        {
            int tileIdx = _activeTiles[ti];
            List<int> spans = _tileCoarseSpans[tileIdx];
            int tx = tileIdx % TileGridDim;
            int tz = tileIdx / TileGridDim;
            int gx0 = tx * TileSize;
            int gz0 = tz * TileSize;
            int gx1 = Math.Min(FarTextureSize - 1, gx0 + TileSize - 1);
            int gz1 = Math.Min(FarTextureSize - 1, gz0 + TileSize - 1);

            for (int gz = gz0; gz <= gz1; gz++)
            {
                float relPz = (gz + 0.5f) * FarStepMeters;
                double worldTexelZ = originZ + (gz + 0.5) * FarStepMeters;
                int row = gz * FarTextureSize;

                for (int gx = gx0; gx <= gx1; gx++)
                {
                    float relPx = (gx + 0.5f) * FarStepMeters;
                    if (!FindClosestOnSpline(relPx, relPz, spans, maxReachSq, out int segIdx, out float segT, out float distSq, out float offX, out float offZ, out float endDistM))
                        continue;

                    double worldTexelX = originX + (gx + 0.5) * FarStepMeters;
                    float dist = MathF.Sqrt(distSq);

                    // Broad billowy pillow modulation (3.8 m / 1.9 m / 0.95 m) matching NearGrid seamlessly — zero stride washboard!
                    float nEdge = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 3.8, 1.9, 0.95, 0.58f, 0.30f, 0.12f, 0.0);
                    float nAsym = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 3.4, 1.7, 0.85, 0.58f, 0.30f, 0.12f, 17.3);
                    float warpedDist = MathF.Max(0.0f, dist + fluffyWarpAmp * nEdge);
                    float rNorm = warpedDist * invCapRadius;

                    SplineSample sa = _splineSamples[segIdx];
                    SplineSample sb = segIdx + 1 < mCount ? _splineSamples[segIdx + 1] : sa;
                    float interpDepth = Lerp(sa.DepthM, sb.DepthM, segT);
                    float interpSharp = Lerp(sa.Sharpness, sb.Sharpness, segT);
                    float interpPost = Lerp(sa.Posthole, sb.Posthole, segT);
                    float baseDepth = Math.Clamp(interpDepth * 0.94f, 0.08f, 0.85f);

                    float pitProfile = 0.0f;
                    float indentM = 0.0f;
                    if (rNorm < pitOuter)
                    {
                        float uT = 1.0f - SmoothStep01(wallInner, pitOuter, rNorm);
                        pitProfile = MathF.Pow(uT, 0.85f);
                        float depthMod = 1.0f + 0.09f * nAsym;
                        float baseIndentM = baseDepth * depthMod * pitProfile;
                        float bowlDeltaM = 0.0f;
                        if (rNorm < 1.15f)
                        {
                            float rightX = Lerp(sa.RightX, sb.RightX, segT);
                            float rightZ = Lerp(sa.RightZ, sb.RightZ, segT);
                            float latNorm = (offX * rightX + offZ * rightZ) * invCapRadius;
                            float bowlFbm = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 1.55, 0.78, 0.42, 0.58f, 0.32f, 0.10f, 59.3);
                            float sideBiasFbm = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 1.55, 0.78, 0.42, 0.62f, 0.30f, 0.08f, 103.7);
                            float targetSide = sideBiasFbm * 0.52f;
                            float sideRel = (latNorm - targetSide) / 0.46f;
                            float sideBowl = MathF.Exp(-sideRel * sideRel);
                            float bowlEnv = (1.0f - SmoothStep01(0.42f, 1.15f, rNorm)) * SmoothStep01(0.0f, 0.25f, pitProfile);
                            float interiorCore = 1.0f - SmoothStep01(0.18f, 0.88f, rNorm);
                            float depthScale = Math.Clamp(baseDepth / 0.52f, 0.65f, 1.25f);
                            bowlDeltaM = (0.11f * bowlFbm + 0.045f * (sideBowl - 0.36f) * (0.65f + 0.35f * bowlFbm)) * bowlEnv * depthScale
                                       + 0.035f * interiorCore * SmoothStep01(-0.20f, 0.65f, bowlFbm) * depthScale;
                        }
                        indentM = Math.Clamp(baseIndentM + bowlDeltaM, 0.0f, 0.95f);
                    }

                    float rimProfile = 0.0f;
                    float lipM = 0.0f;
                    if (fluffyBermHeightM > 0.0005f && warpedDist > shoulderStartM && pitProfile < 0.42f)
                    {
                        float nPillow = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 3.6, 1.8, 0.90, 0.58f, 0.30f, 0.12f, 41.7);
                        float nPillowW = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 3.2, 1.6, 0.80, 0.60f, 0.28f, 0.12f, 73.1);
                        float shoulderWidthM = Math.Clamp(0.68f * fluffyBermWScale * (1.0f + 0.22f * nPillowW), 0.45f, 1.65f);
                        float shoulderEndM = shoulderStartM + shoulderWidthM;
                        if (warpedDist < shoulderEndM)
                        {
                            float shoulderPeakM = shoulderStartM + shoulderWidthM * 0.42f;
                            float rise = SmoothStep01(shoulderStartM, shoulderPeakM, warpedDist);
                            float fall = 1.0f - SmoothStep01(shoulderPeakM, shoulderEndM, warpedDist);
                            float bankProfile = rise * fall;
                            float troughSuppress = 1.0f - SmoothStep01(0.06f, 0.38f, pitProfile);
                            float endCapFade = 1.0f - SmoothStep01(0.18f, 0.68f, endDistM);
                            float pillowHeightMod = 0.72f + 0.42f * (nPillow * 0.5f + 0.5f) + 0.12f * (nPillow * nPillow);
                            rimProfile = bankProfile * troughSuppress * endCapFade;
                            float bankTargetM = fluffyBermHeightM * 0.98f * Math.Clamp(baseDepth / 0.50f, 0.65f, 1.20f);
                            lipM = MathF.Min(0.22f, bankTargetM * rimProfile * pillowHeightMod);
                        }
                    }

                    if (indentM <= 0.0005f && lipM <= 0.0005f)
                        continue;

                    int rgba = (row + gx) * 4;
                    float prevR = _farGrid[rgba];
                    float prevG = _farGrid[rgba + 1];
                    float mergedR = MathF.Max(prevR, indentM);
                    float insidePit = SmoothStep01(0.05f, 0.20f, mergedR);
                    float mergedG = MathF.Max(prevG, lipM) * (1.0f - insidePit * 0.96f);

                    _farGrid[rgba] = mergedR;
                    _farGrid[rgba + 1] = mergedG;
                    float edgeFactor = MathF.Max(pitProfile, rimProfile);
                    float newSharp = interpSharp * SmoothStep01(0.01f, 0.12f, edgeFactor) * 0.20f;
                    if (newSharp > _farGrid[rgba + 2])
                        _farGrid[rgba + 2] = newSharp;
                    float newPosthole = interpPost * pitProfile;
                    if (newPosthole > _farGrid[rgba + 3])
                        _farGrid[rgba + 3] = newPosthole;

                    hasDirty = true;
                    if (gx < dirtyMinX) dirtyMinX = gx;
                    if (gz < dirtyMinZ) dirtyMinZ = gz;
                    if (gx > dirtyMaxX) dirtyMaxX = gx;
                    if (gz > dirtyMaxZ) dirtyMaxZ = gz;
                }
            }
        }
    }

    private void RasterizeFarSideSlopeSplineChain(
        int startIdx,
        double originX,
        double originZ,
        Func<double, double, double> sampleElevationMeters)
    {
        const float FarSampleSpacingM = 0.25f;
        CollectAndSmoothChain(startIdx, xySmoothPasses: 4, depthSmoothPasses: 3);
        BuildDenseCatmullRomSamples(_farScratchStamps, _farOrderIndices, originX, originZ, sampleElevationMeters, sampleSlopePerPoint: true, sampleSpacingMeters: FarSampleSpacingM);
        int mCount = _splineSamples.Count;
        if (mCount == 0)
            return;

        float benchWallInner = Math.Clamp(Tuning.BenchWallInner, 0.04f, 0.85f);
        float benchWarpAmp = MathF.Max(0.0f, Tuning.BenchEdgeWarpM);
        float benchLipScale = MathF.Max(0.0f, Tuning.BenchLipHeightScale);
        float wallFootM = 0.14f + 0.22f * benchWallInner;
        float wallRunM = Lerp(0.36f, 0.14f, SmoothStep01(0.10f, 0.50f, benchWallInner));
        float wallCrestM = wallFootM + wallRunM;

        float maxBenchDepthM = 0.28f;
        float minSlopeMag = 0.25f;
        for (int k = 0; k < mCount; k++)
        {
            if (_splineSamples[k].DepthM > maxBenchDepthM)
                maxBenchDepthM = _splineSamples[k].DepthM;
            if (_splineSamples[k].SlopeMag > 0.10f && _splineSamples[k].SlopeMag < minSlopeMag)
                minSlopeMag = _splineSamples[k].SlopeMag;
        }
        float maxDownhillReachM = MathF.Min(2.15f, (MathF.Min(0.38f, maxBenchDepthM) / MathF.Max(0.22f, minSlopeMag)) + 1.50f);
        float maxUphillReachM = wallCrestM + benchWarpAmp * 1.45f + 0.15f;
        float maxReachM = MathF.Max(maxUphillReachM, maxDownhillReachM) + FarStepMeters;
        float maxReachSq = maxReachM * maxReachM;

        BinSplineCoarseSpans(maxReachM, FarStepMeters, FarSampleSpacingM);
        if (_activeTiles.Count == 0)
            return;

        for (int ti = 0; ti < _activeTiles.Count; ti++)
        {
            int tileIdx = _activeTiles[ti];
            List<int> spans = _tileCoarseSpans[tileIdx];
            int tx = tileIdx % TileGridDim;
            int tz = tileIdx / TileGridDim;
            int gx0 = tx * TileSize;
            int gz0 = tz * TileSize;
            int gx1 = Math.Min(FarTextureSize - 1, gx0 + TileSize - 1);
            int gz1 = Math.Min(FarTextureSize - 1, gz0 + TileSize - 1);

            for (int gz = gz0; gz <= gz1; gz++)
            {
                float relPz = (gz + 0.5f) * FarStepMeters;
                double worldTexelZ = originZ + (gz + 0.5) * FarStepMeters;
                int row = gz * FarTextureSize;

                for (int gx = gx0; gx <= gx1; gx++)
                {
                    float relPx = (gx + 0.5f) * FarStepMeters;
                    if (!FindClosestOnSpline(relPx, relPz, spans, maxReachSq, out int segIdx, out float segT, out _, out float offX, out float offZ, out float endDistM))
                        continue;

                    double worldTexelX = originX + (gx + 0.5) * FarStepMeters;

                    SplineSample sa = _splineSamples[segIdx];
                    SplineSample sb = segIdx + 1 < mCount ? _splineSamples[segIdx + 1] : sa;
                    float gxSlope = Lerp(sa.GxSlope, sb.GxSlope, segT);
                    float gzSlope = Lerp(sa.GzSlope, sb.GzSlope, segT);
                    float slopeMag = MathF.Sqrt(gxSlope * gxSlope + gzSlope * gzSlope);
                    float downX = slopeMag > 0.01f ? -gxSlope / slopeMag : sa.DownX;
                    float downZ = slopeMag > 0.01f ? -gzSlope / slopeMag : sa.DownZ;
                    float steepnessT = SmoothStep01(0.12f, 0.45f, slopeMag);

                    double centerX = sa.WorldX + (sb.WorldX - sa.WorldX) * segT;
                    double centerZ = sa.WorldZ + (sb.WorldZ - sa.WorldZ) * segT;
                    float benchDepthM = Math.Clamp(Lerp(sa.DepthM, sb.DepthM, segT), 0.08f, 0.36f);
                    float interpSharp = Lerp(sa.Sharpness, sb.Sharpness, segT);
                    float interpPost = Lerp(sa.Posthole, sb.Posthole, segT);

                    float floorUndulM = 0.03f * SampleMultiScaleFbm(centerX, centerZ, 2.2, 0.95, 0.45, 0.60f, 0.28f, 0.12f, 31.4);
                    float slopeDeltaM = gxSlope * offX + gzSlope * offZ;
                    float rawCutM = benchDepthM - floorUndulM + slopeDeltaM;
                    float dotDown = offX * downX + offZ * downZ;
                    float uphillDist = -dotDown;

                    float endMask = 1.0f - SmoothStep01(0.06f, 0.46f, endDistM);
                    if (endMask <= 0.001f)
                        continue;

                    float uphillW = 1.0f - SmoothStep01(-0.04f, 0.10f, dotDown);
                    float shearWarpM = 0.0f;
                    if (benchWarpAmp > 0.0001f && uphillW > 0.001f)
                    {
                        float slabSlump = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 2.0, 0.90, 0.38, 0.42f, 0.38f, 0.20f, 11.7);
                        shearWarpM = benchWarpAmp * 0.70f * slabSlump * uphillW;
                    }

                    float warpedUphillDist = uphillDist + shearWarpM;
                    float uphillMask = warpedUphillDist < wallCrestM
                        ? (1.0f - SmoothStep01(wallFootM, wallCrestM, warpedUphillDist))
                        : 0.0f;

                    float pitProfile = uphillMask * endMask;
                    float indentM = rawCutM > 0.0f && pitProfile > 0.0005f
                        ? MathF.Min(0.68f, rawCutM * pitProfile)
                        : 0.0f;

                    float rimProfile = 0.0f;
                    float lipM = 0.0f;
                    if (dotDown > 0.04f && benchLipScale > 0.001f)
                    {
                        float lipNoise = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 1.8, 0.95, 0.50, 0.55f, 0.30f, 0.15f, 91.2);
                        float daylightCoord = rawCutM + 0.055f * lipNoise;
                        float daylightBerm = SmoothStep01(0.06f, -0.05f, daylightCoord) * (1.0f - SmoothStep01(-0.07f, -0.38f, daylightCoord));
                        float apronFade = SmoothStep01(0.04f, 0.15f, dotDown) * endMask;
                        float lipHeightMod = 0.72f + 0.52f * (lipNoise * 0.5f + 0.5f);
                        rimProfile = daylightBerm * apronFade;
                        float targetLipM = Math.Clamp(benchDepthM * 0.48f, 0.065f, 0.115f) * benchLipScale;
                        lipM = MathF.Min(0.18f, targetLipM * rimProfile * lipHeightMod * steepnessT);

                        float benchDaylightM = MathF.Max(0.08f, (benchDepthM - floorUndulM) / MathF.Max(0.22f, slopeMag));
                        float distPastLipM = dotDown - benchDaylightM;
                        if (distPastLipM > 0.02f && distPastLipM < 1.00f)
                        {
                            float slumpEnv = SmoothStep01(0.02f, 0.22f, distPastLipM) * (1.0f - SmoothStep01(0.58f, 0.98f, distPastLipM));
                            float slumpFbm = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 1.4, 0.65, 0.32, 0.52f, 0.32f, 0.16f, 137.5);
                            float moundT = SmoothStep01(-0.55f, 0.75f, slumpFbm);
                            float slumpHeightM = Lerp(0.015f, 0.055f, moundT) * slumpEnv * endMask * steepnessT * MathF.Min(1.15f, benchLipScale);
                            if (slumpHeightM > 0.0005f)
                            {
                                lipM = MathF.Min(0.18f, SmoothMax(lipM, slumpHeightM, 0.012f));
                                rimProfile = MathF.Max(rimProfile, slumpEnv * endMask * (0.35f + 0.65f * moundT));
                            }
                        }
                    }

                    if (indentM <= 0.0005f && lipM <= 0.0005f)
                        continue;

                    int rgba = (row + gx) * 4;
                    float prevR = _farGrid[rgba];
                    float prevG = _farGrid[rgba + 1];
                    float mergedR = MathF.Max(prevR, indentM);
                    float insidePit = SmoothStep01(0.006f, 0.032f, mergedR);
                    float mergedG = MathF.Max(prevG, lipM) * (1.0f - insidePit * 0.94f);

                    _farGrid[rgba] = mergedR;
                    _farGrid[rgba + 1] = mergedG;
                    float edgeFactor = MathF.Max(pitProfile, rimProfile);
                    float newSharp = MathF.Max(interpSharp, 0.76f) * SmoothStep01(0.01f, 0.12f, edgeFactor);
                    if (newSharp > _farGrid[rgba + 2])
                        _farGrid[rgba + 2] = newSharp;
                    float newPosthole = interpPost * pitProfile * 0.45f;
                    if (newPosthole > _farGrid[rgba + 3])
                        _farGrid[rgba + 3] = newPosthole;
                }
            }
        }
    }

    private void BlurFarGridRG(int minX, int minZ, int maxX, int maxZ, float w0, float w1, int passes)
    {
        int pad = passes + 1;
        int x0 = Math.Clamp(minX - pad, 0, FarTextureSize - 1);
        int x1 = Math.Clamp(maxX + pad, 0, FarTextureSize - 1);
        int z0 = Math.Clamp(minZ - pad, 0, FarTextureSize - 1);
        int z1 = Math.Clamp(maxZ + pad, 0, FarTextureSize - 1);

        for (int p = 0; p < passes; p++)
        {
            for (int gz = z0; gz <= z1; gz++)
            {
                int row = gz * FarTextureSize;
                for (int gx = x0; gx <= x1; gx++)
                {
                    int cIdx = (row + gx) * 4;
                    int xm1 = Math.Max(x0, gx - 1);
                    int xp1 = Math.Min(x1, gx + 1);
                    int sIdx = (row + gx) * 2;
                    _blurScratch[sIdx] = _farGrid[cIdx] * w0 + (_farGrid[(row + xm1) * 4] + _farGrid[(row + xp1) * 4]) * w1;
                    _blurScratch[sIdx + 1] = _farGrid[cIdx + 1] * w0 + (_farGrid[(row + xm1) * 4 + 1] + _farGrid[(row + xp1) * 4 + 1]) * w1;
                }
            }
            for (int gz = z0; gz <= z1; gz++)
            {
                int row = gz * FarTextureSize;
                int rowM1 = Math.Max(z0, gz - 1) * FarTextureSize;
                int rowP1 = Math.Min(z1, gz + 1) * FarTextureSize;
                for (int gx = x0; gx <= x1; gx++)
                {
                    int sIdx = (row + gx) * 2;
                    int dIdx = (row + gx) * 4;
                    _farGrid[dIdx] = _blurScratch[sIdx] * w0 + (_blurScratch[(rowM1 + gx) * 2] + _blurScratch[(rowP1 + gx) * 2]) * w1;
                    _farGrid[dIdx + 1] = _blurScratch[sIdx + 1] * w0 + (_blurScratch[(rowM1 + gx) * 2 + 1] + _blurScratch[(rowP1 + gx) * 2 + 1]) * w1;
                }
            }
        }
    }

    private static void SortStampIndicesByTime(List<SnowTrackStamp> stamps, ref int[] order)
    {
        int count = stamps.Count;
        if (order.Length < count)
            order = new int[Math.Max(count, order.Length * 2)];
        for (int i = 0; i < count; i++)
            order[i] = i;

        int gap = 1;
        while (gap < count / 3)
            gap = gap * 3 + 1;

        while (gap >= 1)
        {
            for (int i = gap; i < count; i++)
            {
                int keyIdx = order[i];
                double keyT = stamps[keyIdx].StampedAtWorldSeconds.Seconds().ToDisplayDouble();
                int j = i;
                while (j >= gap && stamps[order[j - gap]].StampedAtWorldSeconds.Seconds().ToDisplayDouble() > keyT)
                {
                    order[j] = order[j - gap];
                    j -= gap;
                }
                order[j] = keyIdx;
            }
            gap /= 3;
        }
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

    private static float Hash2D(int ix, int iz)
    {
        unchecked
        {
            uint h = (uint)ix * 374761393u + (uint)iz * 668265263u + 0x9E3779B9u;
            return (MixHash(h) & 0x00FFFFFFu) * (1.0f / 16777216.0f);
        }
    }

    private static float QuinticValueNoise2D(double x, double z)
    {
        int ix = (int)Math.Floor(x);
        int iz = (int)Math.Floor(z);
        float fx = (float)(x - ix);
        float fz = (float)(z - iz);
        float ux = fx * fx * fx * (fx * (fx * 6.0f - 15.0f) + 10.0f);
        float uz = fz * fz * fz * (fz * (fz * 6.0f - 15.0f) + 10.0f);
        float a = Hash2D(ix, iz);
        float b = Hash2D(ix + 1, iz);
        float c = Hash2D(ix, iz + 1);
        float d = Hash2D(ix + 1, iz + 1);
        float ab = a + (b - a) * ux;
        float cd = c + (d - c) * ux;
        return ab + (cd - ab) * uz;
    }

    /// <summary>Rotated 3-octave non-periodic quintic fBM in [-1, 1] (zero periodic scallops or axis banding).</summary>
    private static float SampleFbmSigned(double x, double z)
    {
        double x1 = 0.7986355 * x - 0.6018150 * z + 11.3;
        double z1 = 0.6018150 * x + 0.7986355 * z + 7.1;
        float n1 = QuinticValueNoise2D(x1, z1) * 2.0f - 1.0f;

        double x2 = (-0.3907311 * x - 0.9205049 * z) * 2.07 + 23.7;
        double z2 = ( 0.9205049 * x - 0.3907311 * z) * 2.07 - 15.4;
        float n2 = QuinticValueNoise2D(x2, z2) * 2.0f - 1.0f;

        double x3 = ( 0.9455186 * x - 0.3255682 * z) * 4.21 - 31.1;
        double z3 = ( 0.3255682 * x + 0.9455186 * z) * 4.21 + 19.8;
        float n3 = QuinticValueNoise2D(x3, z3) * 2.0f - 1.0f;

        return n1 * 0.56f + n2 * 0.30f + n3 * 0.14f;
    }

    private static float HashUnit(uint h) => (h & 0x00FFFFFFu) / 16777216.0f;

    private void UploadNearTexture()
    {
        ProjectTrackSupport();
        Buffer.BlockCopy(_nearGrid, 0, _nearBytes, 0, _nearBytes.Length);
        _nearImage.SetData(NearTextureSize, NearTextureSize, false, Image.Format.Rgbaf, _nearBytes);
        _nearTexture.Update(_nearImage);
    }

    private void UploadFarTexture()
    {
        Buffer.BlockCopy(_farGrid, 0, _farBytes, 0, _farBytes.Length);
        _farImage.SetData(FarTextureSize, FarTextureSize, false, Image.Format.Rgbaf, _farBytes);
        _farTexture.Update(_farImage);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static float SmoothMax(float a, float b, float k)
    {
        float h = MathF.Max(k - MathF.Abs(a - b), 0.0f) / k;
        return MathF.Max(a, b) + h * h * k * 0.25f;
    }

    private static float SmoothStep01(float edge0, float edge1, float x)
    {
        float denom = edge1 - edge0;
        if (MathF.Abs(denom) <= 1e-6f)
            return x >= edge1 ? 1.0f : 0.0f;
        float t = Math.Clamp((x - edge0) / denom, 0.0f, 1.0f);
        return t * t * (3.0f - 2.0f * t);
    }
}
