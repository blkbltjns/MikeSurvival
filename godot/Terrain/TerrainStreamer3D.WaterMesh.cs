using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class TerrainStreamer3D
{
    private static void AddWaterSurfaceMesh(
        Node3D parent,
        string name,
        Vector3[] verts,
        Vector3[] normals,
        float[] custom0,
        Vector2[] uvs2,
        int[] indices,
        Material material)
    {
        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.Custom0] = custom0;
        arrays[(int)Mesh.ArrayType.TexUV2] = uvs2;
        arrays[(int)Mesh.ArrayType.Index] = indices;

        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, null, null, WaterMeshFormatFlags);
        parent.AddChild(new MeshInstance3D
        {
            Name = name,
            Mesh = mesh,
            MaterialOverride = material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });
    }

    private static PreparedCell PrepareCellWaterOnlyData(
        TerrainField terrain,
        CellCoord coord,
        int lodStepM,
        CellBoundaryMask boundaryMask,
        int featureVersion,
        int cellFeatureRevision,
        int bedRevision,
        float[] existingGridHeights,
        bool useCoarseStartupFallback = false)
    {
        var prepared = new PreparedCell
        {
            Coord = coord,
            LodStepM = lodStepM,
            BoundaryMask = boundaryMask,
            FeatureVersion = featureVersion,
            CellFeatureRevision = cellFeatureRevision,
            BedRevision = bedRevision,
            RebuildKind = CellRebuildKind.WaterOnly,
            HasDetailedTerrainData = !useCoarseStartupFallback,
        };
        PopulateCellWater(terrain, prepared, existingGridHeights);
        return prepared;
    }

    private static void PopulateCellWater(TerrainField terrain, PreparedCell prepared, float[] existingGridHeights)
    {
        CellCoord coord = prepared.Coord;
        bool useCoarseStartupFallback = !prepared.HasDetailedTerrainData;
        int cellSize = (int)WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        int gridStep = GridStepMeters(existingGridHeights);
        int cells = cellSize / gridStep;
        int vSide = cells + 1;
        (Meter ox, Meter oz) = coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();

        int waterStageRevision = terrain.Unified2mHydrologyRevision;
        var waterSamples = new WaterSample[vSide * vSide];
        for (int iz = 0; iz < vSide; iz++)
        {
            Meter zm = Meter.Create(minZ + iz * gridStep);
            int row = iz * vSide;
            for (int ix = 0; ix < vSide; ix++)
            {
                Meter xm = Meter.Create(minX + ix * gridStep);
                if (useCoarseStartupFallback)
                    terrain.SampleAvailableBedAndWatershedWater(xm, zm, out _, out waterSamples[row + ix]);
                else
                    waterSamples[row + ix] = terrain.SampleWatershedWater(xm, zm);
            }
        }

        prepared.WaterStageRevision = waterStageRevision;
        BuildCellWaterSurfaceMesh(
            terrain, vSide, cells, gridStep, minX, minZ, existingGridHeights, waterSamples, prepared, useCoarseStartupFallback);
    }

    private static bool IsNearSubmergedWater(TerrainField terrain, double wx, double wz, float radiusM)
        => !terrain.IsClearForRiparianPlant(Meter.Create(wx), Meter.Create(wz), Meter.Create(radiusM));

    private static float SampleCachedWaterWetnessFrac(
        WaterSample[]? waterSamples, bool cellHasAnyWater, float lx, float lz,
        TerrainField? terrain, double minX, double minZ)
    {
        if (waterSamples != null)
        {
            if (!cellHasAnyWater)
                return 0.0f;
            if (waterSamples.Length == CellGridSide * CellGridSide)
            {
                float cx = Math.Clamp(lx, 0.0f, CellSpanF);
                float cz = Math.Clamp(lz, 0.0f, CellSpanF);
                int x0 = Math.Min(CellSpanM - 1, (int)MathF.Floor(cx));
                int z0 = Math.Min(CellSpanM - 1, (int)MathF.Floor(cz));
                int x1 = x0 + 1;
                int z1 = z0 + 1;
                float tx = cx - x0;
                float tz = cz - z0;
                float w00 = (float)waterSamples[z0 * CellGridSide + x0].WetnessFrac.ToDisplayDouble();
                float w10 = (float)waterSamples[z0 * CellGridSide + x1].WetnessFrac.ToDisplayDouble();
                float w01 = (float)waterSamples[z1 * CellGridSide + x0].WetnessFrac.ToDisplayDouble();
                float w11 = (float)waterSamples[z1 * CellGridSide + x1].WetnessFrac.ToDisplayDouble();
                float a = w00 + (w10 - w00) * tx;
                float b = w01 + (w11 - w01) * tx;
                return a + (b - a) * tz;
            }
        }
        return terrain != null
            ? (float)terrain.SampleWatershedWater(Meter.Create(minX + lx), Meter.Create(minZ + lz)).WetnessFrac.ToDisplayDouble()
            : 0.0f;
    }

    private static bool IsOpenLiquidWater(WaterSample ws)
        => ws.WaterDepthMeters > OpenWaterDepthThresholdMeters;

    private static bool IsActiveSurfaceWater(WaterSample ws)
        => ws.WaterDepthMeters > UnifiedWatershedConstants.SurfaceWetThresholdMeters;

    /// <summary>
    /// Builds one unified physical water-surface heightfield mesh covering all active surface water
    /// (rivers, creeks, rills, lakes, and tarns) directly from authoritative <see cref="WaterSample"/>
    /// elevations intersecting the carved terrain bed. Dry bank vertices extend the adjacent stage up to the ground.
    /// </summary>
    private static void BuildCellWaterSurfaceMesh(
        TerrainField field, int vSide, int cells, int stepM, double minX, double minZ,
        float[] gridHeights, WaterSample[] waterSamples, PreparedCell output, bool useCoarseStartupFallback = false)
    {
        bool anyWater = false;
        int gridVerts = vSide * vSide;
        for (int i = 0; i < gridVerts; i++)
        {
            if (IsActiveSurfaceWater(waterSamples[i]))
            {
                anyWater = true;
                break;
            }
        }
        if (!anyWater)
            return;

        // Include the four vertices of each quad that intersects the sampled water.
        var usedVert = new bool[gridVerts];
        var cellMask = new bool[cells * cells];
        int wettedCells = 0;
        for (int iz = 0; iz < cells; iz++)
        {
            int row = iz * vSide;
            int crow = iz * cells;
            for (int ix = 0; ix < cells; ix++)
            {
                int i00 = row + ix;
                int i10 = i00 + 1;
                int i01 = i00 + vSide;
                int i11 = i01 + 1;
                if (IsActiveSurfaceWater(waterSamples[i00]) || IsActiveSurfaceWater(waterSamples[i10])
                    || IsActiveSurfaceWater(waterSamples[i01]) || IsActiveSurfaceWater(waterSamples[i11]))
                {
                    cellMask[crow + ix] = true;
                    usedVert[i00] = true;
                    usedVert[i10] = true;
                    usedVert[i01] = true;
                    usedVert[i11] = true;
                    wettedCells++;
                }
            }
        }
        if (wettedCells == 0)
            return;

        var waterY = new float[gridVerts];
        var shorelineStage = new float[gridVerts];
        var waterDepth = new float[gridVerts];
        var waterSpeed = new float[gridVerts];
        var waterFroude = new float[gridVerts];
        var waterAlpha = new float[gridVerts];
        var waterVel = new Vector2[gridVerts];

        static float SampleWaterSurfaceY(WaterSample wsLocal)
            => (float)wsLocal.WaterSurfaceMeters.Meters().ToDisplayDouble();

        for (int iz = 0; iz < vSide; iz++)
        {
            int row = iz * vSide;
            for (int ix = 0; ix < vSide; ix++)
            {
                int idx = row + ix;
                if (!usedVert[idx]) continue;

                WaterSample ws = waterSamples[idx];
                float bedY = gridHeights[idx];
                if (IsActiveSurfaceWater(ws))
                {
                    float wy = SampleWaterSurfaceY(ws);
                    float depth = (float)ws.WaterDepthMeters.Meters().ToDisplayDouble();
                    float spd = (float)ws.CurrentSpeedMps.Mps().ToDisplayDouble();
                    waterY[idx] = shorelineStage[idx] = wy;
                    waterDepth[idx] = depth;
                    waterSpeed[idx] = spd;
                    waterFroude[idx] = (float)ws.FroudeNumber.Number().ToDisplayDouble();
                    waterAlpha[idx] = GodotMath.SmoothStep01(0.004f, 0.045f, depth);
                    waterVel[idx] = new Vector2(
                        (float)ws.FlowDirX.ToDisplayDouble() * spd,
                        (float)ws.FlowDirZ.ToDisplayDouble() * spd);
                }
                else
                {
                    float sumY = 0f, sumSpd = 0f, sumFr = 0f, sumVx = 0f, sumVz = 0f;
                    int cnt = 0;
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        int nz = iz + dz;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = ix + dx;
                            WaterSample nb;
                            if (nx >= 0 && nx < vSide && nz >= 0 && nz < vSide)
                            {
                                nb = waterSamples[nz * vSide + nx];
                            }
                            else if (useCoarseStartupFallback)
                            {
                                field.SampleAvailableBedAndWatershedWater(
                                    Meter.Create(minX + nx * stepM), Meter.Create(minZ + nz * stepM), out _, out nb);
                            }
                            else
                            {
                                nb = field.SampleWatershedWater(Meter.Create(minX + nx * stepM), Meter.Create(minZ + nz * stepM));
                            }
                            if (!IsActiveSurfaceWater(nb)) continue;
                            float nSpd = (float)nb.CurrentSpeedMps.Mps().ToDisplayDouble();
                            sumY += SampleWaterSurfaceY(nb);
                            sumSpd += nSpd;
                            sumFr += (float)nb.FroudeNumber.Number().ToDisplayDouble();
                            sumVx += (float)nb.FlowDirX.ToDisplayDouble() * nSpd;
                            sumVz += (float)nb.FlowDirZ.ToDisplayDouble() * nSpd;
                            cnt++;
                        }
                    }
                    float estY = cnt > 0 ? sumY / cnt : bedY;
                    shorelineStage[idx] = estY;
                    waterY[idx] = MathF.Min(estY, bedY);
                    waterDepth[idx] = 0.0f;
                    waterSpeed[idx] = cnt > 0 ? sumSpd / cnt : 0f;
                    waterFroude[idx] = cnt > 0 ? sumFr / cnt : 0f;
                    waterAlpha[idx] = 0.0f;
                    waterVel[idx] = cnt > 0 ? new Vector2(sumVx / cnt, sumVz / cnt) : Vector2.Zero;
                }
            }
        }

        // Pack only used water vertices with unclamped RgbaFloat Custom0 and consistent world normals.
        var remap = new int[gridVerts];
        Array.Fill(remap, -1);
        var wVerts = new List<Vector3>(wettedCells * 2);
        var wNormals = new List<Vector3>(wettedCells * 2);
        var wCustom0 = new List<float>(wettedCells * 8);
        var wUvs2 = new List<Vector2>(wettedCells * 2);

        float SampleWaterNeighborY(int gxIdx, int gzIdx, float fallbackY, out bool wet)
        {
            WaterSample sample;
            if ((uint)gxIdx < (uint)vSide && (uint)gzIdx < (uint)vSide)
                sample = waterSamples[gzIdx * vSide + gxIdx];
            else
            {
                Meter xm = Meter.Create(minX + gxIdx * stepM);
                Meter zm = Meter.Create(minZ + gzIdx * stepM);
                if (useCoarseStartupFallback)
                    field.SampleAvailableBedAndWatershedWater(xm, zm, out _, out sample);
                else
                    sample = field.SampleWatershedWater(xm, zm);
            }
            wet = IsActiveSurfaceWater(sample);
            return wet ? SampleWaterSurfaceY(sample) : fallbackY;
        }

        for (int iz = 0; iz < vSide; iz++)
        {
            float lz = iz * stepM;
            int row = iz * vSide;
            for (int ix = 0; ix < vSide; ix++)
            {
                int idx = row + ix;
                if (!usedVert[idx]) continue;

                float lx = ix * stepM;
                float yC = shorelineStage[idx];

                // Identical neighbor evaluator on interior and cell borders so shoreline/reach normals never seam.
                float yL = SampleWaterNeighborY(ix - 1, iz, yC, out bool wetL);
                float yR = SampleWaterNeighborY(ix + 1, iz, yC, out bool wetR);
                float yU = SampleWaterNeighborY(ix, iz - 1, yC, out bool wetU);
                float yD = SampleWaterNeighborY(ix, iz + 1, yC, out bool wetD);
                float gx = (yR - yL) / ((wetL && wetR ? 2.0f : 1.0f) * stepM);
                float gz = (yD - yU) / ((wetU && wetD ? 2.0f : 1.0f) * stepM);
                Vector3 nrm = new Vector3(-gx, 1.0f, -gz).Normalized();

                remap[idx] = wVerts.Count;
                wVerts.Add(new Vector3(lx, waterY[idx], lz));
                wNormals.Add(nrm);
                wCustom0.Add(waterDepth[idx]);
                wCustom0.Add(waterSpeed[idx]);
                wCustom0.Add(waterFroude[idx]);
                wCustom0.Add(waterAlpha[idx]);
                wUvs2.Add(waterVel[idx]);
            }
        }

        var wIndices = new List<int>(wettedCells * 6);
        for (int iz = 0; iz < cells; iz++)
        {
            int row = iz * vSide;
            int crow = iz * cells;
            for (int ix = 0; ix < cells; ix++)
            {
                if (!cellMask[crow + ix]) continue;
                int i00 = row + ix;
                int i10 = i00 + 1;
                int i01 = i00 + vSide;
                int i11 = i01 + 1;
                int v00 = remap[i00];
                int v10 = remap[i10];
                int v01 = remap[i01];
                int v11 = remap[i11];
                if (ShouldFlipQuadDiagonalAD(gridHeights[i00], gridHeights[i10], gridHeights[i01], gridHeights[i11]))
                {
                    wIndices.Add(v00); wIndices.Add(v10); wIndices.Add(v11);
                    wIndices.Add(v00); wIndices.Add(v11); wIndices.Add(v01);
                }
                else
                {
                    wIndices.Add(v00); wIndices.Add(v10); wIndices.Add(v01);
                    wIndices.Add(v10); wIndices.Add(v11); wIndices.Add(v01);
                }
            }
        }

        output.WaterVerts = wVerts.ToArray();
        output.WaterNormals = wNormals.ToArray();
        output.WaterCustom0 = wCustom0.ToArray();
        output.WaterUvs2 = wUvs2.ToArray();
        output.WaterIndices = wIndices.ToArray();
    }
}
