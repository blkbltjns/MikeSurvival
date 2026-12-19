using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// Coupled system-invariant verification suite for the Cell-Owned History-Grown Forest Gap
/// and Two-Way Ecohydrology Engine (design/ecohydrology-design.md).
/// </summary>
public partial class EcohydrologyFieldTests
{
    private const ulong WorldSeed = 0x4D696B6553757276UL;

    private static EcoMetTick CreateDailyMet(
        int dayOfYear,
        double airTempC,
        double dailyMinTempC,
        double solarOpenWPerM2,
        double relativeHumidityFrac,
        double vpdKpa,
        Meter siteElevationMeters,
        double openWindSpeedMps,
        double rainDepthMeters = 0.0,
        double snowSweDepthMeters = 0.0,
        PressureKpa? barometricPressureKpa = null,
        AngleRad? windYawRadians = null) =>
        new(
            dayOfYear: dayOfYear,
            airTempC: TempC.C(airTempC),
            dailyMinTempC: TempC.C(dailyMinTempC),
            solarOpenWPerM2: IrradianceWPerM2.WPerM2(solarOpenWPerM2),
            relativeHumidityFrac: Fraction.Of(relativeHumidityFrac),
            vpdKpa: PressureKpa.Kpa(vpdKpa),
            barometricPressureKpa: barometricPressureKpa ?? EcoClimatePhysics.BarometricPressure(siteElevationMeters),
            openWindSpeedMps: SpeedMps.Mps(Fraction.Of(openWindSpeedMps)),
            rainDepthMeters: Meter.Create(rainDepthMeters),
            snowSweDepthMeters: Meter.Create(snowSweDepthMeters),
            durationSeconds: WorldSeconds.Seconds(86400.0),
            windYawRadians: windYawRadians);

    private static (int Overlaps, double MinDistanceMeters) CheckCrossSeamSpacing(
        EcohydrologySubCellState firstCell,
        EcohydrologySubCellState secondCell,
        double seamCoordMeters,
        bool isEastWestSeam,
        double minSeparationMeters)
    {
        int overlaps = 0;
        double minDistMeters = double.PositiveInfinity;
        foreach (EcoTree a in firstCell.Trees!)
        {
            double ax = a.XMeters.Meters().ToDisplayDouble();
            double az = a.ZMeters.Meters().ToDisplayDouble();
            double firstOffset = isEastWestSeam ? seamCoordMeters - ax : seamCoordMeters - az;
            if (firstOffset > 2.0) continue;

            foreach (EcoTree b in secondCell.Trees!)
            {
                double bx = b.XMeters.Meters().ToDisplayDouble();
                double bz = b.ZMeters.Meters().ToDisplayDouble();
                double secondOffset = isEastWestSeam ? bx - seamCoordMeters : bz - seamCoordMeters;
                if (secondOffset > 2.0) continue;

                double distMeters = Math.Sqrt((ax - bx) * (ax - bx) + (az - bz) * (az - bz));
                if (distMeters < minDistMeters) minDistMeters = distMeters;
                if (distMeters < minSeparationMeters - 1e-4) overlaps++;
            }
        }
        return (overlaps, minDistMeters);
    }

    private static (int SubX, int SubZ, int StormDay, List<EcoLightningStrikeStamp> Schedule) FindDeterministicStormCellDay(
        in EcoSiteCondition site,
        int startDay,
        int endDay,
        int searchHalfRadius = 24)
    {
        var schedule = new List<EcoLightningStrikeStamp>(4);
        for (int day = startDay; day < endDay; day++)
        {
            WorldTimeSeconds dayStart = WorldTimeSeconds.FromDays(day);
            EcoMetTick dayMet = EcohydrologyField.SampleCanonicalDailyMet(
                EcoClimatePhysics.SampleDeterministicTick, WorldSeed, dayStart, in site);
            for (int rz = -searchHalfRadius; rz <= searchHalfRadius; rz++)
            {
                for (int rx = -searchHalfRadius; rx <= searchHalfRadius; rx++)
                {
                    schedule.Clear();
                    if (EcohydrologyField.EvaluateDeterministicCellDayStrikes(
                            WorldSeed, rx, rz, day, in site, in dayMet, schedule) > 0)
                    {
                        return (rx, rz, day, schedule);
                    }
                }
            }
        }
        throw new InvalidOperationException(
            $"Expected at least one deterministic storm strike in days {startDay}..{endDay - 1} across radius {searchHalfRadius}.");
    }

    private static void AssertCellsBitExact(
        EcohydrologySubCellState expected,
        EcohydrologySubCellState actual,
        string message)
    {
        Assert.Equal(expected.Trees!.Length, actual.Trees!.Length);
        for (int i = 0; i < expected.Trees.Length; i++)
            Assert.Equal(expected.Trees[i], actual.Trees[i]);

        Assert.Equal(expected.FallenLogs!.Length, actual.FallenLogs!.Length);
        for (int i = 0; i < expected.FallenLogs.Length; i++)
            Assert.Equal(expected.FallenLogs[i], actual.FallenLogs[i]);

        Assert.Equal(expected.Stumps!.Length, actual.Stumps!.Length);
        for (int i = 0; i < expected.Stumps.Length; i++)
            Assert.Equal(expected.Stumps[i], actual.Stumps[i]);

        Assert.Equal(expected.Sticks!.Length, actual.Sticks!.Length);
        for (int i = 0; i < expected.Sticks.Length; i++)
            Assert.Equal(expected.Sticks[i], actual.Sticks[i]);

        Assert.True(expected.BitExactEquals(actual), message);
    }

    private static int CountLiveGuild(EcohydrologySubCellState c, PlantGuild g)
        => c.Trees!.Count(t => !t.IsDead && t.Guild == g);

    private static int CountSnags(EcohydrologySubCellState c)
        => c.Trees!.Count(t => t.IsDead);

    private static int CountShrubGuild(EcohydrologySubCellState c, PlantGuild g)
        => c.Shrubs!.Count(s => !s.IsDead && s.Guild == g);

    [Fact]
    public void HistoricalFallsUseWeatherVectorsAndReplayIndependentlyOfCellVisitOrder()
    {
        static AngleRad[] FallDirections(bool reverse)
        {
            using var field = new EcohydrologyField(WorldSeed, (_, _) => EcoReferenceSitePresets.NorthSubalpine)
            {
                WindClimate = new EcoWindClimate(unchecked((int)WorldSeed)),
            };
            return Enumerable.Range(0, 6)
                .Select(i => field.GetOrSpinUpCell(reverse ? 5 - i : i, 0))
                .SelectMany(cell => cell.FallenLogs ?? Array.Empty<EcoFallenLog>())
                .OrderBy(log => log.StableId)
                .Select(log => log.FallYawRadians)
                .ToArray();
        }

        AngleRad[] first = FallDirections(reverse: false);
        Assert.True(first.Distinct().Count() > 1);
        Assert.Equal(first, FallDirections(reverse: true));
    }

    /// <summary>Verifies emergent Colorado Front Range elevation zonation (Peet 1981) and deadwood lifecycle.</summary>
    [Fact]
    public void EmergentFrontRangeElevationZonationAndDeadwoodLifecycle()
    {
        var ws = new EcoSpinupWorkspace();

        EcohydrologySubCellState northSub = EcohydrologySpinupEngine.SpinUpCell(
            WorldSeed, 0, 0, (_, _) => EcoReferenceSitePresets.NorthSubalpine, ws);
        EcohydrologySubCellState southMon = EcohydrologySpinupEngine.SpinUpCell(
            WorldSeed, 2, 0, (_, _) => EcoReferenceSitePresets.SouthMontane, ws);
        EcohydrologySubCellState alpine = EcohydrologySpinupEngine.SpinUpCell(
            WorldSeed, 4, 0, (_, _) => EcoReferenceSitePresets.AlpineRidge, ws);
        EcohydrologySubCellState riparian = EcohydrologySpinupEngine.SpinUpCell(
            WorldSeed, 6, 0, (_, _) => EcoReferenceSitePresets.WetRiparianBank, ws);
        EcohydrologySubCellState channel = EcohydrologySpinupEngine.SpinUpCell(
            WorldSeed, 8, 0, (_, _) => EcoSiteCondition.FromSlopeDegrees(
                elevationMeters: Meter.Create(2800.0),
                slopeDegrees: Fraction.Of(4.0),
                aspectNorthCos: Fraction.Zero,
                horizonSkyOpenFrac: Fraction.Of(0.95),
                regolithDepthMeters: Meter.Create(1.4),
                equilSoilSaturationFrac: Fraction.Of(0.85),
                meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(3.0)),
                gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(15.0)),
                isFluvialChannel: true), ws);

        // 1. North-facing subalpine slope: Engelmann spruce / subalpine fir climax + snags & logs
        int northLiveConifer = CountLiveGuild(northSub, PlantGuild.SubalpineConifer);
        int northSnags = CountSnags(northSub);
        Assert.True(northSub.GuildPeakLai[(int)PlantGuild.SubalpineConifer] > LeafAreaIndex.Of(2.5),
            $"Expected N-subalpine conifer LAI > 2.5, got {northSub.GuildPeakLai[(int)PlantGuild.SubalpineConifer]}");
        Assert.True(northSub.GuildPeakLai[(int)PlantGuild.SubalpineConifer] > northSub.GuildPeakLai[(int)PlantGuild.MontanePine]);
        Assert.True(northLiveConifer >= 20, $"Expected >= 20 live subalpine conifers in L3 (54 m) cell, got {northLiveConifer}");
        Assert.True(northSnags >= 1, $"Expected >= 1 standing dead snag, got {northSnags}");
        Assert.True((northSub.FallenLogs?.Length ?? 0) >= 1, "Expected natural fallen logs from windthrow/snag toppling.");

        // Standing dead snags carry zero leaf area
        foreach (EcoTree t in northSub.Trees!)
        {
            if (t.IsDead)
                Assert.Equal(AreaM2.Zero, t.LeafAreaM2);
        }

        // 2. South-facing montane slope: pine + dry shrub dominance, lower total LAI, richer grass understory
        int southLivePine = CountLiveGuild(southMon, PlantGuild.MontanePine);
        int southDryShrub = CountShrubGuild(southMon, PlantGuild.DryShrub);
        Assert.True(southMon.GuildPeakLai[(int)PlantGuild.MontanePine] > southMon.GuildPeakLai[(int)PlantGuild.SubalpineConifer]);
        Assert.True(southMon.TotalLiveLai < northSub.TotalLiveLai);
        Assert.True(southLivePine >= 10, $"Expected >= 10 live montane pines, got {southLivePine}");
        Assert.True(southDryShrub >= 5, $"Expected >= 5 dry shrubs, got {southDryShrub}");
        Assert.True(southMon.GrassLiveBiomassKgPerM2 + southMon.GrassCuredBiomassKgPerM2
            > northSub.GrassLiveBiomassKgPerM2 + northSub.GrassCuredBiomassKgPerM2);

        // 3. Exposed alpine ridge (3,550 m, thin soil, high wind): treeless alpine tundra
        Assert.Empty(alpine.Trees!);
        Assert.Empty(alpine.Shrubs!);
        Assert.True(alpine.GrassLiveBiomassKgPerM2 + alpine.GrassCuredBiomassKgPerM2 > BiomassKgPerM2.Zero);

        // 4. Wet riparian bank (S_sat = 0.88): willow + aspen dominate, hypoxia excludes pine, high Wu root cohesion
        int ripWillow = CountShrubGuild(riparian, PlantGuild.RiparianShrub);
        int ripAspen = CountLiveGuild(riparian, PlantGuild.QuakingAspen);
        int ripPine = CountLiveGuild(riparian, PlantGuild.MontanePine);
        Assert.True(ripWillow >= 10, $"Expected >= 10 riparian willow patches in L3 (54 m) cell, got {ripWillow}");
        Assert.True(ripAspen >= 7, $"Expected >= 7 riparian aspen stems in L3 (54 m) cell, got {ripAspen}");
        Assert.Equal(0, ripPine);
        Assert.True(riparian.RootCohesionKpa >= PressureKpa.Kpa(10.0),
            $"Expected riparian root cohesion >= 10 kPa, got {riparian.RootCohesionKpa}");
        Assert.True(riparian.EffectiveBankAngleRadians.Degrees() >= Fraction.Of(44.0),
            $"Expected vegetated bank angle >= 44 deg, got {riparian.EffectiveBankAngleRadians.Degrees()}");
        Assert.True(EcohydrologyField.ComputeBankErodibilityFactor(riparian.RootCohesionKpa) < Fraction.Of(0.30));
        Assert.True(EcohydrologyField.ComputeBankCriticalShearBonusKpa(riparian.RootCohesionKpa) >= PressureKpa.Kpa(0.035));

        // 5. Active fluvial channel exclusion: zero woody stems inside carved channel
        Assert.Empty(channel.Trees!);
        Assert.Empty(channel.Shrubs!);
    }

    [Fact]
    public void DiscoveryOrderThreadOrderCrossSeamAndCompactionInvariance()
    {
        Func<Meter, Meter, EcoSiteCondition> siteFn = (_, _) => EcoReferenceSitePresets.NorthSubalpine;

        // Order 1: A(0,0) -> B(1,0)
        var ws1 = new EcoSpinupWorkspace();
        EcohydrologySubCellState a1 = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 0, 0, siteFn, ws1);
        EcohydrologySubCellState b1 = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 1, 0, siteFn, ws1);

        // Order 2: B(1,0) -> A(0,0)
        var ws2 = new EcoSpinupWorkspace();
        EcohydrologySubCellState b2 = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 1, 0, siteFn, ws2);
        EcohydrologySubCellState a2 = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 0, 0, siteFn, ws2);

        // Order 3: Parallel.For across 4x4 grid (16 cells, 24 internal seams)
        var parCells = new EcohydrologySubCellState[16];
        Parallel.For(0, 16, idx =>
        {
            int sx = idx % 4;
            int sz = idx / 4;
            parCells[idx] = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, sx, sz, siteFn);
        });

        Assert.True(a1.BitExactEquals(a2), "A(0,0) must be bit-exact across A->B and B->A discovery orders.");
        Assert.True(b1.BitExactEquals(b2), "B(1,0) must be bit-exact across A->B and B->A discovery orders.");
        Assert.True(a1.BitExactEquals(parCells[0]), "A(0,0) must be bit-exact under Parallel.For.");
        Assert.True(b1.BitExactEquals(parCells[1]), "B(1,0) must be bit-exact under Parallel.For.");

        // Check all 12 E-W and 12 N-S internal seams for zero trunk overlaps < 0.90 m (including snags) & smooth density.
        int crossSeamOverlapsEW = 0;
        int crossSeamOverlapsNS = 0;
        int seamBandTreesEW = 0;
        int interiorTreesEW = 0;
        int seamBandTreesNS = 0;
        int interiorTreesNS = 0;
        double minCrossSeamDistMeters = double.PositiveInfinity;
        double minSepMeters = EcohydrologySpinupEngine.MinTreeSpacingMeters.Meters().ToDisplayDouble();

        double cellSpanMeters = WorldGrid.L3Meters.Meters().ToDisplayDouble(); // 54.0 m
        double innerBandMaxMeters = cellSpanMeters - 8.0;                      // 46.0 m
        double innerBandWidthTwoSidesMeters = 2.0 * (innerBandMaxMeters - 8.0); // 76.0 m

        for (int sz = 0; sz < 4; sz++)
        {
            for (int sx = 0; sx < 3; sx++)
            {
                EcohydrologySubCellState left = parCells[sz * 4 + sx];
                EcohydrologySubCellState right = parCells[sz * 4 + sx + 1];
                double seamXMeters = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, sx).Meters().ToDisplayDouble();

                foreach (EcoTree t in left.Trees!)
                {
                    if (t.IsDead) continue;
                    double dx = seamXMeters - t.XMeters.Meters().ToDisplayDouble();
                    if (dx <= 8.0) seamBandTreesEW++;
                    else if (dx <= innerBandMaxMeters) interiorTreesEW++;
                }
                foreach (EcoTree t in right.Trees!)
                {
                    if (t.IsDead) continue;
                    double dx = t.XMeters.Meters().ToDisplayDouble() - seamXMeters;
                    if (dx <= 8.0) seamBandTreesEW++;
                    else if (dx <= innerBandMaxMeters) interiorTreesEW++;
                }

                (int overlaps, double minDist) = CheckCrossSeamSpacing(left, right, seamXMeters, isEastWestSeam: true, minSepMeters);
                crossSeamOverlapsEW += overlaps;
                minCrossSeamDistMeters = Math.Min(minCrossSeamDistMeters, minDist);
            }
        }

        for (int sz = 0; sz < 3; sz++)
        {
            for (int sx = 0; sx < 4; sx++)
            {
                EcohydrologySubCellState north = parCells[sz * 4 + sx];
                EcohydrologySubCellState south = parCells[(sz + 1) * 4 + sx];
                double seamZMeters = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, sz).Meters().ToDisplayDouble();

                foreach (EcoTree t in north.Trees!)
                {
                    if (t.IsDead) continue;
                    double dz = seamZMeters - t.ZMeters.Meters().ToDisplayDouble();
                    if (dz <= 8.0) seamBandTreesNS++;
                    else if (dz <= innerBandMaxMeters) interiorTreesNS++;
                }
                foreach (EcoTree t in south.Trees!)
                {
                    if (t.IsDead) continue;
                    double dz = t.ZMeters.Meters().ToDisplayDouble() - seamZMeters;
                    if (dz <= 8.0) seamBandTreesNS++;
                    else if (dz <= innerBandMaxMeters) interiorTreesNS++;
                }

                (int overlaps, double minDist) = CheckCrossSeamSpacing(north, south, seamZMeters, isEastWestSeam: false, minSepMeters);
                crossSeamOverlapsNS += overlaps;
                minCrossSeamDistMeters = Math.Min(minCrossSeamDistMeters, minDist);
            }
        }

        double ewSeamDensityHa = seamBandTreesEW / (12.0 * 16.0 * cellSpanMeters / 10000.0);
        double ewIntDensityHa = interiorTreesEW / (12.0 * innerBandWidthTwoSidesMeters * cellSpanMeters / 10000.0);
        double nsSeamDensityHa = seamBandTreesNS / (12.0 * 16.0 * cellSpanMeters / 10000.0);
        double nsIntDensityHa = interiorTreesNS / (12.0 * innerBandWidthTwoSidesMeters * cellSpanMeters / 10000.0);
        double ewRatio = ewSeamDensityHa / Math.Max(1e-6, ewIntDensityHa);
        double nsRatio = nsSeamDensityHa / Math.Max(1e-6, nsIntDensityHa);

        Assert.Equal(0, crossSeamOverlapsEW);
        Assert.Equal(0, crossSeamOverlapsNS);
        Assert.True(minCrossSeamDistMeters >= minSepMeters,
            $"Min cross-seam trunk distance {minCrossSeamDistMeters:F3} m < {minSepMeters:F2} m");
        Assert.InRange(ewRatio, 0.85, 1.15);
        Assert.InRange(nsRatio, 0.85, 1.15);

        // Distant-cell compaction and bit-exact deterministic re-materialization
        using var field = new EcohydrologyField(WorldSeed, siteFn);
        EcohydrologySubCellState original = field.GetOrSpinUpCell(0, 0).DeepClone();
        Assert.True(field.CompactCell(0, 0));
        EcoCellFeaturesView compactView = field.GetCellFeatures(0, 0, materializeIfCompacted: false);
        Assert.False(compactView.IsMaterialized);
        Assert.Equal(0, compactView.Trees.Length);
        Assert.Equal(original.ConiferLai, compactView.ConiferLai);

        EcohydrologySubCellState rematerialized = field.EnsureMaterialized(0, 0);
        Assert.False(rematerialized.IsCompacted);
        Assert.True(original.BitExactEquals(rematerialized),
            "Compacted cell must re-materialize bit-identically from worldSeed.");

        // Deciduous aspen cell: SpinUpCell, RestoreToBaseline, and CompactCell -> EnsureMaterialized match bit-identically at wyStart
        using var aspenField = new EcohydrologyField(WorldSeed, (_, _) => EcoReferenceSitePresets.MixedAspenBench);
        EcohydrologySubCellState aspenOriginal = aspenField.GetOrSpinUpCell(8, 0).DeepClone();
        EcohydrologySubCellState aspenRestored = aspenOriginal.DeepClone();
        EcohydrologyField.RestoreToBaseline(aspenRestored);
        Assert.True(aspenOriginal.BitExactEquals(aspenRestored),
            "Deciduous aspen SpinUpCell must match RestoreToBaseline bit-identically at Oct-1 water-year start.");
        Assert.True(aspenField.CompactCell(8, 0));
        EcohydrologySubCellState aspenRemat = aspenField.EnsureMaterialized(8, 0);
        Assert.True(aspenOriginal.BitExactEquals(aspenRemat),
            "Compacted deciduous aspen cell must re-materialize bit-identically at Oct-1 water-year start.");

        // Concurrent Parallel.For GetOrSpinUpCell / GetCellFeatures safety on shared EcohydrologyField
        using var sharedField = new EcohydrologyField(WorldSeed, siteFn);
        var views = new EcoCellFeaturesView[16];
        Parallel.For(0, 16, idx =>
        {
            int sx = idx % 4;
            int sz = idx / 4;
            views[idx] = sharedField.GetCellFeatures(sx, sz);
        });
        for (int idx = 0; idx < 16; idx++)
        {
            EcohydrologySubCellState cell = sharedField.GetOrSpinUpCell(idx % 4, idx / 4);
            Assert.True(parCells[idx].BitExactEquals(cell));
            Assert.True(views[idx].IsMaterialized);
            Assert.Equal(parCells[idx].Trees!.Length, views[idx].Trees.Length);
            Assert.Equal(parCells[idx].FallenLogs!.Length, views[idx].FallenLogs.Length);
            Assert.Equal(parCells[idx].ConiferLai, views[idx].ConiferLai);
            Assert.Equal(parCells[idx].TotalLiveLai, views[idx].TotalLiveLai);
        }

        // Heterogeneous forest-next-to-cliff & NorthSubalpine|SouthMontane seam invariance across both visit orders
        Meter cell01SeamX = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, 0); // +27.0 m
        double cell01SeamXMeters = cell01SeamX.Meters().ToDisplayDouble();
        Func<Meter, Meter, EcoSiteCondition> heteroSiteFn = (x, _) =>
            x < cell01SeamX ? EcoReferenceSitePresets.NorthSubalpine : EcoReferenceSitePresets.AlpineRidge;
        var wsForward = new EcoSpinupWorkspace();
        var wsReverse = new EcoSpinupWorkspace();
        EcohydrologySubCellState forestLeftForward = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 0, 0, heteroSiteFn, wsForward);
        EcohydrologySubCellState cliffRightForward = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 1, 0, heteroSiteFn, wsForward);
        EcohydrologySubCellState cliffRightReverse = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 1, 0, heteroSiteFn, wsReverse);
        EcohydrologySubCellState forestLeftReverse = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 0, 0, heteroSiteFn, wsReverse);
        Assert.Empty(cliffRightForward.Trees!);
        Assert.True(forestLeftForward.Trees!.Length >= 20);
        Assert.True(forestLeftForward.BitExactEquals(forestLeftReverse), "Forest|cliff left cell must be order-independent.");
        Assert.True(cliffRightForward.BitExactEquals(cliffRightReverse), "Forest|cliff right cell must be order-independent.");

        Func<Meter, Meter, EcoSiteCondition> forestTransitionFn = (x, _) =>
            x < cell01SeamX ? EcoReferenceSitePresets.NorthSubalpine : EcoReferenceSitePresets.SouthMontane;
        EcohydrologySubCellState transLeftForward = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 0, 0, forestTransitionFn, wsForward);
        EcohydrologySubCellState transRightForward = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 1, 0, forestTransitionFn, wsForward);
        EcohydrologySubCellState transRightReverse = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 1, 0, forestTransitionFn, wsReverse);
        EcohydrologySubCellState transLeftReverse = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 0, 0, forestTransitionFn, wsReverse);
        Assert.True(transLeftForward.BitExactEquals(transLeftReverse), "NorthSubalpine|SouthMontane left cell must be order-independent.");
        Assert.True(transRightForward.BitExactEquals(transRightReverse), "NorthSubalpine|SouthMontane right cell must be order-independent.");

        (int transOverlaps, double transMinDist) = CheckCrossSeamSpacing(
            transLeftForward, transRightForward, cell01SeamXMeters, isEastWestSeam: true, minSepMeters);
        Assert.Equal(0, transOverlaps);
        Assert.True(transMinDist >= minSepMeters - 1e-4, $"Heterogeneous forest-seam trunk overlap: d={transMinDist:F3} m");
    }

    [Fact]
    public void SpinUpWith2mClimateSummary_RecruitsOnBanksInsideFloodedCenterTiles()
    {
        // Each 18 m micro-tile spans 9 L0 (2 m) cells, so L0 % 9 == 0 runs a 2 m flooded stream
        // directly through the center of every 18 m micro-tile while leaving both banks dry.
        static bool Flooded(Meter xMeters) => WorldGrid.WorldToCoord(WorldGridLevel.L0, xMeters) % 9 == 0;
        static EcoSiteCondition Site(Meter xMeters, Meter zMeters) => EcoSiteCondition.FromSlopeDegrees(
            elevationMeters: Meter.Create(2780),
            slopeDegrees: Fraction.Of(5),
            aspectNorthCos: Fraction.Of(0.1),
            horizonSkyOpenFrac: Fraction.Of(0.95),
            regolithDepthMeters: Meter.Create(1),
            equilSoilSaturationFrac: Fraction.Of(0.8),
            meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(2.5)),
            gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(10)),
            isFluvialChannel: Flooded(xMeters));

        var workspace = new EcoSpinupWorkspace();
        EcohydrologySubCellState banks = EcohydrologySpinupEngine.SpinUpCell(
            WorldSeed, 0, 0, Site, workspace,
            climateSummary2mProvider: (x, _) => new UnifiedCell2mClimateSummary(
                meanGrowingSeasonSoilSatFrac: Fraction.Of(0.86),
                minSummerSoilSatFrac: Fraction.Of(0.78),
                snowFreeDaysFrac: Fraction.Of(0.60),
                standingWaterFrac: Flooded(x) ? Fraction.One : Fraction.Zero));
        Assert.Contains(banks.Shrubs!, s => s.Guild == PlantGuild.RiparianShrub);
        Assert.DoesNotContain(banks.Shrubs!, s => Flooded(s.XMeters));
        Assert.DoesNotContain(banks.Trees!, t => Flooded(t.XMeters));

        UnifiedCell2mClimateSummary noObservation = default;
        Assert.False(noObservation.HasObservation);
        EcohydrologySubCellState unknown = EcohydrologySpinupEngine.SpinUpCell(
            WorldSeed, 0, 0, Site, workspace,
            climateSummary2mProvider: (_, _) => noObservation);
        Assert.NotEmpty(unknown.Trees!);

        EcohydrologySubCellState snowbound = EcohydrologySpinupEngine.SpinUpCell(
            WorldSeed, 0, 0, Site, workspace,
            climateSummary2mProvider: (_, _) => new UnifiedCell2mClimateSummary(
                meanGrowingSeasonSoilSatFrac: Fraction.Zero,
                minSummerSoilSatFrac: Fraction.Zero,
                snowFreeDaysFrac: Fraction.Zero,
                standingWaterFrac: Fraction.Zero));
        Assert.Empty(snowbound.Trees!);
        Assert.Empty(snowbound.Shrubs!);
    }

    [Fact]
    public void SpinUpWith2mClimateSummary_ExcludesStandingWaterAndSeparatesDryLedgeFromWetBank()
    {
        // Single centered L3 (54 m) cell (0, 0) [-27..+27 m] split into three 2 m climate zones:
        //  - x < -9 m: dry rocky ledge (low summer sat 0.12 -> drought-hardy pine/dry shrub, zero willow)
        //  - -9 m <= x < +9 m: standing-water tarn/channel (StandingWaterFrac = 0.72 -> ZERO terrestrial trees or shrubs!)
        //  - x >= +9 m: wet seepage bank (high growing-season sat 0.86 -> lush riparian willow/aspen/spruce)
        EcoSiteCondition uniformBaseSite = EcoSiteCondition.FromSlopeDegrees(
            elevationMeters: Meter.Create(2780.0),
            slopeDegrees: Fraction.Of(5.0),
            aspectNorthCos: Fraction.Of(0.10),
            horizonSkyOpenFrac: Fraction.Of(0.95),
            regolithDepthMeters: Meter.Create(1.0),
            equilSoilSaturationFrac: Fraction.Of(0.55),
            meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(2.5)),
            gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(10.0)));

        Func<Meter, Meter, UnifiedCell2mClimateSummary> climate2m = (x, _) =>
        {
            if (x >= Meter.Create(-9.0) && x < Meter.Create(9.0))
            {
                return new UnifiedCell2mClimateSummary(
                    meanGrowingSeasonSoilSatFrac: Fraction.Of(0.98),
                    minSummerSoilSatFrac: Fraction.Of(0.95),
                    snowFreeDaysFrac: Fraction.Of(0.60),
                    standingWaterFrac: Fraction.Of(0.72));
            }
            if (x < Meter.Create(-9.0))
            {
                return new UnifiedCell2mClimateSummary(
                    meanGrowingSeasonSoilSatFrac: Fraction.Of(0.24),
                    minSummerSoilSatFrac: Fraction.Of(0.12),
                    snowFreeDaysFrac: Fraction.Of(0.68),
                    standingWaterFrac: Fraction.Zero);
            }
            return new UnifiedCell2mClimateSummary(
                meanGrowingSeasonSoilSatFrac: Fraction.Of(0.86),
                minSummerSoilSatFrac: Fraction.Of(0.78),
                snowFreeDaysFrac: Fraction.Of(0.60),
                standingWaterFrac: Fraction.Zero);
        };

        var ws1 = new EcoSpinupWorkspace();
        var ws2 = new EcoSpinupWorkspace();
        EcohydrologySubCellState spun1 = EcohydrologySpinupEngine.SpinUpCell(
            WorldSeed, 0, 0, (_, _) => uniformBaseSite, ws1, climateSummary2mProvider: climate2m);
        EcohydrologySubCellState spun2 = EcohydrologySpinupEngine.SpinUpCell(
            WorldSeed, 0, 0, (_, _) => uniformBaseSite, ws2, climateSummary2mProvider: climate2m);

        Assert.True(spun1.BitExactEquals(spun2), "2 m climate-summary-driven spin-up must be bit-exact deterministic.");

        int treesInWater = 0;
        int shrubsInWater = 0;
        int dryWillows = 0;
        int wetWillows = 0;
        int wetAspenOrSpruce = 0;
        int dryAspenOrSpruce = 0;

        foreach (EcoTree t in spun1.Trees!)
        {
            if (t.XMeters >= Meter.Create(-9.0) && t.XMeters < Meter.Create(9.0))
                treesInWater++;
            else if (t.XMeters >= Meter.Create(9.0) && (t.Guild == PlantGuild.QuakingAspen || t.Guild == PlantGuild.SubalpineConifer))
                wetAspenOrSpruce++;
            else if (t.XMeters < Meter.Create(-9.0) && (t.Guild == PlantGuild.QuakingAspen || t.Guild == PlantGuild.SubalpineConifer))
                dryAspenOrSpruce++;
        }

        foreach (EcoShrubPatch s in spun1.Shrubs!)
        {
            if (s.XMeters >= Meter.Create(-9.0) && s.XMeters < Meter.Create(9.0))
                shrubsInWater++;
            else if (s.XMeters < Meter.Create(-9.0) && s.Guild == PlantGuild.RiparianShrub)
                dryWillows++;
            else if (s.XMeters >= Meter.Create(9.0) && s.Guild == PlantGuild.RiparianShrub)
                wetWillows++;
        }

        Assert.Equal(0, treesInWater);
        Assert.Equal(0, shrubsInWater);
        Assert.Equal(0, dryWillows);
        Assert.True(wetWillows >= 3, $"Expected lush riparian willows on wet 2 m bank (>= 3), got {wetWillows}.");
        Assert.True(wetAspenOrSpruce > dryAspenOrSpruce,
            $"Expected more moisture-loving aspen/spruce on wet bank ({wetAspenOrSpruce}) than dry rocky ledge ({dryAspenOrSpruce}).");
    }
}
