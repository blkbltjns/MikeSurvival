using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

public sealed partial class EcohydrologyField
{
    private static readonly SpecificLeafAreaM2PerKg GrassSla = SpecificLeafAreaM2PerKg.M2PerKg(14.5); // Running & Coughlan (1988)
    private static readonly TempC GddBaseTempC = TempC.C(5.0);
    private static readonly TempC TreeGrowthMinTempC = TempC.C(4.0);
    private static readonly TempC AutumnSenescenceTempC = TempC.C(2.0);
    private static readonly TempC LitterDecayMinTempC = TempC.C(2.0);
    private static readonly TempC GrassCureMinTempC = TempC.C(10.0);
    private static readonly TempC HardFrostTempC = TempC.C(-4.0);
    private static readonly TempC AutumnFrostTempC = TempC.C(-3.0);
    private static readonly BiomassKgPerM2 MinGrassLiveBiomass = BiomassKgPerM2.KgPerM2(0.002);
    private static readonly BiomassKgPerM2 SpringGrassSeedBiomass = BiomassKgPerM2.KgPerM2(0.012);
    private static readonly BiomassKgPerM2 GrassCapBiomass = BiomassKgPerM2.KgPerM2(0.24);
    private static readonly BiomassKgPerM2 CureMinBiomass = BiomassKgPerM2.KgPerM2(0.001);
    private static readonly BiomassKgPerM2 TinyBiomass = BiomassKgPerM2.KgPerM2(1e-6);
    // Maps annual JABOWA growth potential across the ~146-day Front Range frost-free growing season (~365 / 146 = 2.5).
    private static readonly Fraction GrowingSeasonTimeScaleFactor = Fraction.Of(2.5);
    private static readonly Comparison<EcoShrubPatch> ShrubIdComparison = static (a, b) => a.StableId.CompareTo(b.StableId);

    /// <summary>
    /// Canonical midnight slow-ecology tick (<c>WorldTimeSeconds % 86400 == 0</c>):
    /// scheduled lightning, GDD_5 phenology, BIOME-BGC herbaceous growth &amp; drought curing, stump decay,
    /// fallen log &amp; stick dynamics, windthrow/snags, drought mortality, weekly DBH growth, and gap recruitment.
    /// </summary>
    public static void StepDailySlowEcology(
        EcohydrologySubCellState cell,
        ulong worldSeed,
        long dayIndex,
        in EcoSiteCondition site,
        in EcoMetTick dailyMet,
        ref EcoWaterEnergyAudit audit,
        bool skipDailyLightningRoll = false,
        Func<Meter, Meter, Fraction>? local2mSoilSaturationProvider = null,
        Func<Meter, Meter, Meter, bool>? stemPlacementFilter = null,
        EcoConvectiveLightningProvider? convectiveLightningProvider = null,
        Func<Meter, Meter, EcoSiteCondition>? siteSampler = null)
    {
        // 0. Unified observer-independent convective CG lightning schedule (Lopez & Holle 1986; Eriksson 1987).
        // Executed FIRST before phenology, grass, stumps, and deadwood so live daytime strikes, midnight catch-up,
        // and multi-day replay execute in identical causal order.
        if (!skipDailyLightningRoll && cell.Trees is not null && cell.Trees.Length > 0)
        {
            ApplyScheduledCellDayStrikes(
                cell, worldSeed, dayIndex, in site, in dailyMet,
                maxWorldTime: null, convectiveLightningProvider, scratchSchedule: null);
        }

        int dayOfYear = dailyMet.DayOfYear;
        bool aggregatesDirty = false;
        bool deadwoodTopologyChanged = false;
        Fraction soilSatFrac = cell.SoilSaturationFrac;
        Fraction dtYearsFrac = Fraction.One / DaysPerYear;
        WorldYears dtYears = WorldYears.Years(dtYearsFrac);
        WorldTimeSeconds dayEnd = WorldTimeSeconds.FromDays(Fraction.Of(dayIndex) + Fraction.One);
        Meter cellMinX = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cell.SubX);
        Meter cellMinZ = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cell.SubZ);
        Meter cellMaxX = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, cell.SubX);
        Meter cellMaxZ = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, cell.SubZ);

        // 1. Thermal accumulator (GDD_5) & deciduous/semi-evergreen phenology
        StepPhenology(cell, dayOfYear, in dailyMet);

        // 2. Herbaceous BIOME-BGC carbon balance & summer drought curing (Running & Coughlan 1988)
        StepHerbaceousGrowthAndCuring(cell, dayOfYear, in site, in dailyMet, soilSatFrac, local2mSoilSaturationProvider);

        // 3. Stump root decay (4-yr exponential)
        if (StepStumpDecay(cell, dayEnd))
            aggregatesDirty = true;

        // 4. Live Harmon (1986) fallen-log decay & Nelson/Fosberg greenwood seasoning
        if (StepFallenLogs(cell, in dailyMet, dtYears, soilSatFrac, local2mSoilSaturationProvider))
            deadwoodTopologyChanged = true;

        // 5. Live Gardiner (2000) windstorm uprooting & snag toppling
        SpeedMps dailyPeakGustMps = SpeedMps.Max(dailyMet.OpenWindSpeedMps * Fraction.Of(1.45), site.MeanWindSpeedMps);
        List<EcoStick>? newSticks = null;
        if (StepWindthrowAndSnags(
            cell, worldSeed, dayIndex, dayEnd, in site, in dailyMet,
            dailyPeakGustMps, dtYears, dtYearsFrac, soilSatFrac,
            cellMinX, cellMinZ, cellMaxX, cellMaxZ,
            local2mSoilSaturationProvider, ref newSticks, ref aggregatesDirty))
        {
            deadwoodTopologyChanged = true;
        }

        // 6. Fine woody debris (EcoStick) decay, moisture, and Poisson live canopy/snag shedding
        if (StepFineWoodyDebris(
            cell, worldSeed, dayIndex, in site, in dailyMet,
            dailyPeakGustMps, dtYears, soilSatFrac,
            cellMinX, cellMinZ, cellMaxX, cellMaxZ,
            local2mSoilSaturationProvider, newSticks))
        {
            deadwoodTopologyChanged = true;
        }

        // 7. Per-tree drought stress, live crown dieback, drought mortality, and background age mortality
        if (StepTreeDroughtAndMortality(
            cell, worldSeed, dayIndex, dayEnd, in dailyMet,
            dtYearsFrac, soilSatFrac, local2mSoilSaturationProvider, ref aggregatesDirty))
        {
            deadwoodTopologyChanged = true;
        }

        if (deadwoodTopologyChanged)
            cell.CellFeatureRevision++;

        // 8. Unconditional calendar aging for live trees & weekly growing-season cohort DBH growth
        EcoTree[]? liveTreesForAging = cell.Trees;
        if (liveTreesForAging is not null)
        {
            for (int i = 0; i < liveTreesForAging.Length; i++)
            {
                if (!liveTreesForAging[i].IsDead)
                    liveTreesForAging[i].AgeYears = liveTreesForAging[i].AgeYears + dtYears;
            }
        }

        EcoAnnualClimateSummary? cachedAnnualClimate = null;
        if (StepWeeklyTreeGrowth(
            cell, dayIndex, in site, in dailyMet, soilSatFrac,
            local2mSoilSaturationProvider, ref cachedAnnualClimate))
        {
            aggregatesDirty = true;
        }

        // 9. Growing-season clonal aspen root-suckering, seed tree recruitment, and shrub recruitment
        if (StepSeasonalRecruitment(
            cell, worldSeed, dayIndex, dayOfYear, in site, in dailyMet,
            soilSatFrac, cellMinX, cellMinZ, cellMaxX, cellMaxZ,
            local2mSoilSaturationProvider, stemPlacementFilter, siteSampler,
            cachedAnnualClimate, ref audit))
        {
            aggregatesDirty = true;
        }

        cell.InvalidateFeatureArraySnapshot();

        if (aggregatesDirty)
            RecomputeAggregates(cell);
        else
            RefreshScalarsFromPeaks(cell);
    }

    private static void StepPhenology(EcohydrologySubCellState cell, int dayOfYear, in EcoMetTick dailyMet)
    {
        if (dayOfYear == 1)
            cell.GrowingDegreeDaysC = DegreeDaysC.Zero;

        if (cell.GroundSweMeters < SnowCoverThresholdMeters && dailyMet.AirTempC > GddBaseTempC)
            cell.GrowingDegreeDaysC = cell.GrowingDegreeDaysC + DegreeDaysC.FromDailyExcess(dailyMet.AirTempC, GddBaseTempC, Fraction.One);

        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;
        for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
        {
            ref readonly EcoGuildSpec spPhen = ref specs[g];
            if ((spPhen.IsEvergreen && spPhen.WinterBranchRatio >= Fraction.One) || g == (int)PlantGuild.MeadowGrass)
            {
                cell.GuildPhenology[g] = Fraction.One;
                continue;
            }

            Fraction phen = cell.GuildPhenology[g];
            if (dayOfYear < 235)
            {
                Fraction flushTarget = ((cell.GrowingDegreeDaysC.DegreeDays() - Fraction.Of(70.0)) / Fraction.Of(140.0)).Limit01();
                phen = Fraction.Max(phen, flushTarget);
                if (dayOfYear > 60 && phen > Fraction.Of(0.1) && dailyMet.DailyMinTempC < HardFrostTempC)
                    phen = Fraction.Max(Fraction.Zero, phen - Fraction.Of(0.12));
            }
            else
            {
                Fraction photoDrop = dayOfYear >= 245 ? Fraction.Of(0.022) : Fraction.Zero;
                Fraction frostDrop = dailyMet.DailyMinTempC < HardFrostTempC
                    ? Fraction.Of(0.14)
                    : (dailyMet.AirTempC < AutumnSenescenceTempC ? Fraction.Of(0.04) : Fraction.Zero);
                phen = Fraction.Max(Fraction.Zero, phen - (photoDrop + frostDrop));
            }
            cell.GuildPhenology[g] = phen;
        }
    }

    private static void StepHerbaceousGrowthAndCuring(
        EcohydrologySubCellState cell,
        int dayOfYear,
        in EcoSiteCondition site,
        in EcoMetTick dailyMet,
        Fraction cellSoilSatFrac,
        Func<Meter, Meter, Fraction>? local2mSoilSaturationProvider)
    {
        ref readonly EcoGuildSpec grassSpec = ref EcoGuildCatalog.Specs[(int)PlantGuild.MeadowGrass];
        Fraction grassSoilSatFrac = cellSoilSatFrac;
        Meter grassWaterTableMeters = cell.WaterTableDepthMeters;
        if (local2mSoilSaturationProvider is not null)
        {
            // Sample a canonical 3x3 18 m lattice across the 54 m forest cell from exact 2 m soil moisture
            Meter baseX = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cell.SubX);
            Meter baseZ = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cell.SubZ);
            Meter step18 = WorldGrid.L2Meters;
            Meter halfStep = WorldGrid.HalfSideMeters(WorldGridLevel.L2);
            Fraction satSum = Fraction.Zero;
            for (int gz = 0; gz < 3; gz++)
            {
                Meter sz = baseZ + step18 * Fraction.Of(gz) + halfStep;
                for (int gx = 0; gx < 3; gx++)
                {
                    Meter sx = baseX + step18 * Fraction.Of(gx) + halfStep;
                    satSum = satSum + local2mSoilSaturationProvider(sx, sz).Limit01();
                }
            }
            grassSoilSatFrac = satSum / Fraction.Of(9.0);
            grassWaterTableMeters = EcohydrologySubCellState.ComputeWaterTableDepthMeters(cell.RegolithDepthMeters, grassSoilSatFrac);
        }

        Fraction grassTempResp = EcoGuildCatalog.BetaThermal(in grassSpec, dailyMet.AirTempC);
        Fraction grassMoistResp = EcoGuildCatalog.FeddesMoisture(in grassSpec, grassSoilSatFrac, cell.RegolithDepthMeters, grassWaterTableMeters);
        Fraction grassDroughtFrac = (Fraction.One - grassMoistResp).Limit01();

        if (cell.GroundSweMeters < SnowCoverThresholdMeters && cell.GrowingDegreeDaysC >= DegreeDaysC.DegreeDays(15.0) && dayOfYear < 275)
        {
            if (cell.GrassLiveBiomassKgPerM2 < SpringGrassSeedBiomass
                && site.SlopeFrac <= grassSpec.MaxSlopeFrac
                && cell.RegolithDepthMeters >= grassSpec.MinSoilDepthMeters
                && cell.CanopyTransmittanceFrac >= grassSpec.MinGerminationLightFrac
                && grassTempResp > Fraction.Of(0.15)
                && grassMoistResp > Fraction.Of(0.15))
            {
                cell.GrassLiveBiomassKgPerM2 = SpringGrassSeedBiomass;
            }

            LeafAreaIndex grassLai = LeafAreaIndex.Min(grassSpec.MaxLaiCap, cell.GrassLiveBiomassKgPerM2 * GrassSla);
            IrradianceWPerM2 groundSolar = dailyMet.SolarOpenWPerM2 * cell.CanopyTransmittanceFrac;
            Fraction aparMj = Fraction.Of(0.45) * groundSolar.WPerM2() * Fraction.Of(0.0864)
                * (Fraction.One - (-grassSpec.ExtinctionK * Fraction.Max(Fraction.Of(0.15), grassLai.Index())).Exp());
            BiomassRateKgPerM2PerDay gppRate = BiomassRateKgPerM2PerDay.KgPerM2PerDay(
                Fraction.Of(0.0022) * aparMj * grassTempResp * grassMoistResp);
            Fraction q10 = Fraction.Of(2.0).Pow((dailyMet.AirTempC.Celsius() - Fraction.Of(15.0)) / Fraction.Of(10.0));
            BiomassRateKgPerM2PerDay respRate = BiomassRateKgPerM2PerDay.KgPerM2PerDay(
                Fraction.Of(0.006) * cell.GrassLiveBiomassKgPerM2.KgPerM2() * q10);

            Fraction growthEfficiency = Fraction.Of(0.75);
            if (gppRate >= respRate)
            {
                BiomassRateKgPerM2PerDay nppRate = (gppRate - respRate) * growthEfficiency;
                Fraction capFactor = (Fraction.One - cell.GrassLiveBiomassKgPerM2 / GrassCapBiomass).Limit01();
                cell.GrassLiveBiomassKgPerM2 = cell.GrassLiveBiomassKgPerM2 + (nppRate * SecondsPerDay) * capFactor;
            }
            else
            {
                BiomassRateKgPerM2PerDay lossRate = respRate - gppRate;
                BiomassKgPerM2 floorBiomass = BiomassKgPerM2.Min(cell.GrassLiveBiomassKgPerM2, MinGrassLiveBiomass);
                cell.GrassLiveBiomassKgPerM2 = BiomassKgPerM2.Max(
                    floorBiomass,
                    cell.GrassLiveBiomassKgPerM2.SubtractClamped(lossRate * SecondsPerDay));
            }
        }

        // Drought curing & autumn frost senescence: live grass -> cured golden litter
        Fraction cureRate = Fraction.Zero;
        if (grassDroughtFrac > Fraction.Of(0.42) && dailyMet.AirTempC > GrassCureMinTempC)
            cureRate = cureRate + Fraction.Of(0.065) * (grassDroughtFrac - Fraction.Of(0.42)) / Fraction.Of(0.58);
        if (dayOfYear >= 255 && dailyMet.DailyMinTempC < AutumnFrostTempC)
            cureRate = cureRate + Fraction.Of(0.08);
        else if (dayOfYear >= 270)
            cureRate = cureRate + Fraction.Of(0.025);

        if (cureRate > Fraction.Zero && cell.GrassLiveBiomassKgPerM2 > CureMinBiomass)
        {
            BiomassKgPerM2 curedDelta = cell.GrassLiveBiomassKgPerM2 * Fraction.Min(Fraction.Of(0.35), cureRate);
            cell.GrassLiveBiomassKgPerM2 = cell.GrassLiveBiomassKgPerM2.SubtractClamped(curedDelta);
            cell.GrassCuredBiomassKgPerM2 = cell.GrassCuredBiomassKgPerM2 + curedDelta;
        }

        Fraction litterDecay = dailyMet.AirTempC > LitterDecayMinTempC
            ? Fraction.Of(0.004) + Fraction.Of(0.022) * (grassSoilSatFrac / Fraction.Of(0.65)).Limit01()
            : Fraction.Of(0.0015);
        cell.GrassCuredBiomassKgPerM2 = cell.GrassCuredBiomassKgPerM2 * (Fraction.One - litterDecay);
        BiomassKgPerM2 totalGrass = cell.GrassLiveBiomassKgPerM2 + cell.GrassCuredBiomassKgPerM2;
        cell.GrassCuringFrac = totalGrass > TinyBiomass
            ? (cell.GrassCuredBiomassKgPerM2 / totalGrass).Limit01()
            : Fraction.Zero;
    }

    private static bool StepStumpDecay(EcohydrologySubCellState cell, WorldTimeSeconds dayEnd)
    {
        EcoStump[]? stumps = cell.Stumps;
        if (stumps is null || stumps.Length == 0)
            return false;

        bool changed = false;
        Fraction secondsPerYear = DaysPerYear * SecondsPerDay.Seconds();
        Fraction decayTauYears = Fraction.Of(4.0);
        for (int i = 0; i < stumps.Length; i++)
        {
            if (dayEnd <= stumps[i].FelledAtWorldTime)
                continue;

            WorldSeconds ageSec = dayEnd - stumps[i].FelledAtWorldTime;
            Fraction ageYears = ageSec.Seconds() / secondsPerYear;
            Fraction rootDecayFrac = (Fraction.One - (-ageYears / decayTauYears).Exp()).Limit01();
            byte nextRootDecayByte = Math.Max(stumps[i].RootDecayByte, EcoDeterministicHash.FractionToByte(rootDecayFrac));
            if (nextRootDecayByte != stumps[i].RootDecayByte)
            {
                stumps[i].RootDecayByte = nextRootDecayByte;
                changed = true;
            }
        }
        return changed;
    }

    private static bool StepFallenLogs(
        EcohydrologySubCellState cell,
        in EcoMetTick dailyMet,
        WorldYears dtYears,
        Fraction cellSoilSatFrac,
        Func<Meter, Meter, Fraction>? local2mSoilSaturationProvider)
    {
        EcoFallenLog[]? logs = cell.FallenLogs;
        if (logs is null || logs.Length == 0)
            return false;

        int writeLog = 0;
        bool logPruned = false;
        bool topologyChanged = false;
        for (int i = 0; i < logs.Length; i++)
        {
            EcoFallenLog lg = logs[i];
            if (TryAdvanceLogDecay(ref lg, dtYears, out bool stageChanged))
            {
                Fraction logSoilSatFrac = SampleLocalSoilSat(lg.XMeters, lg.ZMeters, local2mSoilSaturationProvider, cellSoilSatFrac);
                UpdateLogMoisture(ref lg, in dailyMet, cell.CanopyTransmittanceFrac, cell.SubCanopyWindAttenuationFrac, logSoilSatFrac, cell.GroundSweMeters);
                logs[writeLog++] = lg;
                if (stageChanged)
                    topologyChanged = true;
            }
            else
            {
                logPruned = true;
                topologyChanged = true;
            }
        }
        if (logPruned)
        {
            EcoFallenLog[] shrunk = writeLog == 0 ? Array.Empty<EcoFallenLog>() : new EcoFallenLog[writeLog];
            if (writeLog > 0) Array.Copy(logs, shrunk, writeLog);
            cell.FallenLogs = shrunk;
        }
        return topologyChanged;
    }

    private static bool StepWindthrowAndSnags(
        EcohydrologySubCellState cell,
        ulong worldSeed,
        long dayIndex,
        WorldTimeSeconds dayEnd,
        in EcoSiteCondition site,
        in EcoMetTick dailyMet,
        SpeedMps dailyPeakGustMps,
        WorldYears dtYears,
        Fraction dtYearsFrac,
        Fraction cellSoilSatFrac,
        Meter cellMinX,
        Meter cellMinZ,
        Meter cellMaxX,
        Meter cellMaxZ,
        Func<Meter, Meter, Fraction>? local2mSoilSaturationProvider,
        ref List<EcoStick>? newSticks,
        ref bool aggregatesDirty)
    {
        EcoTree[]? trees = cell.Trees;
        if (trees is null || trees.Length == 0)
            return false;

        Fraction baseRootAnchorageFactor = (cell.RegolithDepthMeters / AnchorRefRegolithMeters).LimitTo(Fraction.Of(0.12), Fraction.Of(1.25));
        Fraction cellRootAnchorageFactor = cellSoilSatFrac > Fraction.Of(0.85)
            ? baseRootAnchorageFactor * Fraction.Of(0.72)
            : baseRootAnchorageFactor;
        AngleRad windYawRadians = dailyMet.WindYawRadians ?? site.PrevailingWindYawRad;

        Fraction[]? existingStress = cell.TreeDroughtStress;
        bool syncStress = existingStress is not null && existingStress.Length == trees.Length;
        List<EcoFallenLog>? newStormLogs = null;
        int liveWrite = 0;
        bool anyTreeFelledByWind = false;
        EcoStick[] slashBuf = new EcoStick[4];

        for (int i = 0; i < trees.Length; i++)
        {
            EcoTree t = trees[i];
            Fraction treeSoilSatFrac = SampleLocalSoilSat(t.XMeters, t.ZMeters, local2mSoilSaturationProvider, cellSoilSatFrac);
            Fraction treeRootAnchorageFactor = local2mSoilSaturationProvider is not null
                ? (treeSoilSatFrac > Fraction.Of(0.85) ? baseRootAnchorageFactor * Fraction.Of(0.72) : baseRootAnchorageFactor)
                : cellRootAnchorageFactor;

            if (t.IsSnag)
            {
                t.YearsSinceDeath = t.YearsSinceDeath + dtYears;
                WorldYears maxSnagLife = ComputeSnagMaxLifeYears(t.Guild, t.StableId, t.DbhMeters);
                if (EvaluateSnagToppling(
                    worldSeed, t.StableId, dayIndex,
                    t.DbhMeters, t.HeightMeters, t.Guild,
                    t.YearsSinceDeath, maxSnagLife,
                    treeRootAnchorageFactor, dailyPeakGustMps, dtYears))
                {
                    anyTreeFelledByWind = true;
                    aggregatesDirty = true;
                    if (t.DbhMeters >= MinLogDbhMeters)
                    {
                        EcoFallenLog fallen = CreateSnagFallLog(
                            t.StableId, t.Guild, t.XMeters, t.ZMeters,
                            t.DbhMeters, t.HeightMeters, t.WoodyBiomassKg,
                            windYawRadians,
                            worldSeed ^ (ulong)dayIndex);
                        fallen.RecordFall(in t, dayEnd);
                        newStormLogs ??= new List<EcoFallenLog>(2);
                        newStormLogs.Add(fallen);

                        int slashCount = 0;
                        AppendImpactSlashSticks(worldSeed, in fallen, dayIndex, treeSoilSatFrac, slashBuf, ref slashCount, slashBuf.Length);
                        for (int s = 0; s < slashCount; s++)
                        {
                            newSticks ??= new List<EcoStick>(8);
                            newSticks.Add(ClampStickToCell(slashBuf[s], cellMinX, cellMinZ, cellMaxX, cellMaxZ));
                        }
                    }
                    continue;
                }
                if (syncStress)
                    existingStress![liveWrite] = existingStress[i];
                trees[liveWrite++] = t;
            }
            else
            {
                // Gardiner (2000) live-tree root-plate overturning windthrow (HeightMeters >= 6.0 m; uprooting leaves no stump)
                bool windthrown = false;
                if (!t.IsDead && t.HeightMeters >= LiveWindthrowMinHeightMeters)
                {
                    SpeedMps critWindMps = ComputeLiveTreeCriticalWindSpeedMps(
                        t.DbhMeters, t.HeightMeters, t.LeafAreaM2, treeRootAnchorageFactor);
                    Fraction windRatio = dailyPeakGustMps / critWindMps;
                    if (windRatio > Fraction.Of(0.78))
                    {
                        Fraction pWindthrow;
                        if (windRatio >= Fraction.Of(1.35))
                        {
                            pWindthrow = Fraction.One;
                        }
                        else
                        {
                            Fraction exc = windRatio - Fraction.Of(0.78);
                            Fraction hazardPerYear = Fraction.Of(0.12) * exc * exc;
                            pWindthrow = Fraction.One - (-hazardPerYear * dtYearsFrac).Exp();
                        }
                        ulong windHash = EcoDeterministicHash.Hash5(worldSeed ^ 0x41AD7400UL, (long)t.StableId, dayIndex, cell.SubX, cell.SubZ);
                        if (EcoDeterministicHash.Low24ToFraction(windHash) < pWindthrow)
                        {
                            windthrown = true;
                            anyTreeFelledByWind = true;
                            aggregatesDirty = true;
                            if (t.DbhMeters >= MinLogDbhMeters)
                            {
                                AngleRad fallYawRadians = ComputeWindthrowFallYawRadians(t.StableId, windHash, windYawRadians);
                                EcoFallenLog fallen = CreateWindthrowLog(
                                    t.StableId, t.Guild, t.XMeters, t.ZMeters,
                                    t.DbhMeters, t.HeightMeters, t.WoodyBiomassKg,
                                    fallYawRadians);
                                fallen.RecordFall(in t, dayEnd);
                                newStormLogs ??= new List<EcoFallenLog>(2);
                                newStormLogs.Add(fallen);

                                int slashCount = 0;
                                AppendImpactSlashSticks(worldSeed, in fallen, dayIndex, treeSoilSatFrac, slashBuf, ref slashCount, slashBuf.Length);
                                for (int s = 0; s < slashCount; s++)
                                {
                                    newSticks ??= new List<EcoStick>(8);
                                    newSticks.Add(ClampStickToCell(slashBuf[s], cellMinX, cellMinZ, cellMaxX, cellMaxZ));
                                }
                            }
                        }
                    }
                }

                if (!windthrown)
                {
                    if (syncStress)
                        existingStress![liveWrite] = existingStress[i];
                    trees[liveWrite++] = t;
                }
            }
        }

        if (!anyTreeFelledByWind)
            return false;

        EcoTree[] nextTrees = liveWrite == 0 ? Array.Empty<EcoTree>() : new EcoTree[liveWrite];
        if (liveWrite > 0) Array.Copy(trees, nextTrees, liveWrite);
        cell.Trees = nextTrees;

        if (syncStress)
        {
            Fraction[] nextStress = liveWrite == 0 ? Array.Empty<Fraction>() : new Fraction[liveWrite];
            if (liveWrite > 0) Array.Copy(existingStress!, nextStress, liveWrite);
            cell.TreeDroughtStress = nextStress;
        }

        if (newStormLogs is not null && newStormLogs.Count > 0)
        {
            EcoFallenLog[]? existingLogs = cell.FallenLogs;
            int existingCount = existingLogs is null ? 0 : existingLogs.Length;
            EcoFallenLog[] mergedLogs = new EcoFallenLog[existingCount + newStormLogs.Count];
            if (existingCount > 0) Array.Copy(existingLogs!, mergedLogs, existingCount);
            for (int k = 0; k < newStormLogs.Count; k++)
                mergedLogs[existingCount + k] = newStormLogs[k];
            Array.Sort(mergedLogs, LogIdComparison);
            cell.FallenLogs = mergedLogs;
        }

        return true;
    }

    private static bool StepFineWoodyDebris(
        EcohydrologySubCellState cell,
        ulong worldSeed,
        long dayIndex,
        in EcoSiteCondition site,
        in EcoMetTick dailyMet,
        SpeedMps dailyPeakGustMps,
        WorldYears dtYears,
        Fraction cellSoilSatFrac,
        Meter cellMinX,
        Meter cellMinZ,
        Meter cellMaxX,
        Meter cellMaxZ,
        Func<Meter, Meter, Fraction>? local2mSoilSaturationProvider,
        List<EcoStick>? newSticks)
    {
        EcoStick[]? sticks = cell.Sticks;
        if (sticks is null)
            return false;

        int writeStick = 0;
        bool stickPruned = false;
        bool topologyChanged = false;
        for (int i = 0; i < sticks.Length; i++)
        {
            EcoStick st = sticks[i];
            if (TryAdvanceStickDecay(ref st, dtYears))
            {
                Fraction stickSoilSatFrac = SampleLocalSoilSat(st.XMeters, st.ZMeters, local2mSoilSaturationProvider, cellSoilSatFrac);
                UpdateStickMoisture(ref st, in dailyMet, cell.CanopyTransmittanceFrac, cell.SubCanopyWindAttenuationFrac, stickSoilSatFrac, cell.GroundSweMeters);
                sticks[writeStick++] = st;
            }
            else
            {
                stickPruned = true;
                topologyChanged = true;
            }
        }

        EcoTree[]? trees = cell.Trees;
        int currentStickTotal = writeStick + (newSticks is null ? 0 : newSticks.Count);
        if (trees is not null && trees.Length > 0 && currentStickTotal < MaxSticksPerCell)
        {
            AngleRad windYawRadians = dailyMet.WindYawRadians ?? site.PrevailingWindYawRad;
            EcoStick[] shedBuf = new EcoStick[4];
            for (int i = 0; i < trees.Length && currentStickTotal < MaxSticksPerCell; i++)
            {
                ref readonly EcoTree t = ref trees[i];
                if (!t.IsSnag && t.HeightMeters < Meter.Create(3.0)) continue;
                Meter canopySweForTree = t.IsSnag ? Meter.Zero : cell.CanopySnowSweMeters;
                Fraction treeSoilSatFrac = SampleLocalSoilSat(t.XMeters, t.ZMeters, local2mSoilSaturationProvider, cellSoilSatFrac);
                int shedCount = 0;
                int room = Math.Min(shedBuf.Length, MaxSticksPerCell - currentStickTotal);
                AppendShedCanopySticks(
                    worldSeed, t.StableId, dayIndex, t.IsSnag, t.Guild,
                    t.XMeters, t.ZMeters, t.CrownRadiusMeters,
                    dailyPeakGustMps, windYawRadians,
                    canopySweForTree, treeSoilSatFrac, dtYears,
                    shedBuf, ref shedCount, room);
                for (int k = 0; k < shedCount; k++)
                {
                    EcoStick shed = shedBuf[k];
                    Fraction shedSoilSatFrac = SampleLocalSoilSat(shed.XMeters, shed.ZMeters, local2mSoilSaturationProvider, cellSoilSatFrac);
                    UpdateStickMoisture(ref shed, in dailyMet, cell.CanopyTransmittanceFrac, cell.SubCanopyWindAttenuationFrac, shedSoilSatFrac, cell.GroundSweMeters);
                    shed = ClampStickToCell(shed, cellMinX, cellMinZ, cellMaxX, cellMaxZ);
                    newSticks ??= new List<EcoStick>(4);
                    newSticks.Add(shed);
                    currentStickTotal++;
                    topologyChanged = true;
                }
            }
        }

        if (stickPruned || (newSticks is not null && newSticks.Count > 0))
        {
            if (MergeClampedSticksIntoCell(cell, sticks, writeStick, newSticks, newSticks?.Count ?? 0))
                topologyChanged = true;
        }

        return topologyChanged;
    }

    private static bool StepTreeDroughtAndMortality(
        EcohydrologySubCellState cell,
        ulong worldSeed,
        long dayIndex,
        WorldTimeSeconds dayEnd,
        in EcoMetTick dailyMet,
        Fraction dtYearsFrac,
        Fraction cellSoilSatFrac,
        Func<Meter, Meter, Fraction>? local2mSoilSaturationProvider,
        ref bool aggregatesDirty)
    {
        EcoTree[]? trees = cell.Trees;
        if (trees is null || trees.Length == 0)
            return false;

        if (cell.TreeDroughtStress is null || cell.TreeDroughtStress.Length != trees.Length)
            cell.TreeDroughtStress = new Fraction[trees.Length];

        bool growingDay = dailyMet.AirTempC > TreeGrowthMinTempC && cell.GroundSweMeters < SnowCoverThresholdMeters;
        Fraction stressDiebackThresh = Fraction.Of(0.78);
        Fraction stressDiebackSpan = Fraction.Of(0.22);
        Fraction stressRecoverThresh = Fraction.Of(0.45);
        Fraction maxDailyDieback = Fraction.Of(0.0040);
        Fraction dailyRecovery = Fraction.Of(0.015);
        Fraction droughtMortThresh = Fraction.Of(0.75);
        Fraction droughtMortDailyRate = Fraction.Of(0.0012);
        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;

        bool anyTreeDied = false;
        bool anySaplingPruned = false;

        for (int i = 0; i < trees.Length; i++)
        {
            ref EcoTree t = ref trees[i];
            if (t.IsDead)
            {
                cell.TreeDroughtStress[i] = Fraction.One;
                continue;
            }

            Fraction treeSoilSatFrac = SampleLocalSoilSat(t.XMeters, t.ZMeters, local2mSoilSaturationProvider, cellSoilSatFrac);
            Meter treeWaterTableMeters = EcohydrologySubCellState.ComputeWaterTableDepthMeters(cell.RegolithDepthMeters, treeSoilSatFrac);
            ref readonly EcoGuildSpec sp = ref specs[(int)t.Guild];
            Fraction moistResp = EcoGuildCatalog.FeddesMoisture(in sp, treeSoilSatFrac, cell.RegolithDepthMeters, treeWaterTableMeters);
            Fraction drought = (Fraction.One - moistResp).Limit01();
            cell.TreeDroughtStress[i] = drought;

            bool treeDied = false;

            // Background age mortality hazard (4 / AgeMaxYears; Botkin et al. 1972)
            Fraction hAgePerYr = Fraction.Of(4.0) / sp.AgeMaxYears.Years();
            Fraction pAgeDay = Fraction.One - (-hAgePerYr * dtYearsFrac).Exp();
            ulong hAge = EcoDeterministicHash.Hash5(worldSeed ^ 0xA6E00001UL, (long)t.StableId, dayIndex, cell.SubX, cell.SubZ);
            if (EcoDeterministicHash.ToUnitFraction(hAge) < pAgeDay)
                treeDied = true;

            if (!treeDied && growingDay)
            {
                Fraction deadFrac = t.DeadnessFrac;
                bool hydraulicFailure = false;
                if (drought > stressDiebackThresh)
                {
                    Fraction excess = ((drought - stressDiebackThresh) / stressDiebackSpan).Limit01();
                    deadFrac = Fraction.Min(Fraction.One, deadFrac + maxDailyDieback * excess);
                    if (deadFrac >= Fraction.Of(0.995))
                    {
                        hydraulicFailure = true;
                    }
                    else
                    {
                        t.DeadnessFrac = deadFrac;
                    }
                }
                else if (drought < stressRecoverThresh && deadFrac > Fraction.Zero)
                {
                    t.DeadnessFrac = Fraction.Max(Fraction.Zero, deadFrac - dailyRecovery);
                }

                // Hydraulic mortality applies across (0.75, 1.0], independent of crown-dieback onset at 0.78.
                if (!hydraulicFailure && drought > droughtMortThresh)
                {
                    Fraction mortProb = droughtMortDailyRate * ((drought - droughtMortThresh) / Fraction.Of(0.25)).Limit01();
                    ulong hMort = EcoDeterministicHash.Hash5(worldSeed ^ 0xD2006471UL, (long)t.StableId, dayIndex, cell.SubX, cell.SubZ);
                    if (EcoDeterministicHash.ToUnitFraction(hMort) < mortProb)
                        hydraulicFailure = true;
                }

                if (hydraulicFailure)
                    treeDied = true;
            }

            if (treeDied)
            {
                t.StemAtDeath = EcoStemAtDeath.Capture(in t, dayEnd);
                t.DeadnessAtDeathByte = EcoStemAtDeath.CrownLoss(in t);
                t.DeadnessFrac = Fraction.One;
                t.LeafAreaM2 = AreaM2.Zero;
                t.YearsSinceDeath = WorldYears.Zero;
                cell.TreeDroughtStress[i] = Fraction.One;
                if (t.DbhMeters >= MinSnagDbhMeters)
                {
                    t.HeightMeters = Meter.Max(Meter.Create(2.0), t.HeightMeters * ComputeSnagBrokenTopHeightFrac(t.StableId));
                    t.CrownRadiusMeters = t.CrownRadiusMeters * Fraction.Of(0.65);
                    t.WoodyBiomassKg = t.WoodyBiomassKg * Fraction.Of(0.80);
                    t.LeanByte = (byte)Math.Min(255, t.LeanByte + 25);
                }
                else
                {
                    anySaplingPruned = true;
                }
                anyTreeDied = true;
                aggregatesDirty = true;
            }
        }

        if (anySaplingPruned)
        {
            int keep = 0;
            for (int i = 0; i < trees.Length; i++)
            {
                if (!trees[i].IsDead || trees[i].DbhMeters >= MinSnagDbhMeters)
                    keep++;
            }
            EcoTree[] nextTrees = keep == 0 ? Array.Empty<EcoTree>() : new EcoTree[keep];
            Fraction[] nextStress = keep == 0 ? Array.Empty<Fraction>() : new Fraction[keep];
            int writeIdx = 0;
            for (int i = 0; i < trees.Length; i++)
            {
                if (!trees[i].IsDead || trees[i].DbhMeters >= MinSnagDbhMeters)
                {
                    nextTrees[writeIdx] = trees[i];
                    nextStress[writeIdx] = cell.TreeDroughtStress[i];
                    writeIdx++;
                }
            }
            cell.Trees = nextTrees;
            cell.TreeDroughtStress = nextStress;
        }

        return anyTreeDied;
    }

    private static bool StepWeeklyTreeGrowth(
        EcohydrologySubCellState cell,
        long dayIndex,
        in EcoSiteCondition site,
        in EcoMetTick dailyMet,
        Fraction cellSoilSatFrac,
        Func<Meter, Meter, Fraction>? local2mSoilSaturationProvider,
        ref EcoAnnualClimateSummary? cachedAnnualClimate)
    {
        EcoTree[]? trees = cell.Trees;
        if (trees is null || trees.Length == 0
            || dailyMet.AirTempC <= TreeGrowthMinTempC
            || cell.GroundSweMeters >= SnowCoverThresholdMeters
            || (((dayIndex % 7L) + 7L) % 7L != 0L))
        {
            return false;
        }

        EcoAnnualClimateSummary annualCl = EcoClimatePhysics.ComputeAnnualSummary(in site);
        cachedAnnualClimate = annualCl;
        Fraction krummholzFactor = annualCl.KrummholzHeightFactor;
        Fraction sqrtKrummholz = Fraction.Max(Fraction.Of(0.05), krummholzFactor).Sqrt();
        Fraction crownScale = Fraction.Max(Fraction.Of(0.5), sqrtKrummholz);
        Fraction leafScale = Fraction.Max(Fraction.Of(0.35), krummholzFactor);
        Meter breastH = Meter.Create(1.37);
        Meter minTreeH = Meter.Create(1.40);
        Meter minCrownR = Meter.Create(0.45);
        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;

        Span<Meter> siteHMax = stackalloc Meter[3];
        Span<Meter> siteDMax = stackalloc Meter[3];
        Span<Fraction> siteB2 = stackalloc Fraction[3];
        Span<Fraction> siteB3 = stackalloc Fraction[3];
        for (int g = 0; g < 3; g++)
        {
            ref readonly EcoGuildSpec sp = ref specs[g];
            Meter hMax = Meter.Max(Meter.Create(1.8), sp.HMaxMeters * krummholzFactor);
            Meter dMax = Meter.Max(Meter.Create(0.10), sp.DMaxMeters * sqrtKrummholz);
            siteHMax[g] = hMax;
            siteDMax[g] = dMax;
            siteB2[g] = Fraction.Of(2.0) * ((hMax - breastH) / dMax);
            siteB3[g] = (hMax - breastH).Meters() / (dMax.Meters() * dMax.Meters());
        }

        WorldYears stepYr = WorldYears.Years(Fraction.Of(7.0) / DaysPerYear);
        Fraction woodyLightScale = Fraction.Max(Fraction.Of(0.35), cell.WoodyTransmittanceFrac) * GrowingSeasonTimeScaleFactor;
        Meter cellWaterTableMeters = cell.WaterTableDepthMeters;
        Span<Fraction> betaTGuild = stackalloc Fraction[3];
        Span<Fraction> growthScaleGuild = stackalloc Fraction[3];
        for (int g = 0; g < 3; g++)
        {
            ref readonly EcoGuildSpec sp = ref specs[g];
            betaTGuild[g] = EcoGuildCatalog.BetaThermal(in sp, dailyMet.AirTempC);
            growthScaleGuild[g] = betaTGuild[g]
                * EcoGuildCatalog.FeddesMoisture(in sp, cellSoilSatFrac, cell.RegolithDepthMeters, cellWaterTableMeters)
                * woodyLightScale;
        }

        bool anyTreeGrew = false;
        for (int i = 0; i < trees.Length; i++)
        {
            ref EcoTree t = ref trees[i];
            if (t.IsDead) continue;
            int g = (int)t.Guild;
            ref readonly EcoGuildSpec sp = ref specs[g];
            Fraction growthScale;
            if (local2mSoilSaturationProvider is not null)
            {
                Fraction treeSoilSatFrac = local2mSoilSaturationProvider(t.XMeters, t.ZMeters).Limit01();
                Meter treeWaterTableMeters = EcohydrologySubCellState.ComputeWaterTableDepthMeters(cell.RegolithDepthMeters, treeSoilSatFrac);
                growthScale = betaTGuild[g]
                    * EcoGuildCatalog.FeddesMoisture(in sp, treeSoilSatFrac, cell.RegolithDepthMeters, treeWaterTableMeters)
                    * woodyLightScale;
            }
            else
            {
                growthScale = growthScaleGuild[g];
            }

            if (growthScale > Fraction.Zero)
            {
                Meter dMax = siteDMax[g];
                if (t.DbhMeters >= dMax)
                    continue;

                Meter hMax = siteHMax[g];
                Fraction b2 = siteB2[g];
                Fraction b3 = siteB3[g];
                Fraction dOld = t.DbhMeters.Meters();

                // Preserve local micro-tile height, crown, and leaf scaling (both wind-dwarfed
                // alpine stems and stems grown on warmer/sheltered 18 m micro-tiles) so live DBH
                // increments never snap stems toward cell-mean allometry or shrink existing dimensions.
                Fraction expectedSpanOld = Fraction.Max(Fraction.Of(0.03), b2 * dOld - b3 * dOld * dOld);
                Fraction actualSpanOld = Fraction.Max(Fraction.Of(0.03), (t.HeightMeters - breastH).Meters());
                Fraction localHFactor = Fraction.Max(Fraction.Of(0.05), actualSpanOld / expectedSpanOld);
                Fraction effHMaxVal = Fraction.Max(Fraction.Of(1.8), breastH.Meters() + (hMax - breastH).Meters() * localHFactor);

                Fraction sqrtDOld = dOld.Sqrt();
                Fraction dOld075 = (dOld * sqrtDOld).Sqrt();
                Fraction expectedCrownOld = Fraction.Max(minCrownR.Meters(), sp.CrownC * sqrtDOld * crownScale);
                Fraction localCrownFactor = Fraction.Max(Fraction.Of(0.05), t.CrownRadiusMeters.Meters() / expectedCrownOld);
                Fraction expectedLeafOld = Fraction.Max(Fraction.Of(1e-4), sp.LeafAlpha * dOld * dOld075 * leafScale);
                Fraction localLeafFactor = Fraction.Max(Fraction.Of(0.05), t.LeafAreaM2.SquareMeters() / expectedLeafOld);

                Meter effDMax = Meter.Max(dMax, t.DbhMeters);
                Fraction sizeRatio = ((dOld * t.HeightMeters.Meters()) / (effDMax.Meters() * effHMaxVal))
                    .LimitTo(Fraction.Zero, Fraction.Of(0.995));
                Fraction denom = Fraction.Max(
                    Fraction.One,
                    Fraction.Of(2.74) + Fraction.Of(3.0) * (b2 * localHFactor) * dOld - Fraction.Of(4.0) * (b3 * localHFactor) * dOld * dOld);
                Meter dD = (sp.GrowthGMetersPerYear * stepYr) * (dOld * (Fraction.One - sizeRatio) / denom * growthScale);
                if (dD.Meters() > Fraction.Zero)
                {
                    Meter dNewM = Meter.Min(effDMax, t.DbhMeters + dD);
                    if (dNewM <= t.DbhMeters)
                        continue;
                    Fraction dNew = dNewM.Meters();
                    Fraction rel = dNew / Fraction.Max(Fraction.Of(0.005), dOld);
                    t.DbhMeters = dNewM;
                    Fraction newSpan = (b2 * dNew - b3 * dNew * dNew) * localHFactor;
                    t.HeightMeters = Meter.Max(t.HeightMeters, Meter.Max(minTreeH, breastH + Meter.Meters(newSpan)));
                    Fraction sqrtD = dNew.Sqrt();
                    Fraction d075 = (dNew * sqrtD).Sqrt();
                    t.CrownRadiusMeters = Meter.Max(t.CrownRadiusMeters, Meter.Max(minCrownR, Meter.Meters(sp.CrownC * sqrtD * crownScale * localCrownFactor)));
                    t.LeafAreaM2 = AreaM2.Max(t.LeafAreaM2, AreaM2.SquareMeters(sp.LeafAlpha * dNew * d075 * leafScale * localLeafFactor));
                    if (rel > Fraction.One)
                        t.WoodyBiomassKg = t.WoodyBiomassKg * (Fraction.One + sp.JenkinsB1 * (rel - Fraction.One));
                    anyTreeGrew = true;
                }
            }
        }
        return anyTreeGrew;
    }

    private static bool StepSeasonalRecruitment(
        EcohydrologySubCellState cell,
        ulong worldSeed,
        long dayIndex,
        int dayOfYear,
        in EcoSiteCondition site,
        in EcoMetTick dailyMet,
        Fraction cellSoilSatFrac,
        Meter cellMinX,
        Meter cellMinZ,
        Meter cellMaxX,
        Meter cellMaxZ,
        Func<Meter, Meter, Fraction>? local2mSoilSaturationProvider,
        Func<Meter, Meter, Meter, bool>? stemPlacementFilter,
        Func<Meter, Meter, EcoSiteCondition>? siteSampler,
        EcoAnnualClimateSummary? cachedAnnualClimate,
        ref EcoWaterEnergyAudit audit)
    {
        EcoTree[]? trees = cell.Trees;
        if (trees is null || dayOfYear < 155 || dayOfYear > 220 || cell.GroundSweMeters >= SnowCoverThresholdMeters)
            return false;

        bool recruited = false;
        EcoAnnualClimateSummary annualCl = cachedAnnualClimate ?? EcoClimatePhysics.ComputeAnnualSummary(in site);
        Fraction krummholzFactor = annualCl.KrummholzHeightFactor;
        Fraction sqrtKrummholz = Fraction.Max(Fraction.Of(0.05), krummholzFactor).Sqrt();
        Fraction crownScale = Fraction.Max(Fraction.Of(0.5), sqrtKrummholz);
        Fraction leafScale = Fraction.Max(Fraction.Of(0.35), krummholzFactor);
        Meter breastH = Meter.Create(1.37);
        Meter minTreeH = Meter.Create(1.40);
        Meter minCrownR = Meter.Create(0.45);
        Fraction minTreeSepSq = EcohydrologySpinupEngine.MinTreeSpacingMeters.Meters()
            * EcohydrologySpinupEngine.MinTreeSpacingMeters.Meters();
        Fraction minShrubSepSq = EcohydrologySpinupEngine.MinShrubSpacingMeters.Meters()
            * EcohydrologySpinupEngine.MinShrubSpacingMeters.Meters();
        Fraction gapLightFrac = cell.WoodyTransmittanceFrac;
        EcoShrubPatch[]? shrubs = cell.Shrubs;
        EcoStump[]? stumps = cell.Stumps;
        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;

        // 9a. Clonal QuakingAspen root-suckering (1.25–1.90 m around recently felled aspen stumps)
        if (stumps is not null && stumps.Length > 0 && gapLightFrac >= Fraction.Of(0.30))
        {
            ref readonly EcoGuildSpec aspenSp = ref specs[(int)PlantGuild.QuakingAspen];
            if (cell.RegolithDepthMeters >= aspenSp.MinSoilDepthMeters
                && site.SlopeFrac <= aspenSp.MaxSlopeFrac
                && annualCl.AnnualGdd5 >= aspenSp.GddMin
                && krummholzFactor > Fraction.Of(0.02))
            {
                Fraction aspenBetaT = EcoGuildCatalog.BetaThermal(in aspenSp, dailyMet.AirTempC);
                if (aspenBetaT > Fraction.Zero)
                {
                    for (int si = 0; si < stumps.Length; si++)
                    {
                        ref readonly EcoStump st = ref stumps[si];
                        if (st.Guild != PlantGuild.QuakingAspen || st.RootDecayFrac >= Fraction.Of(0.85))
                            continue;

                        ulong hSuck = EcoDeterministicHash.Hash5(worldSeed ^ 0xA59E0001UL, (long)st.StableId, dayIndex, cell.SubX, cell.SubZ);
                        Fraction intactRoots = Fraction.One - st.RootDecayFrac;
                        Fraction pSucker = Fraction.Of(0.06) * intactRoots * ((gapLightFrac - Fraction.Of(0.30)) / Fraction.Of(0.70)).Limit01();
                        if (EcoDeterministicHash.ToUnitFraction(hSuck) >= pSucker)
                            continue;

                        Meter radius = Meter.Create(1.25) + Meter.Create(0.65) * EcoDeterministicHash.Slice16ToFraction(hSuck, 16);
                        AngleRad theta = AngleRad.TwoPi * EcoDeterministicHash.Slice16ToFraction(hSuck, 32);
                        Meter sx = st.XMeters + radius * theta.Cos();
                        Meter sz = st.ZMeters + radius * theta.Sin();
                        if (sx < cellMinX || sx >= cellMaxX || sz < cellMinZ || sz >= cellMaxZ)
                            continue;
                        if (stemPlacementFilter is not null && !stemPlacementFilter(sx, sz, StemPlacementClearanceMeters))
                            continue;
                        if (!IsLiveRecruitPositionClear(trees, shrubs, sx, sz, minTreeSepSq, minShrubSepSq, isShrub: false))
                            continue;

                        Fraction suckerSoilSatFrac = SampleLocalSoilSat(sx, sz, local2mSoilSaturationProvider, cellSoilSatFrac);
                        Meter suckerWaterTableMeters = EcohydrologySubCellState.ComputeWaterTableDepthMeters(cell.RegolithDepthMeters, suckerSoilSatFrac);
                        if (EcoGuildCatalog.FeddesMoisture(in aspenSp, suckerSoilSatFrac, cell.RegolithDepthMeters, suckerWaterTableMeters) <= Fraction.Zero)
                            continue;

                        EcoTree sucker = BuildRecruitedSapling(
                            EcoDeterministicHash.Mix64(hSuck ^ 0xA59E9999UL),
                            PlantGuild.QuakingAspen, sx, sz, (byte)(hSuck & 0xFFUL),
                            krummholzFactor, sqrtKrummholz, crownScale, leafScale, breastH, minTreeH, minCrownR);
                        sucker.Species = TreeSpecies.QuakingAspen;

                        trees = InsertTreeSorted(cell, in sucker);
                        cell.CellFeatureRevision++;
                        audit.SaplingsRecruited++;
                        recruited = true;
                        break;
                    }
                }
            }
        }

        // 9b. Seed-based tree recruitment across viable guilds (SubalpineConifer, MontanePine, QuakingAspen)
        if (gapLightFrac >= specs[(int)PlantGuild.SubalpineConifer].MinGerminationLightFrac && krummholzFactor > Fraction.Of(0.02))
        {
            ulong hRec = EcoDeterministicHash.Hash5(worldSeed ^ 0x5EED0001UL, cell.SubX, cell.SubZ, dayIndex, 1);
            Fraction uRec = EcoDeterministicHash.ToUnitFraction(hRec);
            Fraction lightFactor = gapLightFrac >= Fraction.Of(0.35)
                ? Fraction.Of(0.18) + Fraction.Of(0.82) * ((gapLightFrac - Fraction.Of(0.35)) / Fraction.Of(0.65)).Limit01()
                : Fraction.Of(0.18) * ((gapLightFrac - Fraction.Of(0.14)) / Fraction.Of(0.21)).Limit01();
            Fraction pDayRecruit = Fraction.Of(0.14) * lightFactor * (cellSoilSatFrac / Fraction.Of(0.45)).Limit01();
            if (uRec < pDayRecruit)
            {
                Meter x = cellMinX + EcohydrologySubCellState.CellSizeMeters * EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hRec ^ 0x11UL));
                Meter z = cellMinZ + EcohydrologySubCellState.CellSizeMeters * EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hRec ^ 0x22UL));

                if ((stemPlacementFilter is null || stemPlacementFilter(x, z, StemPlacementClearanceMeters))
                    && IsLiveRecruitPositionClear(trees, shrubs, x, z, minTreeSepSq, minShrubSepSq, isShrub: false))
                {
                    Fraction recSoilSatFrac = SampleLocalSoilSat(x, z, local2mSoilSaturationProvider, cellSoilSatFrac);
                    Meter recWaterTableMeters = EcohydrologySubCellState.ComputeWaterTableDepthMeters(cell.RegolithDepthMeters, recSoilSatFrac);
                    Span<Fraction> wTree = stackalloc Fraction[3];
                    Fraction wSum = Fraction.Zero;
                    for (int g = 0; g < 3; g++)
                    {
                        ref readonly EcoGuildSpec sp = ref specs[g];
                        if (cell.RegolithDepthMeters < sp.MinSoilDepthMeters
                            || site.SlopeFrac > sp.MaxSlopeFrac
                            || annualCl.AnnualGdd5 < sp.GddMin
                            || gapLightFrac < sp.MinGerminationLightFrac)
                        {
                            wTree[g] = Fraction.Zero;
                            continue;
                        }
                        Fraction fT = EcoGuildCatalog.BetaThermal(in sp, dailyMet.AirTempC);
                        Fraction fTheta = EcoGuildCatalog.FeddesMoisture(in sp, recSoilSatFrac, cell.RegolithDepthMeters, recWaterTableMeters);
                        Fraction fL = EcoGuildCatalog.LightResponse(in sp, gapLightFrac);
                        Fraction wg = fT * fTheta * fL;
                        wTree[g] = wg;
                        wSum = wSum + wg;
                    }

                    if (wSum > Fraction.Zero)
                    {
                        Fraction uGuild = EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hRec ^ 0x33UL)) * wSum;
                        PlantGuild guild = uGuild < wTree[0]
                            ? PlantGuild.SubalpineConifer
                            : (uGuild < wTree[0] + wTree[1] ? PlantGuild.MontanePine : PlantGuild.QuakingAspen);

                        Fraction withinGuildQuantile = guild == PlantGuild.SubalpineConifer
                            ? (wTree[0] > Fraction.Zero ? (uGuild / wTree[0]).Limit01() : Fraction.Zero)
                            : (guild == PlantGuild.MontanePine
                                ? (wTree[1] > Fraction.Zero ? ((uGuild - wTree[0]) / wTree[1]).Limit01() : Fraction.Zero)
                                : Fraction.Zero);

                        EcoTree sapling = BuildRecruitedSapling(
                            EcoDeterministicHash.Mix64(hRec ^ 0x9999UL),
                            guild, x, z, (byte)(hRec & 0xFFUL),
                            krummholzFactor, sqrtKrummholz, crownScale, leafScale, breastH, minTreeH, minCrownR);
                        EcoSiteCondition establishmentSite = guild != PlantGuild.MontanePine || siteSampler is null ? site : siteSampler(
                            WorldGrid.CoordCenterMeters(WorldGridLevel.L2, WorldGrid.WorldToCoord(WorldGridLevel.L2, x)),
                            WorldGrid.CoordCenterMeters(WorldGridLevel.L2, WorldGrid.WorldToCoord(WorldGridLevel.L2, z)));
                        sapling.Species = TreeRecruitment.Resolve(
                            guild, worldSeed, sapling.StableId, x, z, in establishmentSite, withinGuildQuantile);

                        trees = InsertTreeSorted(cell, in sapling);
                        cell.CellFeatureRevision++;
                        audit.SaplingsRecruited++;
                        recruited = true;
                    }
                }
            }
        }

        // 9c. Shrub recruitment (RiparianShrub, DryShrub) into cell.Shrubs
        if (shrubs is not null && gapLightFrac >= specs[(int)PlantGuild.RiparianShrub].MinGerminationLightFrac)
        {
            ulong hShrub = EcoDeterministicHash.Hash5(worldSeed ^ 0x542B0001UL, cell.SubX, cell.SubZ, dayIndex, 2);
            Fraction pShrubDay = Fraction.Of(0.05) * ((gapLightFrac - Fraction.Of(0.20)) / Fraction.Of(0.80)).Limit01();
            if (EcoDeterministicHash.ToUnitFraction(hShrub) < pShrubDay)
            {
                Meter sx = cellMinX + EcohydrologySubCellState.CellSizeMeters * EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hShrub ^ 0x11UL));
                Meter sz = cellMinZ + EcohydrologySubCellState.CellSizeMeters * EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hShrub ^ 0x22UL));
                if ((stemPlacementFilter is null || stemPlacementFilter(sx, sz, StemPlacementClearanceMeters))
                    && IsLiveRecruitPositionClear(trees, shrubs, sx, sz, minTreeSepSq, minShrubSepSq, isShrub: true))
                {
                    Fraction shrubSoilSatFrac = SampleLocalSoilSat(sx, sz, local2mSoilSaturationProvider, cellSoilSatFrac);
                    Meter shrubWaterTableMeters = EcohydrologySubCellState.ComputeWaterTableDepthMeters(cell.RegolithDepthMeters, shrubSoilSatFrac);
                    Fraction wRip = Fraction.Zero;
                    Fraction wDry = Fraction.Zero;
                    for (int g = 3; g <= 4; g++)
                    {
                        ref readonly EcoGuildSpec sp = ref specs[g];
                        if (cell.RegolithDepthMeters < sp.MinSoilDepthMeters
                            || site.SlopeFrac > sp.MaxSlopeFrac
                            || annualCl.AnnualGdd5 < sp.GddMin
                            || gapLightFrac < sp.MinGerminationLightFrac)
                            continue;
                        Fraction wg = EcoGuildCatalog.BetaThermal(in sp, dailyMet.AirTempC)
                            * EcoGuildCatalog.FeddesMoisture(in sp, shrubSoilSatFrac, cell.RegolithDepthMeters, shrubWaterTableMeters)
                            * EcoGuildCatalog.LightResponse(in sp, gapLightFrac);
                        if (g == 3) wRip = wg;
                        else wDry = wg;
                    }
                    Fraction wShSum = wRip + wDry;
                    if (wShSum > Fraction.Zero)
                    {
                        PlantGuild sg = (EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hShrub ^ 0x33UL)) * wShSum) < wRip
                            ? PlantGuild.RiparianShrub
                            : PlantGuild.DryShrub;
                        ref readonly EcoGuildSpec sp = ref specs[(int)sg];
                        Meter initDbh = Meter.Create(0.018);
                        Fraction frac = (initDbh / sp.DMaxMeters).LimitTo(Fraction.Of(0.05), Fraction.One);
                        Fraction sqrtFrac = frac.Sqrt();
                        Fraction windScale = Fraction.Max(Fraction.Of(0.45), sqrtKrummholz);
                        Meter shH = (Meter.Create(0.35) + (sp.HMaxMeters - Meter.Create(0.35)) * sqrtFrac) * windScale;
                        Meter shRc = Meter.Max(minCrownR, Meter.Meters(sp.CrownC * initDbh.Meters().Sqrt()));
                        Fraction shCrownLai = sp.LeafAlpha * (Fraction.Of(0.45) + Fraction.Of(0.55) * sqrtFrac);
                        AreaM2 shLeafArea = (shRc * shRc) * (AngleRad.Pi.Radians() * shCrownLai);

                        var patch = new EcoShrubPatch
                        {
                            StableId = EcoDeterministicHash.Mix64(hShrub ^ 0x542B9999UL),
                            XMeters = sx,
                            ZMeters = sz,
                            CrownRadiusMeters = shRc,
                            HeightMeters = shH,
                            LeafAreaM2 = shLeafArea,
                            AgeYears = WorldYears.Years(1.0),
                            Guild = sg,
                            DeadnessByte = 0,
                        };
                        EcoShrubPatch[] nextShrubs = new EcoShrubPatch[shrubs.Length + 1];
                        Array.Copy(shrubs, nextShrubs, shrubs.Length);
                        nextShrubs[nextShrubs.Length - 1] = patch;
                        Array.Sort(nextShrubs, ShrubIdComparison);
                        cell.Shrubs = nextShrubs;
                        cell.CellFeatureRevision++;
                        recruited = true;
                    }
                }
            }
        }

        return recruited;
    }

    private static EcoTree[] InsertTreeSorted(EcohydrologySubCellState cell, in EcoTree newTree)
    {
        EcoTree[] existing = cell.Trees ?? Array.Empty<EcoTree>();
        int insertIndex = existing.Length;
        for (int i = 0; i < existing.Length; i++)
        {
            if (newTree.StableId < existing[i].StableId)
            {
                insertIndex = i;
                break;
            }
        }

        EcoTree[] grown = new EcoTree[existing.Length + 1];
        if (insertIndex > 0)
            Array.Copy(existing, 0, grown, 0, insertIndex);
        grown[insertIndex] = newTree;
        if (insertIndex < existing.Length)
            Array.Copy(existing, insertIndex, grown, insertIndex + 1, existing.Length - insertIndex);
        cell.Trees = grown;

        if (cell.TreeDroughtStress is Fraction[] stress && stress.Length == existing.Length)
        {
            Fraction[] grownStress = new Fraction[existing.Length + 1];
            if (insertIndex > 0)
                Array.Copy(stress, 0, grownStress, 0, insertIndex);
            grownStress[insertIndex] = Fraction.Zero;
            if (insertIndex < existing.Length)
                Array.Copy(stress, insertIndex, grownStress, insertIndex + 1, existing.Length - insertIndex);
            cell.TreeDroughtStress = grownStress;
        }

        return grown;
    }

    private static bool IsLiveRecruitPositionClear(
        EcoTree[] trees,
        EcoShrubPatch[]? shrubs,
        Meter xMeters,
        Meter zMeters,
        Fraction minTreeSepSq,
        Fraction minShrubSepSq,
        bool isShrub)
    {
        Fraction treeSepSq = isShrub ? minShrubSepSq : minTreeSepSq;
        for (int i = 0; i < trees.Length; i++)
        {
            Fraction dx = (xMeters - trees[i].XMeters).Meters();
            Fraction dz = (zMeters - trees[i].ZMeters).Meters();
            if (dx * dx + dz * dz < treeSepSq)
                return false;
        }
        if (shrubs is not null)
        {
            for (int i = 0; i < shrubs.Length; i++)
            {
                Fraction dx = (xMeters - shrubs[i].XMeters).Meters();
                Fraction dz = (zMeters - shrubs[i].ZMeters).Meters();
                if (dx * dx + dz * dz < minShrubSepSq)
                    return false;
            }
        }
        return true;
    }

    private static EcoTree BuildRecruitedSapling(
        ulong stableId,
        PlantGuild guild,
        Meter xMeters,
        Meter zMeters,
        byte yawByte,
        Fraction krummholzFactor,
        Fraction sqrtKrummholz,
        Fraction crownScale,
        Fraction leafScale,
        Meter breastHeightMeters,
        Meter minTreeHeightMeters,
        Meter minCrownRadiusMeters)
    {
        ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[(int)guild];
        Meter hMax = Meter.Max(Meter.Create(1.8), sp.HMaxMeters * krummholzFactor);
        Meter dMax = Meter.Max(Meter.Create(0.10), sp.DMaxMeters * sqrtKrummholz);
        Fraction b2 = Fraction.Of(2.0) * ((hMax - breastHeightMeters) / dMax);
        Fraction b3 = (hMax - breastHeightMeters).Meters() / (dMax.Meters() * dMax.Meters());
        Meter dbh = Meter.Min(dMax, Meter.Create(0.018));
        Fraction dVal = dbh.Meters();
        Fraction sqrtD = dVal.Sqrt();
        Fraction d075 = (dVal * sqrtD).Sqrt();
        return new EcoTree
        {
            StableId = stableId,
            XMeters = xMeters,
            ZMeters = zMeters,
            DbhMeters = dbh,
            HeightMeters = Meter.Max(minTreeHeightMeters, breastHeightMeters + Meter.Meters(b2 * dVal - b3 * dVal * dVal)),
            CrownRadiusMeters = Meter.Max(minCrownRadiusMeters, Meter.Meters(sp.CrownC * sqrtD * crownScale)),
            LeafAreaM2 = AreaM2.SquareMeters(sp.LeafAlpha * dVal * d075 * leafScale),
            WoodyBiomassKg = EcoGuildCatalog.ComputeJenkinsMassKg(in sp, dbh),
            AgeYears = WorldYears.Years(1.0),
            YearsSinceDeath = WorldYears.Zero,
            DeadnessFrac = Fraction.Zero,
            Guild = guild,
            LeanByte = 0,
            YawByte = yawByte,
        };
    }

    private static int CollectScheduledCellDayStrikes(
        EcohydrologySubCellState cell,
        ulong worldSeed,
        long dayIndex,
        in EcoSiteCondition site,
        in EcoMetTick dailyMet,
        EcoConvectiveLightningProvider? convectiveLightningProvider,
        List<EcoLightningStrikeStamp> dayStrikes)
    {
        dayStrikes.Clear();
        if (cell.Trees is null || cell.Trees.Length == 0)
            return 0;

        return convectiveLightningProvider is not null
            ? EvaluateConvectiveProviderStrikes(
                worldSeed, cell.SubX, cell.SubZ, dayIndex, 0, LightningBlocksPerDay - 1,
                convectiveLightningProvider, dayStrikes)
            : EvaluateDeterministicCellDayStrikes(
                worldSeed, cell.SubX, cell.SubZ, dayIndex, in site, in dailyMet, dayStrikes);
    }

    private static void ApplyScheduledCellDayStrikes(
        EcohydrologySubCellState cell,
        ulong worldSeed,
        long dayIndex,
        in EcoSiteCondition site,
        in EcoMetTick dailyMet,
        WorldTimeSeconds? maxWorldTime,
        EcoConvectiveLightningProvider? convectiveLightningProvider,
        List<EcoLightningStrikeStamp>? scratchSchedule)
    {
        if (cell.Trees is null || cell.Trees.Length == 0)
            return;

        List<EcoLightningStrikeStamp> dayStrikes = scratchSchedule ?? new List<EcoLightningStrikeStamp>(4);
        int count = CollectScheduledCellDayStrikes(
            cell, worldSeed, dayIndex, in site, in dailyMet, convectiveLightningProvider, dayStrikes);

        if (count == 0)
            return;

        for (int s = 0; s < dayStrikes.Count; s++)
        {
            EcoLightningStrikeStamp st = dayStrikes[s];
            if (maxWorldTime.HasValue && st.WorldTime > maxWorldTime.Value)
                continue;
            if (cell.AppliedLightningStrikeHashes is not null && cell.AppliedLightningStrikeHashes.Contains(st.StrikeHash))
                continue;
            ApplyLightningStrikeToCell(cell, worldSeed, st.WorldTime, st.StrikeHash, st.PeakCurrentKiloAmps);
        }
    }
}
