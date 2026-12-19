using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>
/// Unloaded-cell CPU fallback sampler for visual snowpack surface height synchronized with GPU terrain
/// snow-displacement shaders (<see cref="UnifiedWatershedConstants.SnowDensityKgPerM3"/> = 310 kg/m^3).
/// </summary>
internal static class TerrainVisualSnowSampler
{
    private static readonly Meter WaterSearchRadiusMeters = Meter.Create(6.0);
    private static readonly Meter FeatureSearchRadiusMeters = Meter.Create(16.0);
    private static readonly Meter CanopyShadeRadiusMeters = Meter.Create(4.6);
    private static readonly Fraction WetnessTriggerThreshold = Fraction.Of(0.005);

    public static Meter SampleVisualSnowDepthMeters(
        TerrainField terrain,
        WorldCellStore cells,
        RockiesWeatherModel weather,
        Meter xMeters,
        Meter zMeters,
        Meter bareYMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        out bool isSubmerged)
    {
        WaterSample ws = terrain.WaterAt(xMeters, zMeters);
        isSubmerged = ws.WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters;
        if (isSubmerged)
            return Meter.Zero;

        Meter? distToOpenWaterM = SampleNearbyOpenWaterDistanceMeters(terrain, xMeters, zMeters, in ws);

        ResolveSurfaceNormal(terrain, xMeters, zMeters, normalXFrac, normalYFrac, normalZFrac,
            out Fraction nx, out Fraction ny, out Fraction nz);
        if (ModelMath.SmoothStep(Fraction.Of(0.52), Fraction.Of(0.78), ny) <= Fraction.Of(0.001))
            return Meter.Zero;

        Fraction canopyShade = Fraction.Zero;
        Fraction treeWellDeficit = Fraction.Zero;
        Fraction dripBermGain = Fraction.Zero;
        Fraction obsScourMult = Fraction.One;
        Fraction obsLeeMax = Fraction.Zero;
        Fraction obsLeeSum = Fraction.Zero;

        Fraction cellSizeM = WorldCellStore.CellSizeMeters.Meters();
        Fraction wx = xMeters.Meters();
        Fraction wz = zMeters.Meters();
        CellCoord centerCoord = CellCoord.FromWorld(xMeters, zMeters);
        Fraction maxSearchRadiusSq = FeatureSearchRadiusMeters.Meters() * FeatureSearchRadiusMeters.Meters();

        var nearbyCoords = new List<CellCoord>(4);
        for (int cdz = -1; cdz <= 1; cdz++)
        {
            for (int cdx = -1; cdx <= 1; cdx++)
            {
                var cc = new CellCoord(centerCoord.CellX + cdx, centerCoord.CellZ + cdz);
                (Meter cMinXM, Meter cMinZM) = cc.OriginMeters();
                Fraction cMinX = cMinXM.Meters();
                Fraction cMinZ = cMinZM.Meters();
                Fraction nearX = wx.LimitTo(cMinX, cMinX + cellSizeM);
                Fraction nearZ = wz.LimitTo(cMinZ, cMinZ + cellSizeM);
                Fraction bdx = wx - nearX;
                Fraction bdz = wz - nearZ;
                if (bdx * bdx + bdz * bdz <= maxSearchRadiusSq)
                    nearbyCoords.Add(cc);
            }
        }

        // Pass 1: accumulate living-tree canopy shade & conifer interception tree-well parameters.
        Fraction treeSearchRadiusSq = Fraction.Of(64.0);
        for (int ci = 0; ci < nearbyCoords.Count; ci++)
        {
            CellCoord cc = nearbyCoords[ci];
            if (cells.TryGet(cc, out CellState? cellState) && cellState is not null)
            {
                IReadOnlyList<WorldFeature> features = cellState.Features;
                for (int fi = 0; fi < features.Count; fi++)
                {
                    WorldFeature f = features[fi];
                    if (f.Kind is not (FeatureKind.ConiferTree or FeatureKind.DeciduousTree))
                        continue;
                    if (!WorldCellStore.IsSiteClearOfWaterForWoody(terrain, f.XMeters, f.ZMeters))
                        continue;
                    if (f.Kind == FeatureKind.DeciduousTree
                        && !WorldCellStore.IsAspenSiteClearOfRockslide(terrain, f.XMeters, f.ZMeters))
                        continue;

                    AccumulateTreeCanopyAndWell(
                        wx, wz, f.XMeters, f.ZMeters,
                        isConifer: f.Kind == FeatureKind.ConiferTree,
                        f.HeightMeters, f.ScaleFrac, f.DeadnessFrac,
                        treeSearchRadiusSq,
                        ref canopyShade, ref treeWellDeficit, ref dripBermGain);
                }
            }
            else if (terrain.HasEcohydrologyCell(cc.CellX, cc.CellZ))
            {
                EcoCellFeaturesView view = terrain.GetCellFeatures(cc.CellX, cc.CellZ, materializeIfCompacted: false);
                ReadOnlySpan<EcoTree> ecoTrees = view.Trees.Span;
                for (int ti = 0; ti < ecoTrees.Length; ti++)
                {
                    ref readonly EcoTree t = ref ecoTrees[ti];
                    bool isConifer = t.Guild is PlantGuild.SubalpineConifer or PlantGuild.MontanePine;
                    if (!WorldCellStore.IsSiteClearOfWaterForWoody(terrain, t.XMeters, t.ZMeters))
                        continue;
                    if (!isConifer && !WorldCellStore.IsAspenSiteClearOfRockslide(terrain, t.XMeters, t.ZMeters))
                        continue;

                    Fraction scaleFrac = t.HeightMeters > Meter.Create(0.05) && t.CrownRadiusMeters > Meter.Zero
                        ? (t.CrownRadiusMeters / (t.HeightMeters * Fraction.Of(0.21))).LimitTo(Fraction.Of(0.5), Fraction.Of(1.6))
                        : Fraction.One;
                    AccumulateTreeCanopyAndWell(
                        wx, wz, t.XMeters, t.ZMeters,
                        isConifer, t.HeightMeters, scaleFrac, t.DeadnessFrac,
                        treeSearchRadiusSq,
                        ref canopyShade, ref treeWellDeficit, ref dripBermGain);
                }
            }
        }

        // Pass 2: accumulate Tabler (1975/2003) windward scour & lee snowdrift tails for nearby obstacles.
        Fraction winterWindDirX = SnowpackPhysics.PrevailingWinterWindDirXFrac;
        Fraction winterWindDirZ = SnowpackPhysics.PrevailingWinterWindDirZFrac;
        for (int ci = 0; ci < nearbyCoords.Count; ci++)
        {
            CellCoord cc = nearbyCoords[ci];
            if (cells.TryGet(cc, out CellState? cellState) && cellState is not null)
            {
                IReadOnlyList<WorldFeature> features = cellState.Features;
                for (int fi = 0; fi < features.Count; fi++)
                {
                    WorldFeature f = features[fi];
                    if (f.Kind is not (FeatureKind.Boulder or FeatureKind.RockOverhang or FeatureKind.DeadfallLog or FeatureKind.BrushPatch))
                        continue;
                    if (f.Kind == FeatureKind.BrushPatch
                        && !WorldCellStore.IsSiteClearOfWaterForWoody(
                            terrain, f.XMeters, f.ZMeters,
                            isRiparianShrub: f.EcoGuild == PlantGuild.RiparianShrub))
                        continue;
                    if (!SnowpackPhysics.TryGetFeatureObstacleBounds(f, out FeatureObstacleBounds bounds))
                        continue;

                    AccumulateObstacleVisualDrift(
                        xMeters, zMeters, in bounds, maxSearchRadiusSq,
                        winterWindDirX, winterWindDirZ, canopyShade,
                        ref obsScourMult, ref obsLeeMax, ref obsLeeSum);
                }
            }
            else if (terrain.HasEcohydrologyCell(cc.CellX, cc.CellZ))
            {
                EcoCellFeaturesView view = terrain.GetCellFeatures(cc.CellX, cc.CellZ, materializeIfCompacted: false);
                ReadOnlySpan<EcoFallenLog> ecoLogs = view.FallenLogs.Span;
                for (int i = 0; i < ecoLogs.Length; i++)
                {
                    FeatureObstacleBounds bounds = SnowpackPhysics.GetEcoFallenLogObstacleBounds(in ecoLogs[i]);
                    AccumulateObstacleVisualDrift(
                        xMeters, zMeters, in bounds, maxSearchRadiusSq,
                        winterWindDirX, winterWindDirZ, canopyShade,
                        ref obsScourMult, ref obsLeeMax, ref obsLeeSum);
                }

                ReadOnlySpan<EcoShrubPatch> ecoShrubs = view.Shrubs.Span;
                for (int i = 0; i < ecoShrubs.Length; i++)
                {
                    ref readonly EcoShrubPatch sh = ref ecoShrubs[i];
                    if (!WorldCellStore.IsSiteClearOfWaterForWoody(
                            terrain, sh.XMeters, sh.ZMeters,
                            isRiparianShrub: sh.Guild == PlantGuild.RiparianShrub))
                        continue;
                    FeatureObstacleBounds bounds = SnowpackPhysics.GetEcoShrubObstacleBounds(in sh);
                    AccumulateObstacleVisualDrift(
                        xMeters, zMeters, in bounds, maxSearchRadiusSq,
                        winterWindDirX, winterWindDirZ, canopyShade,
                        ref obsScourMult, ref obsLeeMax, ref obsLeeSum);
                }
            }
        }

        Fraction topoDriftMult = SnowpackPhysics.ComputeTopographicDriftMultiplierFrac(
            terrain, weather, xMeters, zMeters, canopyShade);
        Fraction obsLeeAdd = obsLeeMax + Fraction.Of(0.35) * (obsLeeSum - obsLeeMax);
        Fraction obsMult = (obsScourMult + Fraction.Min(Fraction.Of(1.15), obsLeeAdd))
            .LimitTo(Fraction.Of(0.25), Fraction.Of(2.15));
        Fraction emergentDriftMult = (topoDriftMult * obsMult).LimitTo(Fraction.Of(0.15), Fraction.Of(2.15));

        Meter sweMeters;
        if (weather.Override == RockiesWeatherOverride.Auto
            && terrain.TrySampleWatershedSnowSweMeters(xMeters, zMeters, out Meter wsSwe))
        {
            sweMeters = wsSwe;
        }
        else
        {
            Meter elevAslM = terrain.Geology.SampleEffectiveAslMeters(bareYMeters);
            sweMeters = weather.SampleSnowSweMeters(elevAslM, nx, ny, nz, canopyShade);
        }

        // Keep UnifiedWatershedConstants.SnowDensityKgPerM3 (310 kg/m^3) synchronized with GPU clipmap shaders.
        return SnowpackPhysics.ComputeSnowDepthFromFactorsMeters(
            sweMeters,
            UnifiedWatershedConstants.SnowDensityKgPerM3,
            ny,
            distToOpenWaterM,
            treeWellDeficit,
            dripBermGain,
            emergentDriftMult);
    }

    private static Meter? SampleNearbyOpenWaterDistanceMeters(
        TerrainField terrain,
        Meter xMeters,
        Meter zMeters,
        in WaterSample centerWater)
    {
        bool nearWater = centerWater.WetnessFrac > WetnessTriggerThreshold
            || HasOverlappingDynamicWaterBlock(terrain.DynamicWater, xMeters, zMeters, WaterSearchRadiusMeters);

        if (!nearWater)
        {
            // Coarse 2 m probe over +/-6 m (matching watershed L0 resolution) to detect nearby streams
            // without running the 624-sample fine scan on dry uplands.
            for (int dz = -6; dz <= 6 && !nearWater; dz += 2)
            {
                Meter zmCheck = zMeters + Meter.Create(dz);
                for (int dx = -6; dx <= 6; dx += 2)
                {
                    if (dx == 0 && dz == 0)
                        continue;
                    WaterSample cws = terrain.WaterAt(xMeters + Meter.Create(dx), zmCheck);
                    if (cws.WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters
                        || cws.WetnessFrac > WetnessTriggerThreshold)
                    {
                        nearWater = true;
                        break;
                    }
                }
            }
        }

        if (!nearWater)
            return null;

        Fraction stepM = Fraction.Of(0.5);
        const int ringRadiusSteps = 12; // 12 * 0.5 m = 6.0 m
        Fraction maxRadiusSq = Fraction.Of(36.0);
        Fraction minDistSq = maxRadiusSq;
        for (int dz = -ringRadiusSteps; dz <= ringRadiusSteps; dz++)
        {
            Fraction distZ = Fraction.Of(dz) * stepM;
            Fraction distZSq = distZ * distZ;
            if (distZSq >= minDistSq)
                continue;
            Meter zmSample = zMeters + Meter.Meters(distZ);
            for (int dx = -ringRadiusSteps; dx <= ringRadiusSteps; dx++)
            {
                if (dx == 0 && dz == 0)
                    continue;
                Fraction distX = Fraction.Of(dx) * stepM;
                Fraction distSq = distX * distX + distZSq;
                if (distSq > maxRadiusSq || distSq >= minDistSq)
                    continue;
                WaterSample bws = terrain.WaterAt(xMeters + Meter.Meters(distX), zmSample);
                if (bws.WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters)
                    minDistSq = distSq;
            }
        }

        return minDistSq < maxRadiusSq ? Meter.Meters(minDistSq.Sqrt()) : null;
    }

    private static bool HasOverlappingDynamicWaterBlock(
        DynamicWaterField dynamicWater,
        Meter xMeters,
        Meter zMeters,
        Meter radiusMeters)
    {
        if (!dynamicWater.HasActiveBlocks)
            return false;

        Meter span = DynamicWaterField.BlockSpanMeters;
        int minBx = ((xMeters - radiusMeters) / span).FloorToInt();
        int maxBx = ((xMeters + radiusMeters) / span).FloorToInt();
        int minBz = ((zMeters - radiusMeters) / span).FloorToInt();
        int maxBz = ((zMeters + radiusMeters) / span).FloorToInt();
        for (int bz = minBz; bz <= maxBz; bz++)
        {
            for (int bx = minBx; bx <= maxBx; bx++)
            {
                if (dynamicWater.TryGetBlockVisualCells(bx, bz, out _))
                    return true;
            }
        }
        return false;
    }

    private static void ResolveSurfaceNormal(
        TerrainField terrain,
        Meter xMeters,
        Meter zMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        out Fraction nx,
        out Fraction ny,
        out Fraction nz)
    {
        Fraction nLenSq = normalXFrac * normalXFrac + normalYFrac * normalYFrac + normalZFrac * normalZFrac;
        if (nLenSq > Fraction.Of(1e-12))
        {
            Fraction invLen = Fraction.One / nLenSq.Sqrt();
            nx = normalXFrac * invLen;
            ny = normalYFrac * invLen;
            nz = normalZFrac * invLen;
            return;
        }

        (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(xMeters, zMeters);
        Fraction gx = -dhdx;
        Fraction gz = -dhdz;
        Fraction invGradLen = Fraction.One / (gx * gx + Fraction.One + gz * gz).Sqrt();
        nx = gx * invGradLen;
        ny = invGradLen;
        nz = gz * invGradLen;
    }

    private static void AccumulateTreeCanopyAndWell(
        Fraction wx,
        Fraction wz,
        Meter treeXMeters,
        Meter treeZMeters,
        bool isConifer,
        Meter heightMeters,
        Fraction scaleFrac,
        Fraction deadnessFrac,
        Fraction treeSearchRadiusSq,
        ref Fraction canopyShade,
        ref Fraction treeWellDeficit,
        ref Fraction dripBermGain)
    {
        Fraction dx = wx - treeXMeters.Meters();
        Fraction dz = wz - treeZMeters.Meters();
        Fraction distSq = dx * dx + dz * dz;
        if (distSq > treeSearchRadiusSq)
            return;

        Fraction h = heightMeters.Meters();
        if (h <= Fraction.Zero)
            return;

        Fraction canopyRadius = CanopyShadeRadiusMeters.Meters();
        Fraction treeReach = Fraction.Max(
            canopyRadius,
            Fraction.Min(Fraction.Of(8.0), h * Fraction.Of(0.35) * Fraction.Max(Fraction.Of(0.8), scaleFrac)));
        if (distSq >= treeReach * treeReach)
            return;

        Fraction dist = distSq.Sqrt();
        Fraction livingFrac = (Fraction.One - deadnessFrac.Limit01()).Limit01();
        if (dist < canopyRadius && livingFrac > Fraction.Of(0.01))
        {
            Fraction canopyStrength = (Fraction.Of(0.45) + h * Fraction.Of(0.04))
                .LimitTo(Fraction.Of(0.55), Fraction.Of(0.95));
            Fraction falloff = Fraction.One - ModelMath.SmoothStep(Fraction.Zero, canopyRadius, dist);
            canopyShade = Fraction.Min(Fraction.One, canopyShade + falloff * canopyStrength * livingFrac * Fraction.Of(0.65));
        }

        if (isConifer)
        {
            SnowpackPhysics.ComputeConiferCanopySnowFactors(
                heightMeters,
                scaleFrac.LimitTo(Fraction.Of(0.5), Fraction.Of(1.6)),
                deadnessFrac.Limit01(),
                Meter.Meters(dist),
                out Fraction defFrac,
                out Fraction bermFrac);
            treeWellDeficit = Fraction.Max(treeWellDeficit, defFrac);
            dripBermGain = Fraction.Max(dripBermGain, bermFrac);
        }
    }

    private static void AccumulateObstacleVisualDrift(
        Meter queryXMeters,
        Meter queryZMeters,
        in FeatureObstacleBounds bounds,
        Fraction maxSearchRadiusSq,
        Fraction winterWindDirX,
        Fraction winterWindDirZ,
        Fraction canopyShade,
        ref Fraction obsScourMult,
        ref Fraction obsLeeMax,
        ref Fraction obsLeeSum)
    {
        Fraction dx = (queryXMeters - bounds.CenterXMeters).Meters();
        Fraction dz = (queryZMeters - bounds.CenterZMeters).Meters();
        if (dx * dx + dz * dz > maxSearchRadiusSq)
            return;

        Fraction mult = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            queryXMeters,
            queryZMeters,
            bounds.CenterXMeters,
            bounds.CenterZMeters,
            bounds.WidthMeters,
            bounds.LengthMeters,
            bounds.ExposedHeightMeters,
            bounds.ObsYawRadians,
            bounds.PorosityFrac,
            winterWindDirX,
            winterWindDirZ,
            canopyShade);
        if (mult < Fraction.One)
        {
            obsScourMult = Fraction.Max(Fraction.Of(0.25), obsScourMult * mult);
        }
        else if (mult > Fraction.One)
        {
            Fraction delta = mult - Fraction.One;
            obsLeeSum += delta;
            if (delta > obsLeeMax)
                obsLeeMax = delta;
        }
    }
}
