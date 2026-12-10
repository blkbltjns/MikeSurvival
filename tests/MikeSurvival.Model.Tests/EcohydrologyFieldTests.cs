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
        Assert.True(northLiveConifer >= 30, $"Expected >= 30 live subalpine conifers, got {northLiveConifer}");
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
        Assert.True(ripWillow >= 15, $"Expected >= 15 riparian willow patches, got {ripWillow}");
        Assert.True(ripAspen >= 10, $"Expected >= 10 riparian aspen stems, got {ripAspen}");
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

        for (int sz = 0; sz < 4; sz++)
        {
            for (int sx = 0; sx < 3; sx++)
            {
                EcohydrologySubCellState left = parCells[sz * 4 + sx];
                EcohydrologySubCellState right = parCells[sz * 4 + sx + 1];
                double seamX = (sx + 1) * 64.0;

                foreach (EcoTree t in left.Trees!)
                {
                    if (t.IsDead) continue;
                    double dx = seamX - t.XMeters.Meters().ToDisplayDouble();
                    if (dx <= 8.0) seamBandTreesEW++;
                    else if (dx <= 56.0) interiorTreesEW++;
                }
                foreach (EcoTree t in right.Trees!)
                {
                    if (t.IsDead) continue;
                    double dx = t.XMeters.Meters().ToDisplayDouble() - seamX;
                    if (dx <= 8.0) seamBandTreesEW++;
                    else if (dx <= 56.0) interiorTreesEW++;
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
                double seamZ = (sz + 1) * 64.0;

                foreach (EcoTree t in north.Trees!)
                {
                    if (t.IsDead) continue;
                    double dz = seamZ - t.ZMeters.Meters().ToDisplayDouble();
                    if (dz <= 8.0) seamBandTreesNS++;
                    else if (dz <= 56.0) interiorTreesNS++;
                }
                foreach (EcoTree t in south.Trees!)
                {
                    if (t.IsDead) continue;
                    double dz = t.ZMeters.Meters().ToDisplayDouble() - seamZ;
                    if (dz <= 8.0) seamBandTreesNS++;
                    else if (dz <= 56.0) interiorTreesNS++;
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

        double ewSeamDensityHa = seamBandTreesEW / (12.0 * 16.0 * 64.0 / 10000.0);
        double ewIntDensityHa = interiorTreesEW / (12.0 * 96.0 * 64.0 / 10000.0);
        double nsSeamDensityHa = seamBandTreesNS / (12.0 * 16.0 * 64.0 / 10000.0);
        double nsIntDensityHa = interiorTreesNS / (12.0 * 96.0 * 64.0 / 10000.0);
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

        // Direct RockiesWeatherModel.SampleAt(..., WorldTimeSeconds) coupling mass-balance check
        var weather = new RockiesWeatherModel((int)(WorldSeed & 0x7FFFFFFFUL));
        EcohydrologySubCellState coupledCell = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 0, 0, (_, _) => aspenSite, ws, waterYearStartWorldTime: wyStart);
        EcohydrologyField.RestoreToBaseline(coupledCell);
        EcoWaterEnergyAudit weatherAudit = default;
        weatherAudit.InitialStorageMeters = coupledCell.TotalWaterStorageMeters;
        WorldSeconds oneHour = WorldSeconds.Seconds(3600.0);

        for (int h = 0; h < 72; h++)
        {
            WorldTimeSeconds wt = WorldTimeSeconds.FromDays(-10.0) + oneHour * Fraction.Of(h);
            RockiesWeatherSample sample = weather.SampleAt(Meter.Create(32.0), Meter.Create(32.0), aspenSite.ElevationMeters, wt);
            EcoMetTick tick = EcoMetTick.FromWeatherSample(in sample, dayOfYear: 111 + h / 24, dailyMinTempC: sample.AirTempC - Fraction.Of(4.0), aspenSite.ElevationMeters, oneHour);
            EcohydrologyField.StepFastHydrology(coupledCell, in aspenSite, in tick, ref weatherAudit);
        }
        weatherAudit.FinalStorageMeters = coupledCell.TotalWaterStorageMeters;
        Assert.True(weatherAudit.RelativeWaterMassError < Fraction.Of(1e-6),
            $"RockiesWeatherModel coupled water mass error {weatherAudit.RelativeWaterMassError} >= 1e-6");
    }

    [Fact]
    public void BackwardDayJumpReversibilityAndPlayerFellingFeatureView()
    {
        EcoSiteCondition site = EcoClimatePhysics.NorthSubalpine;
        var field = new EcohydrologyField(WorldSeed, (_, _) => site);

        EcohydrologySubCellState initial = field.GetOrSpinUpCell(0, 0);
        int initialRev = initial.CellFeatureRevision;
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
        Assert.Equal(5, postFellView.Stumps.Length);

        // 1. Replay forward to Day 10 and take bit-exact snapshot
        WorldTimeSeconds day10 = WorldTimeSeconds.FromDays(10.0);
        WorldTimeSeconds day30 = WorldTimeSeconds.FromDays(30.0);
        WorldTimeSeconds day2 = WorldTimeSeconds.FromDays(2.0);

        field.JumpCellToWorldTime(0, 0, day10);
        EcohydrologySubCellState snapDay10 = field.GetOrSpinUpCell(0, 0).DeepClone();
        Assert.Equal(5, snapDay10.Stumps!.Length);

        // 2. Advance further to Day 30 -> state diverges from Day 10
        field.JumpCellToWorldTime(0, 0, day30);
        EcohydrologySubCellState atDay30 = field.GetOrSpinUpCell(0, 0);
        Assert.False(atDay30.BitExactEquals(snapDay10));

        // 3. Jump backward Day 30 -> Day 10 -> bit-exact match across every organism, stump, LAI, SWE, S_sat, GDD
        field.JumpCellToWorldTime(0, 0, day10);
        EcohydrologySubCellState jumpedBackDay10 = field.GetOrSpinUpCell(0, 0);
        Assert.True(jumpedBackDay10.BitExactEquals(snapDay10),
            "Backward jump from Day 30 to Day 10 must reproduce Day 10 bit-identically.");
        Assert.Equal(5, jumpedBackDay10.Stumps!.Length);

        // 4. Jump backward before Day 5 felling (to Day 2) -> zero stumps, all 5 trees restored intact
        field.JumpCellToWorldTime(0, 0, day2);
        EcohydrologySubCellState beforeFelling = field.GetOrSpinUpCell(0, 0);
        Assert.Empty(beforeFelling.Stumps!);
        foreach (ulong treeId in chosenTreeIds)
            Assert.Contains(beforeFelling.Trees!, t => t.StableId == treeId && !t.IsDead);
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
            typeof(EcoStump),
            typeof(EcoCompactedCellSummary),
            typeof(PlayerFellingStamp),
            typeof(EcoSpinupBaseline),
            typeof(EcoSiteCondition),
            typeof(EcoMetTick),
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
}
