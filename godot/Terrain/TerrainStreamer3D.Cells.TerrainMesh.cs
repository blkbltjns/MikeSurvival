using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using MikeSurvival.GpuCompute;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class TerrainStreamer3D
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSiteClearForWoodyOrAspen(
        TerrainField terrain, FeatureKind kind, Meter xMeters, Meter zMeters, PlantGuild? ecoGuild = null)
    {
        if (kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree or FeatureKind.BrushPatch
            && !WorldCellStore.IsSiteClearOfWaterForWoody(
                terrain, xMeters, zMeters,
                isRiparianShrub: kind == FeatureKind.BrushPatch && ecoGuild == PlantGuild.RiparianShrub))
        {
            return false;
        }
        if (kind == FeatureKind.DeciduousTree
            && !WorldCellStore.IsAspenSiteClearOfRockslide(terrain, xMeters, zMeters))
        {
            return false;
        }
        return true;
    }

    private static void CollectBorderFeatures(
        TerrainField terrain,
        WorldCellStore cells,
        CellCoord coord,
        int targetLod,
        out BorderTreeSample[] borderTrees,
        out BorderObstacleSample[] borderObstacles)
    {
        bool includeObstacles = targetLod <= 2;

        (Meter ox, Meter oz) = coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();
        double cellSize = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        double maxX = minX + cellSize;
        double maxZ = minZ + cellSize;
        const double treeMarginM = 16.0;
        const double obstacleMarginM = 16.0;
        var treeList = new List<BorderTreeSample>();
        var obsList = new List<BorderObstacleSample>();
        StageBCoverageManager stageB = terrain.StageBCoverage;

        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dz == 0)
                    continue;
                var neighborCoord = new CellCoord(coord.CellX + dx, coord.CellZ + dz);
                CellState? neighborState;
                if (IsStageBNeighborhoodReady(stageB, neighborCoord.CellX, neighborCoord.CellZ))
                {
                    // Deterministic neighbor materialization ensures border trees and obstacles never
                    // depend on which direction the camera approached from.
                    neighborState = cells.GetOrCreateProcedural(terrain, neighborCoord);
                    cells.SyncEcoFeaturesIfStale(terrain, neighborState);
                }
                else if (!cells.TryGet(neighborCoord, out neighborState) || neighborState == null)
                {
                    continue;
                }

                foreach (WorldFeature f in neighborState.Features)
                {
                    double wx = f.XMeters.Meters().ToDisplayDouble();
                    double wz = f.ZMeters.Meters().ToDisplayDouble();

                    if (f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree)
                    {
                        double dxBox = wx < minX ? minX - wx : (wx > maxX ? wx - maxX : 0.0);
                        double dzBox = wz < minZ ? minZ - wz : (wz > maxZ ? wz - maxZ : 0.0);
                        if (dxBox * dxBox + dzBox * dzBox > treeMarginM * treeMarginM)
                            continue;
                        if (!IsSiteClearForWoodyOrAspen(terrain, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                            continue;

                        treeList.Add(new BorderTreeSample
                        {
                            LocalX = (float)(wx - minX),
                            LocalZ = (float)(wz - minZ),
                            HeightM = (float)f.HeightMeters.Meters().ToDisplayDouble(),
                            ScaleFrac = (float)f.ScaleFrac.ToDisplayDouble(),
                            RadiusMeters = (float)f.RadiusMeters.Meters().ToDisplayDouble(),
                            IsConifer = f.Kind == FeatureKind.ConiferTree,
                            IsSnag = f.IsSnag,
                            Deadness = (float)f.DeadnessFrac.ToDisplayDouble(),
                        });
                    }
                    else if (includeObstacles && f.Kind is FeatureKind.Boulder or FeatureKind.RockOverhang or FeatureKind.DeadfallLog or FeatureKind.BrushPatch)
                    {
                        double testX = wx;
                        double testZ = wz;
                        double extraReach = 0.0;
                        float yawRad = (float)f.YawRadians.Radians().ToDisplayDouble();
                        if (f.Kind == FeatureKind.DeadfallLog)
                        {
                            double logLen = f.LengthMeters.Meters().ToDisplayDouble() > 0.5
                                ? Math.Clamp(f.LengthMeters.Meters().ToDisplayDouble(), 2.5, 22.0)
                                : Math.Clamp(3.6 * f.ScaleFrac.ToDisplayDouble(), 3.0, 9.0);
                            double halfLen = 0.5 * logLen;
                            testX = wx + halfLen * Math.Cos(yawRad);
                            testZ = wz + halfLen * Math.Sin(yawRad);
                            extraReach = halfLen;
                        }

                        double dxBox = testX < minX ? minX - testX : (testX > maxX ? testX - maxX : 0.0);
                        double dzBox = testZ < minZ ? minZ - testZ : (testZ > maxZ ? testZ - maxZ : 0.0);
                        double limit = obstacleMarginM + extraReach;
                        if (dxBox * dxBox + dzBox * dzBox > limit * limit)
                            continue;
                        if (f.Kind == FeatureKind.Boulder && f.HeightMeters.Meters().ToDisplayDouble() < 0.20)
                            continue;
                        if (!IsSiteClearForWoodyOrAspen(terrain, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                            continue;

                        obsList.Add(new BorderObstacleSample
                        {
                            Feature = f,
                            LocalX = (float)(wx - minX),
                            LocalZ = (float)(wz - minZ),
                            YawRadians = yawRad,
                        });
                    }
                }
            }
        }

        borderTrees = treeList.Count == 0 ? Array.Empty<BorderTreeSample>() : treeList.ToArray();
        borderObstacles = obsList.Count == 0 ? Array.Empty<BorderObstacleSample>() : obsList.ToArray();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetCellBedRevision(TerrainField terrain, CellCoord coord, double cellSize)
    {
        (Meter ox, Meter oz) = coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();
        return terrain.DynamicWater.GetMaxBedRevisionInBounds(
            ox, Meter.Create(minX + cellSize),
            oz, Meter.Create(minZ + cellSize));
    }

    private PreparedCell PrepareCellTerrainOnlyData(
        TerrainField terrain, CellCoord coord, int lodStepM, CellBoundaryMask boundaryMask,
        int featureVersion, int cellFeatureRevision, int bedRevision,
        WorldFeature[] featuresSnapshot, BorderTreeSample[] borderTrees, BorderObstacleSample[] borderObstacles,
        bool useCoarseStartupFallback = false, bool includeWaterMesh = false)
    {
        double size = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        (Meter ox, Meter oz) = coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();

        var prepared = new PreparedCell
        {
            Coord = coord,
            LodStepM = lodStepM,
            BoundaryMask = boundaryMask,
            FeatureVersion = featureVersion,
            CellFeatureRevision = cellFeatureRevision,
            BedRevision = bedRevision,
            WaterStageRevision = terrain.Unified2mHydrologyRevision,
            RebuildKind = CellRebuildKind.TerrainOnly,
            HasDetailedTerrainData = !useCoarseStartupFallback,
        };
        PrepareTerrainCellArrays(
            terrain, minX, minZ, (int)size, lodStepM, boundaryMask,
            (!useCoarseStartupFallback && lodStepM <= 2) ? featuresSnapshot : null,
            borderTrees, borderObstacles, prepared,
            useCoarseStartupFallback, includeWaterMesh: includeWaterMesh);
        return prepared;
    }

    private PreparedCell PrepareCellData(
        TerrainField terrain, CellCoord coord, int lodStepM, CellBoundaryMask boundaryMask,
        int featureVersion, int cellFeatureRevision,
        WorldFeature[] featuresSnapshot, BorderTreeSample[] borderTrees, BorderObstacleSample[] borderObstacles,
        bool useCoarseStartupFallback = false)
    {
        double size = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        (Meter ox, Meter oz) = coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();

        var prepared = new PreparedCell
        {
            Coord = coord,
            LodStepM = lodStepM,
            BoundaryMask = boundaryMask,
            FeatureVersion = featureVersion,
            CellFeatureRevision = cellFeatureRevision,
            BedRevision = terrain.DynamicWater.GetMaxBedRevisionInBounds(
                ox, Meter.Create(minX + size), oz, Meter.Create(minZ + size)),
            FeatureWaterSource = terrain.Unified2mHydrology,
            WaterStageRevision = terrain.Unified2mHydrologyRevision,
            HasDetailedTerrainData = !useCoarseStartupFallback,
        };

        PrepareTerrainCellArrays(
            terrain, minX, minZ, (int)size, lodStepM, boundaryMask,
            (!useCoarseStartupFallback && lodStepM <= 2) ? featuresSnapshot : null,
            borderTrees, borderObstacles, prepared,
            useCoarseStartupFallback, includeWaterMesh: true);

        if (useCoarseStartupFallback)
            return prepared;

        PrepareCellFeatures(terrain, coord, lodStepM, featuresSnapshot, borderTrees, prepared, minX, minZ);
        return prepared;
    }

    // Exact 1D squared Euclidean distance transform (Felzenszwalb & Huttenlocher 2012) in double precision.
    private static void Edt1D(double[] f, int offset, int stride, int n, double[] d, int[] v, double[] z)
    {
        int k = 0;
        v[0] = 0;
        z[0] = double.NegativeInfinity;
        z[1] = double.PositiveInfinity;
        for (int q = 1; q < n; q++)
        {
            double fq = f[offset + q * stride];
            double s;
            while (true)
            {
                int r = v[k];
                double fr = f[offset + r * stride];
                s = ((fq + (double)q * q) - (fr + (double)r * r)) / (2.0 * (q - r));
                if (s > z[k])
                    break;
                k--;
            }
            k++;
            v[k] = q;
            z[k] = s;
            z[k + 1] = double.PositiveInfinity;
        }
        k = 0;
        for (int q = 0; q < n; q++)
        {
            while (z[k + 1] < q)
                k++;
            int r = v[k];
            double dx = q - r;
            d[q] = dx * dx + f[offset + r * stride];
        }
    }

    private static void Edt2D(double[] grid, int width, int height)
    {
        int maxDim = Math.Max(width, height);
        var d = new double[maxDim];
        var v = new int[maxDim];
        var z = new double[maxDim + 1];

        for (int row = 0; row < height; row++)
        {
            int rowOff = row * width;
            Edt1D(grid, rowOff, 1, width, d, v, z);
            for (int col = 0; col < width; col++)
                grid[rowOff + col] = d[col];
        }

        for (int col = 0; col < width; col++)
        {
            Edt1D(grid, col, width, height, d, v, z);
            for (int row = 0; row < height; row++)
                grid[row * width + col] = d[row];
        }
    }

    private static float ComputeLod2Fade(float vx, float vz, int cellSizeM, int meshStepM, CellBoundaryMask boundaryMask)
    {
        if (meshStepM != 2)
            return 1.0f;
        byte edges = boundaryMask.CoarserNeighborEdges;
        byte corners = boundaryMask.Lod2OuterCorners;
        if ((edges | corners) == 0)
            return 1.0f;

        float minDist = float.PositiveInfinity;
        if ((edges & EdgeWestBit) != 0) minDist = MathF.Min(minDist, vx);
        if ((edges & EdgeEastBit) != 0) minDist = MathF.Min(minDist, cellSizeM - vx);
        if ((edges & EdgeNorthBit) != 0) minDist = MathF.Min(minDist, vz);
        if ((edges & EdgeSouthBit) != 0) minDist = MathF.Min(minDist, cellSizeM - vz);
        if ((corners & (1 << 0)) != 0) minDist = MathF.Min(minDist, MathF.Sqrt(vx * vx + vz * vz));
        if ((corners & (1 << 1)) != 0) minDist = MathF.Min(minDist, MathF.Sqrt((cellSizeM - vx) * (cellSizeM - vx) + vz * vz));
        if ((corners & (1 << 2)) != 0) minDist = MathF.Min(minDist, MathF.Sqrt(vx * vx + (cellSizeM - vz) * (cellSizeM - vz)));
        if ((corners & (1 << 3)) != 0) minDist = MathF.Min(minDist, MathF.Sqrt((cellSizeM - vx) * (cellSizeM - vx) + (cellSizeM - vz) * (cellSizeM - vz)));
        return GodotMath.SmoothStep01(0.0f, 12.0f, minDist);
    }

    private static void WriteWaterDistanceAndGradient(
        float[] distGrid,
        int distSide,
        int cIdx,
        int vertIdx,
        float maxWaterDistM,
        float invTwoGridStep,
        float[] custom1,
        float[] custom2)
    {
        float distToWaterM = MathF.Min(maxWaterDistM, distGrid[cIdx]);
        custom1[vertIdx * 4 + 0] = distToWaterM;
        if (distToWaterM >= maxWaterDistM)
            return;

        float gxDist = (distGrid[cIdx + 1] - distGrid[cIdx - 1]) * invTwoGridStep;
        float gzDist = (distGrid[cIdx + distSide] - distGrid[cIdx - distSide]) * invTwoGridStep;
        float lenSq = gxDist * gxDist + gzDist * gzDist;
        if (lenSq > 1.0f)
        {
            float invLen = 1.0f / MathF.Sqrt(lenSq);
            gxDist *= invLen;
            gzDist *= invLen;
        }
        float gradFade = 1.0f - GodotMath.SmoothStep01(5.5f, 6.0f, distToWaterM);
        custom2[vertIdx * 4 + 0] = gxDist * gradFade;
        custom2[vertIdx * 4 + 1] = gzDist * gradFade;
    }

    private static void ApplyContactAoDisc(
        float[] contactAo, int cells, int vSide, int meshStepM,
        float centerX, float centerZ, float radiusM, float minAo)
    {
        int x0 = Math.Max(0, (int)MathF.Floor((centerX - radiusM) / meshStepM));
        int x1 = Math.Min(cells, (int)MathF.Ceiling((centerX + radiusM) / meshStepM));
        int z0 = Math.Max(0, (int)MathF.Floor((centerZ - radiusM) / meshStepM));
        int z1 = Math.Min(cells, (int)MathF.Ceiling((centerZ + radiusM) / meshStepM));
        for (int iz = z0; iz <= z1; iz++)
        {
            float dz = iz * meshStepM - centerZ;
            int row = iz * vSide;
            for (int ix = x0; ix <= x1; ix++)
            {
                float dx = ix * meshStepM - centerX;
                float dist = MathF.Sqrt(dx * dx + dz * dz);
                if (dist >= radiusM) continue;
                float ao = 1.0f - (1.0f - minAo) * GodotMath.SmoothFalloff(dist, radiusM);
                contactAo[row + ix] = MathF.Min(contactAo[row + ix], ao);
            }
        }
    }

    private static void ApplyContactAoLog(
        float[] contactAo, int cells, int vSide, int meshStepM,
        float buttX, float buttZ, float yawRad, float logLen)
    {
        float halfLen = logLen * 0.5f;
        float ldx = MathF.Cos(yawRad) * halfLen;
        float ldz = MathF.Sin(yawRad) * halfLen;
        float midX = buttX + ldx;
        float midZ = buttZ + ldz;
        float ax = midX - ldx, az = midZ - ldz;
        float bx = midX + ldx, bz = midZ + ldz;
        float reach = halfLen + 1.2f;
        int x0 = Math.Max(0, (int)MathF.Floor((midX - reach) / meshStepM));
        int x1 = Math.Min(cells, (int)MathF.Ceiling((midX + reach) / meshStepM));
        int z0 = Math.Max(0, (int)MathF.Floor((midZ - reach) / meshStepM));
        int z1 = Math.Min(cells, (int)MathF.Ceiling((midZ + reach) / meshStepM));
        for (int iz = z0; iz <= z1; iz++)
        {
            float vz = iz * meshStepM;
            int row = iz * vSide;
            for (int ix = x0; ix <= x1; ix++)
            {
                float vx = ix * meshStepM;
                float dist = SegmentDistance2D(vx, vz, ax, az, bx, bz);
                if (dist >= 1.2f) continue;
                float ao = 1.0f - (1.0f - 0.46f) * GodotMath.SmoothFalloff(dist, 1.2f);
                contactAo[row + ix] = MathF.Min(contactAo[row + ix], ao);
            }
        }
    }

    private static void StitchEdgeSegment(
        int i0, int iEnd, int stride, int spanSteps,
        Vector3[] verts, float[] gridHeights, Vector3[] normals, float[] tangents,
        Color[] colors, Vector2[] uvs, Vector2[] uvs2,
        float[] custom0, float[] custom1, float[] custom2, float[] custom3)
    {
        float invSpan = 1.0f / spanSteps;
        Vector3 n0 = normals[i0], n1 = normals[iEnd];
        Color c0 = colors[i0], c1 = colors[iEnd];
        Vector2 uv0 = uvs[i0], uv1 = uvs[iEnd];
        Vector2 uv20 = uvs2[i0], uv21 = uvs2[iEnd];
        int a0 = i0 * 4, a1 = iEnd * 4;
        Vector3 t0 = new Vector3(tangents[a0], tangents[a0 + 1], tangents[a0 + 2]);
        Vector3 t1 = new Vector3(tangents[a1], tangents[a1 + 1], tangents[a1 + 2]);

        for (int k = 1; k < spanSteps; k++)
        {
            float frac = k * invSpan;
            int idx = i0 + k * stride;
            verts[idx].Y = gridHeights[idx] = Mathf.Lerp(verts[i0].Y, verts[iEnd].Y, frac);
            Vector3 blendedN = n0.Lerp(n1, frac);
            normals[idx] = blendedN.LengthSquared() > 1e-8f ? blendedN.Normalized() : Vector3.Up;
            Vector3 blendedT = t0.Lerp(t1, frac);
            blendedT = blendedT.LengthSquared() > 1e-8f ? blendedT.Normalized() : Vector3.Right;
            int a = idx * 4;
            tangents[a + 0] = blendedT.X;
            tangents[a + 1] = blendedT.Y;
            tangents[a + 2] = blendedT.Z;
            tangents[a + 3] = tangents[a0 + 3];
            colors[idx] = c0.Lerp(c1, frac);
            uvs[idx] = uv0.Lerp(uv1, frac);
            uvs2[idx] = uv20.Lerp(uv21, frac);
            for (int ch = 0; ch < 4; ch++)
            {
                custom0[a + ch] = Mathf.Lerp(custom0[a0 + ch], custom0[a1 + ch], frac);
                custom1[a + ch] = Mathf.Lerp(custom1[a0 + ch], custom1[a1 + ch], frac);
                custom2[a + ch] = Mathf.Lerp(custom2[a0 + ch], custom2[a1 + ch], frac);
                custom3[a + ch] = Mathf.Lerp(custom3[a0 + ch], custom3[a1 + ch], frac);
            }
        }
    }

    private static void StitchBoundaryEdges(
        int cells, int vSide, int meshStepM, CellBoundaryMask boundaryMask,
        Vector3[] verts, float[] gridHeights, Vector3[] normals, float[] tangents,
        Color[] colors, Vector2[] uvs, Vector2[] uvs2,
        float[] custom0, float[] custom1, float[] custom2, float[] custom3)
    {
        byte coarserEdges = boundaryMask.CoarserNeighborEdges;
        if (coarserEdges == 0)
            return;

        int spanSteps = meshStepM == 1 ? 2 : (meshStepM == 2 ? 3 : 0);
        if (spanSteps == 0 || (cells % spanSteps) != 0)
            return;

        if ((coarserEdges & EdgeWestBit) != 0)
        {
            for (int iz = 0; iz < cells; iz += spanSteps)
                StitchEdgeSegment(iz * vSide, (iz + spanSteps) * vSide, vSide, spanSteps,
                    verts, gridHeights, normals, tangents, colors, uvs, uvs2, custom0, custom1, custom2, custom3);
        }
        if ((coarserEdges & EdgeEastBit) != 0)
        {
            for (int iz = 0; iz < cells; iz += spanSteps)
                StitchEdgeSegment(iz * vSide + cells, (iz + spanSteps) * vSide + cells, vSide, spanSteps,
                    verts, gridHeights, normals, tangents, colors, uvs, uvs2, custom0, custom1, custom2, custom3);
        }
        if ((coarserEdges & EdgeNorthBit) != 0)
        {
            for (int ix = 0; ix < cells; ix += spanSteps)
                StitchEdgeSegment(ix, ix + spanSteps, 1, spanSteps,
                    verts, gridHeights, normals, tangents, colors, uvs, uvs2, custom0, custom1, custom2, custom3);
        }
        if ((coarserEdges & EdgeSouthBit) != 0)
        {
            int row = cells * vSide;
            for (int ix = 0; ix < cells; ix += spanSteps)
                StitchEdgeSegment(row + ix, row + ix + spanSteps, 1, spanSteps,
                    verts, gridHeights, normals, tangents, colors, uvs, uvs2, custom0, custom1, custom2, custom3);
        }
    }

    private static void PrepareTerrainCellArrays(
        TerrainField field, double minX, double minZ, int cellSizeM, int lodStepM, CellBoundaryMask boundaryMask,
        WorldFeature[]? featuresSnapshot, BorderTreeSample[] borderTrees, BorderObstacleSample[] borderObstacles,
        PreparedCell output, bool useCoarseStartupFallback = false, bool includeWaterMesh = true)
    {
        int meshStepM = StreamTerrainStep(field, output.Coord, lodStepM, !useCoarseStartupFallback);
        output.ShoreSupport = ReadShoreSupport(
            field, output.Coord, output.LodStepM, meshStepM, !useCoarseStartupFallback, out RegisteredGround? registeredGround);
        ShoreMesh? shore = output.ShoreSupport.IsEmpty || registeredGround == null
            ? null
            : new ShoreMesh(output.ShoreSupport, boundaryMask, registeredGround);

        int cells = Math.Max(1, cellSizeM / meshStepM);
        int vSide = cells + 1;
        int gridVerts = vSide * vSide;
        // Edge skirt vertices (4 sides x vSide) prevent T-junction sky seams between 1 m / 2 m / 6 m LOD cells.
        int skirtVerts = vSide * 4;
        int totalVerts = gridVerts + skirtVerts;

        var verts = new Vector3[totalVerts];
        var normals = new Vector3[totalVerts];
        var tangents = new float[totalVerts * 4];
        var colors = new Color[totalVerts];
        var custom0 = new float[totalVerts * 4];
        var custom1 = new float[totalVerts * 4];
        var custom2 = new float[totalVerts * 4];
        var custom3 = new float[totalVerts * 4];

        // Same standing LAI as PopulateNearCellGroundCover. Average only valid present neighbors
        // at shared corners so missing far neighbors never zero out an edge cover value.
        Span<float> cover = stackalloc float[9];
        cover.Fill(-1f);
        if (!useCoarseStartupFallback)
        {
            EcohydrologyField ecology = field.Ecohydrology;
            for (int dz = 0; dz < 3; dz++)
            {
                for (int dx = 0; dx < 3; dx++)
                {
                    if (!ecology.TryGetCellSummary(output.Coord.CellX + dx - 1, output.Coord.CellZ + dz - 1, out EcoCompactedCellSummary eco))
                        continue;
                    float standingLai = MathF.Max(
                        (float)eco.GrassLai.Index().ToDisplayDouble(),
                        (float)(eco.GrassLiveBiomassKgPerM2 + eco.GrassCuredBiomassKgPerM2).KgPerM2().ToDisplayDouble() * 14.5f);
                    cover[dz * 3 + dx] = 1f - MathF.Exp(-0.5f * standingLai);
                }
            }
        }
        static float Corner(ReadOnlySpan<float> c, int i)
        {
            float sum = 0f;
            int valid = 0;
            if (c[i] >= 0f) { sum += c[i]; valid++; }
            if (c[i + 1] >= 0f) { sum += c[i + 1]; valid++; }
            if (c[i + 3] >= 0f) { sum += c[i + 3]; valid++; }
            if (c[i + 4] >= 0f) { sum += c[i + 4]; valid++; }
            return valid > 0 ? sum / valid : 0f;
        }
        float c00 = Corner(cover, 0), c10 = Corner(cover, 1);
        float c01 = Corner(cover, 3), c11 = Corner(cover, 4);
        float centerCover = MathF.Max(cover[4], 0f);

        var uvs = new Vector2[totalVerts];
        var uvs2 = new Vector2[totalVerts];
        var contactAo = new float[gridVerts];
        Array.Fill(contactAo, 1.0f);

        // 1-ring padded snow-multiplier grid (pSide = vSide + 2) for world-continuous central-difference CUSTOM2.zw normals.
        int pSide = vSide + 2;
        int pGridVerts = pSide * pSide;
        var paddedCanopyShade = new float[pGridVerts];
        float[]? paddedConiferDeficit = meshStepM <= 2 ? new float[pGridVerts] : null;
        float[]? paddedConiferDripBerm = meshStepM <= 2 ? new float[pGridVerts] : null;
        float[]? trunkMeltProx = meshStepM <= 2 ? new float[gridVerts] : null;
        float[]? paddedObsScourMult = meshStepM <= 2 ? new float[pGridVerts] : null;
        float[]? paddedObsLeeMax = meshStepM <= 2 ? new float[pGridVerts] : null;
        float[]? paddedObsLeeSum = meshStepM <= 2 ? new float[pGridVerts] : null;
        if (paddedObsScourMult != null)
            Array.Fill(paddedObsScourMult, 1.0f);

        var gridHeights = new float[gridVerts];
        var waterSamples = new WaterSample[gridVerts];
        var gridSurfaces = new byte[gridVerts];

        // Single-pass padded elevation + water grid so heights, normals, surface blends, and EDT reuse one lookup per point.
        int surfPad = meshStepM == 1 ? 3 : (meshStepM == 2 ? 1 : 0);
        int hwPad = meshStepM == 1 ? (surfPad + 2) : (meshStepM == 2 ? (surfPad + 1) : 1);
        int hSide = vSide + hwPad * 2;
        var paddedHeights = new float[hSide * hSide];
        var paddedWaters = new WaterSample[hSide * hSide];
        for (int hz = 0; hz < hSide; hz++)
        {
            Meter zmH = Meter.Create(minZ + (hz - hwPad) * meshStepM);
            int hRow = hz * hSide;
            for (int hx = 0; hx < hSide; hx++)
            {
                Meter xmH = Meter.Create(minX + (hx - hwPad) * meshStepM);
                Meter elevM;
                WaterSample wsH;
                if (useCoarseStartupFallback)
                    field.SampleAvailableBedAndWatershedWater(xmH, zmH, out elevM, out wsH);
                else
                    field.SampleElevationAndWatershedWater(xmH, zmH, out elevM, out wsH);
                paddedHeights[hRow + hx] = (float)elevM.Meters().ToDisplayDouble();
                paddedWaters[hRow + hx] = wsH;
            }
        }
        float invTwoStepM = 1.0f / (2.0f * meshStepM);

        // Pre-classify padded surface grid directly from paddedHeights & paddedWaters.
        int surfSide = vSide + surfPad * 2;
        byte[]? paddedSurfs = surfPad > 0 ? new byte[surfSide * surfSide] : null;
        if (surfPad > 0 && paddedSurfs != null)
        {
            int padDelta = hwPad - surfPad;
            for (int sz = 0; sz < surfSide; sz++)
            {
                int hz = sz + padDelta;
                Meter zmS = Meter.Create(minZ + (sz - surfPad) * meshStepM);
                int sRow = sz * surfSide;
                int hRow = hz * hSide;
                int hRowM1 = (hz - 1) * hSide;
                int hRowP1 = (hz + 1) * hSide;
                int hRowM2 = meshStepM == 1 ? (hz - 2) * hSide : hRowM1;
                int hRowP2 = meshStepM == 1 ? (hz + 2) * hSide : hRowP1;

                for (int sx = 0; sx < surfSide; sx++)
                {
                    int hx = sx + padDelta;
                    Meter xmS = Meter.Create(minX + (sx - surfPad) * meshStepM);
                    int hIdx = hRow + hx;
                    float hC = paddedHeights[hIdx];
                    float dhdx1 = (paddedHeights[hRow + (hx + 1)] - paddedHeights[hRow + (hx - 1)]) * invTwoStepM;
                    float dhdz1 = (paddedHeights[hRowP1 + hx] - paddedHeights[hRowM1 + hx]) * invTwoStepM;
                    float coarseDhDx;
                    float coarseDhDz;
                    float fineSlopePct;
                    float oneMeterSlopePct = MathF.Sqrt(dhdx1 * dhdx1 + dhdz1 * dhdz1) * 100.0f;
                    if (meshStepM == 1)
                    {
                        float dhdx2 = (paddedHeights[hRow + (hx + 2)] - paddedHeights[hRow + (hx - 2)]) * 0.25f;
                        float dhdz2 = (paddedHeights[hRowP2 + hx] - paddedHeights[hRowM2 + hx]) * 0.25f;
                        coarseDhDx = 0.5f * (dhdx1 + dhdx2);
                        coarseDhDz = 0.5f * (dhdz1 + dhdz2);
                        float maxStepDx = MathF.Max(MathF.Abs(paddedHeights[hRow + (hx + 1)] - hC), MathF.Abs(hC - paddedHeights[hRow + (hx - 1)]));
                        float maxStepDz = MathF.Max(MathF.Abs(paddedHeights[hRowP1 + hx] - hC), MathF.Abs(hC - paddedHeights[hRowM1 + hx]));
                        float localMag = MathF.Sqrt(maxStepDx * maxStepDx + maxStepDz * maxStepDz) * 100.0f;
                        fineSlopePct = 0.5f * (oneMeterSlopePct + localMag);
                    }
                    else
                    {
                        coarseDhDx = dhdx1;
                        coarseDhDz = dhdz1;
                        fineSlopePct = oneMeterSlopePct;
                    }

                    paddedSurfs[sRow + sx] = EncodeSurface(field.ClassifySurfaceAtHeightAndSlopes(
                        xmS, zmS, Meter.Create(hC), in paddedWaters[hIdx],
                        Fraction.Of(coarseDhDx), Fraction.Of(coarseDhDz),
                        Fraction.Of(fineSlopePct), Fraction.Of(oneMeterSlopePct)));
                }
            }
        }

        bool anyVertexWater = false;
        for (int iz = 0; iz < vSide; iz++)
        {
            double lz = iz * meshStepM;
            double wz = minZ + lz;
            Meter zm = Meter.Create(wz);
            int hRow = (iz + hwPad) * hSide;
            int hRowUp = (iz + hwPad + 1) * hSide;
            int hRowDn = (iz + hwPad - 1) * hSide;
            for (int ix = 0; ix < vSide; ix++)
            {
                double lx = ix * meshStepM;
                double wx = minX + lx;
                Meter xm = Meter.Create(wx);
                int hx = ix + hwPad;
                float y = paddedHeights[hRow + hx];
                float gx = (paddedHeights[hRow + hx + 1] - paddedHeights[hRow + hx - 1]) * invTwoStepM;
                float gz = (paddedHeights[hRowUp + hx] - paddedHeights[hRowDn + hx]) * invTwoStepM;

                int idx = iz * vSide + ix;
                WaterSample ws = paddedWaters[hRow + hx];
                Color w0;
                Color w1;
                if (surfPad > 0 && paddedSurfs != null)
                {
                    int psx = ix + surfPad;
                    int psz = iz + surfPad;
                    byte cSurf = paddedSurfs[psz * surfSide + psx];
                    gridSurfaces[idx] = cSurf;
                    SurfaceWeightsFromByte(cSurf, out Color c0, out Color c1);
                    if (meshStepM == 1)
                    {
                        SurfaceWeightsFromByte(paddedSurfs[psz * surfSide + (psx + 1)], out Color e10, out Color e11);
                        SurfaceWeightsFromByte(paddedSurfs[psz * surfSide + (psx - 1)], out Color w10, out Color w11);
                        SurfaceWeightsFromByte(paddedSurfs[(psz + 1) * surfSide + psx], out Color s10, out Color s11);
                        SurfaceWeightsFromByte(paddedSurfs[(psz - 1) * surfSide + psx], out Color n10, out Color n11);
                        SurfaceWeightsFromByte(paddedSurfs[psz * surfSide + (psx + 2)], out Color e20, out Color e21);
                        SurfaceWeightsFromByte(paddedSurfs[psz * surfSide + (psx - 2)], out Color w20, out Color w21);
                        SurfaceWeightsFromByte(paddedSurfs[(psz + 2) * surfSide + psx], out Color s20, out Color s21);
                        SurfaceWeightsFromByte(paddedSurfs[(psz - 2) * surfSide + psx], out Color n20, out Color n21);
                        w0 = (c0 * 2.0f + (e10 + w10 + s10 + n10) * 0.5f + (e20 + w20 + s20 + n20) * 0.5f) / 6.0f;
                        w1 = (c1 * 2.0f + (e11 + w11 + s11 + n11) * 0.5f + (e21 + w21 + s21 + n21) * 0.5f) / 6.0f;
                    }
                    else
                    {
                        SurfaceWeightsFromByte(paddedSurfs[psz * surfSide + (psx + 1)], out Color e0, out Color e1);
                        SurfaceWeightsFromByte(paddedSurfs[psz * surfSide + (psx - 1)], out Color west0, out Color west1);
                        SurfaceWeightsFromByte(paddedSurfs[(psz + 1) * surfSide + psx], out Color s0, out Color s1);
                        SurfaceWeightsFromByte(paddedSurfs[(psz - 1) * surfSide + psx], out Color n0, out Color n1);
                        w0 = (c0 * 2.0f + e0 + west0 + s0 + n0) / 6.0f;
                        w1 = (c1 * 2.0f + e1 + west1 + s1 + n1) / 6.0f;
                    }
                }
                else
                {
                    float coarseSlopePct = MathF.Sqrt(gx * gx + gz * gz) * 100.0f;
                    byte cSurf = EncodeSurface(field.ClassifySurfaceAtHeightAndSlopes(
                        xm, zm, Meter.Create(y), in ws,
                        Fraction.Of(gx), Fraction.Of(gz),
                        Fraction.Of(coarseSlopePct), Fraction.Of(coarseSlopePct)));
                    gridSurfaces[idx] = cSurf;
                    SurfaceWeightsFromByte(cSurf, out Color c0, out Color c1);
                    double tapM = meshStepM * 0.85;
                    SurfaceWeights(field.SampleMacroSurfaceAt(Meter.Create(wx + tapM), zm), out Color e0, out Color e1);
                    SurfaceWeights(field.SampleMacroSurfaceAt(Meter.Create(wx - tapM), zm), out Color west0, out Color west1);
                    SurfaceWeights(field.SampleMacroSurfaceAt(xm, Meter.Create(wz + tapM)), out Color s0, out Color s1);
                    SurfaceWeights(field.SampleMacroSurfaceAt(xm, Meter.Create(wz - tapM)), out Color n0, out Color n1);
                    w0 = (c0 * 2.0f + e0 + west0 + s0 + n0) / 6.0f;
                    w1 = (c1 * 2.0f + e1 + west1 + s1 + n1) / 6.0f;
                }

                waterSamples[idx] = ws;
                if (meshStepM == 1 && (ws.IsSubmerged
                    || ws.WaterDepthMeters > OpenWaterDepthThresholdMeters
                    || ws.WetnessFrac > OpenWaterWetnessThreshold))
                {
                    anyVertexWater = true;
                }

                gridHeights[idx] = y;
                verts[idx] = new Vector3((float)lx, y, (float)lz);
                normals[idx] = new Vector3(-gx, 1.0f, -gz).Normalized();

                Vector3 tan = new Vector3(1.0f, gx, 0.0f).Normalized();
                int idx4 = idx * 4;
                tangents[idx4 + 0] = tan.X;
                tangents[idx4 + 1] = tan.Y;
                tangents[idx4 + 2] = tan.Z;
                tangents[idx4 + 3] = -1.0f;

                uvs[idx] = new Vector2((float)(wx / 8.0), (float)(wz / 8.0));

                colors[idx] = w0;
                float u = (float)lx / cellSizeM, v = (float)lz / cellSizeM;
                float edgeCover = ((1f - u) * c00 + u * c10) * (1f - v) + ((1f - u) * c01 + u * c11) * v;
                custom3[idx4 + 1] = Mathf.Lerp(edgeCover, centerCover, 16f * u * (1f - u) * v * (1f - v));
                custom0[idx4 + 0] = w1.R;
                custom0[idx4 + 1] = w1.G;
                custom0[idx4 + 2] = w1.B;
                custom0[idx4 + 3] = w1.A;
                custom1[idx4 + 0] = (meshStepM >= 6 && IsOpenLiquidWater(ws)) ? 0.0f : 6.0f;
            }
        }

        // Compute Euclidean distance to open water for snow repose (depth > 0.005 m).
        const float maxWaterDistM = 6.0f;
        const int edtPadM = ShorePadM;
        const float subStepM = 0.5f;
        int side05 = (cellSizeM + edtPadM * 2) * 2 + 1;
        int edtPadSub = edtPadM * 2;
        bool anyEdtWater = false;

        if (!useCoarseStartupFallback && meshStepM >= 6 && (meshStepM % 2) == 0)
        {
            bool anyNearWater6 = false;
            for (int k = 0; k < paddedWaters.Length; k++)
            {
                ref readonly WaterSample pw = ref paddedWaters[k];
                if (IsOpenLiquidWater(pw) || pw.WetnessFrac > OpenWaterWetnessThreshold)
                {
                    anyNearWater6 = true;
                    break;
                }
            }
            bool triggeredByGpuFallback = false;
            if (!anyNearWater6 && field.Unified2mHydrology is GpuWatershedCompute gpu)
            {
                triggeredByGpuFallback = gpu.HasPublishedSurfaceWater(
                    Meter.Create(minX - maxWaterDistM), Meter.Create(minZ - maxWaterDistM),
                    Meter.Create(cellSizeM + 2 * maxWaterDistM));
                anyNearWater6 = triggeredByGpuFallback;
            }

            if (anyNearWater6)
            {
                const int edtPad2M = 6;
                const float subStep2M = 2.0f;
                int side2m = (cellSizeM + edtPad2M * 2) / 2 + 1;
                int edtPad2 = edtPad2M / 2;
                const double infSq2 = 1e9;
                var distSq2m = new double[side2m * side2m];
                bool anyOpen2m = false;

                for (int sz = 0; sz < side2m; sz++)
                {
                    int gz = -edtPad2M + sz * 2;
                    Meter zm2 = Meter.Create(minZ + gz);
                    int row2 = sz * side2m;
                    int hgz = (int)MathF.Floor((float)gz / meshStepM) + hwPad;
                    int hgz0 = Math.Clamp(hgz, 0, hSide - 1);
                    int hgz1 = Math.Clamp(hgz + 1, 0, hSide - 1);
                    for (int sx = 0; sx < side2m; sx++)
                    {
                        int gx = -edtPad2M + sx * 2;
                        bool open;
                        if ((gx % meshStepM) == 0 && (gz % meshStepM) == 0)
                        {
                            int hgxExact = gx / meshStepM + hwPad;
                            int hgzExact = gz / meshStepM + hwPad;
                            open = ((uint)hgxExact < (uint)hSide && (uint)hgzExact < (uint)hSide)
                                ? IsOpenLiquidWater(paddedWaters[hgzExact * hSide + hgxExact])
                                : IsOpenLiquidWater(field.SampleWatershedWater(Meter.Create(minX + gx), zm2));
                        }
                        else
                        {
                            // When triggered via GPU narrow-stream fallback, bypass the coarse 6 m wetness gate
                            // so sub-6 m headwater streams between coarse vertices are actually resolved.
                            bool check = triggeredByGpuFallback;
                            if (!check)
                            {
                                int hgx = (int)MathF.Floor((float)gx / meshStepM) + hwPad;
                                int hgx0 = Math.Clamp(hgx, 0, hSide - 1);
                                int hgx1 = Math.Clamp(hgx + 1, 0, hSide - 1);
                                WaterSample s00 = paddedWaters[hgz0 * hSide + hgx0];
                                WaterSample s10 = paddedWaters[hgz0 * hSide + hgx1];
                                WaterSample s01 = paddedWaters[hgz1 * hSide + hgx0];
                                WaterSample s11 = paddedWaters[hgz1 * hSide + hgx1];
                                check = IsOpenLiquidWater(s00) || IsOpenLiquidWater(s10)
                                    || IsOpenLiquidWater(s01) || IsOpenLiquidWater(s11)
                                    || s00.WetnessFrac > Fraction.Of(0.02) || s10.WetnessFrac > Fraction.Of(0.02)
                                    || s01.WetnessFrac > Fraction.Of(0.02) || s11.WetnessFrac > Fraction.Of(0.02);
                            }
                            open = check && IsOpenLiquidWater(field.SampleWatershedWater(Meter.Create(minX + gx), zm2));
                        }
                        if (open) anyOpen2m = true;
                        distSq2m[row2 + sx] = open ? 0.0 : infSq2;
                    }
                }

                if (anyOpen2m)
                {
                    anyEdtWater = true;
                    Edt2D(distSq2m, side2m, side2m);
                    int len2 = side2m * side2m;
                    var dist2m = new float[len2];
                    for (int k = 0; k < len2; k++)
                        dist2m[k] = MathF.Sqrt((float)distSq2m[k]) * subStep2M;

                    int step2 = meshStepM / 2;
                    for (int iz = 0; iz < vSide; iz++)
                    {
                        int sz = edtPad2 + iz * step2;
                        int row2 = sz * side2m;
                        for (int ix = 0; ix < vSide; ix++)
                        {
                            int sx = edtPad2 + ix * step2;
                            WriteWaterDistanceAndGradient(
                                dist2m, side2m, row2 + sx, iz * vSide + ix,
                                maxWaterDistM, invTwoGridStep: 0.25f, custom1, custom2);
                        }
                    }
                }
            }
        }
        else if (!useCoarseStartupFallback && meshStepM < 6)
        {
            int side025 = 2 * side05 - 1;
            double[]? PointWaterSeeds()
            {
                int detectSide = cellSizeM + 1 + edtPadM * 2;
                var open1m = new bool[detectSide * detectSide];
                var nearWater1m = new bool[detectSide * detectSide];
                bool anyNearWater = false;
                bool anyOpenWater = false;

                for (int pz = 0; pz < detectSide; pz++)
                {
                    int gz = pz - edtPadM;
                    Meter zm = Meter.Create(minZ + gz);
                    int row = pz * detectSide;
                    for (int px = 0; px < detectSide; px++)
                    {
                        int gx = px - edtPadM;
                        WaterSample wsCell;
                        int hgx = gx / meshStepM + hwPad;
                        int hgz = gz / meshStepM + hwPad;
                        if ((gx % meshStepM) == 0 && (gz % meshStepM) == 0
                            && (uint)hgx < (uint)hSide && (uint)hgz < (uint)hSide)
                        {
                            wsCell = paddedWaters[hgz * hSide + hgx];
                        }
                        else
                        {
                            wsCell = field.SampleWatershedWater(Meter.Create(minX + gx), zm);
                        }

                        bool open = IsOpenLiquidWater(wsCell);
                        if (open)
                        {
                            open1m[row + px] = true;
                            nearWater1m[row + px] = true;
                            anyOpenWater = true;
                            anyNearWater = true;
                        }
                        else if (wsCell.WetnessFrac > OpenWaterWetnessThreshold)
                        {
                            nearWater1m[row + px] = true;
                            anyNearWater = true;
                        }
                    }
                }

                if (!anyNearWater) return null;
                const double infSq = 1e9;
                var distSq05 = new double[side05 * side05];

                for (int sz = 0; sz < side05; sz++)
                {
                    double wz05 = minZ - edtPadM + sz * subStepM;
                    Meter zm05 = Meter.Create(wz05);
                    int row05 = sz * side05;
                    int pz0 = sz >> 1;
                    int pz1 = Math.Min(detectSide - 1, (sz + 1) >> 1);
                    for (int sx = 0; sx < side05; sx++)
                    {
                        bool open;
                        if ((sx & 1) == 0 && (sz & 1) == 0)
                        {
                            open = open1m[pz0 * detectSide + (sx >> 1)];
                        }
                        else
                        {
                            int px0 = sx >> 1;
                            int px1 = Math.Min(detectSide - 1, (sx + 1) >> 1);
                            bool check = nearWater1m[pz0 * detectSide + px0]
                                || nearWater1m[pz0 * detectSide + px1]
                                || nearWater1m[pz1 * detectSide + px0]
                                || nearWater1m[pz1 * detectSide + px1];
                            if (check)
                            {
                                double wx05 = minX - edtPadM + sx * subStepM;
                                open = IsOpenLiquidWater(field.SampleWatershedWater(Meter.Create(wx05), zm05));
                                if (open) anyOpenWater = true;
                            }
                            else
                            {
                                open = false;
                            }
                        }
                        distSq05[row05 + sx] = open ? 0.0 : infSq;
                    }
                }

                if (!anyOpenWater) return null;
                // Hydraulic heads are per 0.5 m subcell; resolve partially wet centers for snow repose.
                var seeds = new double[side025 * side025];
                Array.Fill(seeds, infSq);
                for (int sz = 0; sz < side05; sz++)
                {
                    int row = sz * side05;
                    int subRow = 2 * sz * side025;
                    Meter zCenter = Meter.Create(minZ - edtPadM + (sz + 0.5) * subStepM);
                    for (int sx = 0; sx < side05; sx++)
                    {
                        int p = row + sx;
                        int sub = subRow + 2 * sx;
                        seeds[sub] = distSq05[p];
                        if (sx + 1 == side05 || sz + 1 == side05) continue;
                        bool open = distSq05[p] == 0.0;
                        if (open == (distSq05[p + 1] == 0.0)
                            && open == (distSq05[p + side05] == 0.0)
                            && open == (distSq05[p + side05 + 1] == 0.0))
                            continue;
                        Meter xCenter = Meter.Create(minX - edtPadM + (sx + 0.5) * subStepM);
                        if (IsOpenLiquidWater(field.SampleWatershedWater(xCenter, zCenter)))
                            seeds[sub + side025 + 1] = 0.0;
                    }
                }
                return seeds;
            }

            double[]? distSq025 = UsesShoreProjection(field, output.LodStepM, meshStepM, !useCoarseStartupFallback)
                ? shore?.OpenWaterSeeds()
                : PointWaterSeeds();
            if (distSq025 != null)
            {
                anyEdtWater = true;
                Edt2D(distSq025, side025, side025);
                shore?.RefineDistances();

                // Nyquist 3x3 Gaussian pre-filtering on the 0.5 m distance field before downsampling to 1 m vertices,
                // keeping actual open-water cells strictly 0.0 so wet-bank channels never smear shut.
                int len05 = side05 * side05;
                var dist05 = new float[len05];
                for (int sz = 0; sz < side05; sz++)
                {
                    for (int sx = 0; sx < side05; sx++)
                        dist05[sz * side05 + sx] = MathF.Sqrt((float)distSq025[2 * (sz * side025 + sx)]) * (0.5f * subStepM);
                }

                var dist05Smooth = new float[len05];
                for (int sz = 0; sz < side05; sz++)
                {
                    int row05 = sz * side05;
                    if (sz == 0 || sz == side05 - 1)
                    {
                        for (int sx = 0; sx < side05; sx++)
                            dist05Smooth[row05 + sx] = dist05[row05 + sx];
                        continue;
                    }
                    int rowDn = row05 - side05;
                    int rowUp = row05 + side05;
                    dist05Smooth[row05] = dist05[row05];
                    dist05Smooth[row05 + side05 - 1] = dist05[row05 + side05 - 1];
                    for (int sx = 1; sx < side05 - 1; sx++)
                    {
                        int cIdx = row05 + sx;
                        if (dist05[cIdx] <= 1e-6f)
                        {
                            dist05Smooth[cIdx] = 0.0f;
                            continue;
                        }
                        float sum =
                            dist05[rowDn + sx - 1] + 2.0f * dist05[rowDn + sx] + dist05[rowDn + sx + 1] +
                            2.0f * dist05[cIdx - 1] + 4.0f * dist05[cIdx] + 2.0f * dist05[cIdx + 1] +
                            dist05[rowUp + sx - 1] + 2.0f * dist05[rowUp + sx] + dist05[rowUp + sx + 1];
                        dist05Smooth[cIdx] = sum * (1.0f / 16.0f);
                    }
                }

                for (int iz = 0; iz < vSide; iz++)
                {
                    int sz = edtPadSub + iz * meshStepM * 2;
                    int row05 = sz * side05;
                    for (int ix = 0; ix < vSide; ix++)
                    {
                        int sx = edtPadSub + ix * meshStepM * 2;
                        // Central difference at h = 0.5 m has 2 * h = 1.0 m -> invTwoGridStep = 1.0f.
                        WriteWaterDistanceAndGradient(
                            dist05Smooth, side05, row05 + sx, iz * vSide + ix,
                            maxWaterDistM, invTwoGridStep: 1.0f, custom1, custom2);
                    }
                }
            }
        }

        // Pad both coarseCanopyShade (-6..cellSizeM+6 m @ 3 m) and coarseTopo (-6..cellSizeM+6 m @ 6 m)
        // by one outer ring so central-difference CUSTOM2.zw snow normals at cell edges never clamp.
        const int coarseStepM = 3;
        const int coarsePadCells = 2; // 2 * 3 m = 6 m halo
        int coarseCells = Math.Max(1, cellSizeM / coarseStepM);
        int coarseSide = coarseCells + 1 + coarsePadCells * 2;
        float[]? coarseCanopyShade = meshStepM <= 2 ? new float[coarseSide * coarseSide] : null;

        if (meshStepM <= 2 && coarseCanopyShade != null)
        {
            void AccumulateTreeTerrain(float fx, float fz, float h, float scaleFrac, bool isConifer, float deadness)
            {
                if (h < 4.5f)
                    return;
                float canopyStrength = Math.Clamp(0.45f + h * 0.04f, 0.55f, 0.95f);
                float trunkRadiusM = Math.Clamp(0.05f + h * 0.015f * Math.Clamp(scaleFrac, 0.7f, 1.4f), 0.06f, 0.45f);
                float treeReach = MathF.Max(4.6f, MathF.Min(8.0f, h * 0.35f * MathF.Max(0.8f, scaleFrac)));
                Meter treeHeightM = Meter.Create(h);
                Fraction crownScaleF = Fraction.Of(Math.Clamp(scaleFrac, 0.5f, 1.6f));
                Fraction deadnessF = Fraction.Of(Math.Clamp(deadness, 0.0f, 1.0f));
                Meter trunkRadM = Meter.Create(trunkRadiusM);

                int cx0 = Math.Max(0, (int)MathF.Floor((fx - 4.6f) / coarseStepM) + coarsePadCells);
                int cx1 = Math.Min(coarseSide - 1, (int)MathF.Ceiling((fx + 4.6f) / coarseStepM) + coarsePadCells);
                int cz0 = Math.Max(0, (int)MathF.Floor((fz - 4.6f) / coarseStepM) + coarsePadCells);
                int cz1 = Math.Min(coarseSide - 1, (int)MathF.Ceiling((fz + 4.6f) / coarseStepM) + coarsePadCells);
                for (int cz = cz0; cz <= cz1; cz++)
                {
                    float cdz = (cz - coarsePadCells) * coarseStepM - fz;
                    int cRow = cz * coarseSide;
                    for (int cx = cx0; cx <= cx1; cx++)
                    {
                        float cdx = (cx - coarsePadCells) * coarseStepM - fx;
                        float cDist = MathF.Sqrt(cdx * cdx + cdz * cdz);
                        if (cDist >= 4.6f) continue;
                        int cIdx = cRow + cx;
                        coarseCanopyShade[cIdx] = MathF.Min(1.0f, coarseCanopyShade[cIdx] + GodotMath.SmoothFalloff(cDist, 4.6f) * canopyStrength * 0.65f);
                    }
                }

                int x0 = Math.Max(-1, (int)MathF.Floor((fx - treeReach) / meshStepM));
                int x1 = Math.Min(cells + 1, (int)MathF.Ceiling((fx + treeReach) / meshStepM));
                int z0 = Math.Max(-1, (int)MathF.Floor((fz - treeReach) / meshStepM));
                int z1 = Math.Min(cells + 1, (int)MathF.Ceiling((fz + treeReach) / meshStepM));
                for (int iz = z0; iz <= z1; iz++)
                {
                    float vz = iz * meshStepM;
                    float dz = vz - fz;
                    bool inZ = iz >= 0 && iz <= cells;
                    for (int ix = x0; ix <= x1; ix++)
                    {
                        float vx = ix * meshStepM;
                        float dx = vx - fx;
                        float dist = MathF.Sqrt(dx * dx + dz * dz);
                        if (dist >= treeReach) continue;

                        int pIdx = (iz + 1) * pSide + (ix + 1);
                        if (dist < 4.6f)
                            paddedCanopyShade[pIdx] = MathF.Min(1.0f, paddedCanopyShade[pIdx] + GodotMath.SmoothFalloff(dist, 4.6f) * canopyStrength * 0.65f);

                        Meter distM = Meter.Create(dist);
                        if (isConifer && paddedConiferDeficit != null)
                        {
                            SnowpackPhysics.ComputeConiferCanopySnowFactors(
                                treeHeightM, crownScaleF, deadnessF, distM,
                                out Fraction deficitFrac, out Fraction bermGainFrac);
                            float deficit = (float)deficitFrac.ToDisplayDouble();
                            float bermGain = (float)bermGainFrac.ToDisplayDouble();
                            if (deficit > 0.0001f)
                                paddedConiferDeficit[pIdx] = MathF.Max(paddedConiferDeficit[pIdx], deficit);
                            if (bermGain > 0.0001f && paddedConiferDripBerm != null)
                                paddedConiferDripBerm[pIdx] = MathF.Max(paddedConiferDripBerm[pIdx], bermGain);
                        }

                        if (!inZ || ix < 0 || ix > cells) continue;

                        int idx = iz * vSide + ix;
                        float litterRadiusM = Math.Clamp(
                            ConiferLitterRadiusBaseM + ConiferLitterRadiusPerHeightM * h,
                            ConiferLitterRadiusMinM, ConiferLitterRadiusMaxM);
                        if (isConifer && dist < litterRadiusM && colors[idx].R > 0.001f)
                        {
                            double litterWx = minX + vx;
                            double litterWz = minZ + vz;
                            float litterMacro = WorldValueNoise01(litterWx + 13.7, litterWz - 21.3, ConiferLitterPatchCellM * 2.8f);
                            float litterDetail = WorldValueNoise01(litterWx - 7.1, litterWz + 11.9, ConiferLitterPatchCellM);
                            float litterPatch = 0.25f + 0.75f * (0.62f * litterMacro + 0.38f * litterDetail);
                            float duffShift = GodotMath.SmoothFalloff(dist, litterRadiusM) * ConiferLitterMaxCover * litterPatch;
                            float moved = colors[idx].R * duffShift;
                            colors[idx] = new Color(colors[idx].R - moved, colors[idx].G + moved, colors[idx].B, colors[idx].A);
                        }
                        if (trunkMeltProx != null && dist < 3.5f)
                        {
                            float trunkMelt = (float)SnowpackPhysics.ComputeTrunkRadiativeMeltFrac(
                                trunkRadM, distM, Fraction.One).ToDisplayDouble();
                            if (trunkMelt > 0.0001f)
                                trunkMeltProx[idx] = MathF.Max(trunkMeltProx[idx], trunkMelt);
                        }
                        if (dist < 1.9f)
                        {
                            float ao = 1.0f - (1.0f - 0.48f) * GodotMath.SmoothFalloff(dist, 1.9f);
                            contactAo[idx] = MathF.Min(contactAo[idx], ao);
                        }
                    }
                }
            }

            void AccumulateObstacleContactAo(WorldFeature f, float fx, float fz, float yawRad)
            {
                switch (f.Kind)
                {
                    case FeatureKind.Boulder:
                        if (f.ExposedHeightMeters >= Meter.Create(0.7))
                            ApplyContactAoDisc(contactAo, cells, vSide, meshStepM, fx, fz, (float)f.RadiusMeters.Meters().ToDisplayDouble(), 0.50f);
                        break;
                    case FeatureKind.DeadfallLog:
                    {
                        float s = (float)f.ScaleFrac.ToDisplayDouble();
                        float logLen = f.LengthMeters.Meters().ToDisplayDouble() > 0.5
                            ? Math.Clamp((float)f.LengthMeters.Meters().ToDisplayDouble(), 2.5f, 18.0f)
                            : Math.Clamp(3.6f * s, 3.0f, 4.5f);
                        ApplyContactAoLog(contactAo, cells, vSide, meshStepM, fx, fz, yawRad, logLen);
                        break;
                    }
                    case FeatureKind.BrushPatch:
                        if (IsSiteClearForWoodyOrAspen(field, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                            ApplyContactAoDisc(contactAo, cells, vSide, meshStepM, fx, fz, 1.6f, 0.62f);
                        break;
                }
            }

            Fraction winterWindDirX = SnowpackPhysics.PrevailingWinterWindDirXFrac;
            Fraction winterWindDirZ = SnowpackPhysics.PrevailingWinterWindDirZFrac;

            void AccumulateObstacleSnowDrifts(WorldFeature feature)
            {
                if (!SnowpackPhysics.TryGetFeatureObstacleBounds(feature, out FeatureObstacleBounds bounds))
                    return;

                Meter obsLM = bounds.HalfLengthMeters * Fraction.Of(2.0);
                Meter obsWM = bounds.HalfWidthMeters * Fraction.Of(2.0);
                Meter obsHM = bounds.ExposedHeightMeters;
                double obsW = obsWM.Meters().ToDisplayDouble();
                double obsL = obsLM.Meters().ToDisplayDouble();
                double obsH = obsHM.Meters().ToDisplayDouble();
                float cxLocal = (float)(bounds.CenterXMeters.Meters().ToDisplayDouble() - minX);
                float czLocal = (float)(bounds.CenterZMeters.Meters().ToDisplayDouble() - minZ);
                float reach = MathF.Min(16.0f, MathF.Max(2.5f, (float)(0.5 * Math.Max(obsW, obsL) + 6.2 * Math.Min(obsH, 2.5))));
                int x0 = Math.Max(-1, (int)MathF.Floor((cxLocal - reach) / meshStepM));
                int x1 = Math.Min(cells + 1, (int)MathF.Ceiling((cxLocal + reach) / meshStepM));
                int z0 = Math.Max(-1, (int)MathF.Floor((czLocal - reach) / meshStepM));
                int z1 = Math.Min(cells + 1, (int)MathF.Ceiling((czLocal + reach) / meshStepM));

                for (int iz = z0; iz <= z1; iz++)
                {
                    float vz = iz * meshStepM;
                    Meter qzM = Meter.Create(minZ + vz);
                    int pRow = (iz + 1) * pSide;
                    for (int ix = x0; ix <= x1; ix++)
                    {
                        float vx = ix * meshStepM;
                        int pIdx = pRow + (ix + 1);
                        float mult = (float)SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
                            Meter.Create(minX + vx),
                            qzM,
                            bounds.CenterXMeters,
                            bounds.CenterZMeters,
                            obsWM,
                            obsLM,
                            obsHM,
                            bounds.ObsYawRadians,
                            bounds.PorosityFrac,
                            winterWindDirX,
                            winterWindDirZ,
                            Fraction.Of(paddedCanopyShade[pIdx])).ToDisplayDouble();
                        if (mult < 1.0f && paddedObsScourMult != null)
                        {
                            paddedObsScourMult[pIdx] = MathF.Max(0.25f, paddedObsScourMult[pIdx] * mult);
                        }
                        else if (mult > 1.0f && paddedObsLeeSum != null && paddedObsLeeMax != null)
                        {
                            float delta = mult - 1.0f;
                            paddedObsLeeSum[pIdx] += delta;
                            if (delta > paddedObsLeeMax[pIdx])
                                paddedObsLeeMax[pIdx] = delta;
                        }
                    }
                }
            }

            if (featuresSnapshot != null)
            {
                foreach (WorldFeature f in featuresSnapshot)
                {
                    float fx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
                    float fz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
                    if (f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree)
                    {
                        if (!IsSiteClearForWoodyOrAspen(field, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                            continue;
                        AccumulateTreeTerrain(
                            fx, fz,
                            (float)f.HeightMeters.Meters().ToDisplayDouble(),
                            (float)f.ScaleFrac.ToDisplayDouble(),
                            isConifer: f.Kind == FeatureKind.ConiferTree,
                            deadness: (float)f.DeadnessFrac.ToDisplayDouble());
                    }
                    else
                    {
                        AccumulateObstacleContactAo(f, fx, fz, (float)f.YawRadians.Radians().ToDisplayDouble());
                    }
                }
            }

            if (borderTrees != null)
            {
                for (int i = 0; i < borderTrees.Length; i++)
                {
                    BorderTreeSample bt = borderTrees[i];
                    AccumulateTreeTerrain(bt.LocalX, bt.LocalZ, bt.HeightM, bt.ScaleFrac, isConifer: bt.IsConifer, deadness: bt.Deadness);
                }
            }
            if (borderObstacles != null)
            {
                for (int i = 0; i < borderObstacles.Length; i++)
                {
                    BorderObstacleSample bo = borderObstacles[i];
                    AccumulateObstacleContactAo(bo.Feature, bo.LocalX, bo.LocalZ, bo.YawRadians);
                }
            }

            void AccumulateTreeTrunkWindScour(float fx, float fz, float h, float scaleFrac)
            {
                if (h < 4.5f || paddedObsScourMult == null || paddedObsLeeMax == null || paddedObsLeeSum == null)
                    return;

                float trunkRadiusM = Math.Clamp(0.05f + h * 0.015f * Math.Clamp(scaleFrac, 0.7f, 1.4f), 0.06f, 0.45f);
                double trunkWD = Math.Max(0.24, trunkRadiusM * 2.2);
                double trunkHD = Math.Clamp(trunkRadiusM * 4.2, 0.45, 1.65);
                Meter trunkW = Meter.Create(trunkWD);
                Meter trunkH = Meter.Create(trunkHD);
                Meter centerX = Meter.Create(minX + fx);
                Meter centerZ = Meter.Create(minZ + fz);
                float reach = MathF.Max(2.2f, MathF.Min(7.0f, (float)(0.5 * trunkWD + 4.5 * trunkHD)));
                int x0 = Math.Max(-1, (int)MathF.Floor((fx - reach) / meshStepM));
                int x1 = Math.Min(cells + 1, (int)MathF.Ceiling((fx + reach) / meshStepM));
                int z0 = Math.Max(-1, (int)MathF.Floor((fz - reach) / meshStepM));
                int z1 = Math.Min(cells + 1, (int)MathF.Ceiling((fz + reach) / meshStepM));

                for (int iz = z0; iz <= z1; iz++)
                {
                    float vz = iz * meshStepM;
                    Meter qzM = Meter.Create(minZ + vz);
                    int pRow = (iz + 1) * pSide;
                    for (int ix = x0; ix <= x1; ix++)
                    {
                        float vx = ix * meshStepM;
                        int pIdx = pRow + (ix + 1);
                        float mult = (float)SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
                            Meter.Create(minX + vx),
                            qzM,
                            centerX,
                            centerZ,
                            trunkW,
                            trunkW,
                            trunkH,
                            AngleRad.Zero,
                            Fraction.Zero,
                            winterWindDirX,
                            winterWindDirZ,
                            Fraction.Of(paddedCanopyShade[pIdx])).ToDisplayDouble();
                        if (mult < 1.0f)
                        {
                            paddedObsScourMult[pIdx] = MathF.Max(0.25f, paddedObsScourMult[pIdx] * mult);
                        }
                        else if (mult > 1.0f)
                        {
                            float delta = mult - 1.0f;
                            paddedObsLeeSum[pIdx] += delta;
                            if (delta > paddedObsLeeMax[pIdx])
                                paddedObsLeeMax[pIdx] = delta;
                        }
                    }
                }
            }

            // Evaluate Tabler (1975/2003) obstacle and basal tree-trunk windward scour & lee snowdrift tails after canopyShade is complete.
            if (featuresSnapshot != null)
            {
                foreach (WorldFeature f in featuresSnapshot)
                {
                    if (f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree)
                    {
                        if (!IsSiteClearForWoodyOrAspen(field, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                            continue;
                        AccumulateTreeTrunkWindScour(
                            (float)(f.XMeters.Meters().ToDisplayDouble() - minX),
                            (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ),
                            (float)f.HeightMeters.Meters().ToDisplayDouble(),
                            (float)f.ScaleFrac.ToDisplayDouble());
                        continue;
                    }
                    if (f.Kind is not (FeatureKind.Boulder or FeatureKind.RockOverhang or FeatureKind.DeadfallLog or FeatureKind.BrushPatch))
                        continue;
                    if (f.Kind == FeatureKind.Boulder && f.HeightMeters.Meters().ToDisplayDouble() < 0.20)
                        continue;
                    if (!IsSiteClearForWoodyOrAspen(field, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                        continue;
                    AccumulateObstacleSnowDrifts(f);
                }
            }
            if (borderTrees != null)
            {
                for (int i = 0; i < borderTrees.Length; i++)
                {
                    BorderTreeSample bt = borderTrees[i];
                    AccumulateTreeTrunkWindScour(bt.LocalX, bt.LocalZ, bt.HeightM, bt.ScaleFrac);
                }
            }
            if (borderObstacles != null)
            {
                for (int i = 0; i < borderObstacles.Length; i++)
                    AccumulateObstacleSnowDrifts(borderObstacles[i].Feature);
            }
        }

        // Sample SnowTran-3D + Winstral Sx topographic snowdrift multiplier on a 1-ring padded 6 m grid
        // for LOD1/LOD2 so outer padded vertices (-meshStepM..cellSizeM+meshStepM) interpolate smoothly.
        var paddedTotalSnowMult = new float[pGridVerts];
        if (meshStepM <= 2 && coarseCanopyShade != null)
        {
            const int topoStepM = 6;
            const int topoPadCells = 1; // -6..cellSizeM+6 m
            int topoCells = Math.Max(1, cellSizeM / topoStepM);
            int topoSide = topoCells + 1 + topoPadCells * 2;
            var coarseTopo = new float[topoSide * topoSide];
            for (int tz = 0; tz < topoSide; tz++)
            {
                float lz = (tz - topoPadCells) * topoStepM;
                Meter zm = Meter.Create(minZ + lz);
                int tRow = tz * topoSide;
                int cRow = (tz * 2) * coarseSide;
                for (int tx = 0; tx < topoSide; tx++)
                {
                    float lx = (tx - topoPadCells) * topoStepM;
                    float fade = ComputeLod2Fade(Math.Clamp(lx, 0f, cellSizeM), Math.Clamp(lz, 0f, cellSizeM), cellSizeM, meshStepM, boundaryMask);
                    float shade = coarseCanopyShade[cRow + (tx * 2)] * fade;
                    coarseTopo[tRow + tx] = (float)SnowpackPhysics.ComputeTopographicDriftMultiplierFrac(
                        field, null, Meter.Create(minX + lx), zm, Fraction.Of(shade)).ToDisplayDouble();
                }
            }

            float invTopoStep = 1.0f / topoStepM;
            for (int iz = -1; iz <= cells + 1; iz++)
            {
                float vz = iz * meshStepM;
                float fz = Math.Clamp(vz * invTopoStep + topoPadCells, 0.0f, topoSide - 1.0001f);
                int tz0 = Math.Min(topoSide - 2, (int)MathF.Floor(fz));
                int tz1 = tz0 + 1;
                float tz = fz - tz0;
                int tRow0 = tz0 * topoSide;
                int tRow1 = tz1 * topoSide;
                int pz = iz + 1;
                int pRow = pz * pSide;
                bool inZ = iz >= 0 && iz <= cells;
                for (int ix = -1; ix <= cells + 1; ix++)
                {
                    float vx = ix * meshStepM;
                    float fx = Math.Clamp(vx * invTopoStep + topoPadCells, 0.0f, topoSide - 1.0001f);
                    int tx0 = Math.Min(topoSide - 2, (int)MathF.Floor(fx));
                    int tx1 = tx0 + 1;
                    float tx = fx - tx0;
                    float v00 = coarseTopo[tRow0 + tx0];
                    float v10 = coarseTopo[tRow0 + tx1];
                    float v01 = coarseTopo[tRow1 + tx0];
                    float v11 = coarseTopo[tRow1 + tx1];
                    float top = v00 + (v10 - v00) * tx;
                    float bot = v01 + (v11 - v01) * tx;
                    float topoVal = top + (bot - top) * tz;

                    int px = ix + 1;
                    int pIdx = pRow + px;
                    float lod2Fade = ComputeLod2Fade(vx, vz, cellSizeM, meshStepM, boundaryMask);
                    float deficit = paddedConiferDeficit != null ? paddedConiferDeficit[pIdx] * lod2Fade : 0f;
                    float bermGain = paddedConiferDripBerm != null ? paddedConiferDripBerm[pIdx] * lod2Fade : 0f;

                    float obsMultRaw = 1.0f;
                    if (paddedObsScourMult != null && paddedObsLeeMax != null && paddedObsLeeSum != null)
                    {
                        float leeAdd = paddedObsLeeMax[pIdx] + 0.35f * (paddedObsLeeSum[pIdx] - paddedObsLeeMax[pIdx]);
                        obsMultRaw = Math.Clamp(paddedObsScourMult[pIdx] + MathF.Min(1.15f, leeAdd), 0.25f, 2.15f);
                    }
                    float obsMult = 1.0f + (obsMultRaw - 1.0f) * lod2Fade;
                    // Blend topographic snow drift multiplier toward 1.0 across outer LOD2 boundaries to match LOD6.
                    float topoOut = 1.0f + (topoVal - 1.0f) * lod2Fade;
                    float emergentDriftMult = Math.Clamp(topoOut * obsMult, 0.15f, 2.15f);
                    float treeWellFactor = MathF.Max(0.08f, 1.0f - deficit + bermGain);
                    paddedTotalSnowMult[pIdx] = emergentDriftMult * treeWellFactor;

                    if (inZ && ix >= 0 && ix <= cells)
                    {
                        int i = iz * vSide + ix;
                        float ao = lod2Fade < 0.9999f
                            ? 1.0f + (contactAo[i] - 1.0f) * lod2Fade
                            : contactAo[i];
                        uvs2[i] = new Vector2(ao, paddedCanopyShade[pIdx] * lod2Fade);
                        custom1[i * 4 + 1] = deficit;
                        custom1[i * 4 + 2] = bermGain;
                        custom1[i * 4 + 3] = emergentDriftMult;
                        custom3[i * 4 + 0] = trunkMeltProx != null ? trunkMeltProx[i] * lod2Fade : 0f;
                    }
                }
            }
        }
        else
        {
            for (int iz = -1; iz <= cells + 1; iz++)
            {
                int pRow = (iz + 1) * pSide;
                bool inZ = iz >= 0 && iz <= cells;
                for (int ix = -1; ix <= cells + 1; ix++)
                {
                    const float emergentDriftMult = 1.0f;
                    paddedTotalSnowMult[pRow + (ix + 1)] = emergentDriftMult;

                    if (inZ && ix >= 0 && ix <= cells)
                    {
                        int i = iz * vSide + ix;
                        uvs2[i] = new Vector2(contactAo[i], 0f);
                        custom1[i * 4 + 1] = 0f;
                        custom1[i * 4 + 2] = 0f;
                        custom1[i * 4 + 3] = emergentDriftMult;
                    }
                }
            }
        }

        // World-continuous central-difference spatial gradient of totalSnowMult (CUSTOM2.zw) for analytical snow normals.
        for (int iz = 0; iz < vSide; iz++)
        {
            int pz = iz + 1;
            int pRow = pz * pSide;
            int pRowDn = (pz - 1) * pSide;
            int pRowUp = (pz + 1) * pSide;
            int row = iz * vSide;
            for (int ix = 0; ix < vSide; ix++)
            {
                int px = ix + 1;
                int c4 = (row + ix) * 4;
                custom2[c4 + 2] = (paddedTotalSnowMult[pRow + px + 1] - paddedTotalSnowMult[pRow + px - 1]) * invTwoStepM;
                custom2[c4 + 3] = (paddedTotalSnowMult[pRowUp + px] - paddedTotalSnowMult[pRowDn + px]) * invTwoStepM;
            }
        }

        // Stitch LOD1/LOD2 outer boundary edges facing coarser neighbors, interpolating all vertex attributes.
        StitchBoundaryEdges(
            cells, vSide, meshStepM, boundaryMask,
            verts, gridHeights, normals, tangents, colors, uvs, uvs2, custom0, custom1, custom2, custom3);

        // Skirt indices: north (iz=0), south (iz=cells), west (ix=0), east (ix=cells).
        int skirtStart = gridVerts;
        for (int i = 0; i < vSide; i++)
        {
            CopySkirtVertex(i, skirtStart + i, verts, normals, tangents, colors, custom0, custom1, custom2, custom3, uvs, uvs2);
            CopySkirtVertex(cells * vSide + i, skirtStart + vSide + i, verts, normals, tangents, colors, custom0, custom1, custom2, custom3, uvs, uvs2);
            CopySkirtVertex(i * vSide, skirtStart + vSide * 2 + i, verts, normals, tangents, colors, custom0, custom1, custom2, custom3, uvs, uvs2);
            CopySkirtVertex(i * vSide + cells, skirtStart + vSide * 3 + i, verts, normals, tangents, colors, custom0, custom1, custom2, custom3, uvs, uvs2);
        }

        var indices = new List<int>(cells * cells * 6 + cells * 4 * 6);
        for (int iz = 0; iz < cells; iz++)
        {
            for (int ix = 0; ix < cells; ix++)
            {
                int a = iz * vSide + ix;
                int b = a + 1;
                int c = a + vSide;
                int d = c + 1;
                if (shore != null && shore.Emit(ix, iz, totalVerts, indices)) continue;
                if (ShouldFlipQuadDiagonalAD(verts[a].Y, verts[b].Y, verts[c].Y, verts[d].Y))
                {
                    indices.Add(a); indices.Add(b); indices.Add(d);
                    indices.Add(a); indices.Add(d); indices.Add(c);
                }
                else
                {
                    indices.Add(a); indices.Add(b); indices.Add(c);
                    indices.Add(b); indices.Add(d); indices.Add(c);
                }
            }
        }
        output.TopTriangleIndexCount = indices.Count;

        void AddBoundary(int a, int b, int lowA, int lowB)
        {
            if (shore == null) AddSkirtQuad(indices, a, b, lowA, lowB);
            else shore.EmitSkirt(indices, a, b, lowA, lowB);
        }
        for (int i = 0; i < cells; i++)
        {
            AddBoundary(i, i + 1, skirtStart + i, skirtStart + i + 1);
            AddBoundary(cells * vSide + i + 1, cells * vSide + i, skirtStart + vSide + i + 1, skirtStart + vSide + i);
            AddBoundary((i + 1) * vSide, i * vSide, skirtStart + vSide * 2 + i + 1, skirtStart + vSide * 2 + i);
            AddBoundary(i * vSide + cells, (i + 1) * vSide + cells, skirtStart + vSide * 3 + i, skirtStart + vSide * 3 + i + 1);
        }

        output.Verts = verts;
        output.Normals = normals;
        output.Tangents = tangents;
        output.Colors = colors;
        output.Custom0 = custom0;
        output.Custom1 = custom1;
        output.Custom2 = custom2;
        output.Custom3 = custom3;
        output.Uvs = uvs;
        output.Uvs2 = uvs2;
        output.Indices = indices.ToArray();
        output.GridHeights = gridHeights;
        output.GridSurfaces = gridSurfaces;
        shore?.Complete(output);
        if (includeWaterMesh)
            BuildCellWaterSurfaceMesh(field, vSide, cells, meshStepM, minX, minZ, gridHeights, waterSamples, output, useCoarseStartupFallback);

        if (meshStepM == 1)
        {
            output.GridWaterSamples = waterSamples;
            output.CellHasAnyWater = anyVertexWater
                || anyEdtWater
                || (output.WaterIndices != null && output.WaterIndices.Length > 0);
        }
    }

    private static void SurfaceWeightsFromByte(byte surf, out Color w0, out Color w1)
    {
        w0 = new Color(0f, 0f, 0f, 0f);
        w1 = new Color(0f, 0f, 0f, 0f);
        switch (surf)
        {
            case SurfGrass:  w0.R = 1f; break;
            case SurfDirt:   w0.G = 1f; break;
            case SurfRock:   w0.B = 1f; break;
            case SurfSnow:   w0.A = 1f; break;
            case SurfGravel: w1.R = 1f; break;
            case SurfRoad:   w1.G = 1f; break;
            case SurfSand:   w1.B = 1f; break;
            case SurfMud:    w1.A = 1f; break;
            default:         w0.R = 1f; break;
        }
    }

    private static void SurfaceWeights(string surface, out Color w0, out Color w1)
        => SurfaceWeightsFromByte(EncodeSurface(surface), out w0, out w1);

    private static void CopySkirtVertex(
        int src, int dst, Vector3[] verts, Vector3[] normals,
        float[] tangents, Color[] colors, float[] custom0, float[] custom1, float[] custom2, float[] custom3,
        Vector2[] uvs, Vector2[] uvs2)
    {
        verts[dst] = verts[src] + new Vector3(0f, -EdgeSkirtDepthM, 0f);
        normals[dst] = normals[src];
        colors[dst] = colors[src];
        uvs[dst] = uvs[src];
        uvs2[dst] = uvs2[src];
        int s4 = src * 4;
        int d4 = dst * 4;
        for (int k = 0; k < 4; k++)
        {
            tangents[d4 + k] = tangents[s4 + k];
            custom0[d4 + k] = custom0[s4 + k];
            custom1[d4 + k] = custom1[s4 + k];
            custom2[d4 + k] = custom2[s4 + k];
            custom3[d4 + k] = custom3[s4 + k];
        }
    }

    private static void AddSkirtQuad(List<int> indices, int topA, int topB, int botA, int botB)
    {
        indices.Add(topA); indices.Add(botA); indices.Add(topB);
        indices.Add(topB); indices.Add(botA); indices.Add(botB);
    }
}
