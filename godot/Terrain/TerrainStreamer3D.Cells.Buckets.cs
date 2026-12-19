using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class TerrainStreamer3D
{
    private enum BatchSplitMode : byte
    {
        WholeCell = 0,
        SubCell2x2 = 1,
        FineGrid6x6 = 2,
    }

    /// <summary>
    /// Fast stack-allocated 32-bit SplitMix PRNG replacing per-cluster heap <see cref="Random"/> allocations.
    /// </summary>
    private struct SplitMix32
    {
        private uint _state;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public SplitMix32(uint seed) => _state = seed;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint NextUInt()
        {
            uint z = _state += 0x9E3779B9u;
            z = (z ^ (z >> 16)) * 0x85EBCA6Bu;
            z = (z ^ (z >> 13)) * 0xC2B2AE35u;
            return z ^ (z >> 16);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int NextInt(int maxExclusive) => (int)(NextUInt() % (uint)maxExclusive);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float NextFloat01() => (NextUInt() >> 8) * (1.0f / 16777216.0f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint StableHash(string id) => FarRingSpatialDistribution.StableHash(id);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint FeatureHash(CellCoord coord, WorldFeature feature)
        => feature.SourceTreeStableId != 0
            ? StableHash($"{coord.CellX}_{coord.CellZ}_eco_t_{feature.SourceTreeStableId:x}")
            : StableHash(feature.Id);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Color PackGrassInstanceColor(float drynessBias, float hueVar, float coniferShadeFrac)
        => new Color(drynessBias, hueVar, Math.Clamp(coniferShadeFrac, 0.0f, 1.0f), 0.0f);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Color PackWildflowerInstanceColor(float drynessBias, float hueVar, float coniferShadeFrac)
        => new Color(drynessBias, hueVar, Math.Clamp(coniferShadeFrac, 0.0f, 1.0f), 0.0f);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Color PackDryBranchColor(float r, float g, float b, bool isCharred)
        => isCharred
            ? new Color(0.42f, 0.39f, 0.37f, 0.20f)
            : new Color(r, g, b, 0.60f);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Color PackConiferTint(
        bool isSnag,
        bool isLightningScarred,
        bool usesAspenBark,
        bool isFittedStem,
        float packedRatio,
        int lodStepM,
        out bool hasInstanceColor)
    {
        hasInstanceColor = isSnag || isLightningScarred;
        Color tint = isLightningScarred
            ? new Color(0.56f, 0.52f, 0.49f, 0.20f)
            : (lodStepM >= 6
                ? new Color(0.42f, 0.39f, 0.36f, 1.0f)
                : (lodStepM >= 2
                    ? new Color(0.56f, 0.52f, 0.48f, 1.0f)
                    : new Color(0.68f, 0.64f, 0.59f, 1.0f)));
        if (isSnag)
            tint.B = usesAspenBark ? 0.25f : 0f;
        if (isFittedStem)
        {
            if (!hasInstanceColor) tint = Colors.White;
            // Reserve the lower half of the snag alpha range [0, 0.5) for lightning-charred stems.
            tint.A = isSnag
                ? (packedRatio + (isLightningScarred ? 0f : 1f)) * 0.5f
                : packedRatio;
            hasInstanceColor = true;
        }
        return tint;
    }

    private static int SubCellKey(float lx, float lz, BatchSplitMode mode) => mode switch
    {
        BatchSplitMode.WholeCell => 0,
        BatchSplitMode.SubCell2x2 => (Math.Clamp((int)(lz / (CellSpanF * 0.5f)), 0, 1) << 1)
            | Math.Clamp((int)(lx / (CellSpanF * 0.5f)), 0, 1),
        // Negative keys keep dense 6x6 ground-cover batches out of whole-cell merges.
        BatchSplitMode.FineGrid6x6 => -1 - (Math.Clamp((int)(lx / (CellSpanF / 6f)), 0, 5)
            + 6 * Math.Clamp((int)(lz / (CellSpanF / 6f)), 0, 5)),
        _ => 0,
    };

    private static void AddCellAssetToBuckets(
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> buckets,
        float lx, float lz,
        WildernessAssets.MeshAsset asset,
        Transform3D instanceXform,
        BatchSplitMode splitMode = BatchSplitMode.SubCell2x2,
        Material? materialOverride = null,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>>? colorBuckets = null,
        Color instanceColor = default,
        bool hasInstanceColor = false)
    {
        int cell = SubCellKey(lx, lz, splitMode);
        foreach ((Mesh mesh, Transform3D local) in asset.Parts)
            AddCellBucket(buckets, cell, mesh, materialOverride, instanceXform * local, colorBuckets, instanceColor, hasInstanceColor);
    }

    private static void AddCellBucket(
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> buckets,
        float lx, float lz,
        Mesh mesh, Material? material, Transform3D xform,
        BatchSplitMode splitMode = BatchSplitMode.SubCell2x2,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>>? colorBuckets = null,
        Color instanceColor = default,
        bool hasInstanceColor = false)
        => AddCellBucket(buckets, SubCellKey(lx, lz, splitMode), mesh, material, xform, colorBuckets, instanceColor, hasInstanceColor);

    private static void AddCellBucket(
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> buckets,
        int cell, Mesh mesh, Material? material, Transform3D xform,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>>? colorBuckets = null,
        Color instanceColor = default,
        bool hasInstanceColor = false)
    {
        var key = (cell, mesh, material);
        if (!buckets.TryGetValue(key, out List<Transform3D>? list))
        {
            list = new List<Transform3D>();
            buckets[key] = list;
        }
        list.Add(xform);
        if (colorBuckets != null && hasInstanceColor)
        {
            if (!colorBuckets.TryGetValue(key, out List<Color>? colList))
            {
                colList = new List<Color>(list.Count);
                colorBuckets[key] = colList;
            }
            while (colList.Count < list.Count - 1)
                colList.Add(Colors.White);
            colList.Add(instanceColor);
        }
    }

    private static void AppendBuckets(
        List<PreparedBucket> output,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> buckets,
        bool castShadow, float visibilityRangeEndM, float visibilityRangeEndMarginM, float lodBias,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>>? colorBuckets = null,
        BucketLodCategory lodCategory = BucketLodCategory.Default, Mesh? projectedCaster = null)
    {
        if (buckets.Count == 0)
            return;

        // Only keep 2x2 sub-cell MultiMesh splits when a (Mesh, Material) pair has enough instances
        // to justify up to 4 draw calls; merge sparser pairs into a single cell MultiMesh.
        var totals = new Dictionary<(Mesh Mesh, Material? Material), (int Count, int CellCount)>();
        foreach (var kv in buckets)
        {
            int count = kv.Value.Count;
            if (count == 0) continue;
            var mmKey = (kv.Key.Mesh, kv.Key.Material);
            totals[mmKey] = totals.TryGetValue(mmKey, out var cur)
                ? (cur.Count + count, cur.CellCount + 1)
                : (count, 1);
        }

        Dictionary<(Mesh Mesh, Material? Material), List<Transform3D>>? merged = null;
        Dictionary<(Mesh Mesh, Material? Material), List<Color>>? mergedColors = null;
        foreach (var kv in buckets)
        {
            if (kv.Value.Count == 0) continue;
            var mmKey = (kv.Key.Mesh, kv.Key.Material);
            var info = totals[mmKey];
            // Keep SmallRock buckets split into 2x2 (27 m) sub-quadrants so tight view-distance sliders
            // never cull rocks near the player's feet due to full-cell 54 m AABB centers.
            if (kv.Key.Cell >= 0 && lodCategory != BucketLodCategory.SmallRock
                && info.CellCount > 1
                && info.Count <= SubCellSplitInstanceThreshold)
            {
                merged ??= new Dictionary<(Mesh Mesh, Material? Material), List<Transform3D>>();
                if (!merged.TryGetValue(mmKey, out List<Transform3D>? combined))
                {
                    combined = new List<Transform3D>(info.Count);
                    merged[mmKey] = combined;
                }
                combined.AddRange(kv.Value);
                if (colorBuckets != null
                    && colorBuckets.TryGetValue(kv.Key, out List<Color>? cList)
                    && cList.Count > 0)
                {
                    while (cList.Count < kv.Value.Count)
                        cList.Add(Colors.White);
                    mergedColors ??= new Dictionary<(Mesh Mesh, Material? Material), List<Color>>();
                    if (!mergedColors.TryGetValue(mmKey, out List<Color>? combColors))
                    {
                        combColors = new List<Color>(info.Count);
                        mergedColors[mmKey] = combColors;
                    }
                    int priorCount = combined.Count - kv.Value.Count;
                    while (combColors.Count < priorCount)
                        combColors.Add(Colors.White);
                    combColors.AddRange(cList);
                }
                else if (mergedColors != null && mergedColors.TryGetValue(mmKey, out List<Color>? existingCombColors))
                {
                    while (existingCombColors.Count < combined.Count)
                        existingCombColors.Add(Colors.White);
                }
                continue;
            }

            List<Color>? bucketColors = null;
            if (colorBuckets != null
                && colorBuckets.TryGetValue(kv.Key, out List<Color>? rawColors)
                && rawColors.Count > 0)
            {
                while (rawColors.Count < kv.Value.Count)
                    rawColors.Add(Colors.White);
                bucketColors = rawColors;
            }

            output.Add(new PreparedBucket
            {
                Mesh = kv.Key.Mesh,
                Material = kv.Key.Material,
                Transforms = kv.Value,
                Colors = bucketColors,
                CastShadow = castShadow || ReferenceEquals(kv.Key.Mesh, projectedCaster),
                VisibilityRangeEndM = visibilityRangeEndM,
                VisibilityRangeEndMarginM = visibilityRangeEndMarginM,
                LodBias = lodBias,
                LodCategory = lodCategory,
            });
        }

        if (merged != null)
        {
            foreach (var kv in merged)
            {
                List<Color>? mColors = (mergedColors != null
                    && mergedColors.TryGetValue(kv.Key, out List<Color>? rawMergedColors)
                    && rawMergedColors.Count == kv.Value.Count)
                    ? rawMergedColors
                    : null;

                output.Add(new PreparedBucket
                {
                    Mesh = kv.Key.Mesh,
                    Material = kv.Key.Material,
                    Transforms = kv.Value,
                    Colors = mColors,
                    CastShadow = castShadow || ReferenceEquals(kv.Key.Mesh, projectedCaster),
                    VisibilityRangeEndM = visibilityRangeEndM,
                    VisibilityRangeEndMarginM = visibilityRangeEndMarginM,
                    LodBias = lodBias,
                    LodCategory = lodCategory,
                });
            }
        }
    }

    private static Transform3D ScaledLocal(Vector3 pos, Vector3 rotRad, Vector3 scale)
        => new Transform3D(Basis.FromEuler(rotRad) * Basis.Identity.Scaled(scale), pos);

    private static MultiMeshInstance3D? AddMultiMeshBucket(
        Node3D parent, Mesh mesh, Material? material, List<Transform3D> transforms,
        List<Color>? colors = null,
        bool castShadow = true, float visibilityRangeEndM = 0f, float visibilityRangeEndMarginM = 0f,
        float lodBias = 1.0f)
    {
        if (transforms.Count == 0) return null;

        bool useColors = colors != null && colors.Count == transforms.Count;
        var mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = useColors,
            Mesh = mesh,
            InstanceCount = transforms.Count,
        };
        for (int i = 0; i < transforms.Count; i++)
        {
            mm.SetInstanceTransform(i, transforms[i]);
            if (useColors)
                mm.SetInstanceColor(i, colors![i]);
        }

        var mmi = new MultiMeshInstance3D
        {
            Multimesh = mm,
            LodBias = lodBias,
            CastShadow = castShadow
                ? GeometryInstance3D.ShadowCastingSetting.On
                : GeometryInstance3D.ShadowCastingSetting.Off,
        };
        if (visibilityRangeEndM > 0f)
        {
            mmi.VisibilityRangeEnd = visibilityRangeEndM;
            mmi.VisibilityRangeEndMargin = visibilityRangeEndMarginM > 0f
                ? visibilityRangeEndMarginM
                : MathF.Max(6.0f, MathF.Min(24.0f, visibilityRangeEndM * 0.12f));
            mmi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self;
        }
        if (material != null)
            mmi.MaterialOverride = material;

        parent.AddChild(mmi);
        return mmi;
    }

    private static byte EncodeSurface(string surf) => surf switch
    {
        "grass" => SurfGrass,
        "dirt" => SurfDirt,
        "rock" => SurfRock,
        "snow" => SurfSnow,
        "gravel" => SurfGravel,
        "road" => SurfRoad,
        "sand" => SurfSand,
        "mud" => SurfMud,
        _ => SurfGrass,
    };

    private static byte SampleGridSurface(byte[] surfaces, int stepM, float lx, float lz)
    {
        int cells = CellSpanM / stepM;
        float invStep = 1.0f / stepM;
        int ix = Math.Clamp((int)MathF.Round(lx * invStep), 0, cells);
        int iz = Math.Clamp((int)MathF.Round(lz * invStep), 0, cells);
        return surfaces[iz * (cells + 1) + ix];
    }

    private static byte SampleCachedSurface(byte[] surfaces, float lx, float lz)
        => SampleGridSurface(surfaces, stepM: 1, lx, lz);

    /// <summary>
    /// Bilinear sampler on a 1 m unit-resolution (55 x 55) continuous mask such as canopy or conifer shade.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float SampleUnitGridBilinear(float[] unitGrid, float lx, float lz)
    {
        float cx = Math.Clamp(lx, 0f, CellSpanF);
        float cz = Math.Clamp(lz, 0f, CellSpanF);
        int x0 = Math.Min(CellSpanM - 1, (int)MathF.Floor(cx));
        int z0 = Math.Min(CellSpanM - 1, (int)MathF.Floor(cz));
        float tx = cx - x0;
        float tz = cz - z0;
        int row0 = z0 * CellGridSide + x0;
        int row1 = row0 + CellGridSide;
        float top = unitGrid[row0] + (unitGrid[row0 + 1] - unitGrid[row0]) * tx;
        float bot = unitGrid[row1] + (unitGrid[row1 + 1] - unitGrid[row1]) * tx;
        return top + (bot - top) * tz;
    }

    private static float SampleCachedHeight(float[] heights, float lx, float lz)
        => SampleCellGridTriangleHeight(heights, lx, lz);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool ShouldFlipQuadDiagonalAD(float h00, float h10, float h01, float h11)
    {
        // Thalweg-aligned diagonal rule (slope-invariant discrete curvature): any planar slope gives
        // (h00 + h11) == (h10 + h01), so choosing the strictly lower diagonal sum aligns triangle edges
        // along concave stream bottoms while the 2 mm hysteresis avoids diagonal creases on steep planes.
        return (h00 + h11) < (h10 + h01) - 2e-3f;
    }

    private static float SampleCellGridTriangleHeight(float[] gridHeights, float lx, float lz)
    {
        int stepM = GridStepMeters(gridHeights);
        int cells = Math.Max(1, CellSpanM / stepM);
        return SampleGridTriangleHeight(gridHeights, cells + 1, 0f, stepM, lx, lz);
    }

    private static float SampleCellGridTriangleSlope(float[] gridHeights, float lx, float lz)
    {
        int stepM = GridStepMeters(gridHeights);
        int cells = Math.Max(1, CellSpanM / stepM);
        SampleGridTriangleHeightAndSlope(gridHeights, cells + 1, 0f, stepM, lx, lz, out float gx, out float gz);
        return MathF.Sqrt(gx * gx + gz * gz);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float SampleGridTriangleHeight(
        float[] grid, int vSide, float outerHalfM, float stepM, float lx, float lz)
        => SampleGridTriangleHeightAndSlope(grid, vSide, outerHalfM, stepM, lx, lz, out _, out _);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float SampleGridTriangleHeightAndSlope(
        float[] grid, int vSide, float outerHalfM, float stepM, float lx, float lz,
        out float dhdx, out float dhdz)
    {
        float gx = (lx + outerHalfM) / stepM;
        float gz = (lz + outerHalfM) / stepM;
        int ix = Math.Clamp((int)MathF.Floor(gx), 0, vSide - 2);
        int iz = Math.Clamp((int)MathF.Floor(gz), 0, vSide - 2);
        float fx = Math.Clamp(gx - ix, 0f, 1f);
        float fz = Math.Clamp(gz - iz, 0f, 1f);
        int i00 = iz * vSide + ix;
        int i10 = i00 + 1;
        int i01 = i00 + vSide;
        int i11 = i01 + 1;
        float h00 = grid[i00];
        float h10 = grid[i10];
        float h01 = grid[i01];
        float h11 = grid[i11];
        float invStep = 1.0f / stepM;
        if (ShouldFlipQuadDiagonalAD(h00, h10, h01, h11))
        {
            if (fz <= fx)
            {
                dhdx = (h10 - h00) * invStep;
                dhdz = (h11 - h10) * invStep;
                return h00 + fx * (h10 - h00) + fz * (h11 - h10);
            }
            dhdx = (h11 - h01) * invStep;
            dhdz = (h01 - h00) * invStep;
            return h00 + fx * (h11 - h01) + fz * (h01 - h00);
        }
        if (fx + fz <= 1.0f)
        {
            dhdx = (h10 - h00) * invStep;
            dhdz = (h01 - h00) * invStep;
            return h00 + fx * (h10 - h00) + fz * (h01 - h00);
        }
        dhdx = (h11 - h01) * invStep;
        dhdz = (h11 - h10) * invStep;
        return h11 + (1.0f - fx) * (h01 - h11) + (1.0f - fz) * (h10 - h11);
    }

    private static float SampleCellOrTerrainHeight(
        float[]? gridHeights, int lodStepM, TerrainField terrain, float lx, float lz, Meter xm, Meter zm)
    {
        if (gridHeights != null && lodStepM > 0)
        {
            int cells = CellSpanM / GridStepMeters(gridHeights);
            int vSide = cells + 1;
            if (gridHeights.Length == vSide * vSide && lx >= 0f && lx <= CellSpanF && lz >= 0f && lz <= CellSpanF)
                return SampleCellGridTriangleHeight(gridHeights, lx, lz);
        }
        return (float)terrain.ElevationAt(xm, zm).Meters().ToDisplayDouble();
    }

    private static float SampleShoreAwareGroundHeightMeters(
        float[] gridHeights, int lodStepM, TerrainField terrain, double minX, double minZ, double wx, double wz, ShoreLookup? lookup = null)
    {
        float lx = (float)(wx - minX);
        float lz = (float)(wz - minZ);
        if (lookup != null && lookup.TryHeight(lx, lz, out float registeredY))
            return registeredY;
        return SampleCellOrTerrainHeight(gridHeights, lodStepM, terrain, lx, lz, Meter.Create(wx), Meter.Create(wz));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector3 SlopeToNormal(float dhdx, float dhdz)
        => new Vector3(-dhdx, 1.0f, -dhdz).Normalized();

    private static void SampleCachedSlope(float[] heights, float lx, float lz, out float dhdx, out float dhdz)
    {
        const float fdStep = 0.85f;
        float x0 = MathF.Max(0f, lx - fdStep);
        float x1 = MathF.Min(CellSpanF, lx + fdStep);
        float z0 = MathF.Max(0f, lz - fdStep);
        float z1 = MathF.Min(CellSpanF, lz + fdStep);
        float hx1 = SampleCachedHeight(heights, x1, lz);
        float hx0 = SampleCachedHeight(heights, x0, lz);
        float hz1 = SampleCachedHeight(heights, lx, z1);
        float hz0 = SampleCachedHeight(heights, lx, z0);
        dhdx = (hx1 - hx0) / MathF.Max(0.1f, x1 - x0);
        dhdz = (hz1 - hz0) / MathF.Max(0.1f, z1 - z0);
    }

    private static Vector3 SampleCachedNormal(float[] heights, float lx, float lz)
    {
        SampleCachedSlope(heights, lx, lz, out float dhdx, out float dhdz);
        return SlopeToNormal(dhdx, dhdz);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float ToEffectiveAslM(TerrainField? terrain, float localYM)
        => (float)(terrain != null ? terrain.ValleyDatumAslMeters.Meters().ToDisplayDouble() : 2400.0) + localYM;

    private static float ComputeMinRockSlopeSinkM(
        float slope, float worldSpan, float scaleXZ, float nativeMaxHorizRadiusM, float upBlend, float extraOffsetM = 0f)
    {
        float footRadiusM = MathF.Max(worldSpan * 0.55f, scaleXZ * nativeMaxHorizRadiusM);
        return slope * (footRadiusM + extraOffsetM) * (1.0f - upBlend * 0.35f);
    }

    private static Basis BasisAlignedToNormal(Vector3 up, float yawRad, Vector3 scale)
    {
        Vector3 forward = new Vector3(MathF.Sin(yawRad), 0f, MathF.Cos(yawRad));
        Vector3 right = up.Cross(forward);
        if (right.LengthSquared() < 1e-6f)
            right = up.Cross(Vector3.Right);
        right = right.Normalized();
        forward = right.Cross(up).Normalized();
        return new Basis(right * scale.X, up * scale.Y, forward * scale.Z);
    }

    private static Vector3 ScaleAlongLongestAxis(Vector3 nativeSizeM, float scaleL, float scaleR)
    {
        if (nativeSizeM.X >= nativeSizeM.Y && nativeSizeM.X >= nativeSizeM.Z)
            return new Vector3(scaleL, scaleR, scaleR);
        if (nativeSizeM.Z >= nativeSizeM.Y)
            return new Vector3(scaleR, scaleR, scaleL);
        return new Vector3(scaleR, scaleL, scaleR);
    }

    private static Basis AlignLongestAxisToSlope(Vector3 nativeSizeM, Vector3 dir, Vector3 up, out float nativeLenM)
    {
        if (nativeSizeM.X >= nativeSizeM.Y && nativeSizeM.X >= nativeSizeM.Z)
        {
            nativeLenM = nativeSizeM.X;
            Vector3 zAxis = dir.Cross(up).Normalized();
            Vector3 orthoUp = zAxis.Cross(dir).Normalized();
            return new Basis(dir, orthoUp, zAxis);
        }
        if (nativeSizeM.Z >= nativeSizeM.Y)
        {
            nativeLenM = nativeSizeM.Z;
            Vector3 xAxis = up.Cross(dir).Normalized();
            Vector3 orthoUp = dir.Cross(xAxis).Normalized();
            return new Basis(xAxis, orthoUp, dir);
        }
        nativeLenM = nativeSizeM.Y;
        Vector3 logX = up.Cross(dir).Normalized();
        Vector3 logZ = logX.Cross(dir).Normalized();
        var basis = new Basis(logX, dir, logZ);
        return basis.Determinant() < 0f ? new Basis(-logX, dir, logZ) : basis;
    }

    private static float SegmentDistance2D(float px, float pz, float ax, float az, float bx, float bz)
    {
        float abx = bx - ax;
        float abz = bz - az;
        float lenSq = abx * abx + abz * abz;
        if (lenSq <= 1e-6f)
            return MathF.Sqrt((px - ax) * (px - ax) + (pz - az) * (pz - az));
        float t = Math.Clamp(((px - ax) * abx + (pz - az) * abz) / lenSq, 0f, 1f);
        float cx = ax + abx * t;
        float cz = az + abz * t;
        return MathF.Sqrt((px - cx) * (px - cx) + (pz - cz) * (pz - cz));
    }

    /// <summary>Position-keyed bilinear value noise in [0, 1] (seam-consistent across cells).</summary>
    private static float WorldValueNoise01(double wx, double wz, float cellM)
    {
        double gx = wx / cellM;
        double gz = wz / cellM;
        int ix = (int)Math.Floor(gx);
        int iz = (int)Math.Floor(gz);
        float fx = (float)(gx - ix);
        float fz = (float)(gz - iz);
        fx = fx * fx * (3.0f - 2.0f * fx);
        fz = fz * fz * (3.0f - 2.0f * fz);
        static float Corner(int cx, int cz)
        {
            uint h = (uint)(cx * 73856093) ^ (uint)(cz * 19349663);
            h ^= h >> 13;
            h *= 0x5bd1e995u;
            h ^= h >> 15;
            return (h & 0xFFFFu) / 65535.0f;
        }
        float a = Corner(ix, iz);
        float b = Corner(ix + 1, iz);
        float c = Corner(ix, iz + 1);
        float d = Corner(ix + 1, iz + 1);
        float top = a + (b - a) * fx;
        float bottom = c + (d - c) * fx;
        return top + (bottom - top) * fz;
    }
}
