using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class TerrainStreamer3D
{
    private readonly struct CellGroundCoverContext
    {
        public readonly TerrainField Terrain;
        public readonly double MinX;
        public readonly double MinZ;
        public readonly float[] Heights;
        public readonly byte[] Surfaces;
        public readonly float[] ConiferShade;
        public readonly float[]? Custom1;
        public readonly ShoreLookup? ShoreLookup;
        public readonly WaterSample[]? WaterSamples;
        public readonly bool CellHasAnyWater;
        public readonly float CellGrassProd;
        public readonly float EcoCanopyTrans;
        public readonly float EcoGrassCuring;
        public readonly List<(float X, float Z, float Radius)> RockFootprints;
        public readonly List<(float X, float Z, float Radius)>? TreeFootprints;
        public readonly List<DeadfallCapsule2D>? DeadfallCapsules;

        public CellGroundCoverContext(
            TerrainField terrain, double minX, double minZ,
            float[] heights, byte[] surfaces, float[] coniferShade,
            float[]? custom1, ShoreLookup? shoreLookup,
            WaterSample[]? waterSamples, bool cellHasAnyWater,
            float cellGrassProd, float ecoCanopyTrans, float ecoGrassCuring,
            List<(float X, float Z, float Radius)> rockFootprints,
            List<(float X, float Z, float Radius)>? treeFootprints,
            List<DeadfallCapsule2D>? deadfallCapsules)
        {
            Terrain = terrain;
            MinX = minX;
            MinZ = minZ;
            Heights = heights;
            Surfaces = surfaces;
            ConiferShade = coniferShade;
            Custom1 = custom1;
            ShoreLookup = shoreLookup;
            WaterSamples = waterSamples;
            CellHasAnyWater = cellHasAnyWater;
            CellGrassProd = cellGrassProd;
            EcoCanopyTrans = ecoCanopyTrans;
            EcoGrassCuring = ecoGrassCuring;
            RockFootprints = rockFootprints;
            TreeFootprints = treeFootprints;
            DeadfallCapsules = deadfallCapsules;
        }

        public float SampleGroundHeight(float lx, float lz)
            => ShoreLookup != null && ShoreLookup.TryHeight(lx, lz, out float shoreY)
                ? shoreY
                : SampleCachedHeight(Heights, lx, lz);
    }

    private readonly struct GroundCoverBucketSet
    {
        public readonly Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> Cover;
        public readonly Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> Grass;
        public readonly Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>> GrassColors;
        public readonly Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> Wildflowers;
        public readonly Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>> WildflowerColors;
        public readonly Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> Shrubs;
        public readonly Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> Twigs;
        public readonly Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>> TwigColors;

        public GroundCoverBucketSet()
        {
            Cover = new();
            Grass = new();
            GrassColors = new();
            Wildflowers = new();
            WildflowerColors = new();
            Shrubs = new();
            Twigs = new();
            TwigColors = new();
        }
    }

    private static float UnderstoryLightFraction(float crownShade, float cellCanopyTransmittance)
        => Math.Clamp((1.0f - crownShade) * (0.5f + 0.5f * cellCanopyTransmittance), 0.0f, 1.0f);

    private static float UnderstoryDensityScale(float crownShade, float cellCanopyTransmittance)
        => ShadeTolerantUnderstoryFloor + (1.0f - ShadeTolerantUnderstoryFloor) * UnderstoryLightFraction(crownShade, cellCanopyTransmittance);

    private static float WildflowerLightResponse(float crownShade, float cellCanopyTransmittance)
        => MathF.Max(WildflowerShadeFloor,
            GodotMath.SmoothStep01(WildflowerLightLowFrac, WildflowerLightHighFrac, UnderstoryLightFraction(crownShade, cellCanopyTransmittance)));

    /// <summary>Rounds expected instance count stochastically via the site's deterministic RNG.</summary>
    private static int StochasticRound(float expected, ref SplitMix32 rng)
        => Math.Max(0, (int)MathF.Floor(expected + rng.NextFloat01()));

    private static bool TryPickOffsetPoint(
        byte[] surfaces, float cx, float cz, float minRadius, float maxRadius,
        bool allowRock, ref SplitMix32 rng, out float px, out float pz)
    {
        float ang = rng.NextFloat01() * MathF.Tau;
        float r = minRadius + rng.NextFloat01() * (maxRadius - minRadius);
        px = Math.Clamp(cx + MathF.Cos(ang) * r, 0.05f, CellSpanF - 0.05f);
        pz = Math.Clamp(cz + MathF.Sin(ang) * r, 0.05f, CellSpanF - 0.05f);
        byte s = SampleCachedSurface(surfaces, px, pz);
        return s != SurfRoad && s != SurfSnow && (allowRock || s != SurfRock);
    }

    private void PopulateNearCellGroundCover(
        TerrainField terrain, CellCoord coord, float[]? gridHeights, byte[]? cachedSurfaces,
        WorldFeature[]? featuresSnapshot, BorderTreeSample[]? borderTrees, double minX, double minZ,
        List<PreparedBucket> outputBuckets, out int grassCount,
        List<(float X, float Z, float Radius)> rockFootprints,
        List<(float X, float Z, float Radius)>? treeFootprints,
        List<DeadfallCapsule2D>? deadfallCapsules, float[]? custom1, ShoreLookup? shoreLookup,
        WaterSample[]? waterSamples, bool cellHasAnyWater,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>>? smallRockBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>>? smallRockColors,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>>? largeBoulderBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>>? largeBoulderColors)
    {
        var buckets = new GroundCoverBucketSet();
        EcoCellFeaturesView cellEco = terrain.GetCellFeatures(coord.CellX, coord.CellZ, materializeIfCompacted: false);
        float ecoGrassLai = (float)cellEco.GrassLai.Index().ToDisplayDouble();
        float ecoStandingGrassLai = MathF.Max(
            ecoGrassLai,
            (float)((cellEco.GrassLiveBiomassKgPerM2 + cellEco.GrassCuredBiomassKgPerM2).KgPerM2().ToDisplayDouble()) * 14.5f);
        float cellGrassProd = Math.Clamp(ecoStandingGrassLai / 2.0f, 0.38f, 1.28f);
        float ecoCanopyTrans = Math.Clamp((float)cellEco.CanopyTransmittanceFrac.ToDisplayDouble(), 0.08f, 1.0f);
        float ecoGrassCuring = Math.Clamp((float)cellEco.GrassCuringFrac.ToDisplayDouble(), 0.05f, 0.95f);

        const int cellSpanM = CellSpanM;
        const int gridSide = cellSpanM + 1;
        bool hasCachedHeights = gridHeights != null && gridHeights.Length == gridSide * gridSide;
        bool hasCachedSurfs = cachedSurfaces != null && cachedSurfaces.Length == gridSide * gridSide;
        float[] heights = hasCachedHeights ? gridHeights! : new float[gridSide * gridSide];
        if (!hasCachedHeights || custom1 == null || custom1.Length < gridSide * gridSide * 4)
            custom1 = null;
        byte[] surfaces = hasCachedSurfs ? cachedSurfaces! : new byte[gridSide * gridSide];

        if (!hasCachedHeights || !hasCachedSurfs)
        {
            for (int iz = 0; iz < gridSide; iz++)
            {
                Meter zm = Meter.Create(minZ + iz);
                int row = iz * gridSide;
                for (int ix = 0; ix < gridSide; ix++)
                {
                    Meter xm = Meter.Create(minX + ix);
                    if (!hasCachedHeights)
                        heights[row + ix] = (float)terrain.ElevationAt(xm, zm).Meters().ToDisplayDouble();
                    if (!hasCachedSurfs)
                        surfaces[row + ix] = EncodeSurface(terrain.SurfaceAt(xm, zm));
                }
            }
        }

        var canopyShade = new float[gridSide * gridSide];
        var coniferShade = new float[gridSide * gridSide];
        var aspenShade = new float[gridSide * gridSide];

        void AccumulateTreeShade(float fx, float fz, float fh, bool isConifer)
        {
            float canopyStrength = Math.Clamp(0.45f + fh * 0.04f, 0.55f, 0.95f);
            int x0 = Math.Max(0, (int)MathF.Floor(fx - 4.6f));
            int x1 = Math.Min(cellSpanM, (int)MathF.Ceiling(fx + 4.6f));
            int z0 = Math.Max(0, (int)MathF.Floor(fz - 4.6f));
            int z1 = Math.Min(cellSpanM, (int)MathF.Ceiling(fz + 4.6f));
            float[] speciesShade = isConifer ? coniferShade : aspenShade;
            for (int iz = z0; iz <= z1; iz++)
            {
                float dz = iz - fz;
                for (int ix = x0; ix <= x1; ix++)
                {
                    float dx = ix - fx;
                    float dist = MathF.Sqrt(dx * dx + dz * dz);
                    if (dist >= 4.6f) continue;
                    int idx = iz * gridSide + ix;
                    float add = GodotMath.SmoothFalloff(dist, 4.6f) * canopyStrength * 0.65f;
                    canopyShade[idx] = MathF.Min(1.0f, canopyShade[idx] + add);
                    speciesShade[idx] = MathF.Min(1.0f, speciesShade[idx] + add);
                }
            }
        }

        // Track non-rock feature footprints (logs, stumps, brush) so LOD1 granite fins never land on them.
        var nonRockObstacles = new List<(float X, float Z, float Radius)>(32);
        if (featuresSnapshot != null)
        {
            foreach (WorldFeature f in featuresSnapshot)
            {
                float fx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
                float fz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
                if (f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree)
                {
                    if (!IsSiteClearForWoodyOrAspen(terrain, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                        continue;
                    float fh = (float)f.HeightMeters.Meters().ToDisplayDouble();
                    if (fh >= 4.5f)
                        AccumulateTreeShade(fx, fz, fh, f.Kind == FeatureKind.ConiferTree);
                }
                else if (f.Kind == FeatureKind.DeadfallLog)
                {
                    float yawRad = (float)f.YawRadians.Radians().ToDisplayDouble();
                    float halfLen = 0.5f * Math.Clamp((float)f.LengthMeters.Meters().ToDisplayDouble(), 2.0f, 18.0f);
                    nonRockObstacles.Add((fx + MathF.Cos(yawRad) * halfLen, fz + MathF.Sin(yawRad) * halfLen, halfLen + 0.6f));
                }
                else if (f.Kind is FeatureKind.TreeStump or FeatureKind.BrushPatch)
                {
                    nonRockObstacles.Add((fx, fz, MathF.Max(0.8f, (float)f.RadiusMeters.Meters().ToDisplayDouble() + 0.5f)));
                }
            }
            AppendFeatureRockFootprints(featuresSnapshot, minX, minZ, rockFootprints, treeFootprints, deadfallCapsules);
        }
        if (borderTrees != null)
        {
            for (int i = 0; i < borderTrees.Length; i++)
            {
                BorderTreeSample bt = borderTrees[i];
                if (bt.HeightM >= 4.5f)
                    AccumulateTreeShade(bt.LocalX, bt.LocalZ, bt.HeightM, bt.IsConifer);
            }
        }

        // Local fin footprints keep LOD1 granite fins from overlapping each other without mutating
        // shared rockFootprints (which would wrongly cull real eco trees/logs at LOD1 only).
        var finFootprints = new List<(float X, float Z, float Radius)>(16);

        var ctx = new CellGroundCoverContext(
            terrain, minX, minZ, heights, surfaces, coniferShade, custom1, shoreLookup,
            waterSamples, cellHasAnyWater, cellGrassProd, ecoCanopyTrans, ecoGrassCuring,
            rockFootprints, treeFootprints, deadfallCapsules);

        // Pass 1: Object-anchored collar growth wrapping trees, boulders, overhangs, and deadfall logs.
        if (featuresSnapshot != null)
        {
            foreach (WorldFeature f in featuresSnapshot)
            {
                float fx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
                float fz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
                if (fx < 0.1f || fx > CellSpanF - 0.1f || fz < 0.1f || fz > CellSpanF - 0.1f)
                    continue;
                if (rockFootprints.Count > 0
                    && f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree or FeatureKind.DeadfallLog or FeatureKind.BrushPatch)
                {
                    float objR = f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree
                        ? ComputeExactTreeTrunkOuterRadiusM(terrain, coord, f, ctx.SampleGroundHeight(fx, fz))
                        : 0.25f;
                    if (IsInsideRockFootprint(rockFootprints, fx, fz, 1.0f, 0f, objR))
                        continue;
                }
                float fh = (float)f.HeightMeters.Meters().ToDisplayDouble();
                if (f.Kind is FeatureKind.Boulder or FeatureKind.RockOverhang)
                {
                    float featureRockRadius = EstimateFeatureRockRadiusM(f, fh);
                    if (!f.IsDepositedRock && IsOverlappingTreeFootprint(treeFootprints, fx, fz, featureRockRadius, 0.0f))
                        continue;
                    if (f.Kind == FeatureKind.Boulder && !f.IsDepositedRock
                        && IsInsideDeadfallCapsule(deadfallCapsules, fx, fz, featureRockRadius + 0.15f))
                    {
                        continue;
                    }
                }
                if (!IsSiteClearForWoodyOrAspen(terrain, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                    continue;
                byte groundSurf = SampleCachedSurface(surfaces, fx, fz);
                if (groundSurf == SurfSnow || groundSurf == SurfRoad)
                    continue;

                var collarRng = new SplitMix32(StableHash($"collar_{f.Id}"));
                switch (f.Kind)
                {
                    case FeatureKind.ConiferTree:
                    case FeatureKind.DeciduousTree:
                    {
                        if (groundSurf == SurfRock) break;
                        if (f.Kind == FeatureKind.DeciduousTree)
                        {
                            int baseTufts = 5 + collarRng.NextInt(4);
                            for (int i = 0; i < baseTufts; i++)
                            {
                                if (!TryPickOffsetPoint(surfaces, fx, fz, 0.28f, 1.25f, allowRock: false, ref collarRng, out float gx, out float gz))
                                    continue;
                                float gyaw = collarRng.NextFloat01() * MathF.Tau;
                                float gSpread = 1.75f + collarRng.NextFloat01() * 0.50f;
                                AddGrassTuftCover(in ctx, in buckets, gx, gz, gyaw, ref collarRng, 0.28f, 0.62f, gSpread, 0.45f);
                            }
                        }
                        if (fh < 4.5f) break;

                        int barkBits = (f.Kind == FeatureKind.ConiferTree ? 4 : 3) + collarRng.NextInt(f.Kind == FeatureKind.ConiferTree ? 3 : 2);
                        float barkMinR = f.IsSnag ? 0.25f : 0.45f;
                        float barkMaxR = f.IsSnag ? 1.55f : 2.35f;
                        for (int i = 0; i < barkBits; i++)
                        {
                            if (!TryPickOffsetPoint(surfaces, fx, fz, barkMinR, barkMaxR, allowRock: false, ref collarRng, out float bkx, out float bkz))
                                continue;
                            AddBarkDebrisCover(in ctx, buckets.Cover, bkx, bkz, collarRng.NextFloat01() * MathF.Tau, ref collarRng);
                        }
                        if (f.Kind == FeatureKind.ConiferTree && smallRockBuckets != null && collarRng.NextFloat01() < 0.42f)
                        {
                            int collarPebbles = 1 + collarRng.NextInt(2);
                            for (int i = 0; i < collarPebbles; i++)
                            {
                                if (!TryPickOffsetPoint(surfaces, fx, fz, 0.55f, 2.25f, allowRock: false, ref collarRng, out float stx, out float stz))
                                    continue;
                                AddPebbleStoneCover(in ctx, smallRockBuckets, smallRockColors, stx, stz, collarRng.NextFloat01() * MathF.Tau, ref collarRng, 0.08f, 0.20f);
                            }
                        }
                        if (f.IsSnag)
                        {
                            int snagCollar = 2 + collarRng.NextInt(2);
                            for (int i = 0; i < snagCollar; i++)
                            {
                                if (!TryPickOffsetPoint(surfaces, fx, fz, 0.25f, 0.95f, allowRock: false, ref collarRng, out float px, out float pz))
                                    continue;
                                AddCollarPlant(in ctx, in buckets, px, pz, ref collarRng, includeBark: true);
                            }
                        }
                        else if (f.Kind == FeatureKind.DeciduousTree)
                        {
                            int count = 6 + collarRng.NextInt(4);
                            for (int i = 0; i < count; i++)
                            {
                                if (!TryPickOffsetPoint(surfaces, fx, fz, 0.35f, 1.70f, allowRock: false, ref collarRng, out float px, out float pz))
                                    continue;
                                AddCollarPlant(in ctx, in buckets, px, pz, ref collarRng, includeBark: false);
                            }
                        }

                        float canopyShadeFrac = SampleUnitGridBilinear(coniferShade, fx, fz);
                        float treeWet = SampleCachedWaterWetnessFrac(waterSamples, cellHasAnyWater, fx, fz, terrain, minX, minZ);
                        int floorPlants = StochasticRound(4.0f * (0.6f + 0.4f * canopyShadeFrac) * (1.0f + 2.0f * Math.Clamp(treeWet * 4.0f, 0.0f, 1.0f)), ref collarRng);
                        for (int i = 0; i < floorPlants; i++)
                        {
                            if (!TryPickOffsetPoint(surfaces, fx, fz, 0.35f, 2.60f, allowRock: false, ref collarRng, out float cfx, out float cfz))
                                continue;
                            AddUndergrowthCover(in ctx, buckets.Cover, cfx, cfz, collarRng.NextFloat01() * MathF.Tau, ref collarRng, 0.14f, 0.30f);
                        }

                        int skirtTufts = StochasticRound(3.0f * cellGrassProd * UnderstoryDensityScale(canopyShadeFrac, ecoCanopyTrans), ref collarRng);
                        for (int i = 0; i < skirtTufts; i++)
                        {
                            if (!TryPickOffsetPoint(surfaces, fx, fz, 1.40f, 3.40f, allowRock: false, ref collarRng, out float cgx, out float cgz))
                                continue;
                            AddGrassTuftCover(in ctx, in buckets, cgx, cgz, collarRng.NextFloat01() * MathF.Tau, ref collarRng, 0.18f, 0.46f, 1.20f, 0.50f);
                        }

                        int limbs = (f.Kind == FeatureKind.ConiferTree ? 4 : 3) + collarRng.NextInt(3);
                        float limbMinR = f.IsSnag ? 0.35f : 0.60f;
                        float limbMaxR = f.IsSnag ? 2.10f : 2.75f;
                        for (int i = 0; i < limbs; i++)
                        {
                            if (!TryPickOffsetPoint(surfaces, fx, fz, limbMinR, limbMaxR, allowRock: false, ref collarRng, out float lx2, out float lz2))
                                continue;
                            AddDryBranchCover(in ctx, in buckets, lx2, lz2, collarRng.NextFloat01() * MathF.Tau, ref collarRng, 0.45f, 1.00f);
                        }

                        if (collarRng.NextFloat01() < 0.45f
                            && TryPickOffsetPoint(surfaces, fx, fz, 0.85f, 1.65f, allowRock: false, ref collarRng, out float bx, out float bz)
                            && !IsInsideRockFootprint(rockFootprints, bx, bz, 1.02f))
                        {
                            AddShrubCover(in ctx, buckets.Shrubs, bx, bz, collarRng.NextFloat01() * MathF.Tau, ref collarRng, 0.42f, 0.88f, xzSpread: 1.20f);
                        }
                        if (_assets.ConiferSapling != null
                            && collarRng.NextFloat01() < 0.26f
                            && TryPickOffsetPoint(surfaces, fx, fz, 0.90f, 2.10f, allowRock: false, ref collarRng, out float sx, out float sz))
                        {
                            AddSaplingCover(in ctx, buckets.Shrubs, sx, sz, collarRng.NextFloat01() * MathF.Tau, ref collarRng, 0.75f, 1.75f);
                        }
                        break;
                    }
                    case FeatureKind.Boulder:
                    case FeatureKind.RockOverhang:
                    {
                        if (f.Kind == FeatureKind.Boulder && fh < 0.20f) break;
                        float rockRadius = f.Kind == FeatureKind.Boulder
                            ? (float)f.RadiusMeters.Meters().ToDisplayDouble()
                            : EstimateFeatureRockRadiusM(f, fh);
                        bool nearWater = !terrain.IsClearOfFluvialChannel(f.XMeters, f.ZMeters, Meter.Create(MathF.Max(0.5f, rockRadius)))
                            || IsNearSubmergedWater(terrain, f.XMeters.Meters().ToDisplayDouble(), f.ZMeters.Meters().ToDisplayDouble(), 1.5f);

                        if (!nearWater && (groundSurf == SurfDirt || groundSurf == SurfGrass))
                        {
                            int count = 5 + collarRng.NextInt(4);
                            float collarMin = MathF.Max(0.70f, rockRadius * 1.08f);
                            float collarMax = MathF.Max(1.75f, rockRadius * 1.50f);
                            for (int i = 0; i < count; i++)
                            {
                                if (!TryPickOffsetPoint(surfaces, fx, fz, collarMin, collarMax, allowRock: false, ref collarRng, out float px, out float pz))
                                    continue;
                                AddCollarPlant(in ctx, in buckets, px, pz, ref collarRng, includeBark: false);
                            }
                            if (collarRng.NextFloat01() < 0.55f
                                && TryPickOffsetPoint(surfaces, fx, fz, MathF.Max(0.85f, rockRadius * 1.08f), MathF.Max(1.80f, rockRadius * 1.55f), allowRock: false, ref collarRng, out float bx, out float bz)
                                && !IsInsideRockFootprint(rockFootprints, bx, bz, 1.02f))
                            {
                                AddShrubCover(in ctx, buckets.Shrubs, bx, bz, collarRng.NextFloat01() * MathF.Tau, ref collarRng, 0.40f, 0.85f, xzSpread: 1.20f);
                            }
                        }
                        break;
                    }
                    case FeatureKind.DeadfallLog:
                    {
                        if (groundSurf == SurfRock) break;
                        float yaw = (float)f.YawRadians.Radians().ToDisplayDouble();
                        float s = (float)f.ScaleFrac.ToDisplayDouble();
                        float logLen = f.LengthMeters.Meters().ToDisplayDouble() > 0.5
                            ? Math.Clamp((float)f.LengthMeters.Meters().ToDisplayDouble(), 2.5f, 18.0f)
                            : Math.Clamp(3.6f * s, 3.0f, 9.0f);
                        float dx = MathF.Cos(yaw), dz = MathF.Sin(yaw);
                        float nx = -dz, nz = dx;

                        int count = 3 + collarRng.NextInt(3);
                        for (int i = 0; i < count; i++)
                        {
                            float along = collarRng.NextFloat01() * logLen;
                            float side = (i & 1) == 0 ? 1.0f : -1.0f;
                            float off = side * (0.28f + collarRng.NextFloat01() * 0.85f);
                            float px = Math.Clamp(fx + dx * along + nx * off, 0.05f, CellSpanF - 0.05f);
                            float pz = Math.Clamp(fz + dz * along + nz * off, 0.05f, CellSpanF - 0.05f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow || ps == SurfRock) continue;
                            AddCollarPlant(in ctx, in buckets, px, pz, ref collarRng, includeBark: true);
                        }
                        int logBushes = 1 + collarRng.NextInt(2);
                        for (int i = 0; i < logBushes; i++)
                        {
                            float along = collarRng.NextFloat01() * (logLen * 0.90f);
                            float side = collarRng.NextFloat01() < 0.5f ? 1.0f : -1.0f;
                            float off = side * (0.45f + collarRng.NextFloat01() * 0.65f);
                            float bx = Math.Clamp(fx + dx * along + nx * off, 0.05f, CellSpanF - 0.05f);
                            float bz = Math.Clamp(fz + dz * along + nz * off, 0.05f, CellSpanF - 0.05f);
                            byte bs = SampleCachedSurface(surfaces, bx, bz);
                            if (bs == SurfRoad || bs == SurfSnow || bs == SurfRock || IsInsideRockFootprint(rockFootprints, bx, bz, 1.02f))
                                continue;
                            AddShrubCover(in ctx, buckets.Shrubs, bx, bz, collarRng.NextFloat01() * MathF.Tau, ref collarRng, 0.42f, 0.88f, xzSpread: 1.20f);
                        }
                        int logLimbs = 6 + collarRng.NextInt(4);
                        for (int i = 0; i < logLimbs; i++)
                        {
                            float along = (collarRng.NextFloat01() * 1.12f - 0.06f) * logLen;
                            float side = collarRng.NextFloat01() < 0.5f ? 1.0f : -1.0f;
                            float off = side * (0.35f + collarRng.NextFloat01() * 1.65f);
                            float lx2 = Math.Clamp(fx + dx * along + nx * off, 0.05f, CellSpanF - 0.05f);
                            float lz2 = Math.Clamp(fz + dz * along + nz * off, 0.05f, CellSpanF - 0.05f);
                            byte ls = SampleCachedSurface(surfaces, lx2, lz2);
                            if (ls == SurfRoad || ls == SurfSnow || ls == SurfRock) continue;
                            AddDryBranchCover(in ctx, in buckets, lx2, lz2, collarRng.NextFloat01() * MathF.Tau, ref collarRng, 0.45f, 1.05f);
                        }
                        int logBark = 4 + collarRng.NextInt(3);
                        for (int i = 0; i < logBark; i++)
                        {
                            float along = collarRng.NextFloat01() * logLen;
                            float side = collarRng.NextFloat01() < 0.5f ? 1.0f : -1.0f;
                            float off = side * (0.28f + collarRng.NextFloat01() * 0.95f);
                            float bkx = Math.Clamp(fx + dx * along + nx * off, 0.05f, CellSpanF - 0.05f);
                            float bkz = Math.Clamp(fz + dz * along + nz * off, 0.05f, CellSpanF - 0.05f);
                            byte bks = SampleCachedSurface(surfaces, bkx, bkz);
                            if (bks == SurfRoad || bks == SurfSnow || bks == SurfRock) continue;
                            AddBarkDebrisCover(in ctx, buckets.Cover, bkx, bkz, collarRng.NextFloat01() * MathF.Tau, ref collarRng);
                        }
                        break;
                    }
                }
            }
        }

        // Vegetation in soil pockets bordering exposed rock.
        for (int iz = 1; iz < cellSpanM; iz += 2)
        {
            for (int ix = 1; ix < cellSpanM; ix += 2)
            {
                byte cellSurf = surfaces[iz * gridSide + ix];
                if (cellSurf != SurfDirt && cellSurf != SurfGrass) continue;

                int minRockDistSq = int.MaxValue;
                int minGravelDistSq = int.MaxValue;
                for (int oz = -5; oz <= 5; oz++)
                {
                    int nz = Math.Clamp(iz + oz, 0, cellSpanM);
                    for (int ox = -5; ox <= 5; ox++)
                    {
                        int dSq = ox * ox + oz * oz;
                        if (dSq == 0 || dSq > 25) continue;
                        int nx = Math.Clamp(ix + ox, 0, cellSpanM);
                        byte nSurf = surfaces[nz * gridSide + nx];
                        if (nSurf == SurfRock && dSq < minRockDistSq) minRockDistSq = dSq;
                        else if (nSurf == SurfGravel && dSq <= 9 && dSq < minGravelDistSq) minGravelDistSq = dSq;
                    }
                }
                if (minRockDistSq == int.MaxValue && minGravelDistSq == int.MaxValue) continue;

                var rockBorderRng = new SplitMix32(StableHash($"rock_border_b_{coord.CellX}_{coord.CellZ}_{ix}_{iz}"));
                float distToRockM = minRockDistSq != int.MaxValue
                    ? Math.Clamp(MathF.Sqrt(minRockDistSq), 1.0f, 5.0f)
                    : Math.Clamp(MathF.Sqrt(minGravelDistSq), 1.0f, 3.0f);
                if (distToRockM > 2.5f)
                {
                    if (rockBorderRng.NextFloat01() < 0.52f)
                    {
                        int tufts = 1 + (rockBorderRng.NextFloat01() < 0.45f ? 1 : 0);
                        for (int t = 0; t < tufts; t++)
                        {
                            float px = Math.Clamp(ix + (rockBorderRng.NextFloat01() - 0.5f) * 1.65f, 0.05f, CellSpanF - 0.05f);
                            float pz = Math.Clamp(iz + (rockBorderRng.NextFloat01() - 0.5f) * 1.65f, 0.05f, CellSpanF - 0.05f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow || ps == SurfRock) continue;
                            AddGrassTuftCover(in ctx, in buckets, px, pz, rockBorderRng.NextFloat01() * MathF.Tau, ref rockBorderRng, 0.20f, 0.46f, 1.15f, 0.48f);
                        }
                    }
                    if (rockBorderRng.NextFloat01() < 0.11f)
                    {
                        float px = Math.Clamp(ix + (rockBorderRng.NextFloat01() - 0.5f) * 1.50f, 0.05f, CellSpanF - 0.05f);
                        float pz = Math.Clamp(iz + (rockBorderRng.NextFloat01() - 0.5f) * 1.50f, 0.05f, CellSpanF - 0.05f);
                        byte ps = SampleCachedSurface(surfaces, px, pz);
                        if (ps != SurfRoad && ps != SurfSnow && ps != SurfRock && !IsInsideRockFootprint(rockFootprints, px, pz, 1.02f))
                            AddShrubCover(in ctx, buckets.Shrubs, px, pz, rockBorderRng.NextFloat01() * MathF.Tau, ref rockBorderRng, 0.38f, 0.78f, xzSpread: 1.18f);
                    }
                }
            }
        }

        // Pass 1b: Lush overhanging forest growth bordering worn trail (SurfRoad) edges.
        for (int iz = 1; iz < cellSpanM; iz += 2)
        {
            for (int ix = 1; ix < cellSpanM; ix += 2)
            {
                byte cellSurf = surfaces[iz * gridSide + ix];
                if (cellSurf != SurfDirt && cellSurf != SurfGrass) continue;

                bool nearRoad = false;
                for (int oz = -2; oz <= 2 && !nearRoad; oz++)
                {
                    int nz = Math.Clamp(iz + oz, 0, cellSpanM);
                    for (int ox = -2; ox <= 2; ox++)
                    {
                        if (surfaces[nz * gridSide + Math.Clamp(ix + ox, 0, cellSpanM)] == SurfRoad)
                        {
                            nearRoad = true;
                            break;
                        }
                    }
                }
                if (!nearRoad) continue;

                var trailRng = new SplitMix32(StableHash($"trail_border_{coord.CellX}_{coord.CellZ}_{ix}_{iz}"));
                float bx = Math.Clamp(ix + (trailRng.NextFloat01() - 0.5f) * 1.4f, 0.1f, CellSpanF - 0.1f);
                float bz = Math.Clamp(iz + (trailRng.NextFloat01() - 0.5f) * 1.4f, 0.1f, CellSpanF - 0.1f);
                byte bSurf = SampleCachedSurface(surfaces, bx, bz);
                if (bSurf == SurfRoad || bSurf == SurfSnow) continue;

                int borderTufts = 3 + trailRng.NextInt(3);
                for (int t = 0; t < borderTufts; t++)
                {
                    if (!TryPickOffsetPoint(surfaces, bx, bz, 0.05f, 0.75f, allowRock: true, ref trailRng, out float px, out float pz))
                        continue;
                    float spread = 1.35f + 0.35f * trailRng.NextFloat01();
                    AddGrassTuftCover(in ctx, in buckets, px, pz, trailRng.NextFloat01() * MathF.Tau, ref trailRng, 0.34f, 0.78f, spread, 0.48f);
                }
                int borderFerns = 1 + trailRng.NextInt(3);
                for (int u = 0; u < borderFerns; u++)
                {
                    if (!TryPickOffsetPoint(surfaces, bx, bz, 0.08f, 0.75f, allowRock: true, ref trailRng, out float px, out float pz))
                        continue;
                    AddUndergrowthCover(in ctx, buckets.Cover, px, pz, trailRng.NextFloat01() * MathF.Tau, ref trailRng, 0.14f, 0.32f);
                }
                if (trailRng.NextFloat01() < 0.38f && !IsInsideRockFootprint(rockFootprints, bx, bz, 1.02f))
                    AddShrubCover(in ctx, buckets.Shrubs, bx, bz, trailRng.NextFloat01() * MathF.Tau, ref trailRng, 0.40f, 0.90f, xzSpread: 1.24f);
            }
        }

        // Biomass already responds to canopy shading; redistribute grass budget across crown gaps without double-discounting.
        float meanResponse = 0f;
        for (int i = 0; i < coniferShade.Length; i++)
            meanResponse += UnderstoryDensityScale(coniferShade[i], ecoCanopyTrans);
        meanResponse /= coniferShade.Length;

        // Pass 1c: Continuous layered Colorado woodland & meadow understory carpet.
        const float cellStepM = 1.45f;
        int cellCount = (int)MathF.Floor(cellSpanM / cellStepM);
        for (int czIdx = 0; czIdx < cellCount; czIdx++)
        {
            for (int cxIdx = 0; cxIdx < cellCount; cxIdx++)
            {
                var meadowRng = new SplitMix32(StableHash($"meadow_carpet_{coord.CellX}_{coord.CellZ}_{cxIdx}_{czIdx}"));
                float cx = Math.Clamp((cxIdx + 0.15f + meadowRng.NextFloat01() * 0.70f) * cellStepM, 0.1f, CellSpanF - 0.1f);
                float cz = Math.Clamp((czIdx + 0.15f + meadowRng.NextFloat01() * 0.70f) * cellStepM, 0.1f, CellSpanF - 0.1f);
                byte surf = SampleCachedSurface(surfaces, cx, cz);
                if (surf != SurfGrass && surf != SurfDirt) continue;

                float shade = SampleUnitGridBilinear(canopyShade, cx, cz);
                float cShade = SampleUnitGridBilinear(coniferShade, cx, cz);
                float aShade = SampleUnitGridBilinear(aspenShade, cx, cz);

                int tufts;
                float minH, maxH, spreadMin, spreadMax;
                bool inAspenGrove = aShade > 0.08f && cShade < 0.26f;
                if (inAspenGrove || (surf == SurfGrass && shade <= 0.30f))
                {
                    tufts = 6 + meadowRng.NextInt(4); minH = 0.28f; maxH = 0.64f; spreadMin = 1.85f; spreadMax = 2.55f;
                }
                else if (surf == SurfGrass)
                {
                    tufts = 4 + meadowRng.NextInt(3); minH = 0.24f; maxH = 0.54f; spreadMin = 1.65f; spreadMax = 2.15f;
                }
                else
                {
                    tufts = 2 + meadowRng.NextInt(3); minH = 0.20f; maxH = 0.46f; spreadMin = 1.45f; spreadMax = 1.95f;
                }

                float siteDensityScale = cellGrassProd * UnderstoryDensityScale(cShade, ecoCanopyTrans) / meanResponse;
                tufts = StochasticRound(tufts * siteDensityScale, ref meadowRng);

                int spawnedTufts = 0;
                for (int t = 0; t < tufts; t++)
                {
                    if (!TryPickOffsetPoint(surfaces, cx, cz, 0.05f, 0.95f, allowRock: true, ref meadowRng, out float px, out float pz))
                        continue;
                    byte ps = SampleCachedSurface(surfaces, px, pz);
                    if (ps != SurfGrass && ps != SurfDirt) continue;
                    float spread = spreadMin + meadowRng.NextFloat01() * (spreadMax - spreadMin);
                    AddGrassTuftCover(in ctx, in buckets, px, pz, meadowRng.NextFloat01() * MathF.Tau, ref meadowRng, minH, maxH, spread, 0.48f);
                    spawnedTufts++;
                }

                float crownCover = MathF.Max(cShade, aShade);
                if (crownCover > 0.08f)
                {
                    float floorWet = SampleCachedWaterWetnessFrac(waterSamples, cellHasAnyWater, cx, cz, terrain, minX, minZ);
                    float pFloorPlants = Math.Clamp(0.30f * crownCover * (1.0f + 2.0f * floorWet), 0.0f, 0.75f);
                    if (meadowRng.NextFloat01() < pFloorPlants)
                    {
                        int floorPlants = 2 + meadowRng.NextInt(3);
                        for (int fp = 0; fp < floorPlants; fp++)
                        {
                            if (!TryPickOffsetPoint(surfaces, cx, cz, 0.10f, 0.90f, allowRock: true, ref meadowRng, out float fpx, out float fpz))
                                continue;
                            byte fps = SampleCachedSurface(surfaces, fpx, fpz);
                            if (fps != SurfGrass && fps != SurfDirt) continue;
                            AddUndergrowthCover(in ctx, buckets.Cover, fpx, fpz, meadowRng.NextFloat01() * MathF.Tau, ref meadowRng, 0.14f, 0.30f);
                        }
                    }
                }

                if (spawnedTufts >= 3 && meadowRng.NextFloat01() < 0.14f
                    && TryPickOffsetPoint(surfaces, cx, cz, 0.08f, 0.38f, allowRock: true, ref meadowRng, out float hx, out float hz))
                {
                    byte hs = SampleCachedSurface(surfaces, hx, hz);
                    if (hs == SurfGrass || hs == SurfDirt)
                        AddUndergrowthCover(in ctx, buckets.Cover, hx, hz, meadowRng.NextFloat01() * MathF.Tau, ref meadowRng, 0.14f, 0.28f);
                }

                if ((inAspenGrove || surf == SurfGrass)
                    && meadowRng.NextFloat01() < (inAspenGrove ? 0.09f : 0.05f)
                    && TryPickOffsetPoint(surfaces, cx, cz, 0.05f, 0.70f, allowRock: true, ref meadowRng, out float sbx, out float sbz))
                {
                    byte sbs = SampleCachedSurface(surfaces, sbx, sbz);
                    if ((sbs == SurfGrass || sbs == SurfDirt) && !IsInsideRockFootprint(rockFootprints, sbx, sbz, 1.02f))
                        AddShrubCover(in ctx, buckets.Shrubs, sbx, sbz, meadowRng.NextFloat01() * MathF.Tau, ref meadowRng, 0.35f, 0.75f, xzSpread: 1.22f);
                }
                else if (surf == SurfDirt && cShade < 0.65f && meadowRng.NextFloat01() < 0.22f)
                {
                    int wShrubs = 1 + (meadowRng.NextFloat01() < 0.45f ? 1 : 0);
                    for (int sIdx = 0; sIdx < wShrubs; sIdx++)
                    {
                        if (!TryPickOffsetPoint(surfaces, cx, cz, 0.05f, 0.80f, allowRock: true, ref meadowRng, out float wsbx, out float wsbz))
                            continue;
                        byte sbs = SampleCachedSurface(surfaces, wsbx, wsbz);
                        if ((sbs == SurfDirt || sbs == SurfGrass) && !IsInsideRockFootprint(rockFootprints, wsbx, wsbz, 1.02f))
                        {
                            float sSpread = 1.25f + meadowRng.NextFloat01() * 0.30f;
                            AddShrubCover(in ctx, buckets.Shrubs, wsbx, wsbz, meadowRng.NextFloat01() * MathF.Tau, ref meadowRng, 0.34f, 0.78f, xzSpread: sSpread);
                        }
                    }
                }
            }
        }

        // Pass 2: Continuous undergrowth, bush thickets, alpine scree, and granite fins.
        var posRng = new SplitMix32(StableHash($"groundcover_{coord.CellX}_{coord.CellZ}"));
        const int clusterCount = 2800;

        for (int c = 0; c < clusterCount; c++)
        {
            float cx = posRng.NextFloat01() * cellSpanM;
            float cz = posRng.NextFloat01() * cellSpanM;
            uint siteSeed = posRng.NextUInt();
            byte centerSurf = SampleCachedSurface(surfaces, cx, cz);
            if (centerSurf == SurfRoad || centerSurf == SurfSnow) continue;

            var rng = new SplitMix32(siteSeed);
            float wx = (float)minX + cx;
            float wz = (float)minZ + cz;
            float clump = Math.Clamp(0.50f + 0.30f * MathF.Sin(wx * 0.21f + wz * 0.15f) + 0.20f * MathF.Cos(wx * 0.49f - wz * 0.43f), 0.10f, 1.0f);
            float thicketField = Math.Clamp(0.48f + 0.34f * MathF.Sin(wx * 0.095f + wz * 0.065f) + 0.22f * MathF.Cos(wx * 0.21f - wz * 0.17f), 0.0f, 1.0f);
            bool inThicket = thicketField > 0.50f;
            float roll = rng.NextFloat01();

            switch (centerSurf)
            {
                case SurfGrass:
                {
                    if (smallRockBuckets != null && SampleCachedDistWaterMeters(in ctx, cx, cz) <= 1.4f && rng.NextFloat01() < 0.28f)
                    {
                        int riverCobbles = 2 + rng.NextInt(3);
                        for (int i = 0; i < riverCobbles; i++)
                        {
                            float ang = rng.NextFloat01() * MathF.Tau;
                            float dist = 0.06f + rng.NextFloat01() * 0.72f;
                            float sx = Math.Clamp(cx + MathF.Cos(ang) * dist, 0.15f, CellSpanF - 0.15f);
                            float sz = Math.Clamp(cz + MathF.Sin(ang) * dist, 0.15f, CellSpanF - 0.15f);
                            AddRiverCobbleCover(in ctx, smallRockBuckets, smallRockColors, sx, sz, rng.NextFloat01() * MathF.Tau, ref rng);
                        }
                    }
                    float pShrub = inThicket ? 0.16f : 0.08f;
                    bool shadedGrass = inThicket
                        || SampleCachedSurface(surfaces, Math.Clamp(cx - 3f, 0f, CellSpanF), cz) == SurfDirt
                        || SampleCachedSurface(surfaces, Math.Clamp(cx + 3f, 0f, CellSpanF), cz) == SurfDirt
                        || SampleCachedSurface(surfaces, cx, Math.Clamp(cz - 3f, 0f, CellSpanF)) == SurfDirt
                        || SampleCachedSurface(surfaces, cx, Math.Clamp(cz + 3f, 0f, CellSpanF)) == SurfDirt;
                    float pBranches = shadedGrass ? 0.035f : 0.004f;
                    if (roll < pShrub)
                    {
                        if (inThicket)
                        {
                            AddThicketCluster(in ctx, in buckets, cx, cz, ref rng);
                        }
                        else
                        {
                            int bushes = 1 + (rng.NextFloat01() < 0.35f ? 1 : 0);
                            for (int i = 0; i < bushes; i++)
                            {
                                if (!TryPickOffsetPoint(surfaces, cx, cz, 0.0f, 0.85f, allowRock: true, ref rng, out float px, out float pz))
                                    continue;
                                if (IsInsideRockFootprint(rockFootprints, px, pz, 1.02f)) continue;
                                AddShrubCover(in ctx, buckets.Shrubs, px, pz, rng.NextFloat01() * MathF.Tau, ref rng, 0.35f, 0.75f, xzSpread: 1.20f);
                            }
                        }
                    }
                    else if (roll < pShrub + pBranches)
                    {
                        if (TryPickOffsetPoint(surfaces, cx, cz, 0.10f, 1.10f, allowRock: true, ref rng, out float px, out float pz))
                            AddDryBranchCover(in ctx, in buckets, px, pz, rng.NextFloat01() * MathF.Tau, ref rng, 0.35f, 0.85f);
                    }
                    else if (roll < pShrub + pBranches + 0.16f)
                    {
                        int plants = 3 + rng.NextInt(3);
                        for (int i = 0; i < plants; i++)
                        {
                            if (!TryPickOffsetPoint(surfaces, cx, cz, 0.12f, 0.90f, allowRock: true, ref rng, out float px, out float pz))
                                continue;
                            AddUndergrowthCover(in ctx, buckets.Cover, px, pz, rng.NextFloat01() * MathF.Tau, ref rng, 0.14f, 0.32f);
                        }
                    }
                    else if (smallRockBuckets != null && roll < pShrub + pBranches + 0.16f + 0.045f)
                    {
                        int fieldstones = 1 + rng.NextInt(3);
                        for (int i = 0; i < fieldstones; i++)
                        {
                            if (!TryPickOffsetPoint(surfaces, cx, cz, 0.10f, 0.95f, allowRock: false, ref rng, out float sx, out float sz))
                                continue;
                            AddMontaneFieldstoneCover(in ctx, smallRockBuckets, smallRockColors, sx, sz, rng.NextFloat01() * MathF.Tau, ref rng);
                        }
                    }
                    break;
                }
                case SurfDirt:
                {
                    if (smallRockBuckets != null && SampleCachedDistWaterMeters(in ctx, cx, cz) <= 1.4f && rng.NextFloat01() < 0.34f)
                    {
                        int riverCobbles = 2 + rng.NextInt(3);
                        for (int i = 0; i < riverCobbles; i++)
                        {
                            float ang = rng.NextFloat01() * MathF.Tau;
                            float dist = 0.06f + rng.NextFloat01() * 0.72f;
                            float sx = Math.Clamp(cx + MathF.Cos(ang) * dist, 0.15f, CellSpanF - 0.15f);
                            float sz = Math.Clamp(cz + MathF.Sin(ang) * dist, 0.15f, CellSpanF - 0.15f);
                            AddRiverCobbleCover(in ctx, smallRockBuckets, smallRockColors, sx, sz, rng.NextFloat01() * MathF.Tau, ref rng);
                        }
                    }
                    float clumpMod = Math.Clamp(0.65f + 0.45f * clump, 0.50f, 1.05f);
                    float cShade = SampleUnitGridBilinear(coniferShade, cx, cz);
                    float pShrub = inThicket ? 0.26f : 0.16f;
                    const float pTwigs = 0.105f;
                    float pGrass = 0.22f * clumpMod * UnderstoryDensityScale(cShade, ecoCanopyTrans);
                    const float pBark = 0.044f;
                    const float pStones = 0.032f;

                    if (roll < pShrub)
                    {
                        if (inThicket && rng.NextFloat01() < 0.72f)
                        {
                            AddThicketCluster(in ctx, in buckets, cx, cz, ref rng);
                        }
                        else
                        {
                            int bushes = 1 + rng.NextInt(3);
                            for (int i = 0; i < bushes; i++)
                            {
                                if (!TryPickOffsetPoint(surfaces, cx, cz, 0.0f, 0.95f, allowRock: true, ref rng, out float px, out float pz))
                                    continue;
                                if (IsInsideRockFootprint(rockFootprints, px, pz, 1.02f)) continue;
                                AddShrubCover(in ctx, buckets.Shrubs, px, pz, rng.NextFloat01() * MathF.Tau, ref rng, 0.32f, 0.85f, xzSpread: 1.20f);
                            }
                            int anchoredHerbs = 1 + rng.NextInt(2);
                            for (int i = 0; i < anchoredHerbs; i++)
                            {
                                if (!TryPickOffsetPoint(surfaces, cx, cz, 0.10f, 0.55f, allowRock: false, ref rng, out float px, out float pz))
                                    continue;
                                AddUndergrowthCover(in ctx, buckets.Cover, px, pz, rng.NextFloat01() * MathF.Tau, ref rng, 0.14f, 0.30f);
                            }
                        }
                    }
                    else if (roll < pShrub + pTwigs)
                    {
                        if (TryPickOffsetPoint(surfaces, cx, cz, 0.10f, 1.15f, allowRock: true, ref rng, out float px, out float pz))
                            AddDryBranchCover(in ctx, in buckets, px, pz, rng.NextFloat01() * MathF.Tau, ref rng, 0.35f, 0.95f);
                    }
                    else if (roll < pShrub + pTwigs + pGrass)
                    {
                        int tufts = 3 + rng.NextInt(3);
                        int spawned = 0;
                        for (int i = 0; i < tufts; i++)
                        {
                            if (!TryPickOffsetPoint(surfaces, cx, cz, 0.15f, 0.95f, allowRock: true, ref rng, out float px, out float pz))
                                continue;
                            float spread = 1.15f + 0.35f * rng.NextFloat01();
                            AddGrassTuftCover(in ctx, in buckets, px, pz, rng.NextFloat01() * MathF.Tau, ref rng, 0.18f, 0.46f, spread, 0.55f);
                            spawned++;
                        }
                        if (spawned >= 2 && rng.NextFloat01() < 0.45f)
                        {
                            int tucked = 1 + rng.NextInt(2);
                            for (int i = 0; i < tucked; i++)
                            {
                                if (!TryPickOffsetPoint(surfaces, cx, cz, 0.08f, 0.42f, allowRock: true, ref rng, out float hx, out float hz))
                                    continue;
                                AddUndergrowthCover(in ctx, buckets.Cover, hx, hz, rng.NextFloat01() * MathF.Tau, ref rng, 0.14f, 0.30f);
                            }
                        }
                    }
                    else if (roll < pShrub + pTwigs + pGrass + pBark)
                    {
                        int pieces = 1 + rng.NextInt(3);
                        for (int i = 0; i < pieces; i++)
                        {
                            if (!TryPickOffsetPoint(surfaces, cx, cz, 0.10f, 0.70f, allowRock: true, ref rng, out float px, out float pz))
                                continue;
                            AddBarkDebrisCover(in ctx, buckets.Cover, px, pz, rng.NextFloat01() * MathF.Tau, ref rng);
                        }
                    }
                    else if (smallRockBuckets != null && roll < pShrub + pTwigs + pGrass + pBark + pStones)
                    {
                        int stones = 1 + rng.NextInt(2);
                        for (int i = 0; i < stones; i++)
                        {
                            if (!TryPickOffsetPoint(surfaces, cx, cz, 0.08f, 0.75f, allowRock: true, ref rng, out float sx, out float sz))
                                continue;
                            AddPebbleStoneCover(in ctx, smallRockBuckets, smallRockColors, sx, sz, rng.NextFloat01() * MathF.Tau, ref rng, 0.08f, 0.22f);
                        }
                    }
                    else if (_assets.ConiferSapling != null && roll < pShrub + pTwigs + pGrass + pBark + pStones + 0.032f)
                    {
                        AddSaplingCover(in ctx, buckets.Shrubs, cx, cz, rng.NextFloat01() * MathF.Tau, ref rng, 0.65f, 1.85f);
                    }
                    else if (smallRockBuckets != null && roll < pShrub + pTwigs + pGrass + pBark + pStones + 0.032f + 0.065f)
                    {
                        int fieldstones = 2 + rng.NextInt(3);
                        for (int i = 0; i < fieldstones; i++)
                        {
                            if (!TryPickOffsetPoint(surfaces, cx, cz, 0.10f, 1.05f, allowRock: false, ref rng, out float sx, out float sz))
                                continue;
                            AddMontaneFieldstoneCover(in ctx, smallRockBuckets, smallRockColors, sx, sz, rng.NextFloat01() * MathF.Tau, ref rng);
                        }
                    }
                    break;
                }
                case SurfGravel:
                {
                    SampleCachedSlope(heights, cx, cz, out float gdx, out float gdz);
                    float gravelSlope = MathF.Sqrt(gdx * gdx + gdz * gdz);
                    float gravelY = ctx.SampleGroundHeight(cx, cz);
                    float gravelElevAsl = ToEffectiveAslM(terrain, gravelY);
                    bool wetGravel = IsWetOrSubmergedChannel(in ctx, cx, cz);
                    if (wetGravel)
                    {
                        if (smallRockBuckets != null && rng.NextFloat01() < 0.56f)
                        {
                            int riverCobbles = 3 + rng.NextInt(5);
                            for (int i = 0; i < riverCobbles; i++)
                            {
                                float ang = rng.NextFloat01() * MathF.Tau;
                                float dist = 0.06f + rng.NextFloat01() * 0.72f;
                                float sx = Math.Clamp(cx + MathF.Cos(ang) * dist, 0.15f, CellSpanF - 0.15f);
                                float sz = Math.Clamp(cz + MathF.Sin(ang) * dist, 0.15f, CellSpanF - 0.15f);
                                AddRiverCobbleCover(in ctx, smallRockBuckets, smallRockColors, sx, sz, rng.NextFloat01() * MathF.Tau, ref rng);
                            }
                        }
                    }
                    else if (gravelElevAsl > 3150.0f || gravelSlope >= 0.22f)
                    {
                        float talusProb = gravelElevAsl > 3150.0f ? (gravelSlope < 0.70f ? 0.20f : 0.11f) : 0.11f;
                        if (smallRockBuckets != null && _assets.ScreeVariants.Length > 0 && roll < talusProb)
                        {
                            int talusCount = 1 + rng.NextInt(3);
                            for (int i = 0; i < talusCount; i++)
                            {
                                float ang = rng.NextFloat01() * MathF.Tau;
                                float dist = 0.15f + rng.NextFloat01() * 0.85f;
                                float sx = Math.Clamp(cx + MathF.Cos(ang) * dist, 0.20f, CellSpanF - 0.20f);
                                float sz = Math.Clamp(cz + MathF.Sin(ang) * dist, 0.20f, CellSpanF - 0.20f);
                                byte ss = SampleCachedSurface(surfaces, sx, sz);
                                if (ss != SurfGravel && ss != SurfRock) continue;
                                if (IsWetOrSubmergedChannel(in ctx, sx, sz)) continue;
                                if (IsInsideRockFootprint(rockFootprints, sx, sz, 0.85f)) continue;
                                if (!IsClearForHerbaceousGroundCover(terrain, minX, minZ, sx, sz, 0.45f, custom1, waterSamples))
                                    continue;
                                AddTalusScreeBlock(in ctx, smallRockBuckets, smallRockColors, sx, sz, ref rng);
                            }
                            break;
                        }
                    }

                    float gShade = SampleUnitGridBilinear(coniferShade, cx, cz);
                    float pGravelTwigs = gShade > 0.15f ? 0.11f : 0.065f;
                    float pGravelBark = gShade > 0.15f ? 0.045f : 0.022f;
                    const float pGravelStones = 0.095f;
                    if (roll < 0.16f)
                    {
                        int tufts = 1 + rng.NextInt(2);
                        for (int i = 0; i < tufts; i++)
                        {
                            if (!TryPickOffsetPoint(surfaces, cx, cz, 0.10f, 0.65f, allowRock: true, ref rng, out float px, out float pz))
                                continue;
                            AddGrassTuftCover(in ctx, in buckets, px, pz, rng.NextFloat01() * MathF.Tau, ref rng, 0.22f, 0.50f, 1.15f, 0.50f);
                        }
                    }
                    else if (roll < 0.23f)
                    {
                        if (!IsInsideRockFootprint(rockFootprints, cx, cz, 1.02f))
                            AddShrubCover(in ctx, buckets.Shrubs, cx, cz, rng.NextFloat01() * MathF.Tau, ref rng, 0.38f, 0.74f, xzSpread: 1.18f);
                    }
                    else if (roll < 0.23f + pGravelTwigs)
                    {
                        int pieces = 1 + (gShade > 0.15f ? rng.NextInt(2) : 0);
                        for (int i = 0; i < pieces; i++)
                        {
                            if (!TryPickOffsetPoint(surfaces, cx, cz, 0.08f, 1.05f, allowRock: true, ref rng, out float px, out float pz))
                                continue;
                            AddDryBranchCover(in ctx, in buckets, px, pz, rng.NextFloat01() * MathF.Tau, ref rng, 0.45f, 1.05f);
                        }
                    }
                    else if (roll < 0.23f + pGravelTwigs + pGravelBark)
                    {
                        int pieces = 1 + rng.NextInt(2);
                        for (int i = 0; i < pieces; i++)
                        {
                            if (!TryPickOffsetPoint(surfaces, cx, cz, 0.08f, 0.65f, allowRock: true, ref rng, out float px, out float pz))
                                continue;
                            AddBarkDebrisCover(in ctx, buckets.Cover, px, pz, rng.NextFloat01() * MathF.Tau, ref rng);
                        }
                    }
                    else if (smallRockBuckets != null && roll < 0.23f + pGravelTwigs + pGravelBark + pGravelStones)
                    {
                        int cobbles = 1 + rng.NextInt(3);
                        for (int i = 0; i < cobbles; i++)
                        {
                            if (!TryPickOffsetPoint(surfaces, cx, cz, 0.08f, 0.85f, allowRock: true, ref rng, out float sx, out float sz))
                                continue;
                            AddPebbleStoneCover(in ctx, smallRockBuckets, smallRockColors, sx, sz, rng.NextFloat01() * MathF.Tau, ref rng, 0.09f, 0.24f, allowRiparianBank: true);
                        }
                    }
                    break;
                }
                case SurfRock:
                {
                    if (smallRockBuckets != null && IsWetOrSubmergedChannel(in ctx, cx, cz) && rng.NextFloat01() < 0.34f)
                    {
                        int riverCobbles = 2 + rng.NextInt(3);
                        for (int i = 0; i < riverCobbles; i++)
                        {
                            float ang = rng.NextFloat01() * MathF.Tau;
                            float dist = 0.06f + rng.NextFloat01() * 0.72f;
                            float sx = Math.Clamp(cx + MathF.Cos(ang) * dist, 0.15f, CellSpanF - 0.15f);
                            float sz = Math.Clamp(cz + MathF.Sin(ang) * dist, 0.15f, CellSpanF - 0.15f);
                            AddRiverCobbleCover(in ctx, smallRockBuckets, smallRockColors, sx, sz, rng.NextFloat01() * MathF.Tau, ref rng);
                        }
                    }
                    SampleCachedSlope(heights, cx, cz, out float dhdx, out float dhdz);
                    float rockSlope = MathF.Sqrt(dhdx * dhdx + dhdz * dhdz);
                    float centerY = ctx.SampleGroundHeight(cx, cz);
                    float elevAsl = ToEffectiveAslM(terrain, centerY);
                    if (rockSlope < RockSoilPocketMaxSlope)
                    {
                        const float pocketProbeM = 1.5f;
                        float pocketRimY = 0.25f * (
                            SampleCachedHeight(heights, Math.Clamp(cx + pocketProbeM, 0f, CellSpanF), cz)
                            + SampleCachedHeight(heights, Math.Clamp(cx - pocketProbeM, 0f, CellSpanF), cz)
                            + SampleCachedHeight(heights, cx, Math.Clamp(cz + pocketProbeM, 0f, CellSpanF))
                            + SampleCachedHeight(heights, cx, Math.Clamp(cz - pocketProbeM, 0f, CellSpanF)));
                        float pocketSoil = GodotMath.SmoothStep01(RockSoilPocketConcavityLowM, RockSoilPocketConcavityHighM, pocketRimY - centerY)
                            * (1.0f - rockSlope / RockSoilPocketMaxSlope);
                        if (rng.NextFloat01() < pocketSoil * MathF.Min(1.0f, cellGrassProd))
                        {
                            int pocketPlants = 2 + rng.NextInt(3);
                            for (int i = 0; i < pocketPlants; i++)
                            {
                                if (!TryPickOffsetPoint(surfaces, cx, cz, 0.05f, 0.65f, allowRock: true, ref rng, out float ppx, out float ppz))
                                    continue;
                                float ppyaw = rng.NextFloat01() * MathF.Tau;
                                if (rng.NextFloat01() < 0.55f)
                                    AddGrassTuftCover(in ctx, in buckets, ppx, ppz, ppyaw, ref rng, 0.10f, 0.26f, 1.05f, 0.50f);
                                else
                                    AddUndergrowthCover(in ctx, buckets.Cover, ppx, ppz, ppyaw, ref rng, 0.14f, 0.20f);
                            }
                        }
                    }
                    if (elevAsl > 3150.0f || rockSlope >= 0.22f)
                    {
                        float screeProb = elevAsl > 3150.0f ? (rockSlope < 0.70f ? 0.14f : 0.06f) : 0.08f;
                        if (smallRockBuckets != null && _assets.ScreeVariants.Length > 0 && roll < screeProb)
                        {
                            int screeCount = 1 + rng.NextInt(3);
                            for (int i = 0; i < screeCount; i++)
                            {
                                float ang = rng.NextFloat01() * MathF.Tau;
                                float dist = 0.15f + rng.NextFloat01() * 0.85f;
                                float sx = Math.Clamp(cx + MathF.Cos(ang) * dist, 0.20f, CellSpanF - 0.20f);
                                float sz = Math.Clamp(cz + MathF.Sin(ang) * dist, 0.20f, CellSpanF - 0.20f);
                                byte ss = SampleCachedSurface(surfaces, sx, sz);
                                if (ss != SurfRock && ss != SurfGravel) continue;
                                if (IsInsideRockFootprint(rockFootprints, sx, sz, 0.85f)) continue;
                                if (!IsClearForHerbaceousGroundCover(terrain, minX, minZ, sx, sz, 0.45f, custom1, waterSamples))
                                    continue;
                                AddTalusScreeBlock(in ctx, smallRockBuckets, smallRockColors, sx, sz, ref rng);
                            }
                        }
                        else if (largeBoulderBuckets != null
                            && (rockSlope >= 0.28f || (elevAsl > 3250.0f && rockSlope >= 0.16f))
                            && cx >= 1.5f && cx <= CellSpanF - 1.5f && cz >= 1.5f && cz <= CellSpanF - 1.5f)
                        {
                            float finProb = rockSlope >= 0.35f ? 0.012f : 0.006f;
                            if (roll >= screeProb && roll < screeProb + finProb)
                            {
                                // Roll fin dimensions before clearance checks so the exact fin radius is tested
                                // against trees, rocks, logs, stumps, brush, and other fins without mutating rockFootprints.
                                bool useOutcrop = _assets.GraniteOutcropVariants != null
                                    && _assets.GraniteOutcropVariants.Length > 0
                                    && rng.NextFloat01() < 0.70f;
                                WildernessAssets.MeshAsset finAsset = useOutcrop
                                    ? _assets.GraniteOutcropVariants![rng.NextInt(_assets.GraniteOutcropVariants.Length)]
                                    : (_assets.BoulderVariants.Length > 0 ? _assets.BoulderVariants[rng.NextInt(_assets.BoulderVariants.Length)] : _assets.Boulder01);
                                float finH = 1.2f + rng.NextFloat01() * 2.0f;
                                float finScale = finH / MathF.Max(0.10f, finAsset.NativeHeightM);
                                float finScaleXZ = finScale * (0.95f + rng.NextFloat01() * 0.25f);
                                float finRadius = MathF.Max(0.8f, finScaleXZ * finAsset.NativeMaxHorizRadiusM);

                                Meter fxm = Meter.Create(minX + cx);
                                Meter fzm = Meter.Create(minZ + cz);
                                if (terrain.IsClearOfFluvialChannel(fxm, fzm, Meter.Create(MathF.Max(1.6f, finRadius)))
                                    && !IsNearSubmergedWater(terrain, minX + cx, minZ + cz, MathF.Max(1.8f, finRadius))
                                    && !IsInsideRockFootprint(rockFootprints, cx, cz, 1.15f, 0.60f, finRadius)
                                    && !IsInsideRockFootprint(finFootprints, cx, cz, 1.0f, 0.40f, finRadius)
                                    && !IsInsideRockFootprint(nonRockObstacles, cx, cz, 1.0f, 0.25f, finRadius)
                                    && !IsOverlappingTreeFootprint(treeFootprints, cx, cz, finRadius, RockTreeSafetyMarginM))
                                {
                                    float targetSpan = finScaleXZ * finAsset.NativeSpanM;
                                    const float finUpBlend = 0.32f;
                                    float finSlopeSink = MathF.Max(
                                        MathF.Max(finH, targetSpan * 0.55f) * rockSlope * 0.68f,
                                        ComputeMinRockSlopeSinkM(rockSlope, targetSpan, finScaleXZ, finAsset.NativeMaxHorizRadiusM, finUpBlend));
                                    float finEmbedY = MathF.Min(finH * 0.50f, finSlopeSink + finH * 0.32f);
                                    float finUphillM = rockSlope > 0.25f ? MathF.Min(finRadius * 0.25f, finSlopeSink * 0.45f) : 0f;
                                    float finShiftX = finUphillM > 0f ? (dhdx / rockSlope) * finUphillM : 0f;
                                    float finShiftZ = finUphillM > 0f ? (dhdz / rockSlope) * finUphillM : 0f;
                                    Vector3 finUp = Vector3.Up.Lerp(SlopeToNormal(dhdx, dhdz), finUpBlend).Normalized();
                                    float finYaw = rng.NextFloat01() * MathF.Tau;
                                    float finPitch = Mathf.DegToRad(rng.NextFloat01() * 14.0f - 4.0f);
                                    Basis finBasis = BasisAlignedToNormal(finUp, finYaw, Vector3.One)
                                        * Basis.FromEuler(new Vector3(finPitch, 0f, 0f));
                                    var finXform = new Transform3D(finBasis, new Vector3(cx + finShiftX, centerY - finEmbedY, cz + finShiftZ))
                                        * ScaledLocal(Vector3.Zero, Vector3.Zero, new Vector3(finScaleXZ, finScale, finScaleXZ));
                                    AddCellAssetToBuckets(largeBoulderBuckets, cx, cz, finAsset, finXform, BatchSplitMode.SubCell2x2,
                                        colorBuckets: largeBoulderColors, instanceColor: new Color(finEmbedY, 0f, 0f, 0.5f), hasInstanceColor: true);
                                    finFootprints.Add((cx, cz, finRadius));
                                }
                            }
                        }
                    }
                    break;
                }
                case SurfMud:
                case SurfSand:
                {
                    if (smallRockBuckets != null && IsWetOrSubmergedChannel(in ctx, cx, cz))
                    {
                        float cobbleProb = centerSurf == SurfSand ? 0.32f : 0.18f;
                        if (rng.NextFloat01() < cobbleProb)
                        {
                            int riverCobbles = 2 + rng.NextInt(centerSurf == SurfSand ? 3 : 2);
                            for (int i = 0; i < riverCobbles; i++)
                            {
                                float ang = rng.NextFloat01() * MathF.Tau;
                                float dist = 0.06f + rng.NextFloat01() * 0.72f;
                                float sx = Math.Clamp(cx + MathF.Cos(ang) * dist, 0.15f, CellSpanF - 0.15f);
                                float sz = Math.Clamp(cz + MathF.Sin(ang) * dist, 0.15f, CellSpanF - 0.15f);
                                AddRiverCobbleCover(in ctx, smallRockBuckets, smallRockColors, sx, sz, rng.NextFloat01() * MathF.Tau, ref rng);
                            }
                        }
                    }
                    float branchProb = centerSurf == SurfSand ? 0.003f : 0.015f;
                    if (roll < branchProb)
                    {
                        AddDryBranchCover(in ctx, in buckets, cx, cz, rng.NextFloat01() * MathF.Tau, ref rng, 0.35f, 0.85f);
                    }
                    else if (roll < branchProb + 0.44f)
                    {
                        int tufts = 2 + rng.NextInt(3);
                        for (int i = 0; i < tufts; i++)
                        {
                            if (!TryPickOffsetPoint(surfaces, cx, cz, 0.10f, 0.85f, allowRock: true, ref rng, out float px, out float pz))
                                continue;
                            AddGrassTuftCover(in ctx, in buckets, px, pz, rng.NextFloat01() * MathF.Tau, ref rng,
                                0.26f, 0.64f, 1.22f, 0.38f, isRiparianBank: true, fluvialClearanceM: 0.25f);
                        }
                        if (centerSurf == SurfMud && rng.NextFloat01() < 0.22f && !IsInsideRockFootprint(rockFootprints, cx, cz, 1.02f))
                            AddShrubCover(in ctx, buckets.Shrubs, cx, cz, rng.NextFloat01() * MathF.Tau, ref rng, 0.50f, 1.05f, xzSpread: 1.40f, riparianOnly: true);
                    }
                    break;
                }
            }
        }

        grassCount = 0;
        foreach (List<Transform3D> bucket in buckets.Grass.Values)
            grassCount += bucket.Count;

        // Pass 1c-wf: Bunched Colorado alpine wildflower drifts in sunlit meadows and aspen groves.
        if (_assets.WildflowerVariants.Length > 0)
        {
            var wfCountRng = new SplitMix32(StableHash($"wildflower_drifts_{coord.CellX}_{coord.CellZ}"));
            int driftAttempts = StochasticRound((10 + wfCountRng.NextInt(7)) * MathF.Min(1.0f, cellGrassProd), ref wfCountRng);
            for (int d = 0; d < driftAttempts; d++)
            {
                var wfRng = new SplitMix32(StableHash($"wildflower_drift_{coord.CellX}_{coord.CellZ}_{d}"));
                float dx = 3.0f + wfRng.NextFloat01() * (CellSpanF - 6.0f);
                float dz = 3.0f + wfRng.NextFloat01() * (CellSpanF - 6.0f);
                byte dSurf = SampleCachedSurface(surfaces, dx, dz);
                if (dSurf != SurfGrass && dSurf != SurfDirt) continue;
                float dcShade = SampleUnitGridBilinear(coniferShade, dx, dz);
                if (wfRng.NextFloat01() >= WildflowerLightResponse(dcShade, ecoCanopyTrans)) continue;

                int primarySpecies = wfRng.NextInt(_assets.WildflowerVariants.Length);
                int secondarySpecies = wfRng.NextInt(_assets.WildflowerVariants.Length);
                float driftRadius = 1.35f + wfRng.NextFloat01() * 2.25f;
                float driftAngle = wfRng.NextFloat01() * MathF.Tau;
                float driftCos = MathF.Cos(driftAngle);
                float driftSin = MathF.Sin(driftAngle);
                float aspect = 1.15f + wfRng.NextFloat01() * 0.75f;
                int clumpCount = 6 + wfRng.NextInt(9);

                for (int c = 0; c < clumpCount; c++)
                {
                    var plantRng = new SplitMix32(wfRng.NextUInt());
                    float rNorm = MathF.Pow(plantRng.NextFloat01(), 0.72f);
                    float ang = plantRng.NextFloat01() * MathF.Tau;
                    float lxOff = MathF.Cos(ang) * rNorm * driftRadius * aspect;
                    float lzOff = MathF.Sin(ang) * rNorm * driftRadius;
                    float px = Math.Clamp(dx + lxOff * driftCos - lzOff * driftSin, 0.25f, CellSpanF - 0.25f);
                    float pz = Math.Clamp(dz + lxOff * driftSin + lzOff * driftCos, 0.25f, CellSpanF - 0.25f);
                    byte plantSurf = SampleCachedSurface(surfaces, px, pz);
                    if (plantSurf != SurfGrass && plantSurf != SurfDirt) continue;
                    float wfShade = SampleUnitGridBilinear(coniferShade, px, pz);
                    if (plantRng.NextFloat01() >= WildflowerLightResponse(wfShade, ecoCanopyTrans)) continue;
                    if (IsInsideRockFootprint(rockFootprints, px, pz, 1.02f)) continue;
                    if (!IsClearForHerbaceousGroundCover(terrain, minX, minZ, px, pz, 0.45f, custom1, waterSamples))
                        continue;

                    int spIdx = plantRng.NextFloat01() < 0.80f ? primarySpecies : secondarySpecies;
                    WildernessAssets.MeshAsset wf = _assets.WildflowerVariants[spIdx];
                    float py = ctx.SampleGroundHeight(px, pz);
                    Vector3 n = SampleCachedNormal(heights, px, pz);
                    Vector3 up = Vector3.Up.Lerp(n, 0.42f).Normalized();
                    float targetH = (0.30f + plantRng.NextFloat01() * 0.22f) * Tuning.GrassHeightMult;
                    float scY = targetH / MathF.Max(0.10f, wf.NativeHeightM);
                    float scXZ = scY * (0.88f + plantRng.NextFloat01() * 0.28f);
                    Basis basis = BasisAlignedToNormal(up, plantRng.NextFloat01() * MathF.Tau, new Vector3(scXZ, scY, scXZ));
                    float wfDry = Math.Clamp(0.48f + Math.Clamp(n.Z, -1.0f, 1.0f) * 0.25f, 0.15f, 0.90f);
                    Color wfColor = PackWildflowerInstanceColor(wfDry, plantRng.NextFloat01(), wfShade);
                    AddCellAssetToBuckets(buckets.Wildflowers, px, pz, wf, new Transform3D(basis, new Vector3(px, py - 0.03f, pz)),
                        BatchSplitMode.SubCell2x2, colorBuckets: buckets.WildflowerColors, instanceColor: wfColor, hasInstanceColor: true);
                }
            }
        }

        AppendBuckets(outputBuckets, buckets.Grass, castShadow: true, 162.0f, 12.0f, 1.0f, buckets.GrassColors, BucketLodCategory.PlantAndGrass);
        AppendBuckets(outputBuckets, buckets.Wildflowers, castShadow: false, 162.0f, 12.0f, 1.0f, buckets.WildflowerColors, BucketLodCategory.PlantAndGrass);
        AppendBuckets(outputBuckets, buckets.Cover, castShadow: false, 162.0f, 12.0f, 0.50f, lodCategory: BucketLodCategory.PlantAndGrass);
        AppendBuckets(outputBuckets, buckets.Shrubs, castShadow: false, 162.0f, 12.0f, 1.0f, lodCategory: BucketLodCategory.PlantAndGrass);
        AppendBuckets(outputBuckets, buckets.Twigs, castShadow: false, 48.0f, 5.0f, 1.0f, buckets.TwigColors);
    }

    private void AddCollarPlant(
        in CellGroundCoverContext ctx, in GroundCoverBucketSet buckets,
        float px, float pz, ref SplitMix32 rng, bool includeBark)
    {
        float yaw = rng.NextFloat01() * MathF.Tau;
        float roll = rng.NextFloat01();
        if (roll < 0.58f)
            AddUndergrowthCover(in ctx, buckets.Cover, px, pz, yaw, ref rng, 0.14f, 0.32f);
        else if (roll < 0.95f)
            AddGrassTuftCover(in ctx, in buckets, px, pz, yaw, ref rng, 0.28f, 0.68f, 1.15f, 0.50f);
        else if (roll < 0.98f)
            AddDryBranchCover(in ctx, in buckets, px, pz, yaw, ref rng, 0.35f, 0.80f);
        else if (includeBark)
            AddBarkDebrisCover(in ctx, buckets.Cover, px, pz, yaw, ref rng);
    }

    private void AddThicketCluster(
        in CellGroundCoverContext ctx, in GroundCoverBucketSet buckets,
        float cx, float cz, ref SplitMix32 rng)
    {
        int bushes = 2 + rng.NextInt(2);
        for (int i = 0; i < bushes; i++)
        {
            if (!TryPickOffsetPoint(ctx.Surfaces, cx, cz, 0.0f, 1.15f, allowRock: true, ref rng, out float px, out float pz))
                continue;
            if (IsInsideRockFootprint(ctx.RockFootprints, px, pz, 1.02f)) continue;
            float xzSpread = 1.15f + 0.20f * rng.NextFloat01();
            AddShrubCover(in ctx, buckets.Shrubs, px, pz, rng.NextFloat01() * MathF.Tau, ref rng, 0.38f, 0.85f, xzSpread: xzSpread);
        }

        int underPlants = 3 + rng.NextInt(3);
        for (int i = 0; i < underPlants; i++)
        {
            if (!TryPickOffsetPoint(ctx.Surfaces, cx, cz, 0.15f, 1.25f, allowRock: true, ref rng, out float px, out float pz))
                continue;
            AddUndergrowthCover(in ctx, buckets.Cover, px, pz, rng.NextFloat01() * MathF.Tau, ref rng, 0.14f, 0.32f);
        }

        if (_assets.ConiferSapling != null && rng.NextFloat01() < 0.30f
            && TryPickOffsetPoint(ctx.Surfaces, cx, cz, 0.25f, 1.25f, allowRock: true, ref rng, out float sx, out float sz))
        {
            AddSaplingCover(in ctx, buckets.Shrubs, sx, sz, rng.NextFloat01() * MathF.Tau, ref rng, 0.65f, 1.85f);
        }

        if (rng.NextFloat01() < 0.25f
            && TryPickOffsetPoint(ctx.Surfaces, cx, cz, 0.10f, 1.00f, allowRock: true, ref rng, out float tx, out float tz))
        {
            AddDryBranchCover(in ctx, in buckets, tx, tz, rng.NextFloat01() * MathF.Tau, ref rng, 0.40f, 0.85f);
        }
    }

    private static bool IsClearForHerbaceousGroundCover(
        TerrainField? terrain, double minX, double minZ, float lx, float lz,
        float fluvialClearanceM = 0.35f, float[]? custom1 = null,
        WaterSample[]? waterSamples = null, bool allowRiparianBank = false)
    {
        bool interior = lx >= fluvialClearanceM && lz >= fluvialClearanceM
            && lx <= CellSpanF - fluvialClearanceM && lz <= CellSpanF - fluvialClearanceM;
        if (interior && waterSamples != null && waterSamples.Length == CellGridSide * CellGridSide)
        {
            int x0 = Math.Clamp((int)MathF.Floor(lx), 0, CellSpanM);
            int z0 = Math.Clamp((int)MathF.Floor(lz), 0, CellSpanM);
            int x1 = Math.Min(CellSpanM, x0 + 1);
            int z1 = Math.Min(CellSpanM, z0 + 1);
            int i00 = z0 * CellGridSide + x0;
            int i10 = z0 * CellGridSide + x1;
            int i01 = z1 * CellGridSide + x0;
            int i11 = z1 * CellGridSide + x1;

            ref readonly WaterSample w00 = ref waterSamples[i00];
            ref readonly WaterSample w10 = ref waterSamples[i10];
            ref readonly WaterSample w01 = ref waterSamples[i01];
            ref readonly WaterSample w11 = ref waterSamples[i11];

            bool sub00 = w00.IsSubmerged || w00.WaterDepthMeters > OpenWaterDepthThresholdMeters;
            bool sub10 = w10.IsSubmerged || w10.WaterDepthMeters > OpenWaterDepthThresholdMeters;
            bool sub01 = w01.IsSubmerged || w01.WaterDepthMeters > OpenWaterDepthThresholdMeters;
            bool sub11 = w11.IsSubmerged || w11.WaterDepthMeters > OpenWaterDepthThresholdMeters;
            if (sub00 && sub10 && sub01 && sub11)
                return false;

            bool nearWetGround = sub00 || sub10 || sub01 || sub11
                || (!allowRiparianBank
                    && (w00.WetnessFrac > OpenWaterWetnessThreshold || w10.WetnessFrac > OpenWaterWetnessThreshold
                        || w01.WetnessFrac > OpenWaterWetnessThreshold || w11.WetnessFrac > OpenWaterWetnessThreshold));

            if (!nearWetGround && custom1 != null && custom1.Length >= CellGridSide * CellGridSide * 4)
            {
                float minDistM = MathF.Min(
                    MathF.Min(custom1[i00 * 4], custom1[i10 * 4]),
                    MathF.Min(custom1[i01 * 4], custom1[i11 * 4]));
                float fastMargin = allowRiparianBank ? 0.5f : 2.5f;
                if (minDistM >= fluvialClearanceM + fastMargin)
                    return true;
            }
        }

        if (terrain == null)
            return true;
        Meter wxm = Meter.Create(minX + lx);
        Meter wzm = Meter.Create(minZ + lz);
        return allowRiparianBank
            ? terrain.IsClearForRiparianPlant(wxm, wzm, Meter.Create(fluvialClearanceM))
            : terrain.IsClearForUplandGroundCover(wxm, wzm, Meter.Create(fluvialClearanceM));
    }

    private void AddGrassTuftCover(
        in CellGroundCoverContext ctx, in GroundCoverBucketSet buckets,
        float lx, float lz, float yaw, ref SplitMix32 rng,
        float minHeightM, float maxHeightM, float xzSpread, float normalTilt,
        bool isRiparianBank = false, float fluvialClearanceM = 0.35f)
    {
        if (_assets.GrassTuftVariants.Length == 0) return;
        if (IsInsideRockFootprint(ctx.RockFootprints, lx, lz, 1.05f)) return;
        float wet = SampleCachedWaterWetnessFrac(ctx.WaterSamples, ctx.CellHasAnyWater, lx, lz, ctx.Terrain, ctx.MinX, ctx.MinZ);
        if (wet > 0.25f)
        {
            isRiparianBank = true;
            fluvialClearanceM = MathF.Min(fluvialClearanceM, 0.22f);
        }
        if (!IsClearForHerbaceousGroundCover(ctx.Terrain, ctx.MinX, ctx.MinZ, lx, lz, fluvialClearanceM, ctx.Custom1, ctx.WaterSamples, allowRiparianBank: isRiparianBank))
            return;

        float y = ctx.SampleGroundHeight(lx, lz);
        Vector3 normal = SampleCachedNormal(ctx.Heights, lx, lz);
        Vector3 up = Vector3.Up.Lerp(normal, normalTilt).Normalized();
        WildernessAssets.MeshAsset tuft = _assets.GrassTuftVariants[rng.NextInt(_assets.GrassTuftVariants.Length)];

        float cShade = SampleUnitGridBilinear(ctx.ConiferShade, lx, lz);
        float elevAslM = ToEffectiveAslM(ctx.Terrain, y);
        float alpineScale = 1.0f - 0.52f * GodotMath.SmoothStep01(3250.0f, 3580.0f, elevAslM);
        float lightScale = Math.Clamp(0.48f + 0.58f * (1.0f - cShade) * (0.5f + 0.5f * ctx.EcoCanopyTrans), 0.42f, 1.18f);
        float siteScale = isRiparianBank
            ? 1.12f
            : Math.Clamp((0.72f + 0.38f * ctx.CellGrassProd) * lightScale * alpineScale, 0.36f, 1.30f);

        float targetH = (minHeightM + rng.NextFloat01() * (maxHeightM - minHeightM)) * Tuning.GrassHeightMult * siteScale;
        float scaleY = targetH / MathF.Max(0.12f, tuft.NativeHeightM);
        float scaleXZ = scaleY * xzSpread * Tuning.GrassSpreadMult;
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));

        float southness = Math.Clamp(normal.Z, -1.0f, 1.0f);
        float drynessBias = (isRiparianBank || wet > 0.08f)
            ? Math.Clamp(0.08f + (1.0f - Math.Clamp(wet * 4.0f, 0.0f, 1.0f)) * 0.12f, 0.06f, 0.22f)
            : Math.Clamp(0.48f + southness * 0.28f + (ctx.EcoGrassCuring - 0.35f) * 0.22f - cShade * 0.18f, 0.16f, 0.94f);
        Color instColor = PackGrassInstanceColor(drynessBias, rng.NextFloat01(), cShade);

        AddCellAssetToBuckets(buckets.Grass, lx, lz, tuft, new Transform3D(basis, new Vector3(lx, y - 0.03f, lz)),
            BatchSplitMode.SubCell2x2, colorBuckets: buckets.GrassColors, instanceColor: instColor, hasInstanceColor: true);
    }

    private void AddUndergrowthCover(
        in CellGroundCoverContext ctx,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> buckets,
        float lx, float lz, float yaw, ref SplitMix32 rng, float minHeightM, float maxHeightM)
    {
        WildernessAssets.MeshAsset[] pool = _assets.UnderstoryVariants.Length > 0
            ? _assets.UnderstoryVariants
            : _assets.NettleVariants;
        if (pool.Length == 0) return;
        if (IsInsideRockFootprint(ctx.RockFootprints, lx, lz, 1.02f)) return;
        if (!IsClearForHerbaceousGroundCover(ctx.Terrain, ctx.MinX, ctx.MinZ, lx, lz, 0.35f, ctx.Custom1, ctx.WaterSamples))
            return;

        float y = ctx.SampleGroundHeight(lx, lz);
        Vector3 normal = SampleCachedNormal(ctx.Heights, lx, lz);
        Vector3 up = Vector3.Up.Lerp(normal, 0.50f).Normalized();
        WildernessAssets.MeshAsset plant = pool[rng.NextInt(pool.Length)];
        float clampedMin = Math.Clamp(minHeightM, 0.14f, 0.32f);
        float clampedMax = Math.Clamp(maxHeightM, clampedMin, 0.32f);
        float targetH = clampedMin + rng.NextFloat01() * (clampedMax - clampedMin);
        float maxSpan = targetH * 1.45f;
        float scale = MathF.Min(targetH / MathF.Max(0.03f, plant.NativeHeightM), maxSpan / MathF.Max(0.06f, plant.NativeSpanM));
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scale, scale, scale));
        AddCellAssetToBuckets(buckets, lx, lz, plant, new Transform3D(basis, new Vector3(lx, y - 0.03f, lz)), BatchSplitMode.SubCell2x2);
    }

    private void AddSaplingCover(
        in CellGroundCoverContext ctx,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> buckets,
        float lx, float lz, float yaw, ref SplitMix32 rng, float minHeightM, float maxHeightM)
    {
        if (_assets.ConiferSapling == null) return;
        float targetH = minHeightM + rng.NextFloat01() * (maxHeightM - minHeightM);
        float aboveGroundH = MathF.Max(0.2f, _assets.ConiferSapling.NativeHeightM - _assets.ConiferSapling.RootPlungeM);
        float scaleY = targetH / aboveGroundH;
        float scaleXZ = scaleY * (0.90f + 0.22f * rng.NextFloat01());
        float saplingTrunkOuterR = scaleXZ * _assets.ConiferSapling.NativeTrunkBaseRadiusM;
        if (IsInsideRockFootprint(ctx.RockFootprints, lx, lz, 1.0f, 0f, saplingTrunkOuterR)) return;
        if (IsInsideDeadfallCapsule(ctx.DeadfallCapsules, lx, lz, MathF.Max(0.50f, saplingTrunkOuterR + 0.40f))) return;
        float clearanceRadiusM = MathF.Max(0.8f, saplingTrunkOuterR);
        if (!ctx.Terrain.IsClearOfFluvialChannel(Meter.Create(ctx.MinX + lx), Meter.Create(ctx.MinZ + lz), Meter.Create(clearanceRadiusM)))
            return;

        float y = ctx.SampleGroundHeight(lx, lz);
        SampleCachedSlope(ctx.Heights, lx, lz, out float dhdx, out float dhdz);
        float slope = MathF.Sqrt(dhdx * dhdx + dhdz * dhdz);
        Vector3 up = Vector3.Up.Lerp(SlopeToNormal(dhdx, dhdz), 0.05f).Normalized();
        float sinkY = -(_assets.ConiferSapling.RootPlungeM * scaleY) - 0.04f - slope * 0.16f;
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));
        AddCellAssetToBuckets(buckets, lx, lz, _assets.ConiferSapling, new Transform3D(basis, new Vector3(lx, y + sinkY, lz)), BatchSplitMode.SubCell2x2);
        ctx.TreeFootprints?.Add((lx, lz, saplingTrunkOuterR));
    }

    private void AddShrubCover(
        in CellGroundCoverContext ctx,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> buckets,
        float lx, float lz, float yaw, ref SplitMix32 rng, float minHeightM, float maxHeightM,
        float xzSpread = 1.20f, bool riparianOnly = false)
    {
        WildernessAssets.MeshAsset[] pool = (riparianOnly && _assets.RiparianShrubVariants.Length > 0)
            ? _assets.RiparianShrubVariants
            : _assets.ShrubVariants;
        if (pool.Length == 0) return;
        if (!IsClearForHerbaceousGroundCover(ctx.Terrain, ctx.MinX, ctx.MinZ, lx, lz, riparianOnly ? 0.30f : 0.6f, ctx.Custom1, ctx.WaterSamples, allowRiparianBank: riparianOnly))
            return;

        float y = ctx.SampleGroundHeight(lx, lz);
        Vector3 normal = SampleCachedNormal(ctx.Heights, lx, lz);
        Vector3 up = Vector3.Up.Lerp(normal, 0.35f).Normalized();
        WildernessAssets.MeshAsset shrub = pool[rng.NextInt(pool.Length)];
        float clampedMin = Math.Clamp(minHeightM, 0.30f, 0.92f);
        float clampedMax = Math.Clamp(maxHeightM, clampedMin, 0.92f);
        float targetH = (clampedMin + rng.NextFloat01() * (clampedMax - clampedMin)) * Tuning.ShrubHeightMult;
        float scaleY = targetH / MathF.Max(0.15f, shrub.NativeHeightM);
        float clampedSpread = Math.Clamp(xzSpread, 1.15f, 1.55f);
        float scaleXZ = scaleY * clampedSpread * Tuning.ShrubSpreadMult * (0.95f + 0.10f * rng.NextFloat01());
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));
        AddCellAssetToBuckets(buckets, lx, lz, shrub, new Transform3D(basis, new Vector3(lx, y - 0.05f, lz)), BatchSplitMode.SubCell2x2);
    }

    private void AddBarkDebrisCover(
        in CellGroundCoverContext ctx,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> buckets,
        float lx, float lz, float yaw, ref SplitMix32 rng)
    {
        if (_assets.BarkDebrisVariants.Length == 0) return;
        if (IsInsideRockFootprint(ctx.RockFootprints, lx, lz, 0.72f)) return;
        if (!IsClearForHerbaceousGroundCover(ctx.Terrain, ctx.MinX, ctx.MinZ, lx, lz, 0.35f, ctx.Custom1, ctx.WaterSamples))
            return;

        float y = ctx.SampleGroundHeight(lx, lz);
        Vector3 normal = SampleCachedNormal(ctx.Heights, lx, lz);
        WildernessAssets.MeshAsset bark = _assets.BarkDebrisVariants[rng.NextInt(_assets.BarkDebrisVariants.Length)];
        float targetSpan = 0.24f + rng.NextFloat01() * 0.20f;
        float scale = targetSpan / MathF.Max(0.05f, bark.NativeSpanM);
        Basis basis = BasisAlignedToNormal(normal, yaw, new Vector3(scale, scale, scale));
        Vector3 pos = new Vector3(lx, y - 0.002f, lz) - normal * 0.003f;
        AddCellAssetToBuckets(buckets, lx, lz, bark, new Transform3D(basis, pos), BatchSplitMode.FineGrid6x6);
    }

    private void AddDryBranchCover(
        in CellGroundCoverContext ctx, in GroundCoverBucketSet buckets,
        float lx, float lz, float yaw, ref SplitMix32 rng,
        float minLenM = 0.60f, float maxLenM = 1.60f)
    {
        WildernessAssets.MeshAsset[] pool = _assets.DryBranchVariants;
        WildernessAssets.MeshAsset? branch = (pool != null && pool.Length > 0)
            ? pool[rng.NextInt(pool.Length)]
            : _assets.DryBranches;
        if (branch == null) return;
        float targetSpan = minLenM + rng.NextFloat01() * (maxLenM - minLenM);
        float spanScale = targetSpan / MathF.Max(0.20f, branch.NativeSpanM);
        float clearanceM = branch.NativeMaxHorizRadiusM * spanScale;
        if (!IsClearForHerbaceousGroundCover(ctx.Terrain, ctx.MinX, ctx.MinZ, lx, lz, clearanceM, ctx.Custom1, ctx.WaterSamples))
            return;

        float y = ctx.SampleGroundHeight(lx, lz);
        Vector3 normal = SampleCachedNormal(ctx.Heights, lx, lz);
        Basis basis = BasisAlignedToNormal(normal, yaw, new Vector3(spanScale, spanScale, spanScale));
        float sinkY = 0.002f + (1.0f - normal.Y) * 0.015f;
        AddCellAssetToBuckets(buckets.Twigs, lx, lz, branch, new Transform3D(basis, new Vector3(lx, y - sinkY, lz)),
            BatchSplitMode.FineGrid6x6, colorBuckets: buckets.TwigColors,
            instanceColor: PackDryBranchColor(0.95f, 0.90f, 0.82f, isCharred: false),
            hasInstanceColor: true);
    }

    private void AddPebbleStoneCover(
        in CellGroundCoverContext ctx,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> smallRockBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>>? smallRockColors,
        float lx, float lz, float yaw, ref SplitMix32 rng,
        float minHeightM, float maxHeightM, bool allowRiparianBank = false)
    {
        if (_assets.Stone01Variants.Length == 0) return;
        if (IsInsideRockFootprint(ctx.RockFootprints, lx, lz, 0.65f)) return;
        if (IsInsideDeadfallCapsule(ctx.DeadfallCapsules, lx, lz, 0.22f)) return;
        if (!IsClearForHerbaceousGroundCover(ctx.Terrain, ctx.MinX, ctx.MinZ, lx, lz, 0.25f, ctx.Custom1, ctx.WaterSamples, allowRiparianBank))
            return;

        WildernessAssets.MeshAsset stone = _assets.Stone01Variants[rng.NextInt(_assets.Stone01Variants.Length)];
        float stoneH = minHeightM + rng.NextFloat01() * (maxHeightM - minHeightM);
        float span = stoneH * (1.15f + rng.NextFloat01() * 0.45f);
        Vector3 sc = RockScale(stone.NativeSizeM, span, stoneH);
        sc = new Vector3(sc.X * (0.90f + rng.NextFloat01() * 0.30f), sc.Y, sc.Z * (0.90f + rng.NextFloat01() * 0.30f));
        SampleCachedSlope(ctx.Heights, lx, lz, out float dx, out float dz);
        float slope = MathF.Sqrt(dx * dx + dz * dz);
        Vector3 up = Vector3.Up.Lerp(SlopeToNormal(dx, dz), 0.72f).Normalized();
        Basis basis = BasisAlignedToNormal(up, yaw, sc);
        float worldSpan = MathF.Max(sc.X * stone.NativeSizeM.X, sc.Z * stone.NativeSizeM.Z);
        float slopeSink = ComputeMinRockSlopeSinkM(slope, worldSpan, MathF.Max(sc.X, sc.Z), stone.NativeMaxHorizRadiusM, 0.72f);
        float stoneEmbedY = MathF.Min(stoneH * 0.45f, slopeSink + stoneH * 0.30f);
        float y = ctx.SampleGroundHeight(lx, lz);
        AddCellAssetToBuckets(smallRockBuckets, lx, lz, stone,
            new Transform3D(basis, new Vector3(lx, y - stoneEmbedY, lz)),
            BatchSplitMode.FineGrid6x6,
            colorBuckets: smallRockColors, instanceColor: new Color(stoneEmbedY, 0f, 0f, 0.5f), hasInstanceColor: true);
    }

    private static float SampleCachedDistWaterMeters(in CellGroundCoverContext ctx, float lx, float lz)
    {
        if (ctx.Custom1 != null && ctx.Custom1.Length >= CellGridSide * CellGridSide * 4)
        {
            int ci = Math.Clamp((int)MathF.Round(lz), 0, CellSpanM) * CellGridSide
                   + Math.Clamp((int)MathF.Round(lx), 0, CellSpanM);
            return ctx.Custom1[ci * 4];
        }
        return float.PositiveInfinity;
    }

    private static bool IsWetOrSubmergedChannel(in CellGroundCoverContext ctx, float lx, float lz)
    {
        if (ctx.WaterSamples != null && !ctx.CellHasAnyWater)
            return false;
        if (ctx.WaterSamples != null && ctx.WaterSamples.Length == CellGridSide * CellGridSide)
        {
            int ix = Math.Clamp((int)MathF.Round(lx), 0, CellSpanM);
            int iz = Math.Clamp((int)MathF.Round(lz), 0, CellSpanM);
            int idx = iz * CellGridSide + ix;
            ref readonly WaterSample ws = ref ctx.WaterSamples[idx];
            if (ws.IsSubmerged || ws.WaterDepthMeters > OpenWaterDepthThresholdMeters || ws.WetnessFrac >= Fraction.Of(0.45))
                return true;
            if (ctx.Custom1 != null && ctx.Custom1.Length >= CellGridSide * CellGridSide * 4 && ctx.Custom1[idx * 4] <= 0.90f)
                return true;
            return false;
        }
        WaterSample sample = ctx.Terrain.SampleWatershedWater(Meter.Create(ctx.MinX + lx), Meter.Create(ctx.MinZ + lz));
        return sample.IsSubmerged || sample.WaterDepthMeters > OpenWaterDepthThresholdMeters || sample.WetnessFrac >= Fraction.Of(0.45);
    }

    private void AddMontaneFieldstoneCover(
        in CellGroundCoverContext ctx,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> smallRockBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>>? smallRockColors,
        float lx, float lz, float yaw, ref SplitMix32 rng)
    {
        bool hasStones = _assets.Stone01Variants.Length > 0;
        bool hasScree = _assets.ScreeVariants.Length > 0;
        if (!hasStones && !hasScree)
            return;
        if (IsInsideRockFootprint(ctx.RockFootprints, lx, lz, 0.72f))
            return;
        if (IsInsideDeadfallCapsule(ctx.DeadfallCapsules, lx, lz, 0.30f))
            return;
        if (IsOverlappingTreeFootprint(ctx.TreeFootprints, lx, lz, 0.22f, 0.12f))
            return;
        if (!IsClearForHerbaceousGroundCover(ctx.Terrain, ctx.MinX, ctx.MinZ, lx, lz, 0.45f, ctx.Custom1, ctx.WaterSamples))
            return;

        // Coherent glacial-till clustering concentrates frost-heaved fieldstones into natural rocky pockets.
        double wx = ctx.MinX + lx;
        double wz = ctx.MinZ + lz;
        float tillMacro = WorldValueNoise01(wx + 71.4, wz + 29.8, 11.0f);
        float tillMeso = WorldValueNoise01(wx - 17.2, wz + 63.5, 3.8f);
        float tillKeep = GodotMath.SmoothStep01(0.28f, 0.68f, tillMacro * 0.65f + tillMeso * 0.35f);
        if (tillKeep <= 0.02f || rng.NextFloat01() > tillKeep)
            return;

        WildernessAssets.MeshAsset stone = hasStones && (!hasScree || rng.NextFloat01() < 0.72f)
            ? _assets.Stone01Variants[rng.NextInt(_assets.Stone01Variants.Length)]
            : _assets.ScreeVariants[rng.NextInt(_assets.ScreeVariants.Length)];
        float stoneH = 0.22f + rng.NextFloat01() * 0.30f;
        float span = stoneH * (1.25f + rng.NextFloat01() * 0.55f);
        Vector3 sc = RockScale(stone.NativeSizeM, span, stoneH);
        sc = new Vector3(sc.X * (0.88f + rng.NextFloat01() * 0.34f), sc.Y, sc.Z * (0.88f + rng.NextFloat01() * 0.34f));
        SampleCachedSlope(ctx.Heights, lx, lz, out float dx, out float dz);
        float slope = MathF.Sqrt(dx * dx + dz * dz);
        Vector3 up = Vector3.Up.Lerp(SlopeToNormal(dx, dz), 0.78f).Normalized();
        Basis basis = BasisAlignedToNormal(up, yaw, sc);
        float worldSpan = MathF.Max(sc.X * stone.NativeSizeM.X, sc.Z * stone.NativeSizeM.Z);
        float slopeSink = ComputeMinRockSlopeSinkM(slope, worldSpan, MathF.Max(sc.X, sc.Z), stone.NativeMaxHorizRadiusM, 0.78f);
        float embedFrac = 0.34f + rng.NextFloat01() * 0.10f;
        float stoneEmbedY = MathF.Min(stoneH * 0.52f, MathF.Max(stoneH * embedFrac, slopeSink + stoneH * 0.32f));
        float y = ctx.SampleGroundHeight(lx, lz);
        AddCellAssetToBuckets(smallRockBuckets, lx, lz, stone,
            new Transform3D(basis, new Vector3(lx, y - stoneEmbedY, lz)),
            BatchSplitMode.FineGrid6x6,
            colorBuckets: smallRockColors, instanceColor: new Color(stoneEmbedY, 0f, 0f, 0.5f), hasInstanceColor: true);
    }

    private void AddTalusScreeBlock(
        in CellGroundCoverContext ctx,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> smallRockBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>>? smallRockColors,
        float sx, float sz, ref SplitMix32 rng)
    {
        if (IsInsideDeadfallCapsule(ctx.DeadfallCapsules, sx, sz, 0.30f))
            return;
        WildernessAssets.MeshAsset screeAsset = _assets.ScreeVariants[rng.NextInt(_assets.ScreeVariants.Length)];
        float stoneH = 0.22f + rng.NextFloat01() * 0.63f;
        float span = stoneH * (1.05f + rng.NextFloat01() * 0.45f);
        Vector3 sc = RockScale(screeAsset.NativeSizeM, span, stoneH);
        sc = new Vector3(sc.X * (0.90f + rng.NextFloat01() * 0.40f), sc.Y, sc.Z * (0.85f + rng.NextFloat01() * 0.45f));
        SampleCachedSlope(ctx.Heights, sx, sz, out float sdx, out float sdz);
        float sSlope = MathF.Sqrt(sdx * sdx + sdz * sdz);
        Vector3 sUp = Vector3.Up.Lerp(SlopeToNormal(sdx, sdz), 0.65f).Normalized();
        Basis sBasis = BasisAlignedToNormal(sUp, rng.NextFloat01() * MathF.Tau, sc);
        float worldSpan = MathF.Max(sc.X * screeAsset.NativeSizeM.X, sc.Z * screeAsset.NativeSizeM.Z);
        float slopeSink = ComputeMinRockSlopeSinkM(sSlope, worldSpan, MathF.Max(sc.X, sc.Z), screeAsset.NativeMaxHorizRadiusM, 0.65f);
        float screeEmbedY = MathF.Min(stoneH * 0.45f, MathF.Max(stoneH * 0.35f, slopeSink + stoneH * 0.32f));
        float sy = ctx.SampleGroundHeight(sx, sz);
        AddCellAssetToBuckets(smallRockBuckets, sx, sz, screeAsset,
            new Transform3D(sBasis, new Vector3(sx, sy - screeEmbedY, sz)),
            BatchSplitMode.SubCell2x2,
            colorBuckets: smallRockColors, instanceColor: new Color(screeEmbedY, 0f, 0f, 0.5f), hasInstanceColor: true);
    }

    private const float RiparianBankArmorMarginMeters = 2.8f; // [D] bankfull flood-armored cobble apron reach

    private void AddRiverCobbleCover(
        in CellGroundCoverContext ctx,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> smallRockBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>>? smallRockColors,
        float lx, float lz, float yaw, ref SplitMix32 rng)
    {
        float distWater = SampleCachedDistWaterMeters(in ctx, lx, lz);
        bool withinBankMargin = distWater <= RiparianBankArmorMarginMeters;
        byte surf = SampleCachedSurface(ctx.Surfaces, lx, lz);
        bool allowedSurf = surf is SurfGravel or SurfRock or SurfSand or SurfMud
            || (withinBankMargin && (surf is SurfDirt or SurfGrass));
        if (!allowedSurf)
            return;
        bool inWetChannel = IsWetOrSubmergedChannel(in ctx, lx, lz);
        if (!withinBankMargin && !inWetChannel)
            return;
        if (IsInsideRockFootprint(ctx.RockFootprints, lx, lz, 0.75f))
            return;
        if (IsInsideDeadfallCapsule(ctx.DeadfallCapsules, lx, lz, 0.25f))
            return;

        // Modulate river cobble spawn density with coherent bar/riffle clustering noise so cobbles form
        // natural point bars, riffle aprons, and bank-margin pockets rather than uniform gridded dots.
        double wx = ctx.MinX + lx;
        double wz = ctx.MinZ + lz;
        float barMacro = WorldValueNoise01(wx + 19.3, wz - 31.7, 7.5f);
        float pocketMeso = WorldValueNoise01(wx - 43.1, wz + 11.9, 2.6f);
        float clusterKeep = GodotMath.SmoothStep01(0.32f, 0.72f, barMacro * 0.65f + pocketMeso * 0.35f);
        if (distWater > 0.05f && distWater <= RiparianBankArmorMarginMeters)
            clusterKeep = MathF.Min(1.0f, clusterKeep * 1.25f + 0.12f);
        if (clusterKeep <= 0.02f || rng.NextFloat01() > clusterKeep)
            return;

        bool hasStones = _assets.Stone01Variants.Length > 0;
        bool hasScree = _assets.ScreeVariants.Length > 0;
        if (!hasStones && !hasScree)
            return;

        WildernessAssets.MeshAsset cobbleAsset = hasStones && (!hasScree || rng.NextFloat01() < 0.65f)
            ? _assets.Stone01Variants[rng.NextInt(_assets.Stone01Variants.Length)]
            : _assets.ScreeVariants[rng.NextInt(_assets.ScreeVariants.Length)];
        float cobbleH = 0.12f + rng.NextFloat01() * 0.36f;
        float span = cobbleH * (1.20f + rng.NextFloat01() * 0.55f);
        Vector3 sc = RockScale(cobbleAsset.NativeSizeM, span, cobbleH);
        sc = new Vector3(sc.X * (0.90f + rng.NextFloat01() * 0.30f), sc.Y, sc.Z * (0.85f + rng.NextFloat01() * 0.35f));
        SampleCachedSlope(ctx.Heights, lx, lz, out float dx, out float dz);
        float slope = MathF.Sqrt(dx * dx + dz * dz);
        Vector3 up = Vector3.Up.Lerp(SlopeToNormal(dx, dz), 0.75f).Normalized();
        Basis basis = BasisAlignedToNormal(up, yaw, sc);
        float worldSpan = MathF.Max(sc.X * cobbleAsset.NativeSizeM.X, sc.Z * cobbleAsset.NativeSizeM.Z);
        float slopeSink = ComputeMinRockSlopeSinkM(slope, worldSpan, MathF.Max(sc.X, sc.Z), cobbleAsset.NativeMaxHorizRadiusM, 0.75f);
        float embedY = MathF.Min(cobbleH * 0.45f, MathF.Max(cobbleH * 0.35f, slopeSink + cobbleH * 0.28f));
        float y = ctx.SampleGroundHeight(lx, lz);
        AddCellAssetToBuckets(smallRockBuckets, lx, lz, cobbleAsset,
            new Transform3D(basis, new Vector3(lx, y - embedY, lz)),
            BatchSplitMode.SubCell2x2,
            materialOverride: null,
            colorBuckets: smallRockColors, instanceColor: new Color(embedY, 0f, 0f, 0.5f), hasInstanceColor: true);
    }
}
