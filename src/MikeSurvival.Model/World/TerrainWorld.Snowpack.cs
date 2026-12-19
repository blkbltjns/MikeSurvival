using System;

namespace MikeSurvival.Model;

/// <summary>
/// Projects player-placed dynamic-water logs and boulders onto canonical <see cref="FeatureObstacleBounds"/>
/// shared between micro-shelter wind wake evaluation and obstacle snow redistribution/weakening.
/// </summary>
internal static class DynamicWaterObstacleAdapter
{
    private static readonly Fraction Half = Fraction.Of(0.5);
    private static readonly Fraction Two = Fraction.Of(2.0);
    private static readonly Meter MinLogLengthMeters = Meter.Create(0.25);
    private static readonly Meter MinLogDiameterMeters = Meter.Create(0.15);
    private static readonly Meter MinBoulderDiameterMeters = Meter.Create(0.25);
    private static readonly Meter MinBoulderHeightMeters = Meter.Create(0.15);

    public static bool TryProjectLogToBounds(
        in DynamicWaterLogObstacle log,
        Meter centerXMeters,
        Meter centerZMeters,
        Meter maxRadiusMeters,
        out FeatureObstacleBounds bounds,
        out Meter bareBaseYMeters)
    {
        if (log.SourceTag != 0)
        {
            bounds = default;
            bareBaseYMeters = Meter.Zero;
            return false;
        }

        Meter midX = (log.StartXMeters + log.EndXMeters) * Half;
        Meter midZ = (log.StartZMeters + log.EndZMeters) * Half;
        Fraction dx = (midX - centerXMeters).Meters();
        Fraction dz = (midZ - centerZMeters).Meters();
        Fraction maxR = maxRadiusMeters.Meters();
        if (dx * dx + dz * dz > maxR * maxR)
        {
            bounds = default;
            bareBaseYMeters = Meter.Zero;
            return false;
        }

        Fraction segX = (log.EndXMeters - log.StartXMeters).Meters();
        Fraction segZ = (log.EndZMeters - log.StartZMeters).Meters();
        Meter length = Meter.Max(MinLogLengthMeters, Meter.Meters((segX * segX + segZ * segZ).Sqrt()));
        Meter diam = Meter.Max(MinLogDiameterMeters, log.RadiusMeters * Two);
        AngleRad obsYaw = AngleRad.Atan2(-segZ, segX);
        bareBaseYMeters = log.CenterYMeters - diam * Half;

        bounds = new FeatureObstacleBounds(
            CenterXMeters: midX,
            CenterZMeters: midZ,
            ObsYawRadians: obsYaw,
            HalfLengthMeters: length * Half,
            HalfWidthMeters: diam * Half,
            ExposedHeightMeters: diam,
            PorosityFrac: Fraction.Zero,
            AlbedoFrac: Fraction.Of(0.18),
            WeaknessCheckRadiusMeters: length * Half + Meter.Create(1.6),
            IsRockOrLog: true);
        return true;
    }

    public static bool TryProjectBoulderToBounds(
        in DynamicWaterBoulderObstacle boulder,
        Meter centerXMeters,
        Meter centerZMeters,
        Meter maxRadiusMeters,
        out FeatureObstacleBounds bounds,
        out Meter bareBaseYMeters)
    {
        if (boulder.SourceTag != 0)
        {
            bounds = default;
            bareBaseYMeters = Meter.Zero;
            return false;
        }

        Fraction dx = (boulder.CenterXMeters - centerXMeters).Meters();
        Fraction dz = (boulder.CenterZMeters - centerZMeters).Meters();
        Fraction maxR = maxRadiusMeters.Meters();
        if (dx * dx + dz * dz > maxR * maxR)
        {
            bounds = default;
            bareBaseYMeters = Meter.Zero;
            return false;
        }

        Meter diam = Meter.Max(MinBoulderDiameterMeters, boulder.RadiusMeters * Two);
        Meter height = Meter.Max(MinBoulderHeightMeters, boulder.HeightMeters);
        bareBaseYMeters = boulder.BaseBedMeters;

        bounds = new FeatureObstacleBounds(
            CenterXMeters: boulder.CenterXMeters,
            CenterZMeters: boulder.CenterZMeters,
            ObsYawRadians: AngleRad.Zero,
            HalfLengthMeters: diam * Half,
            HalfWidthMeters: diam * Half,
            ExposedHeightMeters: height,
            PorosityFrac: Fraction.Zero,
            AlbedoFrac: Fraction.Of(0.22),
            WeaknessCheckRadiusMeters: diam * Half + Meter.Create(1.8),
            IsRockOrLog: true);
        return true;
    }
}

public sealed partial class TerrainWorld
{
    private bool UpdateSnowSpatialCacheIfNeeded(
        ref SnowSupportEvalCache snow,
        in WeatherWindRequest req,
        in RockiesWeatherModel.WeatherForecastHandle forecast,
        Meter localElev,
        Meter elevAsl,
        Fraction slopeNx,
        Fraction slopeNy,
        Fraction slopeNz,
        in WaterSample water,
        Fraction canopyShadeFrac,
        Fraction approxSpringMeltFrac,
        Meter flatSweSample,
        int local3x3Rev)
    {
        Meter px = req.PosXMeters;
        Meter pz = req.PosZMeters;
        Second simTime = forecast.SimTimeSeconds;
        Fraction snowDx = (px - snow.PosXMeters).Meters();
        Fraction snowDz = (pz - snow.PosZMeters).Meters();
        int waterObsRev = req.WaterObstacles.ObstacleRevision;

        bool needSpatialRecompute = !snow.HasSpatial
            || (snowDx * snowDx + snowDz * snowDz) >= Fraction.One
            || local3x3Rev != snow.CellsRevision
            || waterObsRev != snow.WaterObstacleRevision
            || forecast.Override != snow.Override
            || (simTime == snow.SimTimeSeconds && forecast.SnowpackRevision != snow.SnowpackRevision)
            || forecast.ResetRevision != snow.ResetRevision
            || (flatSweSample - snow.FlatSweMeters).Meters().Abs() >= Fraction.Of(0.005)
            || (canopyShadeFrac - snow.CanopyShadeFrac).Abs() >= Fraction.Of(0.02)
            || (approxSpringMeltFrac - snow.SpringMeltFrac).Abs() >= Fraction.Of(0.02)
            || simTime < snow.SimTimeSeconds
            || (simTime - snow.SimTimeSeconds).Seconds().Abs() >= Fraction.Of(300.0);

        if (!needSpatialRecompute)
            return false;

        Meter baseSnowMeters = SnowpackPhysics.ComputeAuthoritativeSnowSurfaceDepthAtForecastMeters(
            Terrain, Weather, in forecast, px, pz, elevAsl,
            slopeNx, slopeNy, slopeNz, canopyShadeFrac, in water);

        Fraction topoDrift = Fraction.One;
        Fraction canopyWellMult = Fraction.One;
        Fraction obstacleWindDriftMult = Fraction.One;
        Fraction maxObstacleWeakness = Fraction.Zero;

        if (baseSnowMeters > Meter.Create(1e-6))
        {
            topoDrift = SnowpackPhysics.ComputeTopographicDriftMultiplierFrac(
                Terrain, Weather, px, pz, canopyShadeFrac);
            EvaluateLocalSnowFeatureEffects(
                px, pz, canopyShadeFrac, approxSpringMeltFrac, req.WaterObstacles,
                out canopyWellMult,
                out obstacleWindDriftMult,
                out maxObstacleWeakness);
        }
        else
        {
            baseSnowMeters = Meter.Zero;
        }

        snow.HasSpatial = true;
        snow.PosXMeters = px;
        snow.PosZMeters = pz;
        snow.CellsRevision = local3x3Rev;
        snow.WaterObstacleRevision = waterObsRev;
        snow.Override = forecast.Override;
        snow.SnowpackRevision = forecast.SnowpackRevision;
        snow.ResetRevision = forecast.ResetRevision;
        snow.FlatSweMeters = flatSweSample;
        snow.CanopyShadeFrac = canopyShadeFrac;
        snow.SpringMeltFrac = approxSpringMeltFrac;
        snow.SimTimeSeconds = simTime;
        snow.BaseSnowMeters = baseSnowMeters;
        snow.TopoDriftFrac = topoDrift;
        snow.CanopyWellMultFrac = canopyWellMult;
        snow.ObsDriftMultFrac = obstacleWindDriftMult;
        snow.MaxWeaknessFrac = maxObstacleWeakness;
        return true;
    }

    private static Meter ComputeCachedDriftedSnowDepthMeters(in SnowSupportEvalCache snow)
    {
        if (snow.BaseSnowMeters <= Meter.Create(1e-6))
            return Meter.Zero;

        Fraction emergentDepthMult = (snow.TopoDriftFrac * snow.ObsDriftMultFrac * snow.CanopyWellMultFrac)
            .LimitTo(Fraction.Of(0.10), Fraction.Of(2.20));
        return snow.BaseSnowMeters * emergentDepthMult;
    }

    private static SnowSupportSample EvaluateSnowSupportFromSpatialCache(
        ref SnowSupportEvalCache snow,
        Fraction dayOfYear,
        TempC localAirTempC,
        Fraction springMeltFrac,
        MassKg bodyMassKg,
        LoadKg packKg,
        LoadKg handCarryKg,
        LoadKg totalLoadKg)
    {
        SnowSupportSample evaluated;
        if (snow.BaseSnowMeters <= Meter.Create(1e-6))
        {
            DensityKgPerM3 zeroDensity = RockiesWeatherModel.ComputeSnowBulkDensityKgPerM3(
                Meter.Zero, dayOfYear, localAirTempC);
            evaluated = SnowpackPhysics.EvaluateSnowSupport(
                Meter.Zero,
                zeroDensity,
                Fraction.One,
                Fraction.Zero,
                springMeltFrac,
                bodyMassKg,
                totalLoadKg);
        }
        else
        {
            Meter localSnowDepthM = ComputeCachedDriftedSnowDepthMeters(in snow);
            // Wind-slab sintering comes from wind-packed topographic & obstacle drifts (not loose bough unloading).
            Fraction windDriftMultFrac = (snow.TopoDriftFrac * snow.ObsDriftMultFrac)
                .LimitTo(Fraction.Of(0.25), Fraction.Of(2.0));
            DensityKgPerM3 bulkDensity = RockiesWeatherModel.ComputeSnowBulkDensityKgPerM3(
                localSnowDepthM, dayOfYear, localAirTempC);

            evaluated = SnowpackPhysics.EvaluateSnowSupport(
                localSnowDepthM,
                bulkDensity,
                windDriftMultFrac,
                snow.MaxWeaknessFrac,
                springMeltFrac,
                bodyMassKg,
                totalLoadKg);
        }

        snow.HasEval = true;
        snow.AirTempC = localAirTempC;
        snow.EvalSpringMeltFrac = springMeltFrac;
        snow.BodyMassKg = bodyMassKg;
        snow.PackKg = packKg;
        snow.HandCarryKg = handCarryKg;
        snow.LoadKg = totalLoadKg;
        snow.Sample = evaluated;
        return evaluated;
    }

    private void EvaluateLocalSnowFeatureEffects(
        Meter px,
        Meter pz,
        Fraction canopyShadeFrac,
        Fraction springMeltFrac,
        in DynamicWaterObstacleSnapshot waterObstacles,
        out Fraction canopyWellMult,
        out Fraction obstacleWindDriftMult,
        out Fraction maxObstacleWeakness)
    {
        Fraction windDirX = SnowpackPhysics.PrevailingWinterWindDirXFrac;
        Fraction windDirZ = SnowpackPhysics.PrevailingWinterWindDirZFrac;

        CellCoord centerCoord = CellCoord.FromWorld(px, pz);
        Fraction wellMultF = Fraction.One;
        Fraction driftMultF = Fraction.One;
        Fraction maxWeakF = Fraction.Zero;
        Meter maxSearchRadius = Meter.Create(17.5);
        Fraction maxDistSqF = maxSearchRadius.Meters() * maxSearchRadius.Meters();
        Meter coniferDist = Meter.Create(5.5);
        Meter trunkDist = Meter.Create(2.2);

        for (int cz = -1; cz <= 1; cz++)
        {
            for (int cx = -1; cx <= 1; cx++)
            {
                int subX = centerCoord.CellX + cx;
                int subZ = centerCoord.CellZ + cz;
                var coord = new CellCoord(subX, subZ);
                if (Cells.TryGet(coord, out CellState? cell) && cell is not null)
                {
                    // Strictly read-only query: never mutate WorldCellStore on Weather-Wind worker threads.
                    var features = cell.Features;
                    for (int i = 0; i < features.Count; i++)
                    {
                        WorldFeature f = features[i];
                        if (f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree)
                        {
                            Fraction dx = (px - f.XMeters).Meters();
                            Fraction dz = (pz - f.ZMeters).Meters();
                            Fraction distSq = dx * dx + dz * dz;
                            if (distSq > maxDistSqF)
                                continue;

                            Meter distM = Meter.Meters(distSq.Sqrt());
                            if (f.Kind == FeatureKind.ConiferTree && distM < coniferDist)
                            {
                                SnowpackPhysics.ComputeConiferCanopySnowFactors(
                                    f.HeightMeters,
                                    f.ScaleFrac,
                                    f.DeadnessFrac,
                                    distM,
                                    out Fraction deficitFrac,
                                    out Fraction bermFrac);
                                wellMultF *= (Fraction.One - deficitFrac + bermFrac).LimitTo(Fraction.Of(0.12), Fraction.Of(1.45));
                            }
                            if (distM < trunkDist)
                            {
                                Meter trunkR = WorldCellStore.EstimateTreeTrunkClearanceRadiusMeters(f.HeightMeters);
                                Fraction trunkMelt = SnowpackPhysics.ComputeTrunkRadiativeMeltFrac(
                                    trunkR, distM, springMeltFrac);
                                wellMultF *= Fraction.One - Fraction.Of(0.85) * trunkMelt;
                                maxWeakF = Fraction.Max(maxWeakF, trunkMelt);
                            }
                        }
                        else if (SnowpackPhysics.TryGetFeatureObstacleBounds(f, out FeatureObstacleBounds bounds))
                        {
                            AccumulateObstacleSnowEffects(
                                px, pz, in bounds, maxDistSqF, windDirX, windDirZ,
                                canopyShadeFrac, springMeltFrac, ref driftMultF, ref maxWeakF);
                        }
                    }
                }
                else if (Terrain.HasEcohydrologyCell(subX, subZ))
                {
                    EcoCellFeaturesView view = Terrain.GetCellFeatures(subX, subZ, materializeIfCompacted: false);
                    ReadOnlySpan<EcoTree> ecoTrees = view.Trees.Span;
                    for (int i = 0; i < ecoTrees.Length; i++)
                    {
                        ref readonly EcoTree t = ref ecoTrees[i];
                        Fraction dx = (px - t.XMeters).Meters();
                        Fraction dz = (pz - t.ZMeters).Meters();
                        Fraction distSq = dx * dx + dz * dz;
                        if (distSq > maxDistSqF)
                            continue;

                        Meter distM = Meter.Meters(distSq.Sqrt());
                        if (distM < coniferDist && !t.IsDead && t.Guild is PlantGuild.SubalpineConifer or PlantGuild.MontanePine)
                        {
                            SnowpackPhysics.ComputeEcoTreeCanopySnowFactors(
                                in t, distM, out Fraction deficitFrac, out Fraction bermFrac);
                            wellMultF *= (Fraction.One - deficitFrac + bermFrac).LimitTo(Fraction.Of(0.12), Fraction.Of(1.45));
                        }
                        if (distM < trunkDist)
                        {
                            Meter trunkR = WorldCellStore.EstimateTreeTrunkClearanceRadiusMeters(t.HeightMeters);
                            Fraction trunkMelt = SnowpackPhysics.ComputeTrunkRadiativeMeltFrac(
                                trunkR, distM, springMeltFrac);
                            wellMultF *= Fraction.One - Fraction.Of(0.85) * trunkMelt;
                            maxWeakF = Fraction.Max(maxWeakF, trunkMelt);
                        }
                    }

                    ReadOnlySpan<EcoFallenLog> ecoLogs = view.FallenLogs.Span;
                    for (int i = 0; i < ecoLogs.Length; i++)
                    {
                        FeatureObstacleBounds bounds = SnowpackPhysics.GetEcoFallenLogObstacleBounds(in ecoLogs[i]);
                        AccumulateObstacleSnowEffects(
                            px, pz, in bounds, maxDistSqF, windDirX, windDirZ,
                            canopyShadeFrac, springMeltFrac, ref driftMultF, ref maxWeakF);
                    }

                    ReadOnlySpan<EcoShrubPatch> ecoShrubs = view.Shrubs.Span;
                    for (int i = 0; i < ecoShrubs.Length; i++)
                    {
                        FeatureObstacleBounds bounds = SnowpackPhysics.GetEcoShrubObstacleBounds(in ecoShrubs[i]);
                        AccumulateObstacleSnowEffects(
                            px, pz, in bounds, maxDistSqF, windDirX, windDirZ,
                            canopyShadeFrac, springMeltFrac, ref driftMultF, ref maxWeakF);
                    }
                }
            }
        }

        DynamicWaterLogObstacle[] dynLogs = waterObstacles.Logs;
        for (int i = 0; i < dynLogs.Length; i++)
        {
            if (DynamicWaterObstacleAdapter.TryProjectLogToBounds(
                    in dynLogs[i], px, pz, maxSearchRadius, out FeatureObstacleBounds bounds, out _))
            {
                AccumulateObstacleSnowEffects(
                    px, pz, in bounds, maxDistSqF, windDirX, windDirZ,
                    canopyShadeFrac, springMeltFrac, ref driftMultF, ref maxWeakF);
            }
        }

        DynamicWaterBoulderObstacle[] dynBoulders = waterObstacles.Boulders;
        for (int i = 0; i < dynBoulders.Length; i++)
        {
            if (DynamicWaterObstacleAdapter.TryProjectBoulderToBounds(
                    in dynBoulders[i], px, pz, maxSearchRadius, out FeatureObstacleBounds bounds, out _))
            {
                AccumulateObstacleSnowEffects(
                    px, pz, in bounds, maxDistSqF, windDirX, windDirZ,
                    canopyShadeFrac, springMeltFrac, ref driftMultF, ref maxWeakF);
            }
        }

        canopyWellMult = wellMultF;
        // Clamp once after accumulating all obstacles so result is invariant to iteration order.
        obstacleWindDriftMult = driftMultF.LimitTo(Fraction.Of(0.20), Fraction.Of(2.20));
        maxObstacleWeakness = maxWeakF;
    }

    private static void AccumulateObstacleSnowEffects(
        Meter px,
        Meter pz,
        in FeatureObstacleBounds bounds,
        Fraction maxDistSqF,
        Fraction windDirX,
        Fraction windDirZ,
        Fraction canopyShadeFrac,
        Fraction springMeltFrac,
        ref Fraction driftMultF,
        ref Fraction maxWeakF)
    {
        Fraction bdx = (px - bounds.CenterXMeters).Meters();
        Fraction bdz = (pz - bounds.CenterZMeters).Meters();
        Fraction bDistSq = bdx * bdx + bdz * bdz;
        if (bDistSq > maxDistSqF)
            return;

        Fraction drift = SnowpackPhysics.EvaluateObstacleSnowRedistributionFrac(
            px, pz, bounds.CenterXMeters, bounds.CenterZMeters,
            bounds.WidthMeters, bounds.LengthMeters, bounds.ExposedHeightMeters,
            bounds.ObsYawRadians, bounds.PorosityFrac, windDirX, windDirZ, canopyShadeFrac);
        driftMultF *= drift;

        Meter obsDistM = Meter.Meters(bDistSq.Sqrt());
        if (obsDistM < bounds.WeaknessCheckRadiusMeters
            && (bounds.IsRockOrLog || springMeltFrac > Fraction.Zero))
        {
            Fraction weak = SnowpackPhysics.EvaluateObstacleSnowWeaknessFrac(
                px, pz, bounds.CenterXMeters, bounds.CenterZMeters,
                bounds.WidthMeters, bounds.LengthMeters, bounds.ExposedHeightMeters,
                bounds.ObsYawRadians, bounds.IsRockOrLog, springMeltFrac);
            maxWeakF = Fraction.Max(maxWeakF, weak);
        }
    }

    private static Fraction ComputeSpringMeltFrac(TempC airTempC, IrradianceWPerM2 solarWPerM2)
    {
        Fraction tempF = airTempC.Celsius();
        Fraction tempMelt = ModelMath.SmoothStep(Fraction.Of(-0.5), Fraction.Of(4.5), tempF);
        Fraction solarMelt = ModelMath.SmoothStep(Fraction.Of(180.0), Fraction.Of(620.0), solarWPerM2.WPerM2())
            * ModelMath.SmoothStep(Fraction.Of(-4.0), Fraction.One, tempF);
        return Fraction.Max(tempMelt, Fraction.Of(0.70) * solarMelt).Limit01();
    }

    /// <summary>
    /// Samples visual snowpack depth (m) at (<paramref name="xMeters"/>, <paramref name="zMeters"/>)
    /// synchronized with GPU clipmap snow displacement (<see cref="UnifiedWatershedConstants.SnowDensityKgPerM3"/>).
    /// </summary>
    public Meter SampleVisualSnowDepthMeters(
        Meter xMeters,
        Meter zMeters,
        Meter bareYMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        out bool isSubmerged)
        => TerrainVisualSnowSampler.SampleVisualSnowDepthMeters(
            Terrain, Cells, Weather, xMeters, zMeters, bareYMeters,
            normalXFrac, normalYFrac, normalZFrac, out isSubmerged);
}
