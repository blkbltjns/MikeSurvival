using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// Coupled system-invariant verification suite for the Cell-Owned History-Grown Forest Gap
/// and Two-Way Ecohydrology Engine (design/ecohydrology-design.md §5).
/// </summary>
public class EcohydrologyFieldTests
{
    private const ulong WorldSeed = 0x4D696B6553757276UL;

    [Fact]
    public void HistoricalFallsUseWeatherVectorsAndReplayIndependentlyOfCellVisitOrder()
    {
        static AngleRad[] FallDirections(bool reverse)
        {
            var field = new EcohydrologyField(WorldSeed, (_, _) => EcoClimatePhysics.NorthSubalpine)
            {
                WindClimate = new EcoWindClimate(unchecked((int)WorldSeed))
            };
            return Enumerable.Range(0, 6).Select(i => field.GetOrSpinUpCell(reverse ? 5 - i : i, 0))
                .SelectMany(cell => cell.FallenLogs ?? Array.Empty<EcoFallenLog>())
                .OrderBy(log => log.StableId).Select(log => log.FallYawRad).ToArray();
        }
        var first = FallDirections(false);
        Assert.True(first.Distinct().Count() > 1);
        Assert.Equal(first, FallDirections(true));
    }

    [Fact]
    public void EmergentPeetFrontRangeZonationAndDeadwoodLifecycle()
    {
        var ws = new EcoSpinupWorkspace();

        EcohydrologySubCellState northSub = EcohydrologySpinupEngine.SpinUpCell(
            WorldSeed, 0, 0, (_, _) => EcoClimatePhysics.NorthSubalpine, ws);
        EcohydrologySubCellState southMon = EcohydrologySpinupEngine.SpinUpCell(
            WorldSeed, 2, 0, (_, _) => EcoClimatePhysics.SouthMontane, ws);
        EcohydrologySubCellState alpine = EcohydrologySpinupEngine.SpinUpCell(
            WorldSeed, 4, 0, (_, _) => EcoClimatePhysics.AlpineRidge, ws);
        EcohydrologySubCellState riparian = EcohydrologySpinupEngine.SpinUpCell(
            WorldSeed, 6, 0, (_, _) => EcoClimatePhysics.WetRiparianBank, ws);
        EcohydrologySubCellState channel = EcohydrologySpinupEngine.SpinUpCell(
            WorldSeed, 8, 0, (_, _) => EcoSiteCondition.FromSlopeDegrees(
                Meter.Create(2800.0), Fraction.Of(4.0), Fraction.Zero, Fraction.Of(0.95),
                Meter.Create(1.4), Fraction.Of(0.85), SpeedMps.Mps(Fraction.Of(3.0)), SpeedMps.Mps(Fraction.Of(15.0)),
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
        Assert.True(southMon.GrassLiveBiomass + southMon.GrassCuredBiomass > northSub.GrassLiveBiomass + northSub.GrassCuredBiomass);

        // 3. Exposed alpine ridge (3,550 m, thin soil, high wind): treeless alpine tundra
        Assert.Empty(alpine.Trees!);
        Assert.Empty(alpine.Shrubs!);
        Assert.True(alpine.GrassLiveBiomass + alpine.GrassCuredBiomass > BiomassKgPerM2.Zero);

        // 4. Wet riparian bank (S_sat = 0.88): willow + aspen dominate, hypoxia excludes pine, high Wu root cohesion
        int ripWillow = CountShrubGuild(riparian, PlantGuild.RiparianShrub);
        int ripAspen = CountLiveGuild(riparian, PlantGuild.QuakingAspen);
        int ripPine = CountLiveGuild(riparian, PlantGuild.MontanePine);
        Assert.True(ripWillow >= 10, $"Expected >= 10 riparian willow patches in L3 (54 m) cell, got {ripWillow}");
        Assert.True(ripAspen >= 7, $"Expected >= 7 riparian aspen stems in L3 (54 m) cell, got {ripAspen}");
        Assert.Equal(0, ripPine);
        Assert.True(riparian.RootCohesionKpa >= PressureKpa.Kpa(10.0),
            $"Expected riparian root cohesion >= 10 kPa, got {riparian.RootCohesionKpa}");
        Assert.True(riparian.EffectiveBankAngleRad.Degrees() >= Fraction.Of(44.0),
            $"Expected vegetated bank angle >= 44 deg, got {riparian.EffectiveBankAngleRad.Degrees()}");
        Assert.True(EcohydrologyField.ComputeBankErodibilityFactor(riparian.RootCohesionKpa) < Fraction.Of(0.30));
        Assert.True(EcohydrologyField.ComputeBankCriticalShearBonusKpa(riparian.RootCohesionKpa) >= PressureKpa.Kpa(0.035));

        // 5. Active fluvial channel exclusion: zero woody stems inside carved channel
        Assert.Empty(channel.Trees!);
        Assert.Empty(channel.Shrubs!);
    }

    [Fact]
    public void DiscoveryOrderThreadOrderCrossSeamAndCompactionInvariance()
    {
        Func<Meter, Meter, EcoSiteCondition> siteFn = (_, _) => EcoClimatePhysics.NorthSubalpine;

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

        // Check all 12 E-W and 12 N-S internal seams for zero trunk overlaps < 0.90 m & smooth seam density
        int crossSeamOverlapsEW = 0;
        int crossSeamOverlapsNS = 0;
        int seamBandTreesEW = 0;
        int interiorTreesEW = 0;
        int seamBandTreesNS = 0;
        int interiorTreesNS = 0;
        double minCrossSeamDist = double.PositiveInfinity;
        double minSep = EcohydrologySpinupEngine.MinTreeSpacingMeters.Meters().ToDisplayDouble();

        double cellSpanM = WorldGrid.L3Meters.Meters().ToDisplayDouble(); // 54.0 m
        double innerBandMaxM = cellSpanM - 8.0;                           // 46.0 m
        double innerBandWidthTwoSidesM = 2.0 * (innerBandMaxM - 8.0);     // 76.0 m

        for (int sz = 0; sz < 4; sz++)
        {
            for (int sx = 0; sx < 3; sx++)
            {
                EcohydrologySubCellState left = parCells[sz * 4 + sx];
                EcohydrologySubCellState right = parCells[sz * 4 + sx + 1];
                double seamX = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, sx).Meters().ToDisplayDouble();

                foreach (EcoTree t in left.Trees!)
                {
                    if (t.IsDead) continue;
                    double dx = seamX - t.XMeters.Meters().ToDisplayDouble();
                    if (dx <= 8.0) seamBandTreesEW++;
                    else if (dx <= innerBandMaxM) interiorTreesEW++;
                }
                foreach (EcoTree t in right.Trees!)
                {
                    if (t.IsDead) continue;
                    double dx = t.XMeters.Meters().ToDisplayDouble() - seamX;
                    if (dx <= 8.0) seamBandTreesEW++;
                    else if (dx <= innerBandMaxM) interiorTreesEW++;
                }

                foreach (EcoTree tl in left.Trees!)
                {
                    if (tl.IsDead) continue;
                    double xl = tl.XMeters.Meters().ToDisplayDouble();
                    if (seamX - xl > 2.0) continue;
                    double zl = tl.ZMeters.Meters().ToDisplayDouble();
                    foreach (EcoTree tr in right.Trees!)
                    {
                        if (tr.IsDead) continue;
                        double xr = tr.XMeters.Meters().ToDisplayDouble();
                        if (xr - seamX > 2.0) continue;
                        double zr = tr.ZMeters.Meters().ToDisplayDouble();
                        double d = Math.Sqrt((xl - xr) * (xl - xr) + (zl - zr) * (zl - zr));
                        if (d < minCrossSeamDist) minCrossSeamDist = d;
                        if (d < minSep - 1e-4) crossSeamOverlapsEW++;
                    }
                }
            }
        }

        for (int sz = 0; sz < 3; sz++)
        {
            for (int sx = 0; sx < 4; sx++)
            {
                EcohydrologySubCellState north = parCells[sz * 4 + sx];
                EcohydrologySubCellState south = parCells[(sz + 1) * 4 + sx];
                double seamZ = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, sz).Meters().ToDisplayDouble();

                foreach (EcoTree t in north.Trees!)
                {
                    if (t.IsDead) continue;
                    double dz = seamZ - t.ZMeters.Meters().ToDisplayDouble();
                    if (dz <= 8.0) seamBandTreesNS++;
                    else if (dz <= innerBandMaxM) interiorTreesNS++;
                }
                foreach (EcoTree t in south.Trees!)
                {
                    if (t.IsDead) continue;
                    double dz = t.ZMeters.Meters().ToDisplayDouble() - seamZ;
                    if (dz <= 8.0) seamBandTreesNS++;
                    else if (dz <= innerBandMaxM) interiorTreesNS++;
                }

                foreach (EcoTree tn in north.Trees!)
                {
                    if (tn.IsDead) continue;
                    double zn = tn.ZMeters.Meters().ToDisplayDouble();
                    if (seamZ - zn > 2.0) continue;
                    double xn = tn.XMeters.Meters().ToDisplayDouble();
                    foreach (EcoTree ts in south.Trees!)
                    {
                        if (ts.IsDead) continue;
                        double zs = ts.ZMeters.Meters().ToDisplayDouble();
                        if (zs - seamZ > 2.0) continue;
                        double xs = ts.XMeters.Meters().ToDisplayDouble();
                        double d = Math.Sqrt((xn - xs) * (xn - xs) + (zn - zs) * (zn - zs));
                        if (d < minCrossSeamDist) minCrossSeamDist = d;
                        if (d < minSep - 1e-4) crossSeamOverlapsNS++;
                    }
                }
            }
        }

        double ewSeamDensityHa = seamBandTreesEW / (12.0 * 16.0 * cellSpanM / 10000.0);
        double ewIntDensityHa = interiorTreesEW / (12.0 * innerBandWidthTwoSidesM * cellSpanM / 10000.0);
        double nsSeamDensityHa = seamBandTreesNS / (12.0 * 16.0 * cellSpanM / 10000.0);
        double nsIntDensityHa = interiorTreesNS / (12.0 * innerBandWidthTwoSidesM * cellSpanM / 10000.0);
        double ewRatio = ewSeamDensityHa / Math.Max(1e-6, ewIntDensityHa);
        double nsRatio = nsSeamDensityHa / Math.Max(1e-6, nsIntDensityHa);

        Assert.Equal(0, crossSeamOverlapsEW);
        Assert.Equal(0, crossSeamOverlapsNS);
        Assert.True(minCrossSeamDist >= minSep, $"Min cross-seam trunk distance {minCrossSeamDist:F3} m < {minSep:F2} m");
        Assert.InRange(ewRatio, 0.85, 1.15);
        Assert.InRange(nsRatio, 0.85, 1.15);

        // Distant-cell compaction and bit-exact deterministic re-materialization
        var field = new EcohydrologyField(WorldSeed, siteFn);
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

        // Deciduous aspen cell: SpinUpCell, RestoreToBaseline, and CompactCell -> EnsureMaterialized must all match bit-identically at wyStart
        var aspenField = new EcohydrologyField(WorldSeed, (_, _) => EcoClimatePhysics.MixedAspenBench);
        EcohydrologySubCellState aspenOriginal = aspenField.GetOrSpinUpCell(8, 0).DeepClone();
        EcohydrologySubCellState aspenRestored = aspenOriginal.DeepClone();
        EcohydrologyField.RestoreToBaseline(aspenRestored);
        Assert.True(aspenOriginal.BitExactEquals(aspenRestored),
            "Deciduous aspen SpinUpCell must match RestoreToBaseline bit-identically at Oct-1 wyStart.");
        Assert.True(aspenField.CompactCell(8, 0));
        EcohydrologySubCellState aspenRemat = aspenField.EnsureMaterialized(8, 0);
        Assert.True(aspenOriginal.BitExactEquals(aspenRemat),
            "Compacted deciduous aspen cell must re-materialize bit-identically at Oct-1 wyStart.");

        // Concurrent Parallel.For GetOrSpinUpCell / GetCellFeatures safety on shared EcohydrologyField
        var sharedField = new EcohydrologyField(WorldSeed, siteFn);
        var views = new EcoCellFeaturesView[16];
        Parallel.For(0, 16, idx =>
        {
            int sx = idx % 4;
            int sz = idx / 4;
            views[idx] = sharedField.GetCellFeatures(sx, sz);
        });
        for (int idx = 0; idx < 16; idx++)
            Assert.True(parCells[idx].BitExactEquals(sharedField.GetOrSpinUpCell(idx % 4, idx / 4)));

        // Heterogeneous forest-next-to-cliff seam invariance (dense NorthSubalpine for x < +27 m, bare AlpineRidge cliff for x >= +27 m)
        Meter cell01SeamX = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, 0); // +27.0 m
        double cell01SeamXD = cell01SeamX.Meters().ToDisplayDouble();
        Func<Meter, Meter, EcoSiteCondition> heteroSiteFn = (x, z) =>
            x < cell01SeamX ? EcoClimatePhysics.NorthSubalpine : EcoClimatePhysics.AlpineRidge;
        var wsH1 = new EcoSpinupWorkspace();
        EcohydrologySubCellState forestLeft1 = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 0, 0, heteroSiteFn, wsH1);
        EcohydrologySubCellState cliffRight1 = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 1, 0, heteroSiteFn, wsH1);

        // Also test dense NorthSubalpine adjacent to SouthMontane across x = +27 m (both forested, starkly different LAI!)
        Func<Meter, Meter, EcoSiteCondition> forestTransitionFn = (x, z) =>
            x < cell01SeamX ? EcoClimatePhysics.NorthSubalpine : EcoClimatePhysics.SouthMontane;
        EcohydrologySubCellState transLeft = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 0, 0, forestTransitionFn, wsH1);
        EcohydrologySubCellState transRight = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 1, 0, forestTransitionFn, wsH1);
        Assert.Empty(cliffRight1.Trees!);
        Assert.True(forestLeft1.Trees!.Length >= 20);

        // Zero cross-seam trunk overlap < 0.90 m across the heterogeneous NorthSubalpine | SouthMontane transition seam
        foreach (EcoTree tl in transLeft.Trees!)
        {
            if (tl.IsDead) continue;
            double xl = tl.XMeters.Meters().ToDisplayDouble();
            if (cell01SeamXD - xl > 2.0) continue;
            double zl = tl.ZMeters.Meters().ToDisplayDouble();
            foreach (EcoTree tr in transRight.Trees!)
            {
                if (tr.IsDead) continue;
                double xr = tr.XMeters.Meters().ToDisplayDouble();
                if (xr - cell01SeamXD > 2.0) continue;
                double zr = tr.ZMeters.Meters().ToDisplayDouble();
                double d = Math.Sqrt((xl - xr) * (xl - xr) + (zl - zr) * (zl - zr));
                Assert.True(d >= minSep - 1e-4, $"Heterogeneous forest-seam trunk overlap: d={d:F3} m");
            }
        }
    }

    [Fact]
    public void TwoWayWaterEnergyConservationAndClearCutFeedback()
    {
        EcoSiteCondition site = EcoClimatePhysics.NorthSubalpine;
        var ws = new EcoSpinupWorkspace();
        WorldTimeSeconds wyStart = EcohydrologySpinupEngine.DefaultWaterYearStartWorldTime; // Oct 1 (Day -212)
        WorldTimeSeconds wyEnd = wyStart + WorldSeconds.Seconds(365.0 * 86400.0);          // Sep 30 (Day +153)

        EcohydrologySubCellState denseCell = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 0, 0, (_, _) => site, ws, waterYearStartWorldTime: wyStart);
        EcohydrologySubCellState clearCell = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 0, 0, (_, _) => site, ws, waterYearStartWorldTime: wyStart);

        // Fell 95% of live trees in clearCell on Oct 1
        var fellingStamps = new List<PlayerFellingStamp>();
        int liveSeen = 0;
        foreach (EcoTree t in clearCell.Trees!)
        {
            if (t.IsDead) continue;
            liveSeen++;
            if (liveSeen % 20 != 0)
                fellingStamps.Add(new PlayerFellingStamp(wyStart, t.StableId, AngleRad.Radians(0.4)));
        }

        EcoWaterEnergyAudit denseAudit = EcohydrologyField.ReplayToWorldTime(
            denseCell, WorldSeed, in site, wyStart, wyEnd, Array.Empty<PlayerFellingStamp>(), drySummerSpell: true);
        EcoWaterEnergyAudit clearAudit = EcohydrologyField.ReplayToWorldTime(
            clearCell, WorldSeed, in site, wyStart, wyEnd, fellingStamps, drySummerSpell: true);

        // Strict water mass conservation (< 1e-6) and radiative energy closure (< 1e-12 W/m^2)
        Assert.True(denseAudit.RelativeWaterMassError < Fraction.Of(1e-6),
            $"Dense conifer relative water error {denseAudit.RelativeWaterMassError} >= 1e-6");
        Assert.True(clearAudit.RelativeWaterMassError < Fraction.Of(1e-6),
            $"Clear-cut relative water error {clearAudit.RelativeWaterMassError} >= 1e-6");
        Assert.True(denseAudit.MaxRadiativeBalanceErrWPerM2.WPerM2() < Fraction.Of(1e-12),
            $"Dense radiative imbalance {denseAudit.MaxRadiativeBalanceErrWPerM2.WPerM2()}");
        Assert.True(clearAudit.MaxRadiativeBalanceErrWPerM2.WPerM2() < Fraction.Of(1e-12),
            $"Clear-cut radiative imbalance {clearAudit.MaxRadiativeBalanceErrWPerM2.WPerM2()}");

        // Non-negativity invariants
        Assert.True(denseCell.SoilSaturationFrac >= Fraction.Zero && denseCell.SoilSaturationFrac <= Fraction.One);
        Assert.True(clearCell.SoilSaturationFrac >= Fraction.Zero && clearCell.SoilSaturationFrac <= Fraction.One);
        Assert.True(denseCell.CanopySnowSweMeters >= Meter.Zero);
        Assert.True(clearCell.CanopySnowSweMeters >= Meter.Zero);
        Assert.True(denseCell.TotalLiveLai >= LeafAreaIndex.Zero);
        Assert.True(clearCell.TotalLiveLai >= LeafAreaIndex.Zero);

        // Clear-cut physical feedbacks (Hedstrom & Pomeroy 1998; Musselman et al. 2008; Troendle & King 1985)
        Assert.True(clearAudit.PeakGroundSweMeters > denseAudit.PeakGroundSweMeters * Fraction.Of(1.05),
            $"Clear-cut peak SWE ({clearAudit.PeakGroundSweMeters}) should exceed dense ({denseAudit.PeakGroundSweMeters}) by >5%.");
        Assert.True(clearAudit.PeakSpringMeltRateMetersPerDay > denseAudit.PeakSpringMeltRateMetersPerDay * Fraction.Of(1.15),
            $"Clear-cut melt rate ({clearAudit.PeakSpringMeltRateMetersPerDay}/d) should exceed dense ({denseAudit.PeakSpringMeltRateMetersPerDay}/d) by >15%.");
        Assert.True(clearAudit.MeanSummerSoilSatFrac > denseAudit.MeanSummerSoilSatFrac + Fraction.Of(0.015),
            $"Clear-cut summer soil saturation ({clearAudit.MeanSummerSoilSatFrac}) should stay wetter than dense ({denseAudit.MeanSummerSoilSatFrac}).");

        Meter denseYield = denseAudit.RunoffOutMeters + denseAudit.DrainageOutMeters;
        Meter clearYield = clearAudit.RunoffOutMeters + clearAudit.DrainageOutMeters;
        Assert.True(clearYield > denseYield * Fraction.Of(1.10),
            $"Clear-cut water yield ({clearYield}) should exceed dense ({denseYield}) by >10%.");

        // Post-felling ecological succession: grass surge + pioneer sapling recruitment via WoodyTransmittance
        BiomassKgPerM2 denseGrass = denseCell.GrassLiveBiomass + denseCell.GrassCuredBiomass;
        BiomassKgPerM2 clearGrass = clearCell.GrassLiveBiomass + clearCell.GrassCuredBiomass;
        Assert.True(clearGrass > denseGrass * Fraction.Of(1.5),
            $"Clear-cut grass ({clearGrass}) should exceed dense understory ({denseGrass}) by >1.5x.");
        Assert.True(clearAudit.SaplingsRecruited > denseAudit.SaplingsRecruited,
            $"Clear-cut sapling recruitment ({clearAudit.SaplingsRecruited}) should exceed dense ({denseAudit.SaplingsRecruited}).");

        // All recruited saplings respect the 0.90 m minimum trunk separation invariant
        EcoTree[] finalClearTrees = clearCell.Trees!;
        double minSep = EcohydrologySpinupEngine.MinTreeSpacingMeters.Meters().ToDisplayDouble();
        for (int i = 0; i < finalClearTrees.Length; i++)
        {
            double xi = finalClearTrees[i].XMeters.Meters().ToDisplayDouble();
            double zi = finalClearTrees[i].ZMeters.Meters().ToDisplayDouble();
            for (int j = i + 1; j < finalClearTrees.Length; j++)
            {
                double xj = finalClearTrees[j].XMeters.Meters().ToDisplayDouble();
                double zj = finalClearTrees[j].ZMeters.Meters().ToDisplayDouble();
                double d = Math.Sqrt((xi - xj) * (xi - xj) + (zi - zj) * (zi - zj));
                Assert.True(d >= minSep - 1e-4, $"Recruited sapling violated 0.90 m trunk spacing: d={d:F3} m");
            }
        }
    }

    [Fact]
    public void SeasonalPhenologyDroughtCuringAndRockiesWeatherSampleCoupling()
    {
        var ws = new EcoSpinupWorkspace();
        EcoSiteCondition aspenSite = EcoClimatePhysics.MixedAspenBench;
        EcoSiteCondition drySite = EcoClimatePhysics.SouthMontane;
        EcoSiteCondition ripSite = EcoClimatePhysics.WetRiparianBank;
        WorldTimeSeconds wyStart = EcohydrologySpinupEngine.DefaultWaterYearStartWorldTime;
        WorldSeconds oneDay = WorldSeconds.Seconds(86400.0);

        EcohydrologySubCellState aspenCell = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 8, 0, (_, _) => aspenSite, ws, waterYearStartWorldTime: wyStart);
        EcohydrologySubCellState dryCell = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 2, 0, (_, _) => drySite, ws, waterYearStartWorldTime: wyStart);
        EcohydrologySubCellState ripCell = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 6, 0, (_, _) => ripSite, ws, waterYearStartWorldTime: wyStart);

        EcohydrologyField.RestoreToBaseline(aspenCell);
        EcohydrologyField.RestoreToBaseline(dryCell);
        EcohydrologyField.RestoreToBaseline(ripCell);

        EcoWaterEnergyAudit aAudit = default, dAudit = default, rAudit = default;
        LeafAreaIndex aspenJan = LeafAreaIndex.Zero, aspenJul = LeafAreaIndex.Zero, aspenOct = LeafAreaIndex.Zero;
        LeafAreaIndex willowJan = LeafAreaIndex.Zero, willowJul = LeafAreaIndex.Zero, willowOct = LeafAreaIndex.Zero;
        Fraction dryGrassJunCure = Fraction.Zero, dryGrassAugCure = Fraction.Zero, ripGrassAugCure = Fraction.Zero;

        for (int day = 0; day < 405; day++)
        {
            WorldTimeSeconds t = wyStart + oneDay * Fraction.Of(day);
            long dayIdx = t.ToWorldDays().FloorToLong();
            EcoMetTick mAsp = EcoClimatePhysics.SampleDeterministicTick(WorldSeed, t, oneDay, in aspenSite, drySummerSpell: false);
            EcoMetTick mDry = EcoClimatePhysics.SampleDeterministicTick(WorldSeed, t, oneDay, in drySite, drySummerSpell: true);
            EcoMetTick mRip = EcoClimatePhysics.SampleDeterministicTick(WorldSeed, t, oneDay, in ripSite, drySummerSpell: true);

            EcohydrologyField.StepFastHydrology(aspenCell, in aspenSite, in mAsp, ref aAudit);
            EcohydrologyField.StepDailySlowEcology(aspenCell, WorldSeed, dayIdx, in aspenSite, in mAsp, ref aAudit);

            EcohydrologyField.StepFastHydrology(dryCell, in drySite, in mDry, ref dAudit);
            EcohydrologyField.StepDailySlowEcology(dryCell, WorldSeed, dayIdx, in drySite, in mDry, ref dAudit);

            EcohydrologyField.StepFastHydrology(ripCell, in ripSite, in mRip, ref rAudit, groundwaterBuffered: true);
            EcohydrologyField.StepDailySlowEcology(ripCell, WorldSeed, dayIdx, in ripSite, in mRip, ref rAudit);

            int doy = mAsp.DayOfYear;
            if (day > 60 && doy == 15)
            {
                aspenJan = aspenCell.AspenLai;
                willowJan = ripCell.GuildLai[(int)PlantGuild.RiparianShrub];
            }
            if (day > 150 && doy == 175)
                dryGrassJunCure = dryCell.GrassCuringFrac;
            if (day > 180 && doy == 205)
            {
                aspenJul = aspenCell.AspenLai;
                willowJul = ripCell.GuildLai[(int)PlantGuild.RiparianShrub];
            }
            if (day > 200 && doy == 238)
            {
                dryGrassAugCure = dryCell.GrassCuringFrac;
                ripGrassAugCure = ripCell.GrassCuringFrac;
            }
            if (day > 340 && doy == 285)
            {
                aspenOct = aspenCell.AspenLai;
                willowOct = ripCell.GuildLai[(int)PlantGuild.RiparianShrub];
            }
        }

        // Seasonal deciduous flush & autumn frost abscission
        Assert.True(aspenJul > aspenJan * Fraction.Of(4.0), $"Aspen should flush >4x from Jan ({aspenJan}) to Jul ({aspenJul}).");
        Assert.True(aspenOct < aspenJul * Fraction.Of(0.45), $"Aspen should abscise <45% by Oct DOY285 ({aspenOct} vs {aspenJul}).");
        Assert.True(willowJul > willowJan * Fraction.Of(3.5), $"Willow should flush >3.5x from Jan ({willowJan}) to Jul ({willowJul}).");
        Assert.True(willowOct < willowJul * Fraction.Of(0.45), $"Willow should abscise <45% by Oct DOY285 ({willowOct} vs {willowJul}).");

        // Summer drought grass curing on dry montane slope vs green riparian bank
        Assert.True(dryGrassAugCure > dryGrassJunCure + Fraction.Of(0.15),
            $"Dry montane grass should cure during Aug dry spell (Jun={dryGrassJunCure}, Aug={dryGrassAugCure}).");
        Assert.True(dryGrassAugCure > ripGrassAugCure + Fraction.Of(0.25),
            $"Dry montane grass ({dryGrassAugCure}) should be substantially more cured than wet riparian ({ripGrassAugCure}).");

        // Direct RockiesWeatherModel.SampleAt(..., WorldTimeSeconds) coupling mass-balance & Phase-D seam check
        var weather = new RockiesWeatherModel((int)(WorldSeed & 0x7FFFFFFFUL));
        EcoMetTickSampler rockiesSampler = EcohydrologyField.CreateRockiesWeatherSampler(
            weather, WorldGrid.CoordCenterMeters(WorldGridLevel.L3, 0), WorldGrid.CoordCenterMeters(WorldGridLevel.L3, 0));
        var coupledField = new EcohydrologyField(WorldSeed, (_, _) => aspenSite, metSampler: rockiesSampler);
        EcoWaterEnergyAudit weatherAudit = coupledField.JumpCellToWorldTime(
            0, 0, EcohydrologySpinupEngine.DefaultWaterYearStartWorldTime + WorldSeconds.Seconds(14.0 * 86400.0));
        Assert.True(weatherAudit.RelativeWaterMassError < Fraction.Of(1e-6),
            $"RockiesWeatherModel coupled water mass error {weatherAudit.RelativeWaterMassError} >= 1e-6");

        // Unified SubCellVegetationCouplingProvider & SyncExternalHydrology seam
        SubCellVegetationCouplingProvider provider = coupledField.GetVegetationCoupling;
        SubCellVegetationCoupling wetCoupling = provider(0, 0, WorldTimeSeconds.Epoch, Fraction.Of(0.65));
        SubCellVegetationCoupling dryCoupling = provider(0, 0, WorldTimeSeconds.Epoch, Fraction.Of(0.20));
        Assert.True(wetCoupling.CanopyConductanceMps > dryCoupling.CanopyConductanceMps,
            "Coupled canopy conductance must decline under soil drought.");
        Assert.True(wetCoupling.OverstoryLai > LeafAreaIndex.Zero);

        EcohydrologySubCellState syncedCell = coupledField.GetOrSpinUpCell(0, 0);
        EcohydrologyField.SyncExternalHydrology(
            syncedCell, Fraction.Of(0.42), Meter.Create(0.15), WorldSeconds.Seconds(5.0 * 86400.0));
        Assert.Equal(Fraction.Of(0.42).ToDisplayDouble(), syncedCell.SoilSaturationFrac.ToDisplayDouble(), 6);
        Assert.Equal(Meter.Create(0.15), syncedCell.GroundSweMeters);
        Assert.Equal(WorldSeconds.Seconds(5.0 * 86400.0), syncedCell.DaysSinceRain);
    }

    [Fact]
    public void BackwardDayJumpReversibilityAndPlayerFellingFeatureView()
    {
        EcoSiteCondition site = EcoClimatePhysics.NorthSubalpine;
        var field = new EcohydrologyField(WorldSeed, (_, _) => site);

        EcohydrologySubCellState initial = field.GetOrSpinUpCell(0, 0);
        int initialRev = initial.CellFeatureRevision;
        int baselineStumps = initial.Stumps!.Length;
        LeafAreaIndex initialConiferLai = initial.ConiferLai;

        // Pick 5 mature live trees to fell on Day 5 at 10:00 (positive game time relative to Day 0 = May 1)
        WorldTimeSeconds day5FellingTime = WorldTimeSeconds.FromDays(5.0) + WorldHours.Hours(10.0);
        var chosenTreeIds = new List<ulong>();
        foreach (EcoTree t in initial.Trees!)
        {
            if (!t.IsDead && t.DbhMeters >= Meter.Create(0.20))
            {
                chosenTreeIds.Add(t.StableId);
                if (chosenTreeIds.Count == 5) break;
            }
        }
        Assert.Equal(5, chosenTreeIds.Count);

        // Apply felling stamps via EcohydrologyField and verify immediate GetCellFeatures update
        foreach (ulong treeId in chosenTreeIds)
        {
            bool felled = field.ApplyPlayerFelling(0, 0, new PlayerFellingStamp(day5FellingTime, treeId, AngleRad.Radians(1.15)));
            Assert.True(felled);
        }
        EcoCellFeaturesView postFellView = field.GetCellFeatures(0, 0);
        Assert.Equal(initialRev + 5, postFellView.CellFeatureRevision);
        Assert.True(postFellView.ConiferLai < initialConiferLai);
        Assert.Equal(baselineStumps + 5, postFellView.Stumps.Length);
        var features = new List<WorldFeature>();
        WorldCellStore.AppendDeadwoodFeatures(new CellCoord(0, 0), features, in postFellView);
        var restored = features.Select(feature => WorldFeature.FromDictionary(feature.ToDictionary())).ToArray();
        foreach (ulong treeId in chosenTreeIds)
        {
            var log = Assert.Single(restored, f => f.Kind == FeatureKind.DeadfallLog && f.SourceTreeStableId == treeId);
            var stump = Assert.Single(restored, f => f.Kind == FeatureKind.TreeStump && f.SourceTreeStableId == treeId);
            Assert.NotEqual(treeId, log.EcoStableId);
            Assert.NotEqual(treeId, stump.EcoStableId);
            Assert.NotEqual(log.EcoStableId, stump.EcoStableId);
        }

        // 1. Replay forward to Day 10 and take bit-exact snapshot
        WorldTimeSeconds day10 = WorldTimeSeconds.FromDays(10.0);
        WorldTimeSeconds day30 = WorldTimeSeconds.FromDays(30.0);
        WorldTimeSeconds day2 = WorldTimeSeconds.FromDays(2.0);

        field.JumpCellToWorldTime(0, 0, day10);
        EcohydrologySubCellState snapDay10 = field.GetOrSpinUpCell(0, 0).DeepClone();
        Assert.Equal(baselineStumps + 5, snapDay10.Stumps!.Length);

        // 2. Advance further to Day 30 -> state diverges from Day 10
        field.JumpCellToWorldTime(0, 0, day30);
        EcohydrologySubCellState atDay30 = field.GetOrSpinUpCell(0, 0);
        Assert.False(atDay30.BitExactEquals(snapDay10));

        // 3. Jump backward Day 30 -> Day 10 -> bit-exact match across every organism, stump, LAI, SWE, S_sat, GDD
        field.JumpCellToWorldTime(0, 0, day10);
        EcohydrologySubCellState jumpedBackDay10 = field.GetOrSpinUpCell(0, 0);
        Assert.True(jumpedBackDay10.BitExactEquals(snapDay10),
            "Backward jump from Day 30 to Day 10 must reproduce Day 10 bit-identically.");
        Assert.Equal(baselineStumps + 5, jumpedBackDay10.Stumps!.Length);

        // 4. Jump backward before Day 5 felling (to Day 2) -> zero player-felled stumps, all 5 trees restored intact
        field.JumpCellToWorldTime(0, 0, day2);
        EcohydrologySubCellState beforeFelling = field.GetOrSpinUpCell(0, 0);
        Assert.Equal(baselineStumps, beforeFelling.Stumps!.Length);
        Assert.All(beforeFelling.Stumps!, st => Assert.True(st.IsLightningSplit));
        foreach (ulong treeId in chosenTreeIds)
            Assert.Contains(beforeFelling.Trees!, t => t.StableId == treeId && !t.IsDead);

        // 5. Exact-midnight felling stamp at targetWorldTime == Day 10 00:00 (and at waterYearStart) must NOT be skipped
        var midnightField = new EcohydrologyField(WorldSeed, (_, _) => site);
        int midnightBaseStumps = midnightField.GetOrSpinUpCell(0, 0).Stumps!.Length;
        EcoTree targetTree = midnightField.GetOrSpinUpCell(0, 0).Trees!.First(t => !t.IsDead);
        Assert.True(midnightField.ApplyPlayerFelling(0, 0, new PlayerFellingStamp(day10, targetTree.StableId, AngleRad.Radians(0.5))));
        midnightField.JumpCellToWorldTime(0, 0, day10);
        Assert.Equal(midnightBaseStumps + 1, midnightField.GetOrSpinUpCell(0, 0).Stumps!.Length);

        // Exact wyStart felling stamp replayed to targetWorldTime == wyStart
        WorldTimeSeconds wyStart = midnightField.WaterYearStartWorldTime;
        var wyStartField = new EcohydrologyField(WorldSeed, (_, _) => site);
        int wyBaseStumps = wyStartField.GetOrSpinUpCell(0, 0).Stumps!.Length;
        EcoTree wyTree = wyStartField.GetOrSpinUpCell(0, 0).Trees!.First(t => !t.IsDead);
        Assert.True(wyStartField.ApplyPlayerFelling(0, 0, new PlayerFellingStamp(wyStart, wyTree.StableId, AngleRad.Radians(0.5))));
        wyStartField.JumpCellToWorldTime(0, 0, wyStart);
        Assert.Equal(wyBaseStumps + 1, wyStartField.GetOrSpinUpCell(0, 0).Stumps!.Length);
    }

    [Fact]
    public void LiveLogDecayParityAndSnagWindstormToppling()
    {
        EcoSiteCondition site = EcoClimatePhysics.NorthSubalpine;
        var ws = new EcoSpinupWorkspace();
        EcohydrologySubCellState cell = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 0, 0, (_, _) => site, ws);
        EcohydrologyField.RestoreToBaseline(cell);

        // 1. Verify exact 1:1 Harmon (1986) semigroup parity: 5 years of daily ticks == one 5-yr spin-up step
        Assert.NotEmpty(cell.FallenLogs!);
        EcoFallenLog dailyLog = cell.FallenLogs![0];
        EcoFallenLog spinupLog = dailyLog;
        EcohydrologyField.TryAdvanceLogDecay(ref spinupLog, WorldYears.Years(5.0), out _);

        WorldYears oneDayYr = WorldYears.Years(Fraction.One / Fraction.Of(365.0));
        for (int d = 0; d < 365 * 5; d++)
            Assert.True(EcohydrologyField.TryAdvanceLogDecay(ref dailyLog, oneDayYr, out _));

        Assert.Equal(spinupLog.DecayFrac.ToDisplayDouble(), dailyLog.DecayFrac.ToDisplayDouble(), 8);
        Assert.Equal(spinupLog.DecayByte, dailyLog.DecayByte);
        Assert.Equal((spinupLog.DryFuelKg + spinupLog.DampFuelKg).Kg().ToDisplayDouble(),
            (dailyLog.DryFuelKg + dailyLog.DampFuelKg).Kg().ToDisplayDouble(), 8);
        Assert.True(dailyLog.DecayByte > cell.FallenLogs![0].DecayByte, "Multi-year daily decay must visibly advance DecayByte.");

        // 2. Heavily decayed log prunes cleanly at Class V collapse (DecayFrac >= 0.80) during live StepDailySlowEcology
        EcohydrologySubCellState rotCell = cell.DeepClone();
        EcoFallenLog nearPrune = rotCell.FallenLogs![0];
        ulong nearPruneId = nearPrune.StableId;
        nearPrune.DecayFrac = Fraction.Of(0.796);
        nearPrune.RadiusMeters = Meter.Create(0.14); // D = 0.28 m (tau ~ 12.8-33.6 yr by guild)
        rotCell.FallenLogs = new EcoFallenLog[] { nearPrune };
        int revBeforeRot = rotCell.CellFeatureRevision;

        EcoWaterEnergyAudit rotAudit = default;
        WorldSeconds oneDay = WorldSeconds.Seconds(86400.0);
        for (int d = 0; d < 365 * 3 && rotCell.FallenLogs!.Any(lg => lg.StableId == nearPruneId); d++)
        {
            WorldTimeSeconds wt = rotCell.LastUpdatedWorldTime + oneDay * Fraction.Of(d);
            EcoMetTick met = EcoClimatePhysics.SampleDeterministicTick(WorldSeed, wt, oneDay, in site);
            EcohydrologyField.StepDailySlowEcology(rotCell, WorldSeed, wt.ToWorldDays().FloorToLong(), in site, in met, ref rotAudit);
        }
        Assert.DoesNotContain(rotCell.FallenLogs!, lg => lg.StableId == nearPruneId);
        Assert.True(rotCell.CellFeatureRevision > revBeforeRot, "Pruning a rotted log must increment CellFeatureRevision.");

        // 3. Live Gardiner (2000) windstorm topples decayed standing snags into SnagFall logs + impact slash sticks
        EcohydrologySubCellState stormCell = cell.DeepClone();
        // Age existing snags (or ensure a mature decayed snag is present) so a severe mountain gale topples them
        int snagCountBefore = 0;
        for (int i = 0; i < stormCell.Trees!.Length; i++)
        {
            if (stormCell.Trees[i].IsSnag)
            {
                EcoTree sn = stormCell.Trees[i];
                sn.YearsSinceDeath = WorldYears.Years(12.0);
                stormCell.Trees[i] = sn;
                snagCountBefore++;
            }
        }
        Assert.True(snagCountBefore >= 1, "Mature N-subalpine spin-up must contain at least one standing snag.");

        int logsBeforeStorm = stormCell.FallenLogs!.Length;
        int sticksBeforeStorm = stormCell.Sticks!.Length;
        int revBeforeStorm = stormCell.CellFeatureRevision;
        var galeMet = new EcoMetTick(
            dayOfYear: 210,
            airTempC: TempC.C(12.0),
            dailyMinTempC: TempC.C(6.0),
            solarOpenWPerM2: IrradianceWPerM2.WPerM2(200.0),
            relativeHumidityFrac: Fraction.Of(0.55),
            vpdKpa: PressureKpa.Kpa(0.6),
            barometricPressureKpa: EcoClimatePhysics.BarometricPressure(site.ElevationMeters),
            openWindSpeedMps: SpeedMps.Mps(Fraction.Of(28.0)), // severe gale (~40.6 m/s peak gust)
            rainDepthMeters: Meter.Zero,
            snowSweDepthMeters: Meter.Zero,
            durationSeconds: oneDay);

        EcoWaterEnergyAudit stormAudit = default;
        EcohydrologyField.StepDailySlowEcology(stormCell, WorldSeed, 500L, in site, in galeMet, ref stormAudit);

        int snagCountAfter = stormCell.Trees!.Count(t => t.IsSnag);
        Assert.True(snagCountAfter < snagCountBefore, "Severe windstorm must topple decayed standing snags.");
        Assert.True(stormCell.FallenLogs!.Length > logsBeforeStorm, "Toppled snags must spawn SnagFall fallen logs.");
        Assert.Contains(stormCell.FallenLogs!, lg => lg.FallCause == EcoFallenLogSource.SnagFall && lg.LengthMeters >= Meter.Create(6.0));
        Assert.True(stormCell.Sticks!.Length >= sticksBeforeStorm, "Toppled snags must shed impact slash sticks.");
        Assert.True(stormCell.CellFeatureRevision > revBeforeStorm);
    }

    [Fact]
    public void FallenSticksDistributionMoistureSnowBurialAndReversiblePickup()
    {
        var ws = new EcoSpinupWorkspace();
        EcoSiteCondition forestSite = EcoClimatePhysics.NorthSubalpine;
        EcoSiteCondition alpineSite = EcoClimatePhysics.AlpineRidge;

        EcohydrologySubCellState forestCell = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 0, 0, (_, _) => forestSite, ws);
        EcohydrologySubCellState alpineCell = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 4, 0, (_, _) => alpineSite, ws);

        // 1. Forested cell accumulates realistic EcoSticks; treeless alpine ridge produces strictly zero sticks
        Assert.True(forestCell.Sticks!.Length >= 10, $"Expected >= 10 sticks in forested cell, got {forestCell.Sticks!.Length}");
        Assert.True(forestCell.Sticks!.Length <= EcohydrologyField.MaxSticksPerCell);
        Assert.Empty(alpineCell.Sticks!);

        foreach (EcoStick st in forestCell.Sticks!)
        {
            Assert.InRange(st.LengthMeters.Meters().ToDisplayDouble(), 0.39, 1.81);
            Assert.InRange(st.RadiusMeters.Meters().ToDisplayDouble(), 0.014, 0.056);
            Assert.True(st.DryFuelKg + st.DampFuelKg > MassKg.Zero);
        }

        // Snow burial helper contract (> 0.08 m hides sticks; <= 0.08 m exposes them)
        Assert.True(EcohydrologyField.IsStickBuriedBySnow(Meter.Create(0.12)));
        Assert.False(EcohydrologyField.IsStickBuriedBySnow(Meter.Create(0.05)));

        // 2. Nelson (2000) / Fosberg (1970) moisture dynamics: rain wets sticks, sunny windy days dry them
        EcohydrologySubCellState moistCell = forestCell.DeepClone();
        EcohydrologyField.RestoreToBaseline(moistCell);
        WorldSeconds oneDay = WorldSeconds.Seconds(86400.0);
        EcoWaterEnergyAudit mAudit = default;

        var rainyMet = new EcoMetTick(
            dayOfYear: 195,
            airTempC: TempC.C(11.0),
            dailyMinTempC: TempC.C(6.0),
            solarOpenWPerM2: IrradianceWPerM2.WPerM2(90.0),
            relativeHumidityFrac: Fraction.Of(0.92),
            vpdKpa: PressureKpa.Kpa(0.10),
            barometricPressureKpa: EcoClimatePhysics.BarometricPressure(forestSite.ElevationMeters),
            openWindSpeedMps: SpeedMps.Mps(Fraction.Of(2.0)),
            rainDepthMeters: Meter.Create(0.018),
            snowSweDepthMeters: Meter.Zero,
            durationSeconds: oneDay);

        for (int d = 0; d < 3; d++)
            EcohydrologyField.StepDailySlowEcology(moistCell, WorldSeed, 100L + d, in forestSite, in rainyMet, ref mAudit);
        double wetMeanMoisture = moistCell.Sticks!.Average(s => s.WoodMoistureFrac.ToDisplayDouble());
        double wetMeanDryFuel = moistCell.Sticks!.Average(s => s.DryFuelKg.Kg().ToDisplayDouble());

        var sunnyDryMet = new EcoMetTick(
            dayOfYear: 205,
            airTempC: TempC.C(21.0),
            dailyMinTempC: TempC.C(10.0),
            solarOpenWPerM2: IrradianceWPerM2.WPerM2(420.0),
            relativeHumidityFrac: Fraction.Of(0.24),
            vpdKpa: PressureKpa.Kpa(1.90),
            barometricPressureKpa: EcoClimatePhysics.BarometricPressure(forestSite.ElevationMeters),
            openWindSpeedMps: SpeedMps.Mps(Fraction.Of(6.5)),
            rainDepthMeters: Meter.Zero,
            snowSweDepthMeters: Meter.Zero,
            durationSeconds: oneDay);

        moistCell.SubsurfaceWaterMeters = moistCell.RegolithDepthMeters * (EcohydrologySubCellState.ThetaE * Fraction.Of(0.35));
        for (int d = 0; d < 5; d++)
            EcohydrologyField.StepDailySlowEcology(moistCell, WorldSeed, 110L + d, in forestSite, in sunnyDryMet, ref mAudit);
        double dryMeanMoisture = moistCell.Sticks!.Average(s => s.WoodMoistureFrac.ToDisplayDouble());
        double dryMeanDryFuel = moistCell.Sticks!.Average(s => s.DryFuelKg.Kg().ToDisplayDouble());

        Assert.True(wetMeanMoisture > 0.45, $"Rainy weather should wet sticks (> 0.45), got {wetMeanMoisture:F3}");
        Assert.True(dryMeanMoisture < wetMeanMoisture - 0.25,
            $"Sunny windy days should dry sticks substantially (wet={wetMeanMoisture:F3}, dry={dryMeanMoisture:F3}).");
        Assert.True(dryMeanDryFuel > wetMeanDryFuel, "Drying sticks must increase usable DryFuelKg.");

        // 3. ApplyPlayerStickPickup + CellFeatureRevision + bit-exact backward time-jump reversibility
        var field = new EcohydrologyField(WorldSeed, (_, _) => forestSite);
        WorldTimeSeconds day5 = WorldTimeSeconds.FromDays(5.0);
        WorldTimeSeconds day10 = WorldTimeSeconds.FromDays(10.0);
        WorldTimeSeconds day20 = WorldTimeSeconds.FromDays(20.0);
        WorldTimeSeconds day2 = WorldTimeSeconds.FromDays(2.0);

        field.JumpCellToWorldTime(0, 0, day5);
        EcoCellFeaturesView prePickupView = field.GetCellFeatures(0, 0);
        Assert.True(prePickupView.Sticks.Length > 0);
        ulong pickedStickId = prePickupView.Sticks.Span[0].StableId;
        int preRev = prePickupView.CellFeatureRevision;

        Assert.True(field.ApplyPlayerStickPickup(0, 0, new PlayerStickPickupStamp(day5 + WorldHours.Hours(6.0), pickedStickId)));
        EcoCellFeaturesView postPickupView = field.GetCellFeatures(0, 0);
        Assert.Equal(preRev + 1, postPickupView.CellFeatureRevision);
        Assert.DoesNotContain(postPickupView.Sticks.ToArray(), s => s.StableId == pickedStickId);

        field.JumpCellToWorldTime(0, 0, day10);
        EcohydrologySubCellState snapDay10 = field.GetOrSpinUpCell(0, 0).DeepClone();
        Assert.DoesNotContain(snapDay10.Sticks!, s => s.StableId == pickedStickId);

        field.JumpCellToWorldTime(0, 0, day20);
        field.JumpCellToWorldTime(0, 0, day10);
        Assert.True(snapDay10.BitExactEquals(field.GetOrSpinUpCell(0, 0)),
            "Backward jump Day 20 -> Day 10 with stick pickup must be bit-exact.");

        field.JumpCellToWorldTime(0, 0, day2);
        Assert.Contains(field.GetOrSpinUpCell(0, 0).Sticks!, s => s.StableId == pickedStickId);
    }

    [Fact]
    public void ConvectiveLightningElectrogeometricTargetingGreenwoodSeasoningAndThunderAcoustics()
    {
        EcoSiteCondition subalpineSite = EcoClimatePhysics.NorthSubalpine;
        EcoSiteCondition ridgeSite = EcoClimatePhysics.AlpineRidge;
        var ws = new EcoSpinupWorkspace();

        // 1. López & Holle (1986) ridge/elevation exposure increases CG flash density
        Fraction subalpineCg = EcohydrologyField.ComputeAnnualCgFlashesPerKm2(in subalpineSite);
        Fraction ridgeCg = EcohydrologyField.ComputeAnnualCgFlashesPerKm2(in ridgeSite);
        Assert.InRange(subalpineCg.ToDisplayDouble(), 2.0, 6.5);
        Assert.True(ridgeCg > subalpineCg, "Higher exposed ridge must have greater CG lightning flash density.");

        // 2. Eriksson (1987) / IEC 62305 h^2 electrogeometric targeting favors tall emergent trees over short saplings
        EcohydrologySubCellState baseCell = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 0, 0, (_, _) => subalpineSite, ws);
        var syntheticTrees = new EcoTree[20];
        for (int i = 0; i < 10; i++)
        {
            // 10 tall emergent conifers (22 m) inside centered L3 cell (0, 0) [-27, +27)
            syntheticTrees[i] = new EcoTree
            {
                StableId = (ulong)(1000 + i),
                XMeters = Meter.Create(-18.0 + i * 4.0),
                ZMeters = Meter.Create(-8.0),
                DbhMeters = Meter.Create(0.42),
                HeightMeters = Meter.Create(22.0),
                CrownRadiusMeters = Meter.Create(2.4),
                LeafAreaM2 = AreaM2.SquareMeters(180.0),
                WoodyBiomassKg = MassKg.Kg(Fraction.Of(650.0)),
                AgeYears = WorldYears.Years(160.0),
                Guild = PlantGuild.SubalpineConifer,
            };
            // 10 short understory saplings (5 m)
            syntheticTrees[10 + i] = new EcoTree
            {
                StableId = (ulong)(2000 + i),
                XMeters = Meter.Create(-18.0 + i * 4.0),
                ZMeters = Meter.Create(10.0),
                DbhMeters = Meter.Create(0.08),
                HeightMeters = Meter.Create(5.0),
                CrownRadiusMeters = Meter.Create(0.9),
                LeafAreaM2 = AreaM2.SquareMeters(12.0),
                WoodyBiomassKg = MassKg.Kg(Fraction.Of(18.0)),
                AgeYears = WorldYears.Years(18.0),
                Guild = PlantGuild.SubalpineConifer,
            };
        }

        int tallHits = 0;
        int shortHits = 0;
        for (int trial = 0; trial < 200; trial++)
        {
            EcohydrologySubCellState trialCell = baseCell.DeepClone();
            trialCell.Trees = (EcoTree[])syntheticTrees.Clone();
            trialCell.FallenLogs = Array.Empty<EcoFallenLog>();
            trialCell.Stumps = Array.Empty<EcoStump>();
            trialCell.Sticks = Array.Empty<EcoStick>();

            ulong h = EcoDeterministicHash.Hash5(WorldSeed ^ 0xABCDEF01UL, trial, 0, 0, 0);
            EcoLightningStrikeEvent ev = EcohydrologyField.ApplyLightningStrikeToCell(
                trialCell, WorldSeed, WorldTimeSeconds.FromDays(60.0), h, in subalpineSite,
                peakCurrentOverrideKiloAmps: Fraction.Of(45.0));
            if (ev.HitTreeStableId >= 1000 && ev.HitTreeStableId < 1010) tallHits++;
            else if (ev.HitTreeStableId >= 2000 && ev.HitTreeStableId < 2010) shortHits++;
        }
        Assert.True(tallHits > shortHits * 10,
            $"Eriksson h^2 attraction must heavily favor 22 m emergent trees over 5 m saplings (tall={tallHits}, short={shortHits}).");

        // 3. Explosive lightning strike (> 32 kA) produces green-wood charred LightningStrike log + split stump + slash sticks;
        //    green-wood log starts much wetter than SnagFall and seasons downward over 90 dry summer days
        EcohydrologySubCellState strikeCell = baseCell.DeepClone();
        strikeCell.Trees = (EcoTree[])syntheticTrees.Clone();
        strikeCell.FallenLogs = Array.Empty<EcoFallenLog>();
        strikeCell.Stumps = Array.Empty<EcoStump>();
        strikeCell.Sticks = Array.Empty<EcoStick>();
        EcohydrologyField.RecomputeAggregates(strikeCell);

        EcoLightningStrikeEvent explosiveEv = EcohydrologyField.ApplyLightningStrikeToCell(
            strikeCell, WorldSeed, WorldTimeSeconds.FromDays(40.0), 0x123456789ABCDEF0UL, in subalpineSite,
            peakCurrentOverrideKiloAmps: Fraction.Of(55.0));

        Assert.True(explosiveEv.FelledTree);
        Assert.False(explosiveEv.ScarredSnag);
        Assert.Single(strikeCell.FallenLogs!);
        EcoFallenLog lightningLog = strikeCell.FallenLogs![0];
        Assert.Equal(EcoFallenLogSource.LightningStrike, lightningLog.FallCause);
        Assert.True(lightningLog.IsLightningScarred && lightningLog.IsCharred);
        Assert.True(lightningLog.WoodMoistureFrac >= Fraction.Of(0.50),
            $"Fresh lightning-felled live tree must have green-wood moisture >= 0.50, got {lightningLog.WoodMoistureFrac}");
        Assert.True(lightningLog.WoodMoistureFrac > EcohydrologyField.SeasonedSnagMoistureFrac + Fraction.Of(0.25));
        Assert.Single(strikeCell.Stumps!);
        Assert.True(strikeCell.Stumps![0].IsLightningSplit);
        Assert.Equal(explosiveEv.HitTreeStableId, lightningLog.SourceTreeStableId);
        Assert.Equal(explosiveEv.HitTreeStableId, strikeCell.Stumps[0].SourceTreeStableId);
        Assert.NotEqual(lightningLog.StableId, strikeCell.Stumps[0].StableId);
        Assert.True(strikeCell.Sticks!.Length >= 6, "Explosive lightning strike must burst shattered slash sticks.");

        // Season the green lightning log over 90 warm dry sunny days
        Fraction initialGreenMoist = lightningLog.WoodMoistureFrac;
        MassKg initialDryFuel = lightningLog.DryFuelKg;
        WorldSeconds oneDay = WorldSeconds.Seconds(86400.0);
        var drySeasonMet = new EcoMetTick(
            dayOfYear: 200,
            airTempC: TempC.C(22.0),
            dailyMinTempC: TempC.C(11.0),
            solarOpenWPerM2: IrradianceWPerM2.WPerM2(440.0),
            relativeHumidityFrac: Fraction.Of(0.22),
            vpdKpa: PressureKpa.Kpa(2.0),
            barometricPressureKpa: EcoClimatePhysics.BarometricPressure(subalpineSite.ElevationMeters),
            openWindSpeedMps: SpeedMps.Mps(Fraction.Of(5.5)),
            rainDepthMeters: Meter.Zero,
            snowSweDepthMeters: Meter.Zero,
            durationSeconds: oneDay);
        strikeCell.SubsurfaceWaterMeters = strikeCell.RegolithDepthMeters * (EcohydrologySubCellState.ThetaE * Fraction.Of(0.32));
        EcoWaterEnergyAudit seasonAudit = default;
        for (int d = 0; d < 90; d++)
            EcohydrologyField.StepDailySlowEcology(strikeCell, WorldSeed, 200L + d, in subalpineSite, in drySeasonMet, ref seasonAudit);

        EcoFallenLog seasonedLog = strikeCell.FallenLogs!.First(lg => lg.StableId == lightningLog.StableId);
        Assert.True(seasonedLog.WoodMoistureFrac < initialGreenMoist - Fraction.Of(0.20),
            $"90 dry days must season green lightning log (init={initialGreenMoist}, after={seasonedLog.WoodMoistureFrac}).");
        Assert.True(seasonedLog.DryFuelKg > initialDryFuel,
            "Seasoning greenwood must shift damp wood mass into dry burnable fuel.");

        // Fickian quadratic radial diffusion (tau ~ D^2): thicker log seasons strictly slower than thin log
        EcoFallenLog thinLog = lightningLog;
        EcoFallenLog thickLog = lightningLog;
        thinLog.RadiusMeters = Meter.Create(0.10);
        thickLog.RadiusMeters = Meter.Create(0.24);
        for (int d = 0; d < 30; d++)
        {
            EcohydrologyField.UpdateLogMoisture(ref thinLog, in drySeasonMet, Fraction.Of(0.5), Fraction.Of(0.5), Fraction.Of(0.32), Meter.Zero);
            EcohydrologyField.UpdateLogMoisture(ref thickLog, in drySeasonMet, Fraction.Of(0.5), Fraction.Of(0.5), Fraction.Of(0.32), Meter.Zero);
        }
        Assert.True(thickLog.WoodMoistureFrac > thinLog.WoodMoistureFrac + Fraction.Of(0.08),
            $"Quadratic D^2 diffusion must season thick logs slower than thin logs (thin={thinLog.WoodMoistureFrac}, thick={thickLog.WoodMoistureFrac}).");

        // Moderate strike (< 32 kA) creates a lightning-scarred standing snag with spin-up parity geometry
        EcohydrologySubCellState scarCell = baseCell.DeepClone();
        scarCell.Trees = (EcoTree[])syntheticTrees.Clone();
        scarCell.FallenLogs = Array.Empty<EcoFallenLog>();
        scarCell.Sticks = Array.Empty<EcoStick>();
        EcoLightningStrikeEvent scarEv = EcohydrologyField.ApplyLightningStrikeToCell(
            scarCell, WorldSeed, WorldTimeSeconds.FromDays(40.0), 0x9876543210FEDCBAUL, in subalpineSite,
            peakCurrentOverrideKiloAmps: Fraction.Of(18.0));
        Assert.False(scarEv.FelledTree);
        Assert.True(scarEv.ScarredSnag);
        EcoTree origTree = syntheticTrees.First(t => t.StableId == scarEv.HitTreeStableId);
        EcoTree scarredSnag = scarCell.Trees!.First(t => t.StableId == scarEv.HitTreeStableId);
        Assert.True(scarredSnag.IsSnag && scarredSnag.IsLightningScarred);
        Assert.True(scarredSnag.HeightMeters < origTree.HeightMeters && scarredSnag.CrownRadiusMeters < origTree.CrownRadiusMeters);

        // 4. Live thunderstorm polling is cadence-invariant & emits zero strikes in ClearHigh
        var fieldA = new EcohydrologyField(WorldSeed, (_, _) => subalpineSite);
        var fieldB = new EcohydrologyField(WorldSeed, (_, _) => subalpineSite);
        for (int dz = -4; dz <= 4; dz++)
            for (int dx = -4; dx <= 4; dx++)
            {
                fieldA.GetOrSpinUpCell(dx, dz);
                fieldB.GetOrSpinUpCell(dx, dz);
            }

        var clearEvents = new List<EcoLightningStrikeEvent>();
        WorldTimeSeconds t0 = WorldTimeSeconds.FromDays(75.0) + WorldHours.Hours(15.0);
        WorldTimeSeconds tEnd = t0 + WorldSeconds.Seconds(7200.0); // 2-hour storm window across 9x9 cells (0.236 km^2)
        fieldA.PollLiveThunderstormStrikes(0, 0, 4, t0, tEnd, RockiesWeatherRegime.ClearHigh, TempC.C(18.0), PrecipRateMmPerHour.Zero, clearEvents);
        Assert.Empty(clearEvents);

        var eventsBulk = new List<EcoLightningStrikeEvent>();
        fieldA.PollLiveThunderstormStrikes(0, 0, 4, t0, tEnd, RockiesWeatherRegime.SummerMonsoonStorm, TempC.C(16.0), PrecipRateMmPerHour.MmPerHour(12.0), eventsBulk);

        var eventsSliced = new List<EcoLightningStrikeEvent>();
        WorldSeconds step60 = WorldSeconds.Seconds(60.0);
        for (int m = 0; m < 120; m++)
        {
            WorldTimeSeconds s0 = t0 + step60 * Fraction.Of(m);
            fieldB.PollLiveThunderstormStrikes(0, 0, 4, s0, s0 + step60, RockiesWeatherRegime.SummerMonsoonStorm, TempC.C(16.0), PrecipRateMmPerHour.MmPerHour(12.0), eventsSliced);
        }

        Assert.True(eventsBulk.Count > 0, "2-hour SummerMonsoonStorm across 9x9 cells must emit deterministic CG lightning strikes.");
        Assert.Equal(eventsBulk.Count, eventsSliced.Count);
        for (int i = 0; i < eventsBulk.Count; i++)
            Assert.Equal(eventsBulk[i], eventsSliced[i]);

        // 4b. Live lightning strike stamp survives compaction/re-materialization & is backward-jump reversible
        EcoLightningStrikeEvent treeStrike = eventsBulk.First(e => e.HitTreeStableId != 0);
        int hitSx = treeStrike.SubX;
        int hitSz = treeStrike.SubZ;
        fieldA.JumpCellToWorldTime(hitSx, hitSz, tEnd);
        EcohydrologySubCellState postStrikeSnap = fieldA.GetOrSpinUpCell(hitSx, hitSz).DeepClone();
        Assert.True(fieldA.CompactCell(hitSx, hitSz));
        EcohydrologySubCellState rematAfterStrike = fieldA.EnsureMaterialized(hitSx, hitSz);
        Assert.True(rematAfterStrike.BitExactEquals(postStrikeSnap),
            "Live lightning strike must survive distant-cell compaction and re-materialization bit-identically.");

        // Jump backward BEFORE the strike -> lightning tree damage is undone cleanly
        WorldTimeSeconds beforeStrike = treeStrike.WorldTime - WorldHours.Hours(1.0);
        fieldA.JumpCellToWorldTime(hitSx, hitSz, beforeStrike);
        EcohydrologySubCellState preStrikeCell = fieldA.GetOrSpinUpCell(hitSx, hitSz);
        int postLightningMarks = postStrikeSnap.FallenLogs!.Count(lg => lg.FallCause == EcoFallenLogSource.LightningStrike)
            + postStrikeSnap.Trees!.Count(t => t.IsLightningScarred);
        int preLightningMarks = preStrikeCell.FallenLogs!.Count(lg => lg.FallCause == EcoFallenLogSource.LightningStrike)
            + preStrikeCell.Trees!.Count(t => t.IsLightningScarred);
        Assert.True(postLightningMarks > preLightningMarks,
            "Jumping backward before a persisted live lightning strike must undo the lightning tree damage.");
        // Jump forward again past strike -> bit-exact match with postStrikeSnap
        fieldA.JumpCellToWorldTime(hitSx, hitSz, tEnd);
        Assert.True(fieldA.GetOrSpinUpCell(hitSx, hitSz).BitExactEquals(postStrikeSnap),
            "Jumping forward past a persisted live lightning strike must reproduce post-strike state bit-identically.");

        // 4c. Open-ground strikes on treeless alpine ridge must NOT bump GlobalCellFeatureRevision
        var alpineField = new EcohydrologyField(WorldSeed, (_, _) => ridgeSite);
        for (int dz = -4; dz <= 4; dz++)
            for (int dx = -4; dx <= 4; dx++)
                alpineField.GetOrSpinUpCell(dx, dz);
        int alpineRevBefore = alpineField.GlobalCellFeatureRevision;
        var alpineBolts = new List<EcoLightningStrikeEvent>();
        alpineField.PollLiveThunderstormStrikes(0, 0, 4, t0, tEnd, RockiesWeatherRegime.SummerMonsoonStorm, TempC.C(12.0), PrecipRateMmPerHour.MmPerHour(12.0), alpineBolts);
        Assert.True(alpineBolts.Count > 0 && alpineBolts.All(e => e.HitTreeStableId == 0));
        Assert.Equal(alpineRevBefore, alpineField.GlobalCellFeatureRevision);

        // 5. Exact ideal-gas speed of sound & acoustic thunder propagation
        SpeedMps cs0 = EcoLightningStrikeEvent.SpeedOfSoundMps(TempC.C(0.0));
        SpeedMps cs20 = EcoLightningStrikeEvent.SpeedOfSoundMps(TempC.C(20.0));
        Assert.InRange(cs0.Mps().ToDisplayDouble(), 331.0, 331.6);
        Assert.InRange(cs20.Mps().ToDisplayDouble(), 342.9, 343.6);
        WorldSeconds delay1km = EcoLightningStrikeEvent.ComputeThunderDelay(Meter.Create(1000.0), TempC.C(20.0));
        Assert.InRange(delay1km.Seconds().ToDisplayDouble(), 2.90, 2.93);
        Assert.True(EcoLightningStrikeEvent.ComputeThunderAttenuationFrac(Meter.Create(100.0))
            > EcoLightningStrikeEvent.ComputeThunderAttenuationFrac(Meter.Create(1500.0)));
    }

    [Fact]
    public void LivePlayVsFastForwardCatchUp_LightningAndEcology_AreBitIdentical()
    {
        // Strict Observer Independence (#337 + #346):
        // World A: Survivor stands in the 3x3 subalpine forest polling live 10-second lightning slots + daily ticks across July.
        // World B: Survivor is 10 miles away (zero live polling) and returns at end of month via fast-forward catch-up.
        // Both worlds MUST strike the exact same trees at the exact same timestamps and end bit-identical across every organism.
        EcoSiteCondition site = EcoClimatePhysics.NorthSubalpine;
        var worldA = new EcohydrologyField(WorldSeed, (_, _) => site);
        var worldB = new EcohydrologyField(WorldSeed, (_, _) => site);

        const int StartDay = 60; // June 30 (peak Front Range summer monsoon window)
        const int EndDay = 90;   // July 30 (30 stormy summer days)
        WorldTimeSeconds startTime = WorldTimeSeconds.FromDays(StartDay);
        WorldTimeSeconds endTime = WorldTimeSeconds.FromDays(EndDay);
        WorldSeconds oneDay = WorldSeconds.Seconds(86400.0);
        WorldSeconds tenSec = WorldSeconds.Seconds(10.0);

        // Locate the nearest 3x3 subalpine patch experiencing an active July CG storm under real 1:1 Front Range climatology
        int centerSx = 0;
        int centerSz = 0;
        bool foundStrikePatch = false;
        var probeSchedule = new List<EcoLightningStrikeStamp>(4);
        for (int day = StartDay; day < EndDay && !foundStrikePatch; day++)
        {
            WorldTimeSeconds dayStart = WorldTimeSeconds.FromDays(day);
            EcoMetTick dayMet = EcohydrologyField.SampleCanonicalDailyMet(
                EcoClimatePhysics.SampleDeterministicTick, WorldSeed, dayStart, in site);
            for (int rz = -24; rz <= 24 && !foundStrikePatch; rz++)
            {
                for (int rx = -24; rx <= 24 && !foundStrikePatch; rx++)
                {
                    probeSchedule.Clear();
                    if (EcohydrologyField.EvaluateDeterministicCellDayStrikes(WorldSeed, rx, rz, day, in site, in dayMet, probeSchedule) > 0)
                    {
                        centerSx = rx;
                        centerSz = rz;
                        foundStrikePatch = true;
                    }
                }
            }
        }
        Assert.True(foundStrikePatch, "Expected at least one deterministic July storm-core strike across 49x49 subalpine cells.");

        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                worldA.JumpCellToWorldTime(centerSx + dx, centerSz + dz, startTime);
                worldB.GetOrSpinUpCell(centerSx + dx, centerSz + dz);
            }
        }

        // World A: live play — 10-second afternoon storm polling + midnight daily hydrology & slow ecology
        var liveEvents = new List<EcoLightningStrikeEvent>();
        for (int day = StartDay; day < EndDay; day++)
        {
            WorldTimeSeconds dayStart = WorldTimeSeconds.FromDays(day);
            WorldTimeSeconds dayEnd = dayStart + oneDay;

            // Step 10-second live slots across the full afternoon convective storm window (blocks 26..33,
            // 13:00-17:00) so every cell in the 3x3 neighborhood has its cell-hashed storm window polled.
            WorldTimeSeconds stormStart = dayStart + EcohydrologyField.LightningBlockDuration * Fraction.Of(26);
            WorldTimeSeconds stormEnd = dayStart + EcohydrologyField.LightningBlockDuration * Fraction.Of(34);
            for (WorldTimeSeconds t = stormStart; t < stormEnd; t = t + tenSec)
            {
                worldA.PollLiveThunderstormStrikes(centerSx, centerSz, 1, t, t + tenSec, liveEvents);
            }

            EcoWaterEnergyAudit dayAudit = default;
            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    EcohydrologySubCellState cellA = worldA.GetOrSpinUpCell(centerSx + dx, centerSz + dz);
                    EcoSiteCondition cellSite = cellA.CoreSiteCondition;
                    EcoMetTick dayMet = EcohydrologyField.SampleCanonicalDailyMet(
                        EcoClimatePhysics.SampleDeterministicTick, WorldSeed, dayStart, in cellSite);
                    EcohydrologyField.StepFastHydrology(cellA, in cellSite, in dayMet, ref dayAudit);
                    EcohydrologyField.StepDailySlowEcology(cellA, WorldSeed, day, in cellSite, in dayMet, ref dayAudit);
                    cellA.LastUpdatedWorldTime = dayEnd;
                }
            }
        }

        // World B: observer away the entire month -> fast-forward catch-up on return at Day 90
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
                worldB.JumpCellToWorldTime(centerSx + dx, centerSz + dz, endTime);

        // Must have had real convective tree strikes (non-vacuous proof!)
        Assert.True(liveEvents.Count > 0 && liveEvents.Any(e => e.HitTreeStableId != 0),
            $"Expected real convective lightning tree strikes during 30-day July storm window across 3x3 forest, got {liveEvents.Count}.");

        // Every single cell must be 100% bit-identical across live play vs fast-forward catch-up
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                EcohydrologySubCellState cellA = worldA.GetOrSpinUpCell(centerSx + dx, centerSz + dz);
                EcohydrologySubCellState cellB = worldB.GetOrSpinUpCell(centerSx + dx, centerSz + dz);

                Assert.Equal(cellA.Trees!.Length, cellB.Trees!.Length);
                for (int i = 0; i < cellA.Trees.Length; i++)
                    Assert.Equal(cellA.Trees[i], cellB.Trees[i]);

                Assert.Equal(cellA.FallenLogs!.Length, cellB.FallenLogs!.Length);
                for (int i = 0; i < cellA.FallenLogs.Length; i++)
                    Assert.Equal(cellA.FallenLogs[i], cellB.FallenLogs[i]);

                Assert.Equal(cellA.Stumps!.Length, cellB.Stumps!.Length);
                for (int i = 0; i < cellA.Stumps.Length; i++)
                    Assert.Equal(cellA.Stumps[i], cellB.Stumps[i]);

                Assert.Equal(cellA.Sticks!.Length, cellB.Sticks!.Length);
                for (int i = 0; i < cellA.Sticks.Length; i++)
                    Assert.Equal(cellA.Sticks[i], cellB.Sticks[i]);

                Assert.True(cellA.BitExactEquals(cellB),
                    $"Cell ({dx},{dz}) diverged between live 10s play and fast-forward catch-up!");
            }
        }

        // Verify #346 canonical 4-quarter daily EcoMetTick parity between CreateRockiesWeatherSampler and WatershedTickWeatherFrame
        var weather = new RockiesWeatherModel(unchecked((int)WorldSeed));
        Meter wx = Meter.Create(256.0);
        Meter wz = Meter.Create(-192.0);
        EcoMetTickSampler rockiesSampler = EcohydrologyField.CreateRockiesWeatherSampler(weather, wx, wz);
        WorldTimeSeconds probeDayStart = WorldTimeSeconds.FromDays(75);
        EcoMetTick fromSampler = EcohydrologyField.SampleCanonicalDailyMet(rockiesSampler, WorldSeed, probeDayStart, in site);

        WorldSeconds qDt = WorldSeconds.Seconds(21600.0);
        WatershedWeatherForcing f0 = WatershedWeatherForcing.FromRockiesSample(weather.SampleAt(wx, wz, site.ElevationMeters, probeDayStart + qDt * Fraction.Of(0.5)));
        WatershedWeatherForcing f1 = WatershedWeatherForcing.FromRockiesSample(weather.SampleAt(wx, wz, site.ElevationMeters, probeDayStart + qDt * Fraction.Of(1.5)));
        WatershedWeatherForcing f2 = WatershedWeatherForcing.FromRockiesSample(weather.SampleAt(wx, wz, site.ElevationMeters, probeDayStart + qDt * Fraction.Of(2.5)));
        WatershedWeatherForcing f3 = WatershedWeatherForcing.FromRockiesSample(weather.SampleAt(wx, wz, site.ElevationMeters, probeDayStart + qDt * Fraction.Of(3.5)));
        Fraction q = Fraction.Of(0.25);
        var avgForcing = new WatershedWeatherForcing(
            TempC.C(q * (f0.AirTempC.Celsius() + f1.AirTempC.Celsius() + f2.AirTempC.Celsius() + f3.AirTempC.Celsius())),
            q * (f0.RelativeHumidityFrac + f1.RelativeHumidityFrac + f2.RelativeHumidityFrac + f3.RelativeHumidityFrac),
            IrradianceWPerM2.WPerM2(q * (f0.SolarIrradianceWPerM2.WPerM2() + f1.SolarIrradianceWPerM2.WPerM2() + f2.SolarIrradianceWPerM2.WPerM2() + f3.SolarIrradianceWPerM2.WPerM2())),
            SpeedMps.Mps(q * (f0.RainRateMps.Mps() + f1.RainRateMps.Mps() + f2.RainRateMps.Mps() + f3.RainRateMps.Mps())),
            SpeedMps.Mps(q * (f0.SnowSweRateMps.Mps() + f1.SnowSweRateMps.Mps() + f2.SnowSweRateMps.Mps() + f3.SnowSweRateMps.Mps())),
            SpeedMps.Mps(q * (f0.WindSpeedMps.Mps() + f1.WindSpeedMps.Mps() + f2.WindSpeedMps.Mps() + f3.WindSpeedMps.Mps())),
            q * (f0.CloudCoverFrac + f1.CloudCoverFrac + f2.CloudCoverFrac + f3.CloudCoverFrac));
        EcoMetTick fromWatershed = EcohydrologyField.BuildDailyEcoMetTickFromForcing(in site, in avgForcing, fromSampler.DayOfYear);

        Assert.Equal(fromWatershed.AirTempC.Celsius(), fromSampler.AirTempC.Celsius());
        Assert.Equal(fromWatershed.DailyMinTempC.Celsius(), fromSampler.DailyMinTempC.Celsius());
        Assert.Equal(fromWatershed.SolarOpenWPerM2.WPerM2(), fromSampler.SolarOpenWPerM2.WPerM2());
        Assert.Equal(fromWatershed.RelativeHumidityFrac, fromSampler.RelativeHumidityFrac);
        Assert.Equal(fromWatershed.OpenWindSpeedMps.Mps(), fromSampler.OpenWindSpeedMps.Mps());
        Assert.Equal(fromWatershed.RainDepthMeters.Meters(), fromSampler.RainDepthMeters.Meters());
        Assert.Equal(fromWatershed.SnowSweDepthMeters.Meters(), fromSampler.SnowSweDepthMeters.Meters());

        // Verify compaction EnsureMaterialized with registered 2 m soil-saturation & climate-summary providers
        // reproduces a stay-present cell stepped across the same time span bit-identically.
        WorldTimeSeconds compactStart = WorldTimeSeconds.FromDays(60);
        WorldTimeSeconds compactEnd = WorldTimeSeconds.FromDays(75);
        var stayField = new EcohydrologyField(WorldSeed, (_, _) => site, waterYearStartWorldTime: compactStart, metSampler: rockiesSampler);
        var compactField = new EcohydrologyField(WorldSeed, (_, _) => site, waterYearStartWorldTime: compactStart, metSampler: rockiesSampler);
        Func<Meter, Meter, Fraction> satProvider = (_, _) => Fraction.Of(0.52);
        Func<Meter, Meter, UnifiedCell2mClimateSummary> climateProvider = (_, _) => new UnifiedCell2mClimateSummary(
            meanGrowingSeasonSoilSatFrac: Fraction.Of(0.58),
            minSummerSoilSatFrac: Fraction.Of(0.32),
            snowFreeDaysFrac: Fraction.Of(0.45),
            standingWaterFrac: Fraction.Zero);
        stayField.SetLocal2mSoilSaturationProvider(satProvider);
        stayField.SetClimateSummary2mProvider(climateProvider);
        compactField.SetLocal2mSoilSaturationProvider(satProvider);
        compactField.SetClimateSummary2mProvider(climateProvider);

        stayField.JumpCellToWorldTime(0, 0, compactEnd);
        compactField.JumpCellToWorldTime(0, 0, compactEnd);

        Assert.True(compactField.CompactCell(0, 0));
        EcohydrologySubCellState rematAuth = compactField.EnsureMaterialized(0, 0);
        Assert.True(stayField.GetOrSpinUpCell(0, 0).BitExactEquals(rematAuth),
            "Compacted cell re-materialized with 2 m hydrology/climate providers must match stay-present cell bit-identically.");
    }

    [Fact]
    public void EcohydrologyTypesEnforceStrictUnitsZeroBareDoubleFloatAndZeroRandom()
    {
        Type[] ecoTypes =
        {
            typeof(PlantGuild),
            typeof(EcoFallenLogSource),
            typeof(EcoTree),
            typeof(EcoShrubPatch),
            typeof(EcoFallenLog),
            typeof(EcoStick),
            typeof(EcoStump),
            typeof(EcoCompactedCellSummary),
            typeof(PlayerFellingStamp),
            typeof(PlayerStickPickupStamp),
            typeof(EcoLightningStrikeStamp),
            typeof(EcoLightningStrikeEvent),
            typeof(EcoSpinupBaseline),
            typeof(EcoSiteCondition),
            typeof(EcoMetTick),
            typeof(EcoMetTickSampler),
            typeof(EcoAnnualClimateSummary),
            typeof(EcoWaterEnergyAudit),
            typeof(EcoCellFeaturesView),
            typeof(EcoGuildSpec),
            typeof(EcoGuildCatalog),
            typeof(EcoDeterministicHash),
            typeof(EcoClimatePhysics),
            typeof(EcohydrologySubCellState),
            typeof(EcoSpinupWorkspace),
            typeof(EcohydrologySpinupEngine),
            typeof(EcoTickMetFrame),
            typeof(EcohydrologyField),
        };

        const BindingFlags AllDeclared = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        var reflectionFailures = new List<string>();
        foreach (Type type in ecoTypes)
        {
            foreach (FieldInfo f in type.GetFields(AllDeclared))
            {
                if (ContainsFloatOrDouble(f.FieldType))
                    reflectionFailures.Add($"{type.Name}.{f.Name} declares bare {f.FieldType.Name}");
            }
            foreach (PropertyInfo p in type.GetProperties(AllDeclared))
            {
                if (ContainsFloatOrDouble(p.PropertyType))
                    reflectionFailures.Add($"{type.Name}.{p.Name} declares bare {p.PropertyType.Name}");
            }
            foreach (MethodInfo m in type.GetMethods(AllDeclared))
            {
                if (m.IsSpecialName) continue;
                if (ContainsFloatOrDouble(m.ReturnType))
                    reflectionFailures.Add($"{type.Name}.{m.Name} returns bare {m.ReturnType.Name}");
                foreach (ParameterInfo par in m.GetParameters())
                {
                    if (ContainsFloatOrDouble(par.ParameterType))
                        reflectionFailures.Add($"{type.Name}.{m.Name}({par.Name}) takes bare {par.ParameterType.Name}");
                }
            }
            foreach (ConstructorInfo c in type.GetConstructors(AllDeclared))
            {
                foreach (ParameterInfo par in c.GetParameters())
                {
                    if (ContainsFloatOrDouble(par.ParameterType))
                        reflectionFailures.Add($"{type.Name}..ctor({par.Name}) takes bare {par.ParameterType.Name}");
                }
            }
        }
        Assert.True(reflectionFailures.Count == 0,
            "Bare float/double declarations found in Ecohydrology types:\n" + string.Join("\n", reflectionFailures));

        // Source-level verification of all 4 Ecohydrology*.cs files in src/MikeSurvival.Model/
        string repoRoot = FindRepoRoot();
        string[] ecoFiles =
        {
            "EcohydrologyTypes.cs",
            "EcohydrologySubCellState.cs",
            "EcohydrologySpinupEngine.cs",
            "EcohydrologyField.cs",
        };
        var bareKeywordRx = new Regex(@"\b(double|float)\b", RegexOptions.Compiled);
        var randomRx = new Regex(@"\bnew\s+(System\.)?Random\b", RegexOptions.Compiled);
        var sourceFailures = new List<string>();

        foreach (string fileName in ecoFiles)
        {
            string fullPath = Path.Combine(repoRoot, "src", "MikeSurvival.Model", fileName);
            Assert.True(File.Exists(fullPath), $"Missing {fullPath}");
            string[] lines = File.ReadAllLines(fullPath);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                string codeOnly = StripLineComment(line);
                if (codeOnly.Contains("ToDisplayDouble", StringComparison.Ordinal))
                    sourceFailures.Add($"{fileName}:{i + 1} contains ToDisplayDouble.");
                if (bareKeywordRx.IsMatch(codeOnly))
                    sourceFailures.Add($"{fileName}:{i + 1} declares bare double/float: {codeOnly.Trim()}");
                if (randomRx.IsMatch(codeOnly))
                    sourceFailures.Add($"{fileName}:{i + 1} instantiates System.Random.");
            }
        }

        Assert.True(sourceFailures.Count == 0,
            "Strict units/determinism source check failed:\n" + string.Join("\n", sourceFailures));
    }

    [Fact]
    public void TwoTreesAndTwoLogsSameMacrocell_2mSoilMoistureDivergenceAndObserverIndependence()
    {
        // Mike's exact scenario: inside ONE centered L3 (54 m) cell (0, 0) [-27, +27), dry rocky ground (x < 0 m -> sat = 0.14)
        // sits 60 ft (18.3 m) away from a wet bank / melting snowpatch (x >= 0 m -> sat = 0.90).
        Func<Meter, Meter, Fraction> local2mSat = (x, _) =>
            x < Meter.Zero ? Fraction.Of(0.14) : Fraction.Of(0.90);

        EcoSiteCondition uniformBaseSite = EcoSiteCondition.FromSlopeDegrees(
            elevationMeters: Meter.Create(2780.0),
            slopeDegrees: Fraction.Of(6.0),
            aspectNorthCos: Fraction.Of(0.10),
            horizonShadeFrac: Fraction.Of(0.92),
            regolithDepthMeters: Meter.Create(0.95),
            equilSoilSaturationFrac: Fraction.Of(0.52), // shared macrocell average
            meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(2.8)),
            gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(10.0)));

        EcohydrologySubCellState BuildTestCell()
        {
            var c = new EcohydrologySubCellState
            {
                SubX = 0,
                SubZ = 0,
                RegolithDepthMeters = Meter.Create(0.95),
                SubsurfaceWaterMeters = Meter.Create(0.95) * (EcohydrologySubCellState.ThetaE * Fraction.Of(0.52)),
                CoreSiteCondition = uniformBaseSite,
                GrassLiveBiomass = BiomassKgPerM2.KgPerM2(0.08),
                GrassCuredBiomass = BiomassKgPerM2.KgPerM2(0.02),
                LastUpdatedWorldTime = WorldTimeSeconds.FromDays(40.0),
            };
            for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
                c.GuildPhenology[g] = Fraction.One;

            // Two identical QuakingAspen trees 60 ft (18.3 m) apart inside the same centered L3 (54 m) cell
            Meter dryX = Meter.Create(-9.0);
            Meter wetX = Meter.Create(9.3);
            Meter initDbh = Meter.Create(0.24);
            ref readonly EcoGuildSpec aspenSpec = ref EcoGuildCatalog.Specs[(int)PlantGuild.QuakingAspen];
            MassKg initMass = EcoGuildCatalog.ComputeJenkinsMassKg(in aspenSpec, initDbh);

            c.Trees = new[]
            {
                new EcoTree
                {
                    StableId = 1001UL,
                    XMeters = dryX,
                    ZMeters = Meter.Zero,
                    DbhMeters = initDbh,
                    HeightMeters = Meter.Create(14.0),
                    CrownRadiusMeters = Meter.Create(2.4),
                    LeafAreaM2 = AreaM2.SquareMeters(38.0),
                    WoodyBiomassKg = initMass,
                    AgeYears = WorldYears.Years(35.0),
                    Guild = PlantGuild.QuakingAspen,
                    DeadnessByte = 0,
                },
                new EcoTree
                {
                    StableId = 1002UL,
                    XMeters = wetX,
                    ZMeters = Meter.Zero,
                    DbhMeters = initDbh,
                    HeightMeters = Meter.Create(14.0),
                    CrownRadiusMeters = Meter.Create(2.4),
                    LeafAreaM2 = AreaM2.SquareMeters(38.0),
                    WoodyBiomassKg = initMass,
                    AgeYears = WorldYears.Years(35.0),
                    Guild = PlantGuild.QuakingAspen,
                    DeadnessByte = 0,
                },
            };

            // Two identical fallen logs (dry ledge vs wet bank) inside the same centered L3 (54 m) cell
            var dryLog = new EcoFallenLog
            {
                StableId = 2001UL,
                XMeters = dryX,
                ZMeters = Meter.Create(4.0),
                LengthMeters = Meter.Create(9.0),
                RadiusMeters = Meter.Create(0.14),
                FallYawRad = AngleRad.Zero,
                DryFuelKg = MassKg.From(Kilogram.Create(120.0)),
                DampFuelKg = MassKg.From(Kilogram.Create(120.0)),
                DecayFrac = Fraction.Of(0.12),
                WoodMoistureFrac = Fraction.Of(0.35),
                Guild = PlantGuild.MontanePine,
                Source = EcoFallenLogSource.SnagFall,
            };
            EcohydrologyField.RebalanceLogFuelFromMoisture(ref dryLog);

            var wetLog = dryLog;
            wetLog.StableId = 2002UL;
            wetLog.XMeters = wetX;

            c.FallenLogs = new[] { dryLog, wetLog };

            // Two identical fallen sticks (dry ledge vs wet bank) inside the same centered L3 (54 m) cell
            EcoStick dryStick = EcohydrologyField.CreateStickRecord(
                3001UL, PlantGuild.MontanePine, dryX, Meter.Create(6.0), AngleRad.Zero,
                Meter.Create(0.95), Meter.Create(0.025), Fraction.Of(0.10), Fraction.Of(0.35));
            EcoStick wetStick = EcohydrologyField.CreateStickRecord(
                3002UL, PlantGuild.MontanePine, wetX, Meter.Create(6.0), AngleRad.Zero,
                Meter.Create(0.95), Meter.Create(0.025), Fraction.Of(0.10), Fraction.Of(0.35));

            c.Sticks = new[] { dryStick, wetStick };
            c.Shrubs = Array.Empty<EcoShrubPatch>();
            c.Stumps = Array.Empty<EcoStump>();
            EcohydrologyField.RecomputeAggregates(c);
            return c;
        }

        EcohydrologySubCellState cellLive = BuildTestCell();
        EcohydrologySubCellState cellCatchUp = BuildTestCell();

        // Warm dry summer days (zero rain, RH 0.30, 18 C) so dry wood dries and wet-bank wood stays damp
        EcoMetTick warmDryDay = new(
            dayOfYear: 185,
            airTempC: TempC.C(18.0),
            dailyMinTempC: TempC.C(10.0),
            solarOpenWPerM2: IrradianceWPerM2.WPerM2(420.0),
            relativeHumidityFrac: Fraction.Of(0.30),
            vpdKpa: PressureKpa.Kpa(1.45),
            barometricPressureKpa: PressureKpa.Kpa(73.0),
            openWindSpeedMps: SpeedMps.Mps(Fraction.Of(3.2)),
            rainDepthMeters: Meter.Zero,
            snowSweDepthMeters: Meter.Zero,
            durationSeconds: WorldSeconds.Seconds(86400.0));

        EcoWaterEnergyAudit auditLive = default;
        EcoWaterEnergyAudit auditCatchUp = default;

        // World A: live day-by-day stepping with observer reads interleaved
        for (int day = 0; day < 21; day++)
        {
            EcohydrologyField.StepDailySlowEcology(
                cellLive, WorldSeed, 40L + day, in uniformBaseSite, in warmDryDay, ref auditLive,
                skipDailyLightningRoll: true, local2mSoilSaturationProvider: local2mSat);
            _ = cellLive.CreateFeaturesView();
        }

        // World B: unattended 21-day catch-up
        for (int day = 0; day < 21; day++)
        {
            EcohydrologyField.StepDailySlowEcology(
                cellCatchUp, WorldSeed, 40L + day, in uniformBaseSite, in warmDryDay, ref auditCatchUp,
                skipDailyLightningRoll: true, local2mSoilSaturationProvider: local2mSat);
        }

        // 1. Strict bit-exact observer independence
        Assert.True(cellLive.BitExactEquals(cellCatchUp), "Live vs. catch-up 2 m ecohydrology must be bit-identical.");

        // 2. Two trees 60 ft apart inside the SAME L3 (54 m) container develop completely separate drought stress & growth
        EcoTree dryTree = cellLive.Trees![0];
        EcoTree wetTree = cellLive.Trees![1];
        Fraction dryTreeStress = cellLive.TreeDroughtStress![0];
        Fraction wetTreeStress = cellLive.TreeDroughtStress![1];

        Assert.True(dryTreeStress >= Fraction.Of(0.85), $"Dry-ledge tree should have severe drought stress (>= 0.85), got {dryTreeStress.ToDisplayDouble():F3}.");
        Assert.True(wetTreeStress <= Fraction.Of(0.15), $"Wet-bank tree 60 ft away should have low drought stress (<= 0.15), got {wetTreeStress.ToDisplayDouble():F3}.");
        Assert.True(dryTree.DeadnessByte > 0, $"Dry-ledge tree should accumulate live drought dieback, got DeadnessByte={dryTree.DeadnessByte}.");
        Assert.Equal(0, wetTree.DeadnessByte);
        Assert.True(wetTree.DbhMeters > dryTree.DbhMeters,
            $"Wet-bank tree ({wetTree.DbhMeters}) must outgrow drought-stressed dry-ledge tree ({dryTree.DbhMeters}).");

        // 3. Two fallen logs 60 ft apart inside the SAME L3 (54 m) container develop separate firewood moisture & dry fuel
        EcoFallenLog dryLogFinal = cellLive.FallenLogs![0];
        EcoFallenLog wetLogFinal = cellLive.FallenLogs![1];
        Assert.True(wetLogFinal.WoodMoistureFrac - dryLogFinal.WoodMoistureFrac >= Fraction.Of(0.06),
            $"Expected >= 0.06 log moisture contrast inside same macrocell, got dry={dryLogFinal.WoodMoistureFrac.ToDisplayDouble():F3} vs wet={wetLogFinal.WoodMoistureFrac.ToDisplayDouble():F3}.");
        Assert.True(dryLogFinal.DryFuelKg > wetLogFinal.DryFuelKg,
            "Dry-ledge log must yield strictly more dry burnable firewood than wet-bank log.");

        // 4. Two sticks 60 ft apart inside the SAME L3 (54 m) container develop sharply distinct kindling moisture
        EcoStick dryStickFinal = cellLive.Sticks![0];
        EcoStick wetStickFinal = cellLive.Sticks![1];
        Assert.True(dryStickFinal.WoodMoistureFrac < Fraction.Of(0.14),
            $"Dry-ledge stick should season crisp (< 0.14), got {dryStickFinal.WoodMoistureFrac.ToDisplayDouble():F3}.");
        Assert.True(wetStickFinal.WoodMoistureFrac > Fraction.Of(0.32),
            $"Wet-bank stick should stay damp (> 0.32), got {wetStickFinal.WoodMoistureFrac.ToDisplayDouble():F3}.");

        // 5. EcohydrologyField setter + compaction/re-materialization observer independence + 2 m grass query
        var field = new EcohydrologyField(WorldSeed, (_, _) => uniformBaseSite);
        field.SetLocal2mSoilSaturationProvider(local2mSat);

        field.SampleLocalGrassMoistureAndCuringFrac(cellLive, Meter.Create(-9.0), Meter.Zero, out Fraction grassDrySat, out Fraction grassDryStress);
        field.SampleLocalGrassMoistureAndCuringFrac(cellLive, Meter.Create(9.3), Meter.Zero, out Fraction grassWetSat, out Fraction grassWetStress);
        Assert.True(grassDrySat < Fraction.Of(0.20) && grassDryStress > Fraction.Of(0.80));
        Assert.True(grassWetSat > Fraction.Of(0.85) && grassWetStress < Fraction.Of(0.15));

        WorldTimeSeconds tTarget = field.WaterYearStartWorldTime + WorldSeconds.Seconds(250.0 * 86400.0);
        field.JumpCellToWorldTime(0, 0, tTarget);
        EcohydrologySubCellState beforeCompact = field.EnsureMaterialized(0, 0).DeepClone();
        Assert.True(field.CompactCell(0, 0));
        EcohydrologySubCellState afterRemat = field.EnsureMaterialized(0, 0);
        Assert.True(beforeCompact.BitExactEquals(afterRemat),
            "Compacted + re-materialized cell with 2 m local soil moisture provider must be bit-identical.");
    }

    [Fact]
    public void SpinUpWith2mClimateSummary_RecruitsOnBanksInsideFloodedCenterTiles()
    {
        // A 2 m stream crosses each 18 m tile center. Both banks remain exposed.
        static bool Flooded(Meter x) => WorldGrid.WorldToCoord(WorldGridLevel.L0,x) % 9 == 0;
        static EcoSiteCondition Site(Meter x, Meter z) => EcoSiteCondition.FromSlopeDegrees(
            Meter.Create(2780), Fraction.Of(5), Fraction.Of(0.1), Fraction.Of(0.95),
            Meter.Create(1), Fraction.Of(0.8), SpeedMps.Mps(Fraction.Of(2.5)), SpeedMps.Mps(Fraction.Of(10)),
            isFluvialChannel: Flooded(x));
        var workspace = new EcoSpinupWorkspace();
        var banks = EcohydrologySpinupEngine.SpinUpCell(WorldSeed,0,0,Site,workspace,
            climateSummary2mProvider: (x,_) => new UnifiedCell2mClimateSummary(Fraction.Of(0.86),
                Fraction.Of(0.78),Fraction.Of(0.60),Flooded(x) ? Fraction.One : Fraction.Zero));
        Assert.Contains(banks.Shrubs!, s => s.Guild == PlantGuild.RiparianShrub);
        Assert.DoesNotContain(banks.Shrubs!, s => Flooded(s.XMeters));
        Assert.DoesNotContain(banks.Trees!, t => Flooded(t.XMeters));

        var unknown = EcohydrologySpinupEngine.SpinUpCell(WorldSeed,0,0,Site,workspace,
            climateSummary2mProvider: (_,_) => default);
        Assert.NotEmpty(unknown.Trees!);
        var snowbound = EcohydrologySpinupEngine.SpinUpCell(WorldSeed,0,0,Site,workspace,
            climateSummary2mProvider: (_,_) => new UnifiedCell2mClimateSummary(
                Fraction.Zero,Fraction.Zero,Fraction.Zero,Fraction.Zero));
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
            horizonShadeFrac: Fraction.Of(0.95),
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

    private static int CountLiveGuild(EcohydrologySubCellState c, PlantGuild g)
        => c.Trees!.Count(t => !t.IsDead && t.Guild == g);

    private static int CountSnags(EcohydrologySubCellState c)
        => c.Trees!.Count(t => t.IsDead);

    private static int CountShrubGuild(EcohydrologySubCellState c, PlantGuild g)
        => c.Shrubs!.Count(s => !s.IsDead && s.Guild == g);

    private static bool ContainsFloatOrDouble(Type type)
    {
        if (type == typeof(double) || type == typeof(float)) return true;
        if (type.IsByRef) return ContainsFloatOrDouble(type.GetElementType()!);
        if (type.IsArray) return ContainsFloatOrDouble(type.GetElementType()!);
        if (type.IsGenericType)
            return type.GetGenericArguments().Any(ContainsFloatOrDouble);
        return false;
    }

    private static string StripLineComment(string line)
    {
        int idx = line.IndexOf("//", StringComparison.Ordinal);
        return idx >= 0 ? line.Substring(0, idx) : line;
    }

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "MikeSurvival.slnx")))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }
        throw new DirectoryNotFoundException($"Could not locate MikeSurvival.slnx above {AppContext.BaseDirectory}");
    }

    [Fact]
    public void CanopyConductanceDryShrubWinterLaiLiveWindthrowAndOct1Reset()
    {
        const ulong seed = 20260412UL;

        // 1. DryShrub semi-evergreen winter LAI & canopy conductance without double phenology suppression.
        ref readonly EcoGuildSpec dryShrubSpec = ref EcoGuildCatalog.Specs[(int)PlantGuild.DryShrub];
        ref readonly EcoGuildSpec aspenSpec = ref EcoGuildCatalog.Specs[(int)PlantGuild.QuakingAspen];
        Assert.InRange(dryShrubSpec.WinterBranchRatio.ToDisplayDouble(), 0.35, 0.85);
        Assert.True(dryShrubSpec.WinterBranchRatio > aspenSpec.WinterBranchRatio * Fraction.Of(2.5),
            $"Expected semi-evergreen DryShrub WinterBranchRatio ({dryShrubSpec.WinterBranchRatio}) >> deciduous QuakingAspen ({aspenSpec.WinterBranchRatio}).");

        // Warm dry south-facing montane bench that supports DryShrub + QuakingAspen + Conifers.
        var montaneSite = new EcoSiteCondition(
            elevationMeters: Meter.Create(2650.0),
            slopeRad: AngleRad.Degrees(8.0),
            aspectNorthCos: Fraction.Of(-0.65),
            horizonShadeFrac: Fraction.Of(0.95),
            regolithDepthMeters: Meter.Create(1.10),
            equilSoilSaturationFrac: Fraction.Of(0.55),
            meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(4.5)),
            gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(18.0)),
            prevailingWindYawRad: AngleRad.Zero);

        var field = new EcohydrologyField(seed, (_, _) => montaneSite);
        EcohydrologySubCellState cell = field.GetOrSpinUpCell(0, 0);

        // Verify linear phenology scaling in CreateVegetationCoupling (no double phen^2 suppression!).
        EcoWaterEnergyAudit audit = default;
        WorldSeconds oneDay = WorldSeconds.Seconds(86400.0);
        var springGreenupMet = new EcoMetTick(
            dayOfYear: 155,
            airTempC: TempC.C(14.0),
            dailyMinTempC: TempC.C(6.0),
            solarOpenWPerM2: IrradianceWPerM2.WPerM2(320.0),
            relativeHumidityFrac: Fraction.Of(0.55),
            vpdKpa: PressureKpa.Kpa(0.70),
            barometricPressureKpa: EcoClimatePhysics.BarometricPressure(montaneSite.ElevationMeters),
            openWindSpeedMps: SpeedMps.Mps(Fraction.Of(3.0)),
            rainDepthMeters: Meter.Create(0.005),
            snowSweDepthMeters: Meter.Zero,
            durationSeconds: oneDay);
        for (int d = 0; d < 12; d++)
            EcohydrologyField.StepDailySlowEcology(cell, seed, 30L + d, in montaneSite, in springGreenupMet, ref audit, skipDailyLightningRoll: true);

        Fraction testSat = Fraction.Of(0.70);
        SubCellVegetationCoupling coupling = EcohydrologyField.CreateVegetationCoupling(cell, externalSoilSaturationFrac: testSat);
        Fraction satAboveFc = ((testSat - EcohydrologySubCellState.SFc) / (Fraction.One - EcohydrologySubCellState.SFc)).Limit01();
        Meter zWt = cell.RegolithDepthMeters * (Fraction.One - satAboveFc);
        double expectedCond = 0.0;
        for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
        {
            double laiAct = cell.GuildLaiActive[g].Index().ToDisplayDouble();
            if (laiAct <= 1e-6) continue;
            ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
            double fTheta = EcoGuildCatalog.FeddesMoisture(in sp, testSat, cell.RegolithDepthMeters, zWt).ToDisplayDouble();
            expectedCond += sp.GsMaxMps.Mps().ToDisplayDouble() * laiAct * fTheta;
        }
        Assert.True(expectedCond > 0.0, "Expected positive active canopy conductance during spring green-up.");
        Assert.Equal(expectedCond, coupling.CanopyConductanceMps.Mps().ToDisplayDouble(), precision: 9);

        // Verify DryShrub retains semi-evergreen winter LAI in deep winter (DOY 15, phenology = 0).
        var winterField = new EcohydrologyField(seed, (_, _) => montaneSite);
        EcohydrologySubCellState winterCell = winterField.GetOrSpinUpCell(0, 0);
        var winterMet = new EcoMetTick(
            dayOfYear: 15,
            airTempC: TempC.C(-12.0),
            dailyMinTempC: TempC.C(-18.0),
            solarOpenWPerM2: IrradianceWPerM2.WPerM2(120.0),
            relativeHumidityFrac: Fraction.Of(0.65),
            vpdKpa: PressureKpa.Kpa(0.15),
            barometricPressureKpa: EcoClimatePhysics.BarometricPressure(montaneSite.ElevationMeters),
            openWindSpeedMps: SpeedMps.Mps(Fraction.Of(3.0)),
            rainDepthMeters: Meter.Zero,
            snowSweDepthMeters: Meter.Create(0.01),
            durationSeconds: oneDay);
        // Ensure a DryShrub patch is present on the cell and step deep winter senescence.
        winterCell.Shrubs = new[]
        {
            new EcoShrubPatch
            {
                StableId = 9001UL,
                Guild = PlantGuild.DryShrub,
                XMeters = Meter.Create(5.0),
                ZMeters = Meter.Create(5.0),
                HeightMeters = Meter.Create(1.1),
                CrownRadiusMeters = Meter.Create(1.2),
                LeafAreaM2 = AreaM2.SquareMeters(18.0),
                AgeYears = WorldYears.Years(15.0),
            },
        };
        winterCell.GuildPhenology[(int)PlantGuild.DryShrub] = Fraction.Zero;
        EcohydrologyField.StepDailySlowEcology(winterCell, seed, 200L, in montaneSite, in winterMet, ref audit, skipDailyLightningRoll: true);
        double winterDryShrubLai = winterCell.GuildLai[(int)PlantGuild.DryShrub].Index().ToDisplayDouble();
        Assert.True(winterDryShrubLai > 0.0,
            $"Expected semi-evergreen DryShrub to retain non-zero winter LAI at phen=0, got {winterDryShrubLai:F4}.");

        // 2. Live tree Gardiner (2000) windthrow on extreme Chinook gale vs zero windthrow on calm day.
        var forestSite = new EcoSiteCondition(
            elevationMeters: Meter.Create(2950.0),
            slopeRad: AngleRad.Degrees(7.0),
            aspectNorthCos: Fraction.Of(0.50),
            horizonShadeFrac: Fraction.Of(0.95),
            regolithDepthMeters: Meter.Create(0.55), // shallow rocky soil -> lower root anchorage
            equilSoilSaturationFrac: Fraction.Of(0.60),
            meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(5.0)),
            gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(22.0)),
            prevailingWindYawRad: AngleRad.Zero);

        var calmForest = new EcohydrologyField(seed, (_, _) => forestSite);
        var galeForest = new EcohydrologyField(seed, (_, _) => forestSite);
        EcohydrologySubCellState calmCell = calmForest.GetOrSpinUpCell(0, 0);
        EcohydrologySubCellState galeCell = galeForest.GetOrSpinUpCell(0, 0);

        int initialLiveTrees = galeCell.Trees!.Count(t => !t.IsDead);
        int initialWindthrowLogs = galeCell.FallenLogs!.Count(l => l.Source == EcoFallenLogSource.Windthrow);
        Assert.True(initialLiveTrees >= 10, $"Expected forested cell with >= 10 live trees, got {initialLiveTrees}.");

        var calmDay = new EcoMetTick(
            dayOfYear: 40,
            airTempC: TempC.C(-4.0),
            dailyMinTempC: TempC.C(-9.0),
            solarOpenWPerM2: IrradianceWPerM2.WPerM2(160.0),
            relativeHumidityFrac: Fraction.Of(0.50),
            vpdKpa: PressureKpa.Kpa(0.25),
            barometricPressureKpa: EcoClimatePhysics.BarometricPressure(forestSite.ElevationMeters),
            openWindSpeedMps: SpeedMps.Mps(Fraction.Of(3.0)),
            rainDepthMeters: Meter.Zero,
            snowSweDepthMeters: Meter.Zero,
            durationSeconds: oneDay);
        var chinookGale = new EcoMetTick(
            dayOfYear: 40,
            airTempC: TempC.C(4.0),
            dailyMinTempC: TempC.C(-1.0),
            solarOpenWPerM2: IrradianceWPerM2.WPerM2(180.0),
            relativeHumidityFrac: Fraction.Of(0.18),
            vpdKpa: PressureKpa.Kpa(0.75),
            barometricPressureKpa: EcoClimatePhysics.BarometricPressure(forestSite.ElevationMeters),
            openWindSpeedMps: SpeedMps.Mps(Fraction.Of(42.0)), // extreme downslope Chinook windstorm
            rainDepthMeters: Meter.Zero,
            snowSweDepthMeters: Meter.Zero,
            durationSeconds: oneDay);

        EcohydrologyField.StepDailySlowEcology(calmCell, seed, 40L, in forestSite, in calmDay, ref audit, skipDailyLightningRoll: true);
        EcohydrologyField.StepDailySlowEcology(galeCell, seed, 40L, in forestSite, in chinookGale, ref audit, skipDailyLightningRoll: true);

        int calmWindthrowLogs = calmCell.FallenLogs!.Count(l => l.Source == EcoFallenLogSource.Windthrow);
        int galeWindthrowLogs = galeCell.FallenLogs!.Count(l => l.Source == EcoFallenLogSource.Windthrow);
        int galeLiveTreesAfter = galeCell.Trees!.Count(t => !t.IsDead);

        Assert.Equal(initialWindthrowLogs, calmWindthrowLogs);
        Assert.True(galeLiveTreesAfter < initialLiveTrees,
            $"Expected extreme Chinook windstorm to windthrow live trees ({initialLiveTrees} -> {galeLiveTreesAfter}).");
        Assert.True(galeWindthrowLogs > initialWindthrowLogs,
            $"Expected live Gardiner windthrow to materialize EcoFallenLogSource.Windthrow logs ({initialWindthrowLogs} -> {galeWindthrowLogs}).");

        // 3. ResetLoadedCellsToOct1Baseline restores mutated/stepped cells bit-identically to a fresh Oct-1 spin-up.
        var freshBaselineField = new EcohydrologyField(seed, (_, _) => forestSite);
        EcohydrologySubCellState freshOct1Cell = freshBaselineField.GetOrSpinUpCell(0, 0);

        Assert.False(galeCell.BitExactEquals(freshOct1Cell),
            "Mutated post-windstorm cell should differ from Oct-1 baseline prior to reset.");
        galeForest.ResetLoadedCellsToOct1Baseline();
        EcohydrologySubCellState restoredCell = galeForest.GetOrSpinUpCell(0, 0);
        Assert.True(restoredCell.BitExactEquals(freshOct1Cell),
            "ResetLoadedCellsToOct1Baseline must restore loaded cells bit-identically to their Oct-1 spin-up baseline.");
    }
}
