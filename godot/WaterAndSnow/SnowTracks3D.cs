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
    /// <summary>Controls both uphill bench wall foot offset (0.14 + 0.22 * v) and wall steepness run.</summary>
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
/// - Cascade 0 (Near 3D Deform Window): 1024x1024 over 20x20 m (1.95 cm/texel), re-centered in 1.0 m steps.
/// - Cascade 1 (Far Trail Clipmap): 1024x1024 over 128x128 m (12.5 cm/texel), re-centered every 6.0 m.
/// </summary>
public sealed partial class SnowTracks3D : IDisposable
{
    public const int NearTextureSize = 1024;
    public const float NearSpanMeters = 20.0f;
    private const float NearStepMeters = NearSpanMeters / NearTextureSize; // 0.01953125 m
    private const float NearInvStepMeters = 1.0f / NearStepMeters;
    private const float NearReCenterStepMeters = 1.0f;
    private const double NearReCenterHysteresisMeters = 0.72;
    private const float NearQueryRadiusMeters = 16.0f;

    public const int FarTextureSize = 1024;
    public const float FarSpanMeters = 128.0f;
    private const float FarStepMeters = FarSpanMeters / FarTextureSize; // 0.125 m
    private const float FarInvStepMeters = 1.0f / FarStepMeters;
    private const float FarReCenterStepMeters = 6.0f;
    private const float FarQueryRadiusMeters = 92.0f;
    private const double FarThrottleIntervalSeconds = 0.85;

    internal const int QuarterMeterGridSize = (int)NearSpanMeters * 4;
    internal const float FluffyRegimeCutoff = 0.45f;

    private const float DefaultWarpAmpMeters = 0.14f;
    private const int TileSize = 32;
    private const int MaxTextureSize = NearTextureSize >= FarTextureSize ? NearTextureSize : FarTextureSize;
    private const int MaxTileGridDim = MaxTextureSize / TileSize;
    private const int SplineCoarseStride = 8;
    private const float SplineSampleSpacingMeters = 0.04f;

    private const byte RegimeMaskCohesive = 1;
    private const byte RegimeMaskFluffy = 2;
    private const byte RegimeMaskSideSlope = 4;

    private enum TrackRegime : byte
    {
        Cohesive = 0,
        Fluffy = 1,
        SideSlopeBench = 2,
    }

    private struct StampMeta
    {
        public double WorldXMeters;
        public double WorldZMeters;
        public float DepthMeters;
        public float RimMeters;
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
        public TrackRegime Regime;
        public bool IsRightFoot;
    }

    private struct SplineSample
    {
        public float RelXMeters;
        public float RelZMeters;
        public double WorldXMeters;
        public double WorldZMeters;
        public float TanX;
        public float TanZ;
        public float RightX;
        public float RightZ;
        public float GxSlope;
        public float GzSlope;
        public float SlopeMag;
        public float DownX;
        public float DownZ;
        public float DepthMeters;
        public float Sharpness;
        public float Posthole;
    }

    private struct DirtyRect
    {
        public bool HasDirty;
        public int MinX;
        public int MinZ;
        public int MaxX;
        public int MaxZ;

        public static DirtyRect CreateEmpty(int gridSize) => new()
        {
            HasDirty = false,
            MinX = gridSize,
            MinZ = gridSize,
            MaxX = -1,
            MaxZ = -1,
        };

        public void IncludePoint(int gx, int gz)
        {
            HasDirty = true;
            if (gx < MinX) MinX = gx;
            if (gz < MinZ) MinZ = gz;
            if (gx > MaxX) MaxX = gx;
            if (gz > MaxZ) MaxZ = gz;
        }

        public void IncludeBounds(int minX, int minZ, int maxX, int maxZ)
        {
            HasDirty = true;
            if (minX < MinX) MinX = minX;
            if (minZ < MinZ) MinZ = minZ;
            if (maxX > MaxX) MaxX = maxX;
            if (maxZ > MaxZ) MaxZ = maxZ;
        }
    }

    private readonly struct CascadeRasterContext
    {
        public readonly float[] Grid;
        public readonly byte[]? RegimeMask;
        public readonly int GridSize;
        public readonly int TileGridDim;
        public readonly float StepMeters;
        public readonly double OriginXMeters;
        public readonly double OriginZMeters;
        public readonly List<SnowTrackStamp> Stamps;
        public readonly int[] OrderIndices;
        public readonly bool DetailedNearMode;

        public CascadeRasterContext(
            float[] grid,
            byte[]? regimeMask,
            int gridSize,
            float stepMeters,
            double originXMeters,
            double originZMeters,
            List<SnowTrackStamp> stamps,
            int[] orderIndices,
            bool detailedNearMode)
        {
            Grid = grid;
            RegimeMask = regimeMask;
            GridSize = gridSize;
            TileGridDim = gridSize / TileSize;
            StepMeters = stepMeters;
            OriginXMeters = originXMeters;
            OriginZMeters = originZMeters;
            Stamps = stamps;
            OrderIndices = orderIndices;
            DetailedNearMode = detailedNearMode;
        }
    }

    // R = cavity depression depth (m), G = displaced rim height (m), B = edge sharpness [0..1], A = posthole intensity [0..1].
    private readonly Image _nearImage;
    private readonly ImageTexture _nearTexture;
    private readonly float[] _nearGrid = new float[NearTextureSize * NearTextureSize * 4];
    private readonly byte[] _nearRegimeMask = new byte[NearTextureSize * NearTextureSize];
    private readonly float[] _blurScratch = new float[MaxTextureSize * MaxTextureSize * 2];
    private readonly byte[] _nearBytes = new byte[NearTextureSize * NearTextureSize * 4 * sizeof(float)];
    private readonly byte[] _support = new byte[QuarterMeterGridSize * QuarterMeterGridSize];
    private readonly List<SnowTrackStamp> _nearScratchStamps = new(512);
    private int[] _nearOrderIndices = new int[512];

    private StampMeta[] _workMeta = new StampMeta[512];
    private int[] _workNextLink = new int[512];
    private int[] _workPrevLink = new int[512];
    private int[] _workSameFootNextLink = new int[512];
    private int[] _workSameFootPrevLink = new int[512];
    private bool[] _workVisited = new bool[512];
    private double[] _workSmoothX = new double[512];
    private double[] _workSmoothZ = new double[512];
    private double[] _workTmpX = new double[512];
    private double[] _workTmpZ = new double[512];
    private float[] _workSmoothDepthMeters = new float[512];
    private float[] _workTmpDepthMeters = new float[512];
    private readonly List<int> _chainIndices = new(256);
    private readonly List<SplineSample> _splineSamples = new(1024);
    private readonly List<int>[] _tileCoarseSpans = new List<int>[MaxTileGridDim * MaxTileGridDim];
    private readonly List<int> _activeTiles = new(512);

    private readonly Image _farImage;
    private readonly ImageTexture _farTexture;
    private readonly float[] _farGrid = new float[FarTextureSize * FarTextureSize * 4];
    private readonly byte[] _farBytes = new byte[FarTextureSize * FarTextureSize * 4 * sizeof(float)];
    private readonly List<SnowTrackStamp> _farScratchStamps = new(2048);
    private int[] _farOrderIndices = new int[2048];

    private ShaderMaterial? _boundTerrainMaterial;
    private bool _disposed;
    private bool _hasSupport;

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
    private double _farLastRebuildTimeSeconds = double.NegativeInfinity;

    public SnowTrackVisualTuning Tuning { get; } = new SnowTrackVisualTuning();
    public ImageTexture NearTexture => _nearTexture;
    internal uint NearRevision { get; private set; }
    public bool HasNearDeformation => _hasNearOrigin && !_nearLastUploadedEmpty && _hasSupport;
    public double NearOriginWorldXMeters => _nearOriginWorldXMeters;
    public double NearOriginWorldZMeters => _nearOriginWorldZMeters;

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

    internal bool HasDeformationInQuarterMeterCell(double worldXMeters, double worldZMeters)
    {
        if (!double.IsFinite(worldXMeters) || !double.IsFinite(worldZMeters))
            return false;
        int ix = (int)Math.Floor((worldXMeters - _nearOriginWorldXMeters) * 4.0);
        int iz = (int)Math.Floor((worldZMeters - _nearOriginWorldZMeters) * 4.0);
        return (uint)ix < QuarterMeterGridSize && (uint)iz < QuarterMeterGridSize
            && _support[iz * QuarterMeterGridSize + ix] != 0;
    }

    public float SampleNearDepthMeters(double worldXMeters, double worldZMeters)
        => SampleNearChannelMeters(worldXMeters, worldZMeters, channelOffset: 0);

    public float SampleNearRimMeters(double worldXMeters, double worldZMeters)
        => SampleNearChannelMeters(worldXMeters, worldZMeters, channelOffset: 1);

    private float SampleNearChannelMeters(double worldXMeters, double worldZMeters, int channelOffset)
    {
        if (!_hasNearOrigin || _nearLastUploadedEmpty || !double.IsFinite(worldXMeters) || !double.IsFinite(worldZMeters))
            return 0.0f;

        float tx = (float)((worldXMeters - _nearOriginWorldXMeters) * NearInvStepMeters) - 0.5f;
        float tz = (float)((worldZMeters - _nearOriginWorldZMeters) * NearInvStepMeters) - 0.5f;
        if (!(tx >= 0.0f && tx < NearTextureSize - 1 && tz >= 0.0f && tz < NearTextureSize - 1))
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
        return GodotMath.Lerp(GodotMath.Lerp(d00, d10, fx), GodotMath.Lerp(d01, d11, fx), fz);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _boundTerrainMaterial = null;
        if (GodotObject.IsInstanceValid(_nearTexture)) _nearTexture.Dispose();
        if (GodotObject.IsInstanceValid(_nearImage)) _nearImage.Dispose();
        if (GodotObject.IsInstanceValid(_farTexture)) _farTexture.Dispose();
        if (GodotObject.IsInstanceValid(_farImage)) _farImage.Dispose();
    }

    public void Update(
        SnowTrackField tracks,
        double survivorWorldXMeters,
        double survivorWorldZMeters,
        double originXMeters,
        double originZMeters,
        ShaderMaterial terrainMaterial,
        Func<double, double, double>? sampleElevationMeters = null)
    {
        if (_disposed || tracks == null || terrainMaterial == null)
            return;

        if (!ReferenceEquals(_boundTerrainMaterial, terrainMaterial))
        {
            terrainMaterial.SetShaderParameter("u_snow_track_tex", _nearTexture);
            terrainMaterial.SetShaderParameter("u_snow_track_span_m", NearSpanMeters);
            terrainMaterial.SetShaderParameter("u_snow_track_enabled", 1.0f);
            terrainMaterial.SetShaderParameter("u_snow_track_far_tex", _farTexture);
            terrainMaterial.SetShaderParameter("u_snow_track_far_span_m", FarSpanMeters);
            _boundTerrainMaterial = terrainMaterial;
        }

        int revision = tracks.Revision;

        // Cascade 0: Near 3D Displacement Window (20x20 m, 1024x1024), snapped in 1.0 m steps
        // around SnowDeformMesh3D (18x18 m) with hysteresis up to 1.5 m before recenter.
        double nearDx = Math.Abs(survivorWorldXMeters - _nearLastCenterWorldXMeters);
        double nearDz = Math.Abs(survivorWorldZMeters - _nearLastCenterWorldZMeters);
        bool nearMovedEnough = !_hasNearOrigin || nearDx >= NearReCenterHysteresisMeters || nearDz >= NearReCenterHysteresisMeters;
        bool nearRevisionChanged = revision != _nearLastRevision;

        if (nearMovedEnough || nearRevisionChanged)
        {
            double nearHalfSpan = NearSpanMeters * 0.5;
            if (nearMovedEnough)
            {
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
        double nowSeconds = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        bool farThrottleReady = farRevisionDirty
            && (nowSeconds - _farLastRebuildTimeSeconds) >= FarThrottleIntervalSeconds;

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
            _farLastRebuildTimeSeconds = nowSeconds;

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

    // A texel centered at i + 1/2 influences coordinates (i - 1/2, i + 3/2).
    // Count only positive-area overlaps with a quarter-meter cell.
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
            int x = (i / 4) % NearTextureSize;
            int z = (i / 4) / NearTextureSize;
            int west = Math.Max(0, ((2 * x - 1) * QuarterMeterGridSize) / denominator);
            int north = Math.Max(0, ((2 * z - 1) * QuarterMeterGridSize) / denominator);
            int east = Math.Min(QuarterMeterGridSize - 1, ((2 * x + 3) * QuarterMeterGridSize - 1) / denominator);
            int south = Math.Min(QuarterMeterGridSize - 1, ((2 * z + 3) * QuarterMeterGridSize - 1) / denominator);
            _support[north * QuarterMeterGridSize + west] = _support[north * QuarterMeterGridSize + east] = 1;
            _support[south * QuarterMeterGridSize + west] = _support[south * QuarterMeterGridSize + east] = 1;
        }
    }

    private static bool TryComputeGridBounds(
        int rawMinX,
        int rawMaxX,
        int rawMinZ,
        int rawMaxZ,
        int gridSize,
        out int minX,
        out int maxX,
        out int minZ,
        out int maxZ)
    {
        if (rawMaxX < 0 || rawMinX >= gridSize || rawMaxZ < 0 || rawMinZ >= gridSize)
        {
            minX = maxX = minZ = maxZ = 0;
            return false;
        }
        minX = Math.Max(0, rawMinX);
        maxX = Math.Min(gridSize - 1, rawMaxX);
        minZ = Math.Max(0, rawMinZ);
        maxZ = Math.Min(gridSize - 1, rawMaxZ);
        return minX <= maxX && minZ <= maxZ;
    }

    private static void MergeTrackTexel(
        float[] grid,
        int texelIndex,
        float indentMeters,
        float lipMeters,
        float newSharpness,
        float newPosthole,
        float smoothMaxK,
        float maxDepthMeters,
        float pitSuppressLoMeters,
        float pitSuppressHiMeters,
        float pitSuppressStrength,
        float rimSoftCapMeters = 0.0f,
        byte[]? regimeMask = null,
        byte regimeFlag = 0)
    {
        int rgba = texelIndex * 4;
        float prevCavityMeters = grid[rgba];
        float prevRimMeters = grid[rgba + 1];

        float mergedCavityMeters;
        if (smoothMaxK > 0.0f)
        {
            float kSmooth = MathF.Min(smoothMaxK, 2.0f * MathF.Min(prevCavityMeters, indentMeters));
            mergedCavityMeters = kSmooth > 1e-5f
                ? MathF.Min(maxDepthMeters, GodotMath.SmoothMax(prevCavityMeters, indentMeters, kSmooth))
                : MathF.Max(prevCavityMeters, indentMeters);
        }
        else
        {
            mergedCavityMeters = MathF.Max(prevCavityMeters, indentMeters);
        }

        float insidePit = GodotMath.SmoothStep01(pitSuppressLoMeters, pitSuppressHiMeters, mergedCavityMeters);
        float rawRimMeters = rimSoftCapMeters > 0.0f && prevRimMeters > 0.005f && lipMeters > 0.005f
            ? MathF.Min(rimSoftCapMeters, GodotMath.SmoothMax(prevRimMeters, lipMeters, 0.022f) * 0.88f)
            : MathF.Max(prevRimMeters, lipMeters);
        float mergedRimMeters = rawRimMeters * (1.0f - Math.Clamp(insidePit, 0.0f, 1.0f) * pitSuppressStrength);

        grid[rgba] = mergedCavityMeters;
        grid[rgba + 1] = mergedRimMeters;
        if (newSharpness > grid[rgba + 2])
            grid[rgba + 2] = newSharpness;
        if (newPosthole > grid[rgba + 3])
            grid[rgba + 3] = newPosthole;

        if (regimeMask != null && regimeFlag != 0)
            regimeMask[texelIndex] |= regimeFlag;
    }

    private void EnsureChainScratchCapacity(int count)
    {
        if (_workMeta.Length >= count)
            return;
        int newCap = Math.Max(count, _workMeta.Length * 2);
        _workMeta = new StampMeta[newCap];
        _workNextLink = new int[newCap];
        _workPrevLink = new int[newCap];
        _workSameFootNextLink = new int[newCap];
        _workSameFootPrevLink = new int[newCap];
        _workVisited = new bool[newCap];
        _workSmoothX = new double[newCap];
        _workSmoothZ = new double[newCap];
        _workTmpX = new double[newCap];
        _workTmpZ = new double[newCap];
        _workSmoothDepthMeters = new float[newCap];
        _workTmpDepthMeters = new float[newCap];
    }

    private void ClassifyAndLinkStamps(
        List<SnowTrackStamp> stamps,
        int[] orderIndices,
        int count,
        Func<double, double, double>? sampleElevationMeters,
        bool linkFluffySameFoot)
    {
        EnsureChainScratchCapacity(count);

        for (int i = 0; i < count; i++)
        {
            SnowTrackStamp stamp = stamps[orderIndices[i]];
            float depthMeters = Math.Clamp((float)stamp.DepthMeters.Meters().ToDisplayDouble(), 0.0f, 1.10f);
            float rimMeters = Math.Clamp((float)stamp.RimHeightMeters.Meters().ToDisplayDouble(), 0.0f, 0.16f);
            float densityKgPerM3 = Math.Clamp((float)stamp.SnowDensityKgPerM3.KgPerM3().ToDisplayDouble(), 50.0f, 650.0f);
            float fluffyT = 1.0f - GodotMath.SmoothStep01(160.0f, 300.0f, densityKgPerM3);
            float cohesiveClodT = GodotMath.SmoothStep01(190.0f, 290.0f, densityKgPerM3) * (1.0f - GodotMath.SmoothStep01(380.0f, 480.0f, densityKgPerM3));
            float denseCleanT = GodotMath.SmoothStep01(380.0f, 480.0f, densityKgPerM3);
            double worldXMeters = stamp.XMeters.Meters().ToDisplayDouble();
            double worldZMeters = stamp.ZMeters.Meters().ToDisplayDouble();

            float gxSlope = 0.0f;
            float gzSlope = 0.0f;
            if (sampleElevationMeters != null)
            {
                double hXp = sampleElevationMeters(worldXMeters + 0.5, worldZMeters);
                double hXm = sampleElevationMeters(worldXMeters - 0.5, worldZMeters);
                double hZp = sampleElevationMeters(worldXMeters, worldZMeters + 0.5);
                double hZm = sampleElevationMeters(worldXMeters, worldZMeters - 0.5);
                gxSlope = Math.Clamp((float)(hXp - hXm), -1.0f, 1.0f);
                gzSlope = Math.Clamp((float)(hZp - hZm), -1.0f, 1.0f);
            }
            float slopeMag = MathF.Sqrt(gxSlope * gxSlope + gzSlope * gzSlope);
            float downX = slopeMag > 0.01f ? -gxSlope / slopeMag : 0.0f;
            float downZ = slopeMag > 0.01f ? -gzSlope / slopeMag : 0.0f;
            float steepnessT = GodotMath.SmoothStep01(0.12f, 0.45f, slopeMag);

            TrackRegime regime = fluffyT > FluffyRegimeCutoff
                ? TrackRegime.Fluffy
                : (steepnessT > 0.25f ? TrackRegime.SideSlopeBench : TrackRegime.Cohesive);

            float rawSharpness = Math.Clamp((float)stamp.EdgeSharpnessFrac.ToDisplayDouble(), 0.0f, 1.0f);
            float sharpness = GodotMath.Lerp(
                GodotMath.Lerp(rawSharpness, MathF.Min(rawSharpness, 0.18f), fluffyT * 0.95f),
                MathF.Max(rawSharpness, 0.88f),
                denseCleanT * 0.72f);

            _workMeta[i] = new StampMeta
            {
                WorldXMeters = worldXMeters,
                WorldZMeters = worldZMeters,
                DepthMeters = depthMeters,
                RimMeters = rimMeters,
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
            _workNextLink[i] = -1;
            _workPrevLink[i] = -1;
            _workSameFootNextLink[i] = -1;
            _workSameFootPrevLink[i] = -1;
            _workVisited[i] = false;
        }

        // Link consecutive same-trail, same-regime footsteps into strictly forward-in-time acyclic polylines.
        for (int ia = 0; ia < count; ia++)
        {
            StampMeta metaA = _workMeta[ia];
            if (metaA.DepthMeters <= 0.002f && metaA.RimMeters <= 0.001f)
                continue;
            double tA = stamps[orderIndices[ia]].StampedAtWorldSeconds.Seconds().ToDisplayDouble();
            int bestIb = -1;
            float bestDist = float.MaxValue;
            for (int ib = ia + 1; ib < count; ib++)
            {
                if (_workPrevLink[ib] >= 0)
                    continue;
                StampMeta metaB = _workMeta[ib];
                if (metaB.Regime != metaA.Regime)
                    continue;
                if (metaB.DepthMeters <= 0.002f && metaB.RimMeters <= 0.001f)
                    continue;
                double dt = stamps[orderIndices[ib]].StampedAtWorldSeconds.Seconds().ToDisplayDouble() - tA;
                if (dt <= 0.05)
                    continue;
                if (dt >= 8.0)
                    break;
                float dxCand = (float)(metaB.WorldXMeters - metaA.WorldXMeters);
                float dzCand = (float)(metaB.WorldZMeters - metaA.WorldZMeters);
                float segLenCand = MathF.Sqrt(dxCand * dxCand + dzCand * dzCand);
                if (segLenCand > 0.12f && segLenCand < 1.35f && segLenCand < bestDist)
                {
                    bestDist = segLenCand;
                    bestIb = ib;
                }
            }
            if (bestIb >= 0)
            {
                _workNextLink[ia] = bestIb;
                _workPrevLink[bestIb] = ia;
            }

            if (metaA.Regime == TrackRegime.Cohesive || (linkFluffySameFoot && metaA.Regime == TrackRegime.Fluffy))
            {
                int bestSameIb = -1;
                float bestSameDist = float.MaxValue;
                for (int ib = ia + 1; ib < count; ib++)
                {
                    if (_workSameFootPrevLink[ib] >= 0)
                        continue;
                    StampMeta metaB = _workMeta[ib];
                    if (metaB.Regime != metaA.Regime || metaB.IsRightFoot != metaA.IsRightFoot)
                        continue;
                    if (metaB.DepthMeters <= 0.002f && metaB.RimMeters <= 0.001f)
                        continue;
                    double dt = stamps[orderIndices[ib]].StampedAtWorldSeconds.Seconds().ToDisplayDouble() - tA;
                    if (dt <= 0.10)
                        continue;
                    if (dt > 14.0)
                        break;
                    float dxCand = (float)(metaB.WorldXMeters - metaA.WorldXMeters);
                    float dzCand = (float)(metaB.WorldZMeters - metaA.WorldZMeters);
                    float segLenCand = MathF.Sqrt(dxCand * dxCand + dzCand * dzCand);
                    if (segLenCand > 0.35f && segLenCand < 2.35f && segLenCand < bestSameDist)
                    {
                        bestSameDist = segLenCand;
                        bestSameIb = ib;
                    }
                }
                if (bestSameIb >= 0)
                {
                    _workSameFootNextLink[ia] = bestSameIb;
                    _workSameFootPrevLink[bestSameIb] = ia;
                }
            }
        }
    }

    // Projects a chain endpoint onto the tangent line passing through the midpoint of its end segment
    // so alternating left/right steps collapse cleanly onto the central trail axis without shortening.
    private static void ProjectChainEndpoint(
        double endX,
        double endZ,
        double adjX,
        double adjZ,
        double dirX,
        double dirZ,
        out double projectedX,
        out double projectedZ)
    {
        double dirLen = Math.Sqrt(dirX * dirX + dirZ * dirZ);
        if (dirLen > 1e-4)
        {
            double midX = 0.5 * (endX + adjX);
            double midZ = 0.5 * (endZ + adjZ);
            dirX /= dirLen;
            dirZ /= dirLen;
            double along = (endX - midX) * dirX + (endZ - midZ) * dirZ;
            projectedX = midX + dirX * along;
            projectedZ = midZ + dirZ * along;
        }
        else
        {
            projectedX = endX;
            projectedZ = endZ;
        }
    }

    private void CollectAndSmoothChain(int startIdx, int xySmoothPasses, int depthSmoothPasses)
    {
        _chainIndices.Clear();
        int cur = startIdx;
        while (cur >= 0 && !_workVisited[cur])
        {
            _workVisited[cur] = true;
            _chainIndices.Add(cur);
            cur = _workNextLink[cur];
        }

        int n = _chainIndices.Count;
        for (int k = 0; k < n; k++)
        {
            int idx = _chainIndices[k];
            _workSmoothX[k] = _workMeta[idx].WorldXMeters;
            _workSmoothZ[k] = _workMeta[idx].WorldZMeters;
            _workSmoothDepthMeters[k] = _workMeta[idx].DepthMeters;
        }

        if (n < 2)
            return;

        for (int pass = 0; pass < xySmoothPasses; pass++)
        {
            for (int k = 0; k < n; k++)
            {
                if (k > 0 && k < n - 1)
                {
                    _workTmpX[k] = 0.25 * _workSmoothX[k - 1] + 0.50 * _workSmoothX[k] + 0.25 * _workSmoothX[k + 1];
                    _workTmpZ[k] = 0.25 * _workSmoothZ[k - 1] + 0.50 * _workSmoothZ[k] + 0.25 * _workSmoothZ[k + 1];
                }
                else if (k == 0 && n >= 3)
                {
                    ProjectChainEndpoint(
                        _workSmoothX[0], _workSmoothZ[0],
                        _workSmoothX[1], _workSmoothZ[1],
                        _workSmoothX[2] - _workSmoothX[0], _workSmoothZ[2] - _workSmoothZ[0],
                        out _workTmpX[0], out _workTmpZ[0]);
                }
                else if (k == n - 1 && n >= 3)
                {
                    ProjectChainEndpoint(
                        _workSmoothX[n - 1], _workSmoothZ[n - 1],
                        _workSmoothX[n - 2], _workSmoothZ[n - 2],
                        _workSmoothX[n - 1] - _workSmoothX[n - 3], _workSmoothZ[n - 1] - _workSmoothZ[n - 3],
                        out _workTmpX[n - 1], out _workTmpZ[n - 1]);
                }
                else
                {
                    _workTmpX[k] = _workSmoothX[k];
                    _workTmpZ[k] = _workSmoothZ[k];
                }
            }
            Array.Copy(_workTmpX, _workSmoothX, n);
            Array.Copy(_workTmpZ, _workSmoothZ, n);
        }

        for (int pass = 0; pass < depthSmoothPasses; pass++)
        {
            for (int k = 0; k < n; k++)
            {
                if (k > 0 && k < n - 1)
                    _workTmpDepthMeters[k] = 0.25f * _workSmoothDepthMeters[k - 1] + 0.50f * _workSmoothDepthMeters[k] + 0.25f * _workSmoothDepthMeters[k + 1];
                else if (k == 0)
                    _workTmpDepthMeters[k] = 0.65f * _workSmoothDepthMeters[0] + 0.35f * _workSmoothDepthMeters[1];
                else
                    _workTmpDepthMeters[k] = 0.65f * _workSmoothDepthMeters[n - 1] + 0.35f * _workSmoothDepthMeters[n - 2];
            }
            Array.Copy(_workTmpDepthMeters, _workSmoothDepthMeters, n);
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
            StampMeta m = _workMeta[_chainIndices[k]];
            double dx = m.WorldXMeters - _workSmoothX[k];
            double dz = m.WorldZMeters - _workSmoothZ[k];
            sum += Math.Sqrt(dx * dx + dz * dz);
        }
        return Math.Clamp((float)(sum / n), 0.0f, 0.35f);
    }

    private void BuildDenseCatmullRomSamples(
        List<SnowTrackStamp> stamps,
        int[] orderIndices,
        double originXMeters,
        double originZMeters,
        Func<double, double, double>? sampleElevationMeters,
        bool sampleSlopePerPoint,
        float sampleSpacingMeters = SplineSampleSpacingMeters)
    {
        _splineSamples.Clear();
        int n = _chainIndices.Count;
        if (n == 0)
            return;

        if (n == 1)
        {
            StampMeta m = _workMeta[_chainIndices[0]];
            SnowTrackStamp st = stamps[orderIndices[_chainIndices[0]]];
            float yaw = (float)st.YawRadians.Radians().ToDisplayDouble();
            float tx = -MathF.Sin(yaw);
            float tz = -MathF.Cos(yaw);
            _splineSamples.Add(new SplineSample
            {
                RelXMeters = (float)(m.WorldXMeters - originXMeters),
                RelZMeters = (float)(m.WorldZMeters - originZMeters),
                WorldXMeters = m.WorldXMeters,
                WorldZMeters = m.WorldZMeters,
                TanX = tx,
                TanZ = tz,
                RightX = -tz,
                RightZ = tx,
                GxSlope = m.GxSlope,
                GzSlope = m.GzSlope,
                SlopeMag = m.SlopeMag,
                DownX = m.DownX,
                DownZ = m.DownZ,
                DepthMeters = m.DepthMeters,
                Sharpness = m.Sharpness,
                Posthole = m.Posthole,
            });
            return;
        }

        for (int seg = 0; seg < n - 1; seg++)
        {
            int i0 = Math.Max(0, seg - 1);
            int i1 = seg;
            int i2 = seg + 1;
            int i3 = Math.Min(n - 1, seg + 2);

            double x0 = _workSmoothX[i0], z0 = _workSmoothZ[i0];
            double x1 = _workSmoothX[i1], z1 = _workSmoothZ[i1];
            double x2 = _workSmoothX[i2], z2 = _workSmoothZ[i2];
            double x3 = _workSmoothX[i3], z3 = _workSmoothZ[i3];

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
            StampMeta m1 = _workMeta[_chainIndices[i1]];
            StampMeta m2 = _workMeta[_chainIndices[i2]];
            float d1 = _workSmoothDepthMeters[i1];
            float d2 = _workSmoothDepthMeters[i2];

            int endStep = seg == n - 2 ? steps : steps - 1;
            for (int s = 0; s <= endStep; s++)
            {
                float t = s / (float)steps;
                double wx = EvalCatmullRom(x0, x1, x2, x3, t);
                double wz = EvalCatmullRom(z0, z1, z2, z3, t);

                float gxSlope = GodotMath.Lerp(m1.GxSlope, m2.GxSlope, t);
                float gzSlope = GodotMath.Lerp(m1.GzSlope, m2.GzSlope, t);
                if (sampleSlopePerPoint && sampleElevationMeters != null)
                {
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

                _splineSamples.Add(new SplineSample
                {
                    RelXMeters = (float)(wx - originXMeters),
                    RelZMeters = (float)(wz - originZMeters),
                    WorldXMeters = wx,
                    WorldZMeters = wz,
                    GxSlope = gxSlope,
                    GzSlope = gzSlope,
                    SlopeMag = slopeMag,
                    DownX = downX,
                    DownZ = downZ,
                    DepthMeters = GodotMath.Lerp(d1, d2, t),
                    Sharpness = GodotMath.Lerp(m1.Sharpness, m2.Sharpness, t),
                    Posthole = GodotMath.Lerp(m1.Posthole, m2.Posthole, t),
                });
            }
        }

        int mCount = _splineSamples.Count;
        for (int k = 0; k < mCount; k++)
        {
            int kp = Math.Max(0, k - 1);
            int kn = Math.Min(mCount - 1, k + 1);
            float tx = _splineSamples[kn].RelXMeters - _splineSamples[kp].RelXMeters;
            float tz = _splineSamples[kn].RelZMeters - _splineSamples[kp].RelZMeters;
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

    private void BinSplineCoarseSpans(float maxReachMeters, int gridSize, float gridStepMeters)
    {
        for (int i = 0; i < _activeTiles.Count; i++)
            _tileCoarseSpans[_activeTiles[i]].Clear();
        _activeTiles.Clear();

        int mCount = _splineSamples.Count;
        if (mCount == 0)
            return;

        int tileGridDim = gridSize / TileSize;
        float tileReachMeters = maxReachMeters + gridStepMeters;
        float invTileMeters = 1.0f / (TileSize * gridStepMeters);
        int loopLimit = mCount == 1 ? 1 : mCount - 1;

        for (int c = 0; c < loopLimit; c += SplineCoarseStride)
        {
            int cEnd = Math.Min(mCount - 1, c + SplineCoarseStride);
            float minX = _splineSamples[c].RelXMeters;
            float maxX = minX;
            float minZ = _splineSamples[c].RelZMeters;
            float maxZ = minZ;
            for (int k = c + 1; k <= cEnd; k++)
            {
                float rx = _splineSamples[k].RelXMeters;
                float rz = _splineSamples[k].RelZMeters;
                if (rx < minX) minX = rx;
                if (rx > maxX) maxX = rx;
                if (rz < minZ) minZ = rz;
                if (rz > maxZ) maxZ = rz;
            }

            if (!TryComputeGridBounds(
                (int)MathF.Floor((minX - tileReachMeters) * invTileMeters),
                (int)MathF.Floor((maxX + tileReachMeters) * invTileMeters),
                (int)MathF.Floor((minZ - tileReachMeters) * invTileMeters),
                (int)MathF.Floor((maxZ + tileReachMeters) * invTileMeters),
                tileGridDim,
                out int tx0, out int tx1, out int tz0, out int tz1))
            {
                continue;
            }

            for (int tz = tz0; tz <= tz1; tz++)
            {
                int row = tz * tileGridDim;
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
        out float endDistMeters)
    {
        int mCount = _splineSamples.Count;
        bestSegIdx = 0;
        bestSegT = 0.0f;
        bestDistSq = float.MaxValue;
        bestOffX = 0.0f;
        bestOffZ = 0.0f;
        endDistMeters = 0.0f;

        if (mCount == 1)
        {
            SplineSample s0 = _splineSamples[0];
            float ox = relPx - s0.RelXMeters;
            float oz = relPz - s0.RelZMeters;
            float d2 = ox * ox + oz * oz;
            if (d2 > maxReachSq)
                return false;
            bestDistSq = d2;
            bestOffX = ox;
            bestOffZ = oz;
            endDistMeters = MathF.Sqrt(d2);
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
                float dx = b.RelXMeters - a.RelXMeters;
                float dz = b.RelZMeters - a.RelZMeters;
                float lenSq = dx * dx + dz * dz;
                float px = relPx - a.RelXMeters;
                float pz = relPz - a.RelZMeters;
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

        if (bestSegIdx == 0 && bestSegT <= 0.0001f)
        {
            SplineSample s0 = _splineSamples[0];
            float back = -(bestOffX * s0.TanX + bestOffZ * s0.TanZ);
            if (back > 0.0f)
                endDistMeters = back;
        }
        else if (bestSegIdx == mCount - 2 && bestSegT >= 0.9999f)
        {
            SplineSample sEnd = _splineSamples[mCount - 1];
            float fwd = bestOffX * sEnd.TanX + bestOffZ * sEnd.TanZ;
            if (fwd > 0.0f)
                endDistMeters = fwd;
        }

        return true;
    }

    private void RasterizeSideSlopeSplineChain(
        in CascadeRasterContext ctx,
        int startIdx,
        Func<double, double, double>? sampleElevationMeters,
        ref DirtyRect dirty)
    {
        float sampleSpacingMeters = ctx.DetailedNearMode ? SplineSampleSpacingMeters : 0.25f;
        CollectAndSmoothChain(startIdx, xySmoothPasses: ctx.DetailedNearMode ? 3 : 4, depthSmoothPasses: ctx.DetailedNearMode ? 2 : 3);
        BuildDenseCatmullRomSamples(ctx.Stamps, ctx.OrderIndices, ctx.OriginXMeters, ctx.OriginZMeters, sampleElevationMeters, sampleSlopePerPoint: true, sampleSpacingMeters);
        int mCount = _splineSamples.Count;
        if (mCount == 0)
            return;

        float benchWallInner = Math.Clamp(Tuning.BenchWallInner, 0.04f, 0.85f);
        float benchWarpAmp = MathF.Max(0.0f, Tuning.BenchEdgeWarpM);
        float sideSlopeCutScale = Math.Clamp(Tuning.SideSlopeCutScale, 0.40f, 2.20f);
        float sideSlopeOpenScale = Math.Clamp(Tuning.SideSlopeOpenScale, 0.35f, 2.20f);
        float sideSlopeSpillScale = Math.Clamp(Tuning.SideSlopeSpillScale, 0.0f, 3.00f);
        float benchLipScale = MathF.Max(0.0f, Tuning.BenchLipHeightScale) * (sideSlopeSpillScale / 1.45f);

        float wallFootMeters = (0.14f + 0.22f * benchWallInner) * Math.Clamp(sideSlopeOpenScale, 0.60f, 1.65f);
        float wallRunMeters = GodotMath.Lerp(0.36f, 0.14f, GodotMath.SmoothStep01(0.10f, 0.50f, benchWallInner));
        float wallCrestMeters = wallFootMeters + wallRunMeters;

        float maxBenchDepthMeters = 0.28f;
        float minSlopeMag = 0.25f;
        for (int k = 0; k < mCount; k++)
        {
            if (_splineSamples[k].DepthMeters > maxBenchDepthMeters)
                maxBenchDepthMeters = _splineSamples[k].DepthMeters;
            if (_splineSamples[k].SlopeMag > 0.10f && _splineSamples[k].SlopeMag < minSlopeMag)
                minSlopeMag = _splineSamples[k].SlopeMag;
        }
        float apronReachMeters = ctx.DetailedNearMode ? 1.45f : 1.00f;
        float maxBenchExitMeters = MathF.Min(0.38f, maxBenchDepthMeters) * sideSlopeCutScale / MathF.Max(0.22f, minSlopeMag * sideSlopeCutScale);
        float maxDownhillReachMeters = maxBenchExitMeters + apronReachMeters + 0.15f;
        float maxUphillReachMeters = wallCrestMeters + benchWarpAmp * 1.45f + 0.15f;
        float maxReachMeters = MathF.Max(maxUphillReachMeters, maxDownhillReachMeters) + ctx.StepMeters;
        float maxReachSq = maxReachMeters * maxReachMeters;

        BinSplineCoarseSpans(maxReachMeters, ctx.GridSize, ctx.StepMeters);
        if (_activeTiles.Count == 0)
            return;

        for (int ti = 0; ti < _activeTiles.Count; ti++)
        {
            int tileIdx = _activeTiles[ti];
            List<int> spans = _tileCoarseSpans[tileIdx];
            int tx = tileIdx % ctx.TileGridDim;
            int tz = tileIdx / ctx.TileGridDim;
            int gx0 = tx * TileSize;
            int gz0 = tz * TileSize;
            int gx1 = Math.Min(ctx.GridSize - 1, gx0 + TileSize - 1);
            int gz1 = Math.Min(ctx.GridSize - 1, gz0 + TileSize - 1);

            for (int gz = gz0; gz <= gz1; gz++)
            {
                float relPz = (gz + 0.5f) * ctx.StepMeters;
                double worldTexelZ = ctx.OriginZMeters + (gz + 0.5) * ctx.StepMeters;
                int row = gz * ctx.GridSize;

                for (int gx = gx0; gx <= gx1; gx++)
                {
                    float relPx = (gx + 0.5f) * ctx.StepMeters;
                    if (!FindClosestOnSpline(relPx, relPz, spans, maxReachSq, out int segIdx, out float segT, out _, out float offX, out float offZ, out float endDistMeters))
                        continue;

                    double worldTexelX = ctx.OriginXMeters + (gx + 0.5) * ctx.StepMeters;
                    SplineSample sa = _splineSamples[segIdx];
                    SplineSample sb = segIdx + 1 < mCount ? _splineSamples[segIdx + 1] : sa;
                    float gxSlope = GodotMath.Lerp(sa.GxSlope, sb.GxSlope, segT);
                    float gzSlope = GodotMath.Lerp(sa.GzSlope, sb.GzSlope, segT);
                    float slopeMag = MathF.Sqrt(gxSlope * gxSlope + gzSlope * gzSlope);
                    float downX = slopeMag > 0.01f ? -gxSlope / slopeMag : sa.DownX;
                    float downZ = slopeMag > 0.01f ? -gzSlope / slopeMag : sa.DownZ;
                    float steepnessT = GodotMath.SmoothStep01(0.12f, 0.45f, slopeMag);

                    double centerX = sa.WorldXMeters + (sb.WorldXMeters - sa.WorldXMeters) * segT;
                    double centerZ = sa.WorldZMeters + (sb.WorldZMeters - sa.WorldZMeters) * segT;
                    float benchDepthMeters = Math.Clamp(GodotMath.Lerp(sa.DepthMeters, sb.DepthMeters, segT) * (0.85f + 0.15f * sideSlopeCutScale), 0.08f, 0.40f);
                    float interpSharp = GodotMath.Lerp(sa.Sharpness, sb.Sharpness, segT);
                    float interpPost = GodotMath.Lerp(sa.Posthole, sb.Posthole, segT);

                    float floorUndulMeters = 0.03f * SampleMultiScaleFbm(centerX, centerZ, 2.2, 0.95, 0.45, 0.60f, 0.28f, 0.12f, 31.4);
                    float slopeDeltaMeters = (gxSlope * offX + gzSlope * offZ) * sideSlopeCutScale;
                    float rawCutMeters = benchDepthMeters - floorUndulMeters + slopeDeltaMeters;
                    float dotDown = offX * downX + offZ * downZ;
                    float uphillDistMeters = -dotDown;

                    float endMask = 1.0f - GodotMath.SmoothStep01(0.06f, 0.46f, endDistMeters);
                    if (endMask <= 0.001f)
                        continue;

                    float uphillW = 1.0f - GodotMath.SmoothStep01(-0.04f, 0.10f, dotDown);
                    float shearWarpMeters = 0.0f;
                    if (benchWarpAmp > 0.0001f && uphillW > 0.001f)
                    {
                        float slabSlump = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 2.0, 0.90, 0.38, 0.42f, 0.38f, 0.20f, 11.7);
                        if (ctx.DetailedNearMode)
                        {
                            float crestJag = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 0.90, 0.38, 0.18, 0.50f, 0.32f, 0.18f, 53.9);
                            shearWarpMeters = benchWarpAmp * (0.55f * slabSlump + 0.45f * crestJag) * uphillW;
                        }
                        else
                        {
                            shearWarpMeters = benchWarpAmp * 0.70f * slabSlump * uphillW;
                        }
                    }

                    float warpedUphillDist = uphillDistMeters + shearWarpMeters;
                    float uphillMask = warpedUphillDist < wallCrestMeters
                        ? (1.0f - GodotMath.SmoothStep01(wallFootMeters, wallCrestMeters, warpedUphillDist))
                        : 0.0f;

                    float pitProfile = uphillMask * endMask;
                    float indentMeters = rawCutMeters > 0.0f && pitProfile > 0.0005f
                        ? MathF.Min(0.68f, rawCutMeters * pitProfile)
                        : 0.0f;

                    float rimProfile = 0.0f;
                    float lipMeters = 0.0f;
                    if (dotDown > 0.04f && benchLipScale > 0.001f)
                    {
                        float lipNoise = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 1.8, 0.95, 0.50, 0.55f, 0.30f, 0.15f, 91.2);
                        float slopeExitCoord = rawCutMeters + 0.055f * lipNoise;
                        float slopeExitBerm = GodotMath.SmoothStep01(0.06f, -0.05f, slopeExitCoord)
                            * (1.0f - GodotMath.SmoothStep01(-0.07f, -0.38f, slopeExitCoord));
                        float apronFade = GodotMath.SmoothStep01(0.04f, 0.15f, dotDown) * endMask;
                        float lipHeightMod = 0.72f + 0.52f * (lipNoise * 0.5f + 0.5f);
                        rimProfile = slopeExitBerm * apronFade;
                        float targetLipMeters = Math.Clamp(benchDepthMeters * 0.48f, 0.065f, 0.115f) * benchLipScale;
                        lipMeters = MathF.Min(0.18f, targetLipMeters * rimProfile * lipHeightMod * steepnessT);

                        float benchExitMeters = MathF.Max(0.08f, (benchDepthMeters - floorUndulMeters) / MathF.Max(0.22f, slopeMag * sideSlopeCutScale));
                        float distPastLipMeters = dotDown - benchExitMeters;
                        if (distPastLipMeters > 0.02f && distPastLipMeters < apronReachMeters)
                        {
                            float slumpFadeStart = ctx.DetailedNearMode ? 0.68f : 0.58f;
                            float slumpFadeEnd = ctx.DetailedNearMode ? 1.38f : 0.98f;
                            float slumpEnv = GodotMath.SmoothStep01(0.02f, 0.22f, distPastLipMeters)
                                * (1.0f - GodotMath.SmoothStep01(slumpFadeStart, slumpFadeEnd, distPastLipMeters));
                            float slumpFbm = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 1.4, 0.65, 0.32, 0.52f, 0.32f, 0.16f, 137.5);
                            float moundT = GodotMath.SmoothStep01(-0.55f, 0.75f, slumpFbm);
                            float slumpHeightMeters = GodotMath.Lerp(0.015f, ctx.DetailedNearMode ? 0.052f : 0.055f, moundT)
                                * slumpEnv * endMask * steepnessT * MathF.Min(1.15f, benchLipScale);
                            if (slumpHeightMeters > 0.0005f)
                            {
                                lipMeters = MathF.Min(0.18f, GodotMath.SmoothMax(lipMeters, slumpHeightMeters, 0.012f));
                                rimProfile = MathF.Max(rimProfile, slumpEnv * endMask * (0.35f + 0.65f * moundT));
                            }

                            if (ctx.DetailedNearMode)
                            {
                                // World-anchored along-contour coordinate so tumble streaks stay stationary across 1 m recenters.
                                float tanX = GodotMath.Lerp(sa.TanX, sb.TanX, segT);
                                float tanZ = GodotMath.Lerp(sa.TanZ, sb.TanZ, segT);
                                double worldAlongMeters = worldTexelX * tanX + worldTexelZ * tanZ;
                                float smearEnv = GodotMath.SmoothStep01(0.04f, 0.18f, distPastLipMeters)
                                    * (1.0f - GodotMath.SmoothStep01(0.82f, 1.42f, distPastLipMeters));
                                double meander = 0.09 * GodotMath.SampleLayeredNoiseSigned(worldAlongMeters * 1.4 + 4.1, distPastLipMeters * 1.2 - 3.7, 0x9E3779B9u, 3);
                                float streakA = GodotMath.SampleLayeredNoiseSigned((worldAlongMeters + meander) * 4.8 + 11.3, distPastLipMeters * 0.85 + 2.7, 0x9E3779B9u, 3);
                                float streakB = GodotMath.SampleLayeredNoiseSigned((worldAlongMeters - meander * 0.7) * 9.5 - 7.9, distPastLipMeters * 1.35 + 19.4, 0x9E3779B9u, 3);
                                float streakVal = streakA * 0.65f + streakB * 0.35f;
                                float grooveT = GodotMath.SmoothStep01(0.18f, 0.72f, streakVal);
                                float grooveMeters = 0.026f * grooveT * smearEnv * endMask * steepnessT;
                                if (grooveMeters > indentMeters)
                                {
                                    indentMeters = grooveMeters;
                                    pitProfile = MathF.Max(pitProfile, grooveT * smearEnv * endMask * 0.55f);
                                }
                                else if (streakVal < -0.15f)
                                {
                                    float ridgeT = GodotMath.SmoothStep01(-0.15f, -0.68f, streakVal);
                                    float smearMoundMeters = 0.024f * ridgeT * smearEnv * endMask * steepnessT * MathF.Min(1.15f, benchLipScale);
                                    lipMeters = MathF.Min(0.18f, GodotMath.SmoothMax(lipMeters, smearMoundMeters, 0.008f));
                                    rimProfile = MathF.Max(rimProfile, ridgeT * smearEnv * endMask * 0.45f);
                                }
                            }
                        }
                    }

                    if (indentMeters <= 0.0005f && lipMeters <= 0.0005f)
                        continue;

                    float edgeFactor = MathF.Max(pitProfile, rimProfile);
                    float newSharp = MathF.Max(interpSharp, 0.76f) * GodotMath.SmoothStep01(0.01f, 0.12f, edgeFactor);
                    float newPosthole = interpPost * pitProfile * 0.45f;
                    MergeTrackTexel(
                        ctx.Grid, row + gx, indentMeters, lipMeters, newSharp, newPosthole,
                        smoothMaxK: 0.0f, maxDepthMeters: 1.10f,
                        pitSuppressLoMeters: 0.006f, pitSuppressHiMeters: 0.032f, pitSuppressStrength: 0.94f,
                        regimeMask: ctx.RegimeMask, regimeFlag: RegimeMaskSideSlope);
                    dirty.IncludePoint(gx, gz);
                }
            }
        }
    }

    private void BlurGridRG(
        float[] grid,
        int gridSize,
        int minX,
        int minZ,
        int maxX,
        int maxZ,
        float w0,
        float w1,
        float w2,
        int passes,
        byte[]? regimeMask = null,
        byte protectedMask = 0)
    {
        int radius = w2 > 0.0f ? 2 : 1;
        int pad = radius * passes + 1;
        int x0 = Math.Clamp(minX - pad, 0, gridSize - 1);
        int x1 = Math.Clamp(maxX + pad, 0, gridSize - 1);
        int z0 = Math.Clamp(minZ - pad, 0, gridSize - 1);
        int z1 = Math.Clamp(maxZ + pad, 0, gridSize - 1);
        bool guardRegimes = regimeMask != null && protectedMask != 0;

        for (int p = 0; p < passes; p++)
        {
            for (int gz = z0; gz <= z1; gz++)
            {
                int row = gz * gridSize;
                for (int gx = x0; gx <= x1; gx++)
                {
                    int texIdx = row + gx;
                    int cIdx = texIdx * 4;
                    int sIdx = texIdx * 2;
                    if (guardRegimes && (regimeMask![texIdx] & protectedMask) != 0)
                    {
                        _blurScratch[sIdx] = grid[cIdx];
                        _blurScratch[sIdx + 1] = grid[cIdx + 1];
                        continue;
                    }

                    float centerR = grid[cIdx];
                    float centerG = grid[cIdx + 1];
                    float sumR = centerR * w0;
                    float sumG = centerG * w0;

                    int xm1 = Math.Max(x0, gx - 1);
                    int xp1 = Math.Min(x1, gx + 1);
                    int l1 = row + xm1;
                    int r1 = row + xp1;
                    sumR += ((guardRegimes && (regimeMask![l1] & protectedMask) != 0 ? centerR : grid[l1 * 4])
                           + (guardRegimes && (regimeMask![r1] & protectedMask) != 0 ? centerR : grid[r1 * 4])) * w1;
                    sumG += ((guardRegimes && (regimeMask![l1] & protectedMask) != 0 ? centerG : grid[l1 * 4 + 1])
                           + (guardRegimes && (regimeMask![r1] & protectedMask) != 0 ? centerG : grid[r1 * 4 + 1])) * w1;

                    if (w2 > 0.0f)
                    {
                        int xm2 = Math.Max(x0, gx - 2);
                        int xp2 = Math.Min(x1, gx + 2);
                        int l2 = row + xm2;
                        int r2 = row + xp2;
                        sumR += ((guardRegimes && (regimeMask![l2] & protectedMask) != 0 ? centerR : grid[l2 * 4])
                               + (guardRegimes && (regimeMask![r2] & protectedMask) != 0 ? centerR : grid[r2 * 4])) * w2;
                        sumG += ((guardRegimes && (regimeMask![l2] & protectedMask) != 0 ? centerG : grid[l2 * 4 + 1])
                               + (guardRegimes && (regimeMask![r2] & protectedMask) != 0 ? centerG : grid[r2 * 4 + 1])) * w2;
                    }

                    _blurScratch[sIdx] = sumR;
                    _blurScratch[sIdx + 1] = sumG;
                }
            }

            for (int gz = z0; gz <= z1; gz++)
            {
                int row = gz * gridSize;
                int rowM1 = Math.Max(z0, gz - 1) * gridSize;
                int rowP1 = Math.Min(z1, gz + 1) * gridSize;
                int rowM2 = Math.Max(z0, gz - 2) * gridSize;
                int rowP2 = Math.Min(z1, gz + 2) * gridSize;

                for (int gx = x0; gx <= x1; gx++)
                {
                    int texIdx = row + gx;
                    if (guardRegimes && (regimeMask![texIdx] & protectedMask) != 0)
                        continue;

                    int sIdx = texIdx * 2;
                    float centerR = _blurScratch[sIdx];
                    float centerG = _blurScratch[sIdx + 1];
                    float sumR = centerR * w0;
                    float sumG = centerG * w0;

                    int u1 = rowM1 + gx;
                    int d1 = rowP1 + gx;
                    sumR += ((guardRegimes && (regimeMask![u1] & protectedMask) != 0 ? centerR : _blurScratch[u1 * 2])
                           + (guardRegimes && (regimeMask![d1] & protectedMask) != 0 ? centerR : _blurScratch[d1 * 2])) * w1;
                    sumG += ((guardRegimes && (regimeMask![u1] & protectedMask) != 0 ? centerG : _blurScratch[u1 * 2 + 1])
                           + (guardRegimes && (regimeMask![d1] & protectedMask) != 0 ? centerG : _blurScratch[d1 * 2 + 1])) * w1;

                    if (w2 > 0.0f)
                    {
                        int u2 = rowM2 + gx;
                        int d2 = rowP2 + gx;
                        sumR += ((guardRegimes && (regimeMask![u2] & protectedMask) != 0 ? centerR : _blurScratch[u2 * 2])
                               + (guardRegimes && (regimeMask![d2] & protectedMask) != 0 ? centerR : _blurScratch[d2 * 2])) * w2;
                        sumG += ((guardRegimes && (regimeMask![u2] & protectedMask) != 0 ? centerG : _blurScratch[u2 * 2 + 1])
                               + (guardRegimes && (regimeMask![d2] & protectedMask) != 0 ? centerG : _blurScratch[d2 * 2 + 1])) * w2;
                    }

                    int dIdx = texIdx * 4;
                    grid[dIdx] = sumR;
                    grid[dIdx + 1] = sumG;
                }
            }
        }
    }

    private static float SampleOppositePairMinDepth(
        float[] grid,
        int gridSize,
        int gx,
        int gz,
        int rNear,
        int rFar,
        float farWeight)
    {
        int row = gz * gridSize;
        int zNPos = Math.Min(gridSize - 1, gz + rNear) * gridSize;
        int zNNeg = Math.Max(0, gz - rNear) * gridSize;
        int zFPos = Math.Min(gridSize - 1, gz + rFar) * gridSize;
        int zFNeg = Math.Max(0, gz - rFar) * gridSize;

        int xNPos = Math.Min(gridSize - 1, gx + rNear);
        int xNNeg = Math.Max(0, gx - rNear);
        int xFPos = Math.Min(gridSize - 1, gx + rFar);
        int xFNeg = Math.Max(0, gx - rFar);

        float oppNX = MathF.Min(grid[(row + xNPos) * 4], grid[(row + xNNeg) * 4]);
        float oppNZ = MathF.Min(grid[(zNPos + gx) * 4], grid[(zNNeg + gx) * 4]);
        float oppND1 = MathF.Min(grid[(zNPos + xNPos) * 4], grid[(zNNeg + xNNeg) * 4]);
        float oppND2 = MathF.Min(grid[(zNPos + xNNeg) * 4], grid[(zNNeg + xNPos) * 4]);

        float oppFX = MathF.Min(grid[(row + xFPos) * 4], grid[(row + xFNeg) * 4]);
        float oppFZ = MathF.Min(grid[(zFPos + gx) * 4], grid[(zFNeg + gx) * 4]);
        float oppFD1 = MathF.Min(grid[(zFPos + xFPos) * 4], grid[(zFNeg + xFNeg) * 4]);
        float oppFD2 = MathF.Min(grid[(zFPos + xFNeg) * 4], grid[(zFNeg + xFPos) * 4]);

        return MathF.Max(
            MathF.Max(MathF.Max(oppNX, oppNZ), MathF.Max(oppND1, oppND2)),
            MathF.Max(MathF.Max(oppFX, oppFZ), MathF.Max(oppFD1, oppFD2)) * farWeight);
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
        double worldXMeters,
        double worldZMeters,
        double wl1,
        double wl2,
        double wl3,
        float w1,
        float w2,
        float w3,
        double seedOffset)
    {
        double f1 = 1.0 / wl1;
        double x1 = (0.7986355 * worldXMeters - 0.6018150 * worldZMeters) * f1 + 11.3 + seedOffset;
        double z1 = (0.6018150 * worldXMeters + 0.7986355 * worldZMeters) * f1 + 7.1 - seedOffset * 0.73;
        float n1 = (float)GodotMath.QuinticValueNoise2DDouble(x1, z1, 0x9E3779B9u) * 2.0f - 1.0f;

        double f2 = 1.0 / wl2;
        double x2 = (-0.3907311 * worldXMeters - 0.9205049 * worldZMeters) * f2 + 23.7 - seedOffset * 1.19;
        double z2 = ( 0.9205049 * worldXMeters - 0.3907311 * worldZMeters) * f2 - 15.4 + seedOffset * 0.57;
        float n2 = (float)GodotMath.QuinticValueNoise2DDouble(x2, z2, 0x9E3779B9u) * 2.0f - 1.0f;

        double f3 = 1.0 / wl3;
        double x3 = (0.9455186 * worldXMeters - 0.3255682 * worldZMeters) * f3 - 31.1 + seedOffset * 0.41;
        double z3 = (0.3255682 * worldXMeters + 0.9455186 * worldZMeters) * f3 + 19.8 + seedOffset * 1.37;
        float n3 = (float)GodotMath.QuinticValueNoise2DDouble(x3, z3, 0x9E3779B9u) * 2.0f - 1.0f;

        return n1 * w1 + n2 * w2 + n3 * w3;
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
}
