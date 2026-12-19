using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class TerrainStreamer3D
{
    private void StartFarRingTask(
        TerrainField terrain,
        double targetOx,
        double targetOz,
        float holeRadiusM,
        bool tryCache = false,
        WorldStartupCache? cacheRef = null,
        WorldStartupCache.CacheKey cacheKey = default,
        bool allowSave = false,
        int weatherResetRevision = 0)
    {
        _farRingInFlight = true;
        int farGen = Volatile.Read(ref _rebuildGeneration);
        _ = RunTrackedBackgroundTask(() =>
        {
            try
            {
                if (_disposed)
                    return;
                PreparedFarRing farData;
                if (tryCache && cacheRef != null && cacheRef.TryLoadFarRing(cacheKey, out PreparedFarRing? cachedFar))
                {
                    cachedFar.HoleRadiusM = holeRadiusM;
                    cachedFar.WeatherResetRevision = weatherResetRevision;
                    cachedFar.FromCache = true;
                    cachedFar.HasCompleteStageBData = true;
                    farData = cachedFar;
                }
                else
                {
                    farData = PrepareFarRingData(terrain, targetOx, targetOz, holeRadiusM);
                    farData.WeatherResetRevision = weatherResetRevision;
                    farData.FromCache = false;
                    if (allowSave && cacheRef != null && !_disposed && !farData.Failed && farData.HasCompleteStageBData)
                    {
                        PreparedFarRing saveFar = farData;
                        _ = RunTrackedBackgroundTask(() => cacheRef.SaveFarRingAtomic(cacheKey, saveFar));
                    }
                }
                farData.RebuildGeneration = farGen;
                if (!_disposed)
                    _readyFarRing.Enqueue(farData);
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[TerrainStreamer3D] Far-ring background task failed: {ex.Message}");
                if (!_disposed)
                {
                    _readyFarRing.Enqueue(new PreparedFarRing
                    {
                        OriginXMeters = targetOx,
                        OriginZMeters = targetOz,
                        HoleRadiusM = holeRadiusM,
                        WeatherResetRevision = weatherResetRevision,
                        RebuildGeneration = farGen,
                        Failed = true,
                        ErrorMessage = ex.Message,
                    });
                }
            }
        });
    }

    public bool TryCompleteStagedFarRing()
    {
        if (!_readyFarRing.TryDequeue(out PreparedFarRing? readyFar))
            return false;

        _farRingInFlight = false;
        if (readyFar.RebuildGeneration != Volatile.Read(ref _rebuildGeneration))
        {
            _farRingDirty = true;
            return true;
        }
        if (readyFar.Failed)
        {
            GD.PrintErr($"[TerrainStreamer3D] Staged far ring build failed: {readyFar.ErrorMessage}");
        }
        else
        {
            ApplyPreparedFarRing(readyFar);
            _farRingInitialized = true;
            if (readyFar.FromCache)
                GD.Print("[TerrainStreamer3D] Loaded far-ring horizon from recent-world cache.");
        }
        return true;
    }

    private PreparedFarRing PrepareFarRingData(
        TerrainField field, double originX, double originZ, float holeRadiusM)
    {
        const int estimatedVerts = 220_000;
        const int estimatedIndices = 1_150_000;
        var verts = new List<Vector3>(estimatedVerts);
        var normals = new List<Vector3>(estimatedVerts);
        var tangents = new List<float>(estimatedVerts * 4);
        var colors = new List<Color>(estimatedVerts);
        var custom0 = new List<float>(estimatedVerts * 4);
        var custom1 = new List<float>(estimatedVerts * 4);
        var custom2 = new List<float>(estimatedVerts * 4);
        var custom3 = new List<float>(estimatedVerts * 4);
        var uvs = new List<Vector2>(estimatedVerts);
        var uvs2 = new List<Vector2>(estimatedVerts);
        var indices = new List<int>(estimatedIndices);

        var ecoCache = new ConcurrentDictionary<(int SubX, int SubZ, bool UseHorizon), FarEcoCellSummary>();

        // Ring 1 (L6 = 1,458 m @ 27 m step, 108x108 cells)
        float[] innerHeights = AddRingGrid(
            field, originX, originZ, ecoCache,
            outerHalfM: FarRing1OuterHalfM, stepM: FarRing1StepM, innerHoleSquareM: 0, innerHoleCircleM: holeRadiusM,
            verts, normals, tangents, colors, custom0, custom1, custom2, custom3, uvs, uvs2, indices,
            out bool[] innerActive);

        // Ring 2 (L7 = 4,374 m @ L3 = 54 m step, 162x162 cells, innerHoleSquareM = 1,350 m)
        float[] outerHeights = AddRingGrid(
            field, originX, originZ, ecoCache,
            outerHalfM: FarRing2OuterHalfM, stepM: FarRing2StepM, innerHoleSquareM: FarRing2InnerSquareHalfM, innerHoleCircleM: holeRadiusM,
            verts, normals, tangents, colors, custom0, custom1, custom2, custom3, uvs, uvs2, indices,
            out bool[] outerActive, skirtDepthM: 96.0f);

        // Ring 3 Distant Cordillera (L9/2 = 19.7 km @ L4 = 162 m step, 244x244 cells, innerHoleSquareM = 4,050 m)
        float[] ring3Heights = AddRingGrid(
            field, originX, originZ, ecoCache,
            outerHalfM: FarRing3OuterHalfM, stepM: FarRing3StepM, innerHoleSquareM: FarRing3InnerSquareHalfM, innerHoleCircleM: 0f,
            verts, normals, tangents, colors, custom0, custom1, custom2, custom3, uvs, uvs2, indices,
            out _, skirtDepthM: 96.0f);

        // Ring 4 Distant Front Range silhouette (58.3 km @ half-L5 spacing)
        AddRingGrid(
            field, originX, originZ, ecoCache,
            outerHalfM: FarRing4OuterHalfM, stepM: FarRing4StepM, innerHoleSquareM: FarRing4InnerSquareHalfM, innerHoleCircleM: 0f,
            verts, normals, tangents, colors, custom0, custom1, custom2, custom3, uvs, uvs2, indices,
            out _, skirtDepthM: 240.0f);

        PrepareFarImpostors(
            field, originX, originZ, ecoCache, innerHeights, innerActive, outerHeights, outerActive,
            out List<Transform3D> coniferTransforms, out List<Color> coniferColors,
            out List<Transform3D> deciduousTransforms, out List<Color> deciduousColors);

        PrepareFarBouldersAndOutcrops(
            field, originX, originZ, holeRadiusM,
            innerHeights, outerHeights, ring3Heights,
            _assets.Boulder01.NativeSizeM, GetFarOutcropAsset().NativeSizeM,
            out List<Transform3D> boulderTransforms,
            out List<Transform3D> outcropTransforms,
            out bool hasCompleteStageBData);

        return new PreparedFarRing
        {
            OriginXMeters = originX,
            OriginZMeters = originZ,
            HoleRadiusM = holeRadiusM,
            HasCompleteStageBData = hasCompleteStageBData,
            Verts = verts.ToArray(),
            Normals = normals.ToArray(),
            Tangents = tangents.ToArray(),
            Colors = colors.ToArray(),
            Custom0 = custom0.ToArray(),
            Custom1 = custom1.ToArray(),
            Custom2 = custom2.ToArray(),
            Custom3 = custom3.ToArray(),
            Uvs = uvs.ToArray(),
            Uvs2 = uvs2.ToArray(),
            Indices = indices.ToArray(),
            TriangleCount = indices.Count / 3,
            ConiferXforms = coniferTransforms,
            ConiferColors = coniferColors,
            DecidXforms = deciduousTransforms,
            DecidColors = deciduousColors,
            BoulderXforms = boulderTransforms,
            OutcropXforms = outcropTransforms,
        };
    }

    private WildernessAssets.MeshAsset GetFarOutcropAsset()
    {
        if (_assets == null || _assets.GraniteOutcropVariants == null || _assets.GraniteOutcropVariants.Length == 0 || _assets.GraniteOutcropVariants[0] == null)
            throw new InvalidOperationException("GraniteOutcropVariants[0] must be loaded for far-ring outcrops.");
        return _assets.GraniteOutcropVariants[0];
    }

    private void ApplyPreparedFarRing(PreparedFarRing prepared)
    {
        ArrayMesh mesh = BuildTerrainArrayMesh(
            prepared.Verts, prepared.Normals, prepared.Tangents, prepared.Colors,
            prepared.Uvs, prepared.Uvs2, prepared.Custom0, prepared.Custom1,
            prepared.Custom2, prepared.Custom3, prepared.Indices);

        _farRingOriginX = prepared.OriginXMeters;
        _farRingOriginZ = prepared.OriginZMeters;
        _farRingBuiltHoleRadiusM = prepared.HoleRadiusM > 0f ? prepared.HoleRadiusM : CurrentFarRingHoleRadiusM;
        _farRingDirty = false;

        var farOffset = new Vector3(
            (float)(_farRingOriginX - OriginXMeters),
            0f,
            (float)(_farRingOriginZ - OriginZMeters));
        SetFarRingPosition(farOffset);
        _coniferImpostors.Position = farOffset;
        _deciduousImpostors.Position = farOffset;

        Mesh? oldFar = _farRingMesh.Mesh;
        _farRingMesh.Mesh = mesh;
        if (oldFar != null && !ReferenceEquals(oldFar, mesh) && IsInstanceValid(oldFar))
            oldFar.Dispose();
        FarRingTriangleCount = prepared.TriangleCount;

        AssignImpostorMultiMesh(
            _coniferImpostors, _assets?.ConiferImpostorMesh,
            prepared.ConiferXforms, prepared.ConiferColors);
        AssignImpostorMultiMesh(
            _deciduousImpostors, _assets?.DeciduousImpostorMesh,
            prepared.DecidXforms, prepared.DecidColors);
        FarConiferImpostorCount = prepared.ConiferXforms.Count;
        FarDeciduousImpostorCount = prepared.DecidXforms.Count;

        ArrayMesh farBoulderMesh = _assets?.FarBoulderProxyMesh
            ?? throw new InvalidOperationException("WildernessAssets.FarBoulderProxyMesh is not initialized.");
        ArrayMesh farOutcropMesh = _assets?.FarOutcropProxyMesh
            ?? throw new InvalidOperationException("WildernessAssets.FarOutcropProxyMesh is not initialized.");

        // Outcrops and boulders are filtered to <= FarRing2OuterHalfM (4,374 m), so only 2 radial splits are reachable.
        RebuildFarRockSectors(
            _farBoulderSectors, farBoulderMesh, prepared.BoulderXforms,
            radialSplitsM: new[] { 486.0f, 1458.0f }, angularSectors: 8, namePrefix: "FarBoulderSector", positionOffset: farOffset);
        RebuildFarRockSectors(
            _farOutcropSectors, farOutcropMesh, prepared.OutcropXforms,
            radialSplitsM: new[] { 486.0f, 1458.0f }, angularSectors: 8, namePrefix: "FarOutcropSector", positionOffset: farOffset);
        FarBoulderCount = prepared.BoulderXforms?.Count ?? 0;
        FarOutcropCount = prepared.OutcropXforms?.Count ?? 0;
        ApplyBoulderLodToFarRing();

        GD.Print($"[TerrainStreamer3D] Far horizon rebuilt (hole={_farRingBuiltHoleRadiusM:F0}m): tris={FarRingTriangleCount}, conifer={FarConiferImpostorCount}, deciduous={FarDeciduousImpostorCount}, boulders={FarBoulderCount}({_farBoulderSectors.Count} sectors, 80-tri proxy), outcrops={FarOutcropCount}({_farOutcropSectors.Count} sectors, 80-tri proxy)");
    }

    private void SetFarRingPosition(Vector3 offset)
    {
        _farRingMesh.Position = offset;
        // The ring selects quads by center. Its nearest corner can be half
        // a diagonal closer. Finish the grass handoff before any overlap.
        int step = _farRingBuiltHoleRadiusM > FarRing2InnerSquareHalfM ? FarRing2StepM : FarRing1StepM;
        float innerEdge = _farRingBuiltHoleRadiusM - step * MathF.Sqrt(0.5f);
        _assets.TerrainMaterial.SetShaderParameter("u_grass_ring", new Vector4(offset.X, offset.Z, innerEdge - CellSpanF, innerEdge));
    }

    private readonly struct FarEcoCellSummary
    {
        public readonly float ConiferLai;
        public readonly float AspenLai;
        public readonly float ConiferMeanHeightM;
        public readonly float AspenMeanHeightM;
        public readonly float GrassCuringFrac;

        public FarEcoCellSummary(
            float coniferLai,
            float aspenLai,
            float coniferMeanHeightM,
            float aspenMeanHeightM,
            float grassCuringFrac)
        {
            ConiferLai = coniferLai;
            AspenLai = aspenLai;
            ConiferMeanHeightM = coniferMeanHeightM;
            AspenMeanHeightM = aspenMeanHeightM;
            GrassCuringFrac = grassCuringFrac;
        }
    }

    private static FarEcoCellSummary SampleCachedFarEco(
        TerrainField terrain,
        ConcurrentDictionary<(int SubX, int SubZ, bool UseHorizon), FarEcoCellSummary> ecoCache,
        int subX,
        int subZ,
        bool useHorizonElevation = false)
        => ecoCache.GetOrAdd((subX, subZ, useHorizonElevation), key =>
        {
            EcoCompactedCellSummary eco = terrain.SampleFarCanopySummary(key.SubX, key.SubZ, key.UseHorizon);
            float subLai = (float)eco.GuildLai[PlantGuild.SubalpineConifer].Index().ToDisplayDouble();
            float pineLai = (float)eco.GuildLai[PlantGuild.MontanePine].Index().ToDisplayDouble();
            float coniferLai = subLai + pineLai;
            float subH = (float)eco.GuildMeanHeightMeters[PlantGuild.SubalpineConifer].Meters().ToDisplayDouble();
            float pineH = (float)eco.GuildMeanHeightMeters[PlantGuild.MontanePine].Meters().ToDisplayDouble();
            float coniferMeanH = coniferLai > 1e-4f
                ? (subLai * subH + pineLai * pineH) / coniferLai
                : MathF.Max(subH, pineH);
            float aspenMeanH = (float)eco.GuildMeanHeightMeters[PlantGuild.QuakingAspen].Meters().ToDisplayDouble();
            return new FarEcoCellSummary(
                coniferLai,
                (float)eco.AspenLai.Index().ToDisplayDouble(),
                coniferMeanH,
                aspenMeanH,
                (float)eco.GrassCuringFrac.ToDisplayDouble());
        });

    private static int AngularSectorIndex(float lx, float lz, int sectorCount)
    {
        float ang = MathF.Atan2(lz, lx);
        if (ang < 0f) ang += MathF.Tau;
        return Math.Clamp((int)(ang / MathF.Tau * sectorCount), 0, sectorCount - 1);
    }

    private static void PrepareFarImpostors(
        TerrainField terrain, double originX, double originZ,
        ConcurrentDictionary<(int SubX, int SubZ, bool UseHorizon), FarEcoCellSummary> ecoCache,
        float[] innerHeights, bool[] innerActive, float[] outerHeights, bool[] outerActive,
        out List<Transform3D> coniferTransforms, out List<Color> coniferColors,
        out List<Transform3D> deciduousTransforms, out List<Color> deciduousColors)
    {
        const int AngularSectors = 8;
        var conifers = new List<Transform3D>(42000);
        var coniferTintList = new List<Color>(42000);
        var deciduous = new List<Transform3D>(8000);
        var deciduousTintList = new List<Color>(8000);

        const int innerCells = FarRing1Cells;
        const int innerVSide = FarRing1VSide;
        const float innerOuter = FarRing1OuterHalfM;
        const float innerStep = FarRing1StepM;
        const int outerCells = FarRing2Cells;
        const int outerVSide = FarRing2VSide;
        const float outerOuter = FarRing2OuterHalfM;
        const float outerStep = FarRing2StepM;
        const float innerSquareHalfM = FarRing2InnerSquareHalfM;

        float SampleRingHeight(float sx, float sz)
        {
            if (MathF.Abs(sx) < innerSquareHalfM && MathF.Abs(sz) < innerSquareHalfM)
                return SampleGridTriangleHeight(innerHeights, innerVSide, innerOuter, innerStep, sx, sz);
            if (MathF.Abs(sx) < innerOuter && MathF.Abs(sz) < innerOuter)
            {
                int iIx = Math.Clamp((int)MathF.Floor((sx + innerOuter) / innerStep), 0, innerCells - 1);
                int iIz = Math.Clamp((int)MathF.Floor((sz + innerOuter) / innerStep), 0, innerCells - 1);
                int oIx = Math.Clamp((int)MathF.Floor((sx + outerOuter) / outerStep), 0, outerCells - 1);
                int oIz = Math.Clamp((int)MathF.Floor((sz + outerOuter) / outerStep), 0, outerCells - 1);
                bool inAct = innerActive[iIz * innerCells + iIx];
                bool outAct = outerActive[oIz * outerCells + oIx];
                float innerY = SampleGridTriangleHeight(innerHeights, innerVSide, innerOuter, innerStep, sx, sz);
                float outerY = SampleGridTriangleHeight(outerHeights, outerVSide, outerOuter, outerStep, sx, sz);
                // In the Ring 1/2 overlap collar, pick whichever active mesh sits visibly higher so impostors are never buried.
                if (inAct && (!outAct || innerY >= outerY))
                    return innerY;
                return outerY;
            }
            return SampleGridTriangleHeight(outerHeights, outerVSide, outerOuter, outerStep, sx, sz);
        }

        void PopulateRing(float spacingM, float minDistM, float maxDistM, int bandConiferCap, int bandDeciduousCap, float maxLambda, ulong ringSalt)
        {
            int minIx = (int)MathF.Floor((float)(originX - maxDistM) / spacingM);
            int maxIx = (int)MathF.Ceiling((float)(originX + maxDistM) / spacingM);
            int minIz = (int)MathF.Floor((float)(originZ - maxDistM) / spacingM);
            int maxIz = (int)MathF.Ceiling((float)(originZ + maxDistM) / spacingM);
            float minSq = minDistM * minDistM;
            float maxSq = maxDistM * maxDistM;
            float cellMinR = MathF.Max(0.0f, minDistM - spacingM);
            float cellMaxR = maxDistM + spacingM;
            float cellMinSq = cellMinR * cellMinR;
            float cellMaxSq = cellMaxR * cellMaxR;
            float minSep = MathF.Min(1.35f, 0.18f * spacingM);
            float minSepSq = minSep * minSep;
            int rowCount = maxIz - minIz + 1;
            var rowConifers = new List<(Transform3D Xf, Color Col, uint Prio, int Sec)>?[rowCount];
            var rowDeciduous = new List<(Transform3D Xf, Color Col, uint Prio, int Sec)>?[rowCount];

            Parallel.For(0, rowCount, rowIdx =>
            {
                int iz = minIz + rowIdx;
                List<(Transform3D Xf, Color Col, uint Prio, int Sec)>? localConifers = null;
                List<(Transform3D Xf, Color Col, uint Prio, int Sec)>? localDeciduous = null;
                int lastSubX = int.MinValue;
                int lastSubZ = int.MinValue;
                FarEcoCellSummary lastEco = default;
                Span<float> placedLx = stackalloc float[FarRingSpatialDistribution.AreaScaledMaxSlotsPerCell];
                Span<float> placedLz = stackalloc float[FarRingSpatialDistribution.AreaScaledMaxSlotsPerCell];

                for (int ix = minIx; ix <= maxIx; ix++)
                {
                    double cx = (ix + 0.5) * spacingM;
                    double cz = (iz + 0.5) * spacingM;
                    float clx = (float)(cx - originX);
                    float clz = (float)(cz - originZ);
                    float cellDistSq = clx * clx + clz * clz;
                    if (cellDistSq < cellMinSq || cellDistSq > cellMaxSq)
                        continue;

                    int subX = WorldGrid.WorldToCoord(WorldGridLevel.L3, Meter.Create(cx));
                    int subZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, Meter.Create(cz));
                    if (subX != lastSubX || subZ != lastSubZ)
                    {
                        lastSubX = subX;
                        lastSubZ = subZ;
                        lastEco = SampleCachedFarEco(terrain, ecoCache, subX, subZ);
                    }
                    float totalTreeLai = lastEco.ConiferLai + lastEco.AspenLai;
                    if (totalTreeLai <= 0.05f)
                        continue;

                    // Inhomogeneous 2D spatial Poisson point process thinned by exact point surface and slope.
                    float cellCanopyClosure = 1.0f - MathF.Exp(-FarRingSpatialDistribution.CanopyClosureDecayPerLai * totalTreeLai);
                    float cellLambda = FarRingSpatialDistribution.ComputeCellLambdaForSpacing(totalTreeLai, spacingM, maxLambda: maxLambda);
                    int kCount = FarRingSpatialDistribution.SamplePoissonSlotCount(
                        ringSalt, ix, iz, cellLambda, FarRingSpatialDistribution.AreaScaledMaxSlotsPerCell, maxLambda);
                    if (kCount == 0)
                        continue;

                    int placedCount = 0;
                    for (uint slot = 0; slot < (uint)kCount; slot++)
                    {
                        (float ux, float uz) = FarRingSpatialDistribution.SampleCellSlotOffset(ringSalt, ix, iz, slot);
                        double wx = (ix + (double)ux) * spacingM;
                        double wz = (iz + (double)uz) * spacingM;

                        float lx = (float)(wx - originX);
                        float lz = (float)(wz - originZ);
                        float distSq = lx * lx + lz * lz;
                        if (distSq < minSq || distSq >= maxSq)
                            continue;

                        bool tooClose = false;
                        for (int m = 0; m < placedCount; m++)
                        {
                            float dx = lx - placedLx[m];
                            float dz = lz - placedLz[m];
                            if (dx * dx + dz * dz < minSepSq)
                            {
                                tooClose = true;
                                break;
                            }
                        }
                        if (tooClose)
                            continue;

                        FarEcoCellSummary pointEco = lastEco;
                        int ptSubX = WorldGrid.WorldToCoord(WorldGridLevel.L3, Meter.Create(wx));
                        int ptSubZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, Meter.Create(wz));
                        if (ptSubX != lastSubX || ptSubZ != lastSubZ)
                            pointEco = SampleCachedFarEco(terrain, ecoCache, ptSubX, ptSubZ);
                        float ptTotalTreeLai = pointEco.ConiferLai + pointEco.AspenLai;
                        if (ptTotalTreeLai <= 0.05f)
                            continue;

                        float meshY;
                        float gx;
                        float gz;
                        if (MathF.Abs(lx) < innerSquareHalfM && MathF.Abs(lz) < innerSquareHalfM)
                        {
                            // innerHeights covers the full Ring 1 grid even inside the carved terrain hole,
                            // keeping GPU impostor handoff smooth across every View Distance setting.
                            meshY = SampleGridTriangleHeightAndSlope(innerHeights, innerVSide, innerOuter, innerStep, lx, lz, out gx, out gz);
                        }
                        else if (MathF.Abs(lx) < innerOuter && MathF.Abs(lz) < innerOuter)
                        {
                            int iIx = Math.Clamp((int)MathF.Floor((lx + innerOuter) / innerStep), 0, innerCells - 1);
                            int iIz = Math.Clamp((int)MathF.Floor((lz + innerOuter) / innerStep), 0, innerCells - 1);
                            int oIx = Math.Clamp((int)MathF.Floor((lx + outerOuter) / outerStep), 0, outerCells - 1);
                            int oIz = Math.Clamp((int)MathF.Floor((lz + outerOuter) / outerStep), 0, outerCells - 1);
                            bool inAct = innerActive[iIz * innerCells + iIx];
                            bool outAct = outerActive[oIz * outerCells + oIx];
                            float innerY = SampleGridTriangleHeightAndSlope(innerHeights, innerVSide, innerOuter, innerStep, lx, lz, out float igx, out float igz);
                            float outerY = SampleGridTriangleHeightAndSlope(outerHeights, outerVSide, outerOuter, outerStep, lx, lz, out float ogx, out float ogz);
                            // Place impostors on whichever active ring surface is visibly higher in the overlap collar.
                            if (inAct && (!outAct || innerY >= outerY))
                            {
                                meshY = innerY;
                                gx = igx;
                                gz = igz;
                            }
                            else
                            {
                                meshY = outerY;
                                gx = ogx;
                                gz = ogz;
                            }
                        }
                        else if (MathF.Abs(lx) < outerOuter && MathF.Abs(lz) < outerOuter)
                        {
                            meshY = SampleGridTriangleHeightAndSlope(outerHeights, outerVSide, outerOuter, outerStep, lx, lz, out gx, out gz);
                        }
                        else
                        {
                            continue;
                        }

                        float slopePct = MathF.Sqrt(gx * gx + gz * gz) * 100.0f;
                        if (slopePct >= 65.0f)
                            continue;

                        Meter impXm = Meter.Create(wx);
                        Meter impZm = Meter.Create(wz);
                        byte surf = EncodeSurface(terrain.SampleMacroSurfaceAt(impXm, impZm));
                        if (surf == SurfSnow || surf == SurfRock || surf == SurfSand || surf == SurfRoad || surf == SurfMud)
                            continue;
                        if (!(surf == SurfGrass || surf == SurfDirt || surf == SurfGravel))
                            continue;

                        // Suppress isolated ridge-crest trees on exposed high-altitude wind-scoured convexities.
                        float elevAsl = ToEffectiveAslM(terrain, meshY);
                        if (elevAsl > 3260.0f)
                        {
                            float probeM = (MathF.Abs(lx) < innerSquareHalfM && MathF.Abs(lz) < innerSquareHalfM) ? innerStep : outerStep;
                            float hN = SampleRingHeight(lx, lz - probeM);
                            float hS = SampleRingHeight(lx, lz + probeM);
                            float hE = SampleRingHeight(lx + probeM, lz);
                            float hW = SampleRingHeight(lx - probeM, lz);
                            float laplacian = (hN + hS + hE + hW) * 0.25f - meshY;
                            if (laplacian < -1.2f)
                                continue;
                        }

                        float ptCanopyClosure = 1.0f - MathF.Exp(-FarRingSpatialDistribution.CanopyClosureDecayPerLai * ptTotalTreeLai);
                        float closureScale = cellCanopyClosure > 1e-4f ? Math.Clamp(ptCanopyClosure / cellCanopyClosure, 0.0f, 1.0f) : 0.0f;
                        float surfFactor = surf == SurfDirt ? 1.0f
                            : surf == SurfGrass ? 0.84f
                            : 0.34f * (1.0f - GodotMath.SmoothStep01(34.0f, 58.0f, slopePct));
                        float slopeFactor = 1.0f - 0.45f * GodotMath.SmoothStep01(38.0f, 65.0f, slopePct);
                        float acceptProb = Math.Clamp(closureScale * surfFactor * slopeFactor, 0.0f, 1.0f);

                        float rollAccept = FarRingSpatialDistribution.SampleThinningRoll(ringSalt, ix, iz, slot, 2u);
                        if (rollAccept >= acceptProb)
                            continue;

                        if (placedCount < placedLx.Length)
                        {
                            placedLx[placedCount] = lx;
                            placedLz[placedCount] = lz;
                            placedCount++;
                        }

                        float rollSpecies = FarRingSpatialDistribution.SampleThinningRoll(ringSalt, ix, iz, slot, 3u);
                        float aspenShare = Math.Clamp(pointEco.AspenLai / ptTotalTreeLai, 0.0f, 1.0f);
                        bool isDeciduous = surf != SurfGravel && slopePct < 26.0f && aspenShare > 0.02f && rollSpecies < aspenShare;

                        float rollHeight = FarRingSpatialDistribution.SampleThinningRoll(ringSalt, ix, iz, slot, 4u);
                        float rollYaw = FarRingSpatialDistribution.SampleThinningRoll(ringSalt, ix, iz, slot, 5u) * MathF.Tau;
                        float radialScale = 0.94f + FarRingSpatialDistribution.SampleThinningRoll(ringSalt, ix, iz, slot, 6u) * 0.12f;

                        // Drive stand height directly from EcoCompactedCellSummary guild mean height.
                        float guildMeanH = isDeciduous
                            ? (pointEco.AspenMeanHeightM > 1.0f ? pointEco.AspenMeanHeightM : 9.5f)
                            : (pointEco.ConiferMeanHeightM > 1.0f ? pointEco.ConiferMeanHeightM : 12.0f);
                        float heightDispersion = 0.68f + rollHeight * 0.68f;
                        if (!isDeciduous && rollHeight > 0.90f)
                            heightDispersion += ((rollHeight - 0.90f) / 0.10f) * 0.16f;
                        float treeHeightM = guildMeanH * heightDispersion * (surf == SurfGravel ? 0.58f : 1.0f);
                        treeHeightM = Math.Clamp(treeHeightM, 2.2f, 23.0f);

                        float slopeSink = MathF.Min(1.2f, slopePct * 0.025f);
                        Basis basis = Basis.FromEuler(new Vector3(0f, rollYaw, 0f)).Scaled(
                            new Vector3(treeHeightM * radialScale, treeHeightM, treeHeightM * radialScale));
                        var xform = new Transform3D(basis, new Vector3(lx, meshY - 0.65f - slopeSink, lz));

                        uint tintHash = (uint)FarRingSpatialDistribution.HashFarImpostor(ringSalt, ix, iz, slot, 7u);
                        uint priority = (uint)FarRingSpatialDistribution.HashFarImpostor(ringSalt, ix, iz, slot, 8u);
                        int sector = AngularSectorIndex(lx, lz, AngularSectors);
                        if (isDeciduous)
                        {
                            localDeciduous ??= new List<(Transform3D, Color, uint, int)>(16);
                            localDeciduous.Add((xform, AspenImpostorVariant(tintHash), priority, sector));
                        }
                        else
                        {
                            localConifers ??= new List<(Transform3D, Color, uint, int)>(64);
                            Color tint = ComputeConiferImpostorTint(tintHash, pointEco.GrassCuringFrac);
                            int atlasRow = treeHeightM < ConiferSaplingHeightM && (tintHash & 1u) == 0u
                                ? 3 : (int)((tintHash >> 2) % 3u);
                            tint.A = (atlasRow + 0.5f) * 0.25f;
                            localConifers.Add((xform, tint, priority, sector));
                        }
                    }
                }

                rowConifers[rowIdx] = localConifers;
                rowDeciduous[rowIdx] = localDeciduous;
            });

            // Sector-partitioned deterministic hash-priority budgeting guarantees balanced 360-degree coverage.
            static void EmitBalancedSectors(
                List<(Transform3D Xf, Color Col, uint Prio, int Sec)>?[] rows,
                int bandCap,
                List<Transform3D> dstXforms,
                List<Color> dstColors)
            {
                var sectorBuckets = new List<(Transform3D Xf, Color Col, uint Prio)>?[AngularSectors];
                for (int r = 0; r < rows.Length; r++)
                {
                    var rowList = rows[r];
                    if (rowList == null) continue;
                    for (int k = 0; k < rowList.Count; k++)
                    {
                        var item = rowList[k];
                        var secList = sectorBuckets[item.Sec];
                        if (secList == null)
                        {
                            secList = new List<(Transform3D, Color, uint)>(256);
                            sectorBuckets[item.Sec] = secList;
                        }
                        secList.Add((item.Xf, item.Col, item.Prio));
                    }
                }

                int perSectorCap = Math.Max(1, bandCap / AngularSectors);
                for (int s = 0; s < AngularSectors; s++)
                {
                    var list = sectorBuckets[s];
                    if (list == null || list.Count == 0) continue;
                    int take = list.Count;
                    if (take > perSectorCap)
                    {
                        list.Sort((a, b) => a.Prio.CompareTo(b.Prio));
                        take = perSectorCap;
                    }
                    for (int k = 0; k < take; k++)
                    {
                        dstXforms.Add(list[k].Xf);
                        dstColors.Add(list[k].Col);
                    }
                }
            }

            EmitBalancedSectors(rowConifers, bandConiferCap, conifers, coniferTintList);
            EmitBalancedSectors(rowDeciduous, bandDeciduousCap, deciduous, deciduousTintList);
        }

        // Three concentric impostor rings spanning 120 m out to 2,600 m (area-scaled Poisson intensity across bands). [D]
        PopulateRing(6.2f, 120.0f, 729.0f, bandConiferCap: 28000, bandDeciduousCap: 5000, maxLambda: 2.2f, 0x496D703036325F31UL);
        PopulateRing(9.0f, 729.0f, 1458.0f, bandConiferCap: 24000, bandDeciduousCap: 4000, maxLambda: 4.5f, 0x496D703131305F32UL);
        PopulateRing(14.5f, 1458.0f, 2600.0f, bandConiferCap: 10000, bandDeciduousCap: 1600, maxLambda: 8.0f, 0x496D703137355F33UL);

        coniferTransforms = conifers;
        coniferColors = coniferTintList;
        deciduousTransforms = deciduous;
        deciduousColors = deciduousTintList;
    }

    private static Vector3 RockScale(Vector3 size, float diameter, float height)
    {
        if (size.X <= 0f || size.Y <= 0f || size.Z <= 0f)
            throw new InvalidOperationException($"Degenerate rock mesh bounds {size}.");
        return new Vector3(diameter / size.X, height / size.Y, diameter / size.Z);
    }

    private static void PrepareFarBouldersAndOutcrops(
        TerrainField terrain, double originX, double originZ, float holeRadiusM,
        float[] ring1Heights, float[] ring2Heights, float[] ring3Heights,
        Vector3 boulderSize, Vector3 outcropSize,
        out List<Transform3D> boulderTransforms,
        out List<Transform3D> outcropTransforms,
        out bool hasCompleteStageBData)
    {
        var boulders = new List<Transform3D>(4096);
        var outcrops = new List<Transform3D>(4096);

        bool TrySampleFarHeightAndSlope(float lx, float lz, out float meshY, out float gx, out float gz)
        {
            float absX = MathF.Abs(lx);
            float absZ = MathF.Abs(lz);
            if (absX < FarRing2InnerSquareHalfM && absZ < FarRing2InnerSquareHalfM)
            {
                meshY = SampleGridTriangleHeightAndSlope(ring1Heights, FarRing1VSide, FarRing1OuterHalfM, FarRing1StepM, lx, lz, out gx, out gz);
                return true;
            }
            // Ring 2 covers up to FarRing2OuterHalfM (4,374 m) at 54 m resolution before handing off to Ring 3.
            if (absX < FarRing2OuterHalfM && absZ < FarRing2OuterHalfM)
            {
                meshY = SampleGridTriangleHeightAndSlope(ring2Heights, FarRing2VSide, FarRing2OuterHalfM, FarRing2StepM, lx, lz, out gx, out gz);
                return true;
            }
            if (absX < FarRing3OuterHalfM && absZ < FarRing3OuterHalfM)
            {
                meshY = SampleGridTriangleHeightAndSlope(ring3Heights, FarRing3VSide, FarRing3OuterHalfM, FarRing3StepM, lx, lz, out gx, out gz);
                return true;
            }
            meshY = gx = gz = 0f;
            return false;
        }

        // A horizon build must never solve a new basin. Only project resident
        // deposits large enough to resolve at this distance [D].
        StageBCoverageManager stageB = terrain.StageBCoverage;
        int x0 = WorldGrid.WorldToCoord(WorldGridLevel.L3, Meter.Create(originX));
        int z0 = WorldGrid.WorldToCoord(WorldGridLevel.L3, Meter.Create(originZ));
        const int extent = FarRing2OuterHalfM / CellSpanM + 1;
        bool missingNearStageB = false;
        const int nearCacheCheckRadius = 6;

        for (int iz = z0 - extent; iz <= z0 + extent; iz++)
        {
            for (int ix = x0 - extent; ix <= x0 + extent; ix++)
            {
                if (!stageB.TryGetL3Container(ix, iz, out StageBL3Container? cell) || cell == null)
                {
                    if (Math.Abs(ix - x0) <= nearCacheCheckRadius && Math.Abs(iz - z0) <= nearCacheCheckRadius)
                        missingNearStageB = true;
                    continue;
                }
                foreach (RockDeposit deposit in cell.Rocks)
                {
                    GeologyBuriedBoulder block = deposit.Block;
                    float lx = (float)(block.XMeters.Meters().ToDisplayDouble() - originX);
                    float lz = (float)(block.ZMeters.Meters().ToDisplayDouble() - originZ);
                    float distance = MathF.Sqrt(lx * lx + lz * lz);
                    float span = 2f * (float)block.RadiusMeters.Meters().ToDisplayDouble();
                    if (distance < holeRadiusM + 48f || distance > FarRing2OuterHalfM || span < distance / 600f) continue;
                    if (!TrySampleFarHeightAndSlope(lx, lz, out float ground, out float gx, out float gz)) continue;

                    float height = (float)block.HeightMeters.Meters().ToDisplayDouble();
                    float burial = (float)block.BurialMeters.Meters().ToDisplayDouble();
                    bool massive = span > 4f;
                    Vector3 scale = RockScale(massive ? outcropSize : boulderSize, span, height);
                    // Partially align rock bases with the far terrain slope so boulders seat naturally on hillsides.
                    Vector3 slopeNormal = SlopeToNormal(gx * 0.45f, gz * 0.45f);
                    Quaternion slopeTilt = new Quaternion(Vector3.Up, slopeNormal);
                    var basis = new Basis(slopeTilt)
                        * new Basis(Vector3.Up, (float)deposit.Parent.StrikeRad.Radians().ToDisplayDouble())
                        * Basis.Identity.Scaled(scale);
                    (massive ? outcrops : boulders).Add(new Transform3D(basis, new Vector3(lx, ground - burial, lz)));
                }
            }
        }

        hasCompleteStageBData = !missingNearStageB;
        boulderTransforms = boulders;
        outcropTransforms = outcrops;
    }

    private void RebuildFarRockSectors(
        List<MultiMeshInstance3D> sectors,
        Mesh? proxyMesh,
        List<Transform3D>? xforms,
        float[] radialSplitsM,
        int angularSectors,
        string namePrefix,
        Vector3 positionOffset)
    {
        for (int i = 0; i < sectors.Count; i++)
        {
            if (GodotObject.IsInstanceValid(sectors[i]))
                sectors[i].QueueFree();
        }
        sectors.Clear();

        if (proxyMesh == null || xforms == null || xforms.Count == 0)
            return;

        int radialBands = radialSplitsM.Length + 1;
        int totalBuckets = radialBands * angularSectors;
        var buckets = new List<Transform3D>?[totalBuckets];

        for (int i = 0; i < xforms.Count; i++)
        {
            Transform3D xf = xforms[i];
            Vector3 p = xf.Origin;
            float dist = MathF.Sqrt(p.X * p.X + p.Z * p.Z);
            int rBand = 0;
            while (rBand < radialSplitsM.Length && dist >= radialSplitsM[rBand])
                rBand++;
            int aSec = AngularSectorIndex(p.X, p.Z, angularSectors);
            int bIdx = rBand * angularSectors + aSec;
            var bucketList = buckets[bIdx];
            if (bucketList == null)
            {
                bucketList = new List<Transform3D>(64);
                buckets[bIdx] = bucketList;
            }
            bucketList.Add(xf);
        }

        Aabb meshAabb = proxyMesh.GetAabb();
        Vector3 mMin = meshAabb.Position;
        Vector3 mMax = meshAabb.Position + meshAabb.Size;
        Vector3[] localCorners =
        {
            new(mMin.X, mMin.Y, mMin.Z), new(mMax.X, mMin.Y, mMin.Z),
            new(mMin.X, mMax.Y, mMin.Z), new(mMax.X, mMax.Y, mMin.Z),
            new(mMin.X, mMin.Y, mMax.Z), new(mMax.X, mMin.Y, mMax.Z),
            new(mMin.X, mMax.Y, mMax.Z), new(mMax.X, mMax.Y, mMax.Z),
        };

        for (int bIdx = 0; bIdx < totalBuckets; bIdx++)
        {
            List<Transform3D>? list = buckets[bIdx];
            if (list == null || list.Count == 0)
                continue;

            var mm = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                UseColors = false,
                Mesh = proxyMesh,
                InstanceCount = list.Count,
            };

            Vector3 bMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            Vector3 bMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            for (int i = 0; i < list.Count; i++)
            {
                Transform3D xf = list[i];
                mm.SetInstanceTransform(i, xf);
                for (int c = 0; c < 8; c++)
                {
                    Vector3 wp = xf * localCorners[c];
                    if (wp.X < bMin.X) bMin.X = wp.X;
                    if (wp.Y < bMin.Y) bMin.Y = wp.Y;
                    if (wp.Z < bMin.Z) bMin.Z = wp.Z;
                    if (wp.X > bMax.X) bMax.X = wp.X;
                    if (wp.Y > bMax.Y) bMax.Y = wp.Y;
                    if (wp.Z > bMax.Z) bMax.Z = wp.Z;
                }
            }

            var tightAabb = new Aabb(bMin, (bMax - bMin).Max(new Vector3(0.5f, 0.5f, 0.5f)));
            var mmi = new MultiMeshInstance3D
            {
                Name = $"{namePrefix}_{bIdx}",
                Multimesh = mm,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                CustomAabb = tightAabb,
                Position = positionOffset,
                Visible = true,
            };
            AddChild(mmi);
            sectors.Add(mmi);
        }
    }

    private static void AssignImpostorMultiMesh(
        MultiMeshInstance3D? mmi, ArrayMesh? mesh, List<Transform3D> xforms, List<Color> colors)
    {
        if (mmi == null)
            return;
        if (mesh == null || xforms.Count == 0)
        {
            MultiMesh? cleared = mmi.Multimesh;
            mmi.Visible = false;
            mmi.Multimesh = null!;
            if (cleared != null && GodotObject.IsInstanceValid(cleared))
                cleared.Dispose();
            return;
        }

        var mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            Mesh = mesh,
            InstanceCount = xforms.Count,
        };
        Vector3 minPt = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        Vector3 maxPt = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
        const float maxCanopyRadiusPadM = 14.0f;
        const float maxCanopyHeightPadM = 26.0f;

        for (int i = 0; i < xforms.Count; i++)
        {
            Transform3D xf = xforms[i];
            mm.SetInstanceTransform(i, xf);
            mm.SetInstanceColor(i, colors[i]);
            Vector3 p = xf.Origin;
            if (p.X < minPt.X) minPt.X = p.X;
            if (p.Y < minPt.Y) minPt.Y = p.Y;
            if (p.Z < minPt.Z) minPt.Z = p.Z;
            if (p.X > maxPt.X) maxPt.X = p.X;
            if (p.Y > maxPt.Y) maxPt.Y = p.Y;
            if (p.Z > maxPt.Z) maxPt.Z = p.Z;
        }

        MultiMesh? oldMm = mmi.Multimesh;
        mmi.Multimesh = mm;
        if (oldMm != null && !ReferenceEquals(oldMm, mm) && GodotObject.IsInstanceValid(oldMm))
            oldMm.Dispose();

        Vector3 aabbMin = minPt - new Vector3(maxCanopyRadiusPadM, 2.0f, maxCanopyRadiusPadM);
        Vector3 aabbMax = maxPt + new Vector3(maxCanopyRadiusPadM, maxCanopyHeightPadM, maxCanopyRadiusPadM);
        mmi.CustomAabb = new Aabb(aabbMin, (aabbMax - aabbMin).Max(new Vector3(1f, 1f, 1f)));
        mmi.Visible = true;
    }

    private static float[] AddRingGrid(
        TerrainField field, double originX, double originZ,
        ConcurrentDictionary<(int SubX, int SubZ, bool UseHorizon), FarEcoCellSummary> ecoCache,
        int outerHalfM, int stepM, int innerHoleSquareM, float innerHoleCircleM,
        List<Vector3> verts, List<Vector3> normals, List<float> tangents,
        List<Color> colors, List<float> custom0, List<float> custom1, List<float> custom2, List<float> custom3,
        List<Vector2> uvs, List<Vector2> uvs2,
        List<int> indices, out bool[] active, float skirtDepthM = FarRingSkirtDepthM)
    {
        int cells = (outerHalfM * 2) / stepM;
        int vSide = cells + 1;
        int vertCount = vSide * vSide;
        var gridHeights = new float[vertCount];
        int hSide = vSide + 2;
        var paddedHeights = new float[hSide * hSide];
        var paddedSurfs = new byte[hSide * hSide];
        bool nonSolvingHorizon = outerHalfM > 5000;
        bool ultraFarSilhouette = outerHalfM > 25000;
        Meter horizonStepM = Meter.Create(MathF.Min(stepM * 0.25f, 180.0f));

        Parallel.For(0, hSide, hz =>
        {
            double wz = originZ - outerHalfM + (hz - 1) * stepM;
            Meter zm = Meter.Create(wz);
            int row = hz * hSide;
            for (int hx = 0; hx < hSide; hx++)
            {
                double wx = originX - outerHalfM + (hx - 1) * stepM;
                Meter xm = Meter.Create(wx);
                if (nonSolvingHorizon)
                {
                    paddedHeights[row + hx] = (float)field.SampleHorizonElevationMeters(xm, zm).Meters().ToDisplayDouble();
                    paddedSurfs[row + hx] = EncodeSurface(field.SampleHorizonSurfaceAt(xm, zm, horizonStepM));
                }
                else
                {
                    paddedHeights[row + hx] = (float)field.SampleMacroElevationMeters(xm, zm).Meters().ToDisplayDouble();
                    paddedSurfs[row + hx] = EncodeSurface(field.SampleMacroSurfaceAt(xm, zm));
                }
            }
        });

        // Precompute active quads and mark referenced vertices so dead hole vertices are never emitted.
        active = new bool[cells * cells];
        var usedVert = new bool[vertCount];
        for (int iz = 0; iz < cells; iz++)
        {
            float cz = -outerHalfM + (iz + 0.5f) * stepM;
            for (int ix = 0; ix < cells; ix++)
            {
                float cx = -outerHalfM + (ix + 0.5f) * stepM;
                bool skip = (innerHoleSquareM > 0 && MathF.Abs(cx) < innerHoleSquareM && MathF.Abs(cz) < innerHoleSquareM)
                    || (innerHoleCircleM > 0f && cx * cx + cz * cz < innerHoleCircleM * innerHoleCircleM);
                if (skip) continue;

                active[iz * cells + ix] = true;
                int v00 = iz * vSide + ix;
                usedVert[v00] = true;
                usedVert[v00 + 1] = true;
                usedVert[v00 + vSide] = true;
                usedVert[v00 + vSide + 1] = true;
            }
        }

        var vertRemap = new int[vertCount];
        int activeVertCount = 0;
        for (int i = 0; i < vertCount; i++)
        {
            if (usedVert[i])
                vertRemap[i] = activeVertCount++;
            else
                vertRemap[i] = -1;
        }

        int baseVert = verts.Count;
        var ringVerts = new Vector3[activeVertCount];
        var ringNormals = new Vector3[activeVertCount];
        var ringTangents = new float[activeVertCount * 4];
        var ringColors = new Color[activeVertCount];
        var ringCustom0 = new float[activeVertCount * 4];
        var ringCustom1 = new float[activeVertCount * 4];
        var ringCustom2 = new float[activeVertCount * 4];
        var ringCustom3 = new float[activeVertCount * 4];
        var ringUvs = new Vector2[activeVertCount];
        var ringUvs2 = new Vector2[activeVertCount];
        float invTwoStepM = 1.0f / (2.0f * stepM);

        Parallel.For(0, vSide, iz =>
        {
            double lz = -outerHalfM + iz * stepM;
            double wz = originZ + lz;
            int hRow = (iz + 1) * hSide;
            int hRowUp = (iz + 2) * hSide;
            int hRowDn = iz * hSide;
            int vRow = iz * vSide;
            int lastSubX = int.MinValue;
            int lastSubZ = int.MinValue;
            FarEcoCellSummary lastEco = default;

            for (int ix = 0; ix < vSide; ix++)
            {
                int gridIdx = vRow + ix;
                int hx = ix + 1;
                float macroY = paddedHeights[hRow + hx];
                // Keep true undepressed macro height in gridHeights for impostor and rock placement.
                gridHeights[gridIdx] = macroY;

                int dstIdx = vertRemap[gridIdx];
                if (dstIdx < 0)
                    continue;

                double lx = -outerHalfM + ix * stepM;
                double wx = originX + lx;
                float y = macroY;
                if (innerHoleCircleM > 0f && innerHoleCircleM < outerHalfM)
                {
                    float rSq = (float)(lx * lx + lz * lz);
                    float depressOuterM = innerHoleCircleM + MathF.Max(44.0f, stepM * 1.5f);
                    if (rSq < depressOuterM * depressOuterM)
                    {
                        float rDist = MathF.Sqrt(rSq);
                        y -= 3.5f * (1.0f - GodotMath.SmoothStep01(innerHoleCircleM + 8.0f, depressOuterM, rDist));
                    }
                }
                float gx = (paddedHeights[hRow + hx + 1] - paddedHeights[hRow + hx - 1]) * invTwoStepM;
                float gz = (paddedHeights[hRowUp + hx] - paddedHeights[hRowDn + hx]) * invTwoStepM;

                ringVerts[dstIdx] = new Vector3((float)lx, y, (float)lz);
                ringNormals[dstIdx] = new Vector3(-gx, 1.0f, -gz).Normalized();
                Vector3 tan = new Vector3(1.0f, gx, 0.0f).Normalized();
                int idx4 = dstIdx * 4;
                ringTangents[idx4 + 0] = tan.X;
                ringTangents[idx4 + 1] = tan.Y;
                ringTangents[idx4 + 2] = tan.Z;
                ringTangents[idx4 + 3] = -1.0f;

                ringUvs[dstIdx] = new Vector2((float)(wx / 8.0), (float)(wz / 8.0));

                Meter farXm = Meter.Create(wx);
                Meter farZm = Meter.Create(wz);
                int subX = WorldGrid.WorldToCoord(WorldGridLevel.L3, farXm);
                int subZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, farZm);
                if (ultraFarSilhouette)
                {
                    subX = WorldGrid.WorldToCoord(WorldGridLevel.L5, farXm) * WorldGrid.L3PerL5Axis;
                    subZ = WorldGrid.WorldToCoord(WorldGridLevel.L5, farZm) * WorldGrid.L3PerL5Axis;
                }
                if (subX != lastSubX || subZ != lastSubZ)
                {
                    lastSubX = subX;
                    lastSubZ = subZ;
                    lastEco = SampleCachedFarEco(field, ecoCache, subX, subZ, nonSolvingHorizon);
                }

                float coniferCover = 1.0f - MathF.Exp(-0.52f * lastEco.ConiferLai);
                float totalCanopyCover = 1.0f - MathF.Exp(-0.46f * (lastEco.ConiferLai + lastEco.AspenLai));
                float canopyShade = Math.Clamp(0.68f * totalCanopyCover, 0.0f, 0.85f);
                float contactAo = Math.Clamp(1.0f - 0.20f * coniferCover, 0.72f, 1.0f);
                ringUvs2[dstIdx] = new Vector2(contactAo, canopyShade);

                SurfaceWeightsFromByte(paddedSurfs[hRow + hx], out Color centerW0, out Color centerW1);
                SurfaceWeightsFromByte(paddedSurfs[hRow + hx + 1], out Color eastW0, out Color eastW1);
                SurfaceWeightsFromByte(paddedSurfs[hRow + hx - 1], out Color westW0, out Color westW1);
                SurfaceWeightsFromByte(paddedSurfs[hRowUp + hx], out Color southW0, out Color southW1);
                SurfaceWeightsFromByte(paddedSurfs[hRowDn + hx], out Color northW0, out Color northW1);
                Color w0 = (centerW0 * 2.0f + eastW0 + westW0 + southW0 + northW0) / 6.0f;
                Color w1 = (centerW1 * 2.0f + eastW1 + westW1 + southW1 + northW1) / 6.0f;

                ringColors[dstIdx] = w0;
                ringCustom0[idx4 + 0] = w1.R;
                ringCustom0[idx4 + 1] = w1.G;
                ringCustom0[idx4 + 2] = w1.B;
                ringCustom0[idx4 + 3] = w1.A;

                ringCustom1[idx4 + 0] = 6.0f; // outside near-surface wetness blend
                ringCustom1[idx4 + 1] = Math.Clamp(coniferCover * 0.34f, 0.0f, 0.45f); // canopy_deficit
                ringCustom1[idx4 + 2] = Math.Clamp(coniferCover * 0.08f, 0.0f, 0.14f); // berm_gain
                ringCustom1[idx4 + 3] = 1.0f;                                          // emergent_drift_mult

                // CUSTOM3.x = trunk radiative melt proximity under conifer canopy.
                ringCustom3[idx4 + 0] = Math.Clamp(coniferCover * 0.16f, 0.0f, 0.25f);
                ringCustom3[idx4 + 1] = 0.0f;
                ringCustom3[idx4 + 2] = 0.0f;
                ringCustom3[idx4 + 3] = 0.0f;
            }
        });

        verts.AddRange(ringVerts);
        normals.AddRange(ringNormals);
        tangents.AddRange(ringTangents);
        colors.AddRange(ringColors);
        custom0.AddRange(ringCustom0);
        custom1.AddRange(ringCustom1);
        custom2.AddRange(ringCustom2);
        custom3.AddRange(ringCustom3);
        uvs.AddRange(ringUvs);
        uvs2.AddRange(ringUvs2);

        for (int iz = 0; iz < cells; iz++)
        {
            for (int ix = 0; ix < cells; ix++)
            {
                if (!active[iz * cells + ix]) continue;
                int g00 = iz * vSide + ix;
                int i00 = baseVert + vertRemap[g00];
                int i10 = baseVert + vertRemap[g00 + 1];
                int i01 = baseVert + vertRemap[g00 + vSide];
                int i11 = baseVert + vertRemap[g00 + vSide + 1];
                if (ShouldFlipQuadDiagonalAD(verts[i00].Y, verts[i10].Y, verts[i01].Y, verts[i11].Y))
                {
                    indices.Add(i00); indices.Add(i10); indices.Add(i11);
                    indices.Add(i00); indices.Add(i11); indices.Add(i01);
                }
                else
                {
                    indices.Add(i00); indices.Add(i10); indices.Add(i01);
                    indices.Add(i10); indices.Add(i11); indices.Add(i01);
                }
            }
        }

        // Inner boundary downward skirts prevent any T-junction or LOD seam at hole edges.
        var skirtVertMap = new Dictionary<int, int>();
        int GetSkirtVert(int srcIdx)
        {
            if (skirtVertMap.TryGetValue(srcIdx, out int dst))
                return dst;
            dst = verts.Count;
            skirtVertMap[srcIdx] = dst;
            verts.Add(verts[srcIdx] + new Vector3(0f, -skirtDepthM, 0f));
            normals.Add(normals[srcIdx]);
            colors.Add(colors[srcIdx]);
            uvs.Add(uvs[srcIdx]);
            uvs2.Add(uvs2[srcIdx]);
            int s4 = srcIdx * 4;
            tangents.Add(tangents[s4 + 0]); tangents.Add(tangents[s4 + 1]); tangents.Add(tangents[s4 + 2]); tangents.Add(tangents[s4 + 3]);
            custom0.Add(custom0[s4 + 0]); custom0.Add(custom0[s4 + 1]); custom0.Add(custom0[s4 + 2]); custom0.Add(custom0[s4 + 3]);
            custom1.Add(custom1[s4 + 0]); custom1.Add(custom1[s4 + 1]); custom1.Add(custom1[s4 + 2]); custom1.Add(custom1[s4 + 3]);
            custom2.Add(custom2[s4 + 0]); custom2.Add(custom2[s4 + 1]); custom2.Add(custom2[s4 + 2]); custom2.Add(custom2[s4 + 3]);
            custom3.Add(custom3[s4 + 0]); custom3.Add(custom3[s4 + 1]); custom3.Add(custom3[s4 + 2]); custom3.Add(custom3[s4 + 3]);
            return dst;
        }

        for (int iz = 0; iz < cells; iz++)
        {
            for (int ix = 0; ix < cells; ix++)
            {
                if (!active[iz * cells + ix]) continue;
                int g00 = iz * vSide + ix;
                int i00 = baseVert + vertRemap[g00];
                int i10 = baseVert + vertRemap[g00 + 1];
                int i01 = baseVert + vertRemap[g00 + vSide];
                int i11 = baseVert + vertRemap[g00 + vSide + 1];

                if (iz > 0 && !active[(iz - 1) * cells + ix])
                    AddSkirtQuad(indices, i00, i10, GetSkirtVert(i00), GetSkirtVert(i10));
                if (iz + 1 < cells && !active[(iz + 1) * cells + ix])
                    AddSkirtQuad(indices, i11, i01, GetSkirtVert(i11), GetSkirtVert(i01));
                if (ix > 0 && !active[iz * cells + (ix - 1)])
                    AddSkirtQuad(indices, i01, i00, GetSkirtVert(i01), GetSkirtVert(i00));
                if (ix + 1 < cells && !active[iz * cells + (ix + 1)])
                    AddSkirtQuad(indices, i10, i11, GetSkirtVert(i10), GetSkirtVert(i11));
            }
        }

        return gridHeights;
    }
}
