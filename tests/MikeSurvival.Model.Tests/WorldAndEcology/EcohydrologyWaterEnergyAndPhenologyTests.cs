using System;
using System.Collections.Generic;
using System.Linq;

namespace MikeSurvival.Model.Tests;

public partial class EcohydrologyFieldTests
{
    [Fact]
    public void TwoWayWaterEnergyConservationAndClearCutFeedback()
    {
        EcoSiteCondition site = EcoReferenceSitePresets.NorthSubalpine;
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
        Assert.True(clearAudit.PeakDailySpringMeltMeters > denseAudit.PeakDailySpringMeltMeters * Fraction.Of(1.15),
            $"Clear-cut melt rate ({clearAudit.PeakDailySpringMeltMeters}/d) should exceed dense ({denseAudit.PeakDailySpringMeltMeters}/d) by >15%.");
        Assert.True(clearAudit.MeanSummerSoilSatFrac > denseAudit.MeanSummerSoilSatFrac + Fraction.Of(0.015),
            $"Clear-cut summer soil saturation ({clearAudit.MeanSummerSoilSatFrac}) should stay wetter than dense ({denseAudit.MeanSummerSoilSatFrac}).");

        Meter denseYield = denseAudit.RunoffOutMeters + denseAudit.DrainageOutMeters;
        Meter clearYield = clearAudit.RunoffOutMeters + clearAudit.DrainageOutMeters;
        Assert.True(clearYield > denseYield * Fraction.Of(1.10),
            $"Clear-cut water yield ({clearYield}) should exceed dense ({denseYield}) by >10%.");

        // Post-felling ecological succession: grass surge + pioneer sapling recruitment via WoodyTransmittance
        BiomassKgPerM2 denseGrass = denseCell.GrassLiveBiomassKgPerM2 + denseCell.GrassCuredBiomassKgPerM2;
        BiomassKgPerM2 clearGrass = clearCell.GrassLiveBiomassKgPerM2 + clearCell.GrassCuredBiomassKgPerM2;
        Assert.True(clearGrass > denseGrass * Fraction.Of(1.5),
            $"Clear-cut grass ({clearGrass}) should exceed dense understory ({denseGrass}) by >1.5x.");
        Assert.True(clearAudit.SaplingsRecruited > denseAudit.SaplingsRecruited,
            $"Clear-cut sapling recruitment ({clearAudit.SaplingsRecruited}) should exceed dense ({denseAudit.SaplingsRecruited}).");

        // All recruited saplings respect the 0.90 m minimum trunk separation invariant
        EcoTree[] finalClearTrees = clearCell.Trees!;
        double minSepMeters = EcohydrologySpinupEngine.MinTreeSpacingMeters.Meters().ToDisplayDouble();
        for (int i = 0; i < finalClearTrees.Length; i++)
        {
            double xi = finalClearTrees[i].XMeters.Meters().ToDisplayDouble();
            double zi = finalClearTrees[i].ZMeters.Meters().ToDisplayDouble();
            for (int j = i + 1; j < finalClearTrees.Length; j++)
            {
                double xj = finalClearTrees[j].XMeters.Meters().ToDisplayDouble();
                double zj = finalClearTrees[j].ZMeters.Meters().ToDisplayDouble();
                double d = Math.Sqrt((xi - xj) * (xi - xj) + (zi - zj) * (zi - zj));
                Assert.True(d >= minSepMeters - 1e-4, $"Recruited sapling violated 0.90 m trunk spacing: d={d:F3} m");
            }
        }
    }

    [Fact]
    public void SeasonalPhenologyDroughtCuringAndRockiesWeatherSampleCoupling()
    {
        var ws = new EcoSpinupWorkspace();
        EcoSiteCondition aspenSite = EcoReferenceSitePresets.MixedAspenBench;
        EcoSiteCondition drySite = EcoReferenceSitePresets.SouthMontane;
        EcoSiteCondition ripSite = EcoReferenceSitePresets.WetRiparianBank;
        WorldTimeSeconds wyStart = EcohydrologySpinupEngine.DefaultWaterYearStartWorldTime;
        WorldSeconds oneDay = WorldSeconds.Seconds(86400.0);

        EcohydrologySubCellState aspenCell = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 8, 0, (_, _) => aspenSite, ws, waterYearStartWorldTime: wyStart);
        EcohydrologySubCellState dryCell = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 2, 0, (_, _) => drySite, ws, waterYearStartWorldTime: wyStart);
        EcohydrologySubCellState ripCell = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 6, 0, (_, _) => ripSite, ws, waterYearStartWorldTime: wyStart);

        EcohydrologyField.RestoreToBaseline(aspenCell);
        EcohydrologyField.RestoreToBaseline(dryCell);
        EcohydrologyField.RestoreToBaseline(ripCell);

        EcoWaterEnergyAudit aAudit = default, dAudit = default, rAudit = default;
        LeafAreaIndex? aspenJan = null, aspenJul = null, aspenOct = null;
        LeafAreaIndex? willowJan = null, willowJul = null, willowOct = null;
        Fraction? dryGrassJunCure = null, dryGrassAugCure = null, ripGrassAugCure = null;

        // 405 days starting Oct 1 (DOY 274) spans one full water year plus early autumn of year 2
        // so DOY 285 autumn frost abscission is observed after a complete summer growing season.
        for (int day = 0; day < 405; day++)
        {
            WorldTimeSeconds t = wyStart + oneDay * Fraction.Of(day);
            long dayIdx = t.Days().FloorToLong();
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
            if (doy == 15)
            {
                aspenJan = aspenCell.AspenLai;
                willowJan = ripCell.GuildLai[(int)PlantGuild.RiparianShrub];
            }
            if (doy == 175)
                dryGrassJunCure = dryCell.GrassCuringFrac;
            if (doy == 205)
            {
                aspenJul = aspenCell.AspenLai;
                willowJul = ripCell.GuildLai[(int)PlantGuild.RiparianShrub];
            }
            if (doy == 238)
            {
                dryGrassAugCure = dryCell.GrassCuringFrac;
                ripGrassAugCure = ripCell.GrassCuringFrac;
            }
            if (day >= 340 && doy == 285)
            {
                aspenOct = aspenCell.AspenLai;
                willowOct = ripCell.GuildLai[(int)PlantGuild.RiparianShrub];
            }
        }

        Assert.True(aspenJan.HasValue && aspenJul.HasValue && aspenOct.HasValue);
        Assert.True(willowJan.HasValue && willowJul.HasValue && willowOct.HasValue);
        Assert.True(dryGrassJunCure.HasValue && dryGrassAugCure.HasValue && ripGrassAugCure.HasValue);

        // Seasonal deciduous flush & autumn frost abscission
        Assert.True(aspenJul.Value > aspenJan.Value * Fraction.Of(4.0), $"Aspen should flush >4x from Jan ({aspenJan}) to Jul ({aspenJul}).");
        Assert.True(aspenOct.Value < aspenJul.Value * Fraction.Of(0.45), $"Aspen should abscise <45% by Oct DOY285 ({aspenOct} vs {aspenJul}).");
        Assert.True(willowJul.Value > willowJan.Value * Fraction.Of(3.5), $"Willow should flush >3.5x from Jan ({willowJan}) to Jul ({willowJul}).");
        Assert.True(willowOct.Value < willowJul.Value * Fraction.Of(0.45), $"Willow should abscise <45% by Oct DOY285 ({willowOct} vs {willowJul}).");

        // Summer drought grass curing on dry montane slope vs green riparian bank
        Assert.True(dryGrassAugCure.Value > dryGrassJunCure.Value + Fraction.Of(0.15),
            $"Dry montane grass should cure during Aug dry spell (Jun={dryGrassJunCure}, Aug={dryGrassAugCure}).");
        Assert.True(dryGrassAugCure.Value > ripGrassAugCure.Value + Fraction.Of(0.25),
            $"Dry montane grass ({dryGrassAugCure}) should be substantially more cured than wet riparian ({ripGrassAugCure}).");

        // Direct RockiesWeatherModel.SampleAt(..., WorldTimeSeconds) coupling mass-balance & vegetation coupling contract
        var weather = new RockiesWeatherModel((int)(WorldSeed & 0x7FFFFFFFUL));
        EcoMetTickSampler rockiesSampler = EcohydrologyField.CreateRockiesWeatherSampler(
            weather, WorldGrid.CoordCenterMeters(WorldGridLevel.L3, 0), WorldGrid.CoordCenterMeters(WorldGridLevel.L3, 0));
        using var coupledField = new EcohydrologyField(WorldSeed, (_, _) => aspenSite, metSampler: rockiesSampler);
        EcoWaterEnergyAudit weatherAudit = coupledField.JumpCellToWorldTime(
            0, 0, EcohydrologySpinupEngine.DefaultWaterYearStartWorldTime + WorldSeconds.Seconds(14.0 * 86400.0));
        Assert.True(weatherAudit.RelativeWaterMassError < Fraction.Of(1e-6),
            $"RockiesWeatherModel coupled water mass error {weatherAudit.RelativeWaterMassError} >= 1e-6");

        // Unified SubCellVegetationCouplingProvider & SyncExternalHydrology contract
        SubCellVegetationCouplingProvider provider = coupledField.GetVegetationCoupling;
        SubCellVegetationCoupling wetCoupling = provider(0, 0, WorldTimeSeconds.Zero, Fraction.Of(0.65));
        SubCellVegetationCoupling dryCoupling = provider(0, 0, WorldTimeSeconds.Zero, Fraction.Of(0.20));
        Assert.True(wetCoupling.CanopyConductanceMps > dryCoupling.CanopyConductanceMps,
            "Coupled canopy conductance must decline under soil drought.");
        Assert.True(wetCoupling.OverstoryLai > LeafAreaIndex.Zero);

        EcohydrologySubCellState syncedCell = coupledField.GetOrSpinUpCell(0, 0);
        EcohydrologyField.SyncExternalHydrology(
            syncedCell, Fraction.Of(0.42), Meter.Create(0.15), WorldSeconds.Seconds(5.0 * 86400.0));
        Assert.Equal(Fraction.Of(0.42).ToDisplayDouble(), syncedCell.SoilSaturationFrac.ToDisplayDouble(), 6);
        Assert.Equal(Meter.Create(0.15), syncedCell.GroundSweMeters);
        Assert.Equal(WorldSeconds.Seconds(5.0 * 86400.0), syncedCell.TimeSinceRainSeconds);
    }

    [Fact]
    public void TwoTreesAndTwoLogsSameMacrocell_2mSoilMoistureDivergenceAndObserverIndependence()
    {
        // Inside ONE centered L3 (54 m) cell (0, 0) [-27, +27), dry rocky ground (x < 0 m -> sat = 0.14)
        // sits 18.3 m away from a wet bank / melting snowpatch (x >= 0 m -> sat = 0.90).
        Func<Meter, Meter, Fraction> local2mSat = (x, _) =>
            x < Meter.Zero ? Fraction.Of(0.14) : Fraction.Of(0.90);

        EcoSiteCondition uniformBaseSite = EcoSiteCondition.FromSlopeDegrees(
            elevationMeters: Meter.Create(2780.0),
            slopeDegrees: Fraction.Of(6.0),
            aspectNorthCos: Fraction.Of(0.10),
            horizonSkyOpenFrac: Fraction.Of(0.92),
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
                SubsurfaceWaterMeters = Meter.Create(0.95) * (EcohydrologySubCellState.SoilPorosityFrac * Fraction.Of(0.52)),
                CoreSiteCondition = uniformBaseSite,
                GrassLiveBiomassKgPerM2 = BiomassKgPerM2.KgPerM2(0.08),
                GrassCuredBiomassKgPerM2 = BiomassKgPerM2.KgPerM2(0.02),
                LastUpdatedWorldTimeSeconds = WorldTimeSeconds.FromDays(40.0),
            };
            for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
                c.GuildPhenology[g] = Fraction.One;

            // Two identical QuakingAspen trees 18.3 m apart inside the same centered L3 (54 m) cell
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
                FallYawRadians = AngleRad.Zero,
                DryFuelKg = MassKg.Kg(120.0),
                DampFuelKg = MassKg.Kg(120.0),
                DecayFrac = Fraction.Of(0.12),
                WoodMoistureFrac = Fraction.Of(0.35),
                Guild = PlantGuild.MontanePine,
                Source = EcoFallenLogSource.SnagFall,
            };
            EcohydrologyField.RebalanceLogFuelFromMoisture(ref dryLog);

            EcoFallenLog wetLog = dryLog;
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
        EcoMetTick warmDryDay = CreateDailyMet(
            dayOfYear: 185,
            airTempC: 18.0,
            dailyMinTempC: 10.0,
            solarOpenWPerM2: 420.0,
            relativeHumidityFrac: 0.30,
            vpdKpa: 1.45,
            siteElevationMeters: uniformBaseSite.ElevationMeters,
            openWindSpeedMps: 3.2,
            barometricPressureKpa: PressureKpa.Kpa(73.0));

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

        // 1. Strict bit-exact observer independence on synthetic organisms
        Assert.True(cellLive.BitExactEquals(cellCatchUp), "Live vs. catch-up 2 m ecohydrology must be bit-identical.");

        // 2. Two trees 18.3 m apart inside the SAME L3 (54 m) container develop completely separate drought stress & growth
        EcoTree dryTree = cellLive.Trees![0];
        EcoTree wetTree = cellLive.Trees![1];
        Fraction dryTreeStress = cellLive.TreeDroughtStress![0];
        Fraction wetTreeStress = cellLive.TreeDroughtStress![1];

        Assert.True(dryTreeStress >= Fraction.Of(0.85), $"Dry-ledge tree should have severe drought stress (>= 0.85), got {dryTreeStress.ToDisplayDouble():F3}.");
        Assert.True(wetTreeStress <= Fraction.Of(0.15), $"Wet-bank tree 18.3 m away should have low drought stress (<= 0.15), got {wetTreeStress.ToDisplayDouble():F3}.");
        Assert.True(dryTree.DeadnessByte > 0, $"Dry-ledge tree should accumulate live drought dieback, got DeadnessByte={dryTree.DeadnessByte}.");
        Assert.Equal(0, wetTree.DeadnessByte);
        Assert.True(wetTree.DbhMeters > dryTree.DbhMeters,
            $"Wet-bank tree ({wetTree.DbhMeters}) must outgrow drought-stressed dry-ledge tree ({dryTree.DbhMeters}).");

        // 3. Two fallen logs 18.3 m apart inside the SAME L3 (54 m) container develop separate firewood moisture & dry fuel
        EcoFallenLog dryLogFinal = cellLive.FallenLogs![0];
        EcoFallenLog wetLogFinal = cellLive.FallenLogs![1];
        Assert.True(wetLogFinal.WoodMoistureFrac - dryLogFinal.WoodMoistureFrac >= Fraction.Of(0.06),
            $"Expected >= 0.06 log moisture contrast inside same macrocell, got dry={dryLogFinal.WoodMoistureFrac.ToDisplayDouble():F3} vs wet={wetLogFinal.WoodMoistureFrac.ToDisplayDouble():F3}.");
        Assert.True(dryLogFinal.DryFuelKg > wetLogFinal.DryFuelKg,
            "Dry-ledge log must yield strictly more dry burnable firewood than wet-bank log.");

        // 4. Two sticks 18.3 m apart inside the SAME L3 (54 m) container develop sharply distinct kindling moisture
        EcoStick dryStickFinal = cellLive.Sticks![0];
        EcoStick wetStickFinal = cellLive.Sticks![1];
        Assert.True(dryStickFinal.WoodMoistureFrac < Fraction.Of(0.14),
            $"Dry-ledge stick should season crisp (< 0.14), got {dryStickFinal.WoodMoistureFrac.ToDisplayDouble():F3}.");
        Assert.True(wetStickFinal.WoodMoistureFrac > Fraction.Of(0.32),
            $"Wet-bank stick should stay damp (> 0.32), got {wetStickFinal.WoodMoistureFrac.ToDisplayDouble():F3}.");

        // 5. EcohydrologyField 2 m provider: day-by-day stepping == single JumpCellToWorldTime catch-up == post-compaction
        using var liveField = new EcohydrologyField(WorldSeed, (_, _) => uniformBaseSite);
        using var jumpField = new EcohydrologyField(WorldSeed, (_, _) => uniformBaseSite);
        liveField.SetLocal2mSoilSaturationProvider(local2mSat);
        jumpField.SetLocal2mSoilSaturationProvider(local2mSat);

        liveField.SampleLocalGrassMoistureAndCuringFrac(cellLive, Meter.Create(-9.0), Meter.Zero, out Fraction grassDrySat, out Fraction grassDryStress);
        liveField.SampleLocalGrassMoistureAndCuringFrac(cellLive, Meter.Create(9.3), Meter.Zero, out Fraction grassWetSat, out Fraction grassWetStress);
        Assert.True(grassDrySat < Fraction.Of(0.20) && grassDryStress > Fraction.Of(0.80));
        Assert.True(grassWetSat > Fraction.Of(0.85) && grassWetStress < Fraction.Of(0.15));

        WorldTimeSeconds tTarget = liveField.WaterYearStartWorldTime + WorldSeconds.Seconds(250.0 * 86400.0);
        for (int day = 1; day <= 250; day++)
            liveField.JumpCellToWorldTime(0, 0, liveField.WaterYearStartWorldTime + WorldSeconds.Seconds(day * 86400.0));
        jumpField.JumpCellToWorldTime(0, 0, tTarget);

        EcohydrologySubCellState steppedDayByDay = liveField.EnsureMaterialized(0, 0);
        EcohydrologySubCellState jumpedSingleCall = jumpField.EnsureMaterialized(0, 0).DeepClone();
        Assert.True(steppedDayByDay.BitExactEquals(jumpedSingleCall),
            "Day-by-day stepping with 2 m soil saturation provider must match single JumpCellToWorldTime catch-up bit-identically.");

        Assert.True(jumpField.CompactCell(0, 0));
        EcohydrologySubCellState afterRemat = jumpField.EnsureMaterialized(0, 0);
        Assert.True(jumpedSingleCall.BitExactEquals(afterRemat),
            "Compacted + re-materialized cell with 2 m local soil moisture provider must be bit-identical.");
    }

    [Fact]
    public void CanopyConductanceDryShrubWinterLaiLiveWindthrowAndOct1Reset()
    {
        const ulong seed = 20260412UL;

        // 1. DryShrub semi-evergreen winter LAI & linear phenology scaling in canopy conductance.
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
            horizonSkyOpenFrac: Fraction.Of(0.95),
            regolithDepthMeters: Meter.Create(1.10),
            equilSoilSaturationFrac: Fraction.Of(0.55),
            meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(4.5)),
            gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(18.0)),
            prevailingWindYawRad: AngleRad.Zero);

        using var field = new EcohydrologyField(seed, (_, _) => montaneSite);
        EcohydrologySubCellState cell = field.GetOrSpinUpCell(0, 0);

        EcoWaterEnergyAudit audit = default;
        EcoMetTick springGreenupMet = CreateDailyMet(
            dayOfYear: 155,
            airTempC: 14.0,
            dailyMinTempC: 6.0,
            solarOpenWPerM2: 320.0,
            relativeHumidityFrac: 0.55,
            vpdKpa: 0.70,
            siteElevationMeters: montaneSite.ElevationMeters,
            openWindSpeedMps: 3.0,
            rainDepthMeters: 0.005);
        for (int d = 0; d < 12; d++)
            EcohydrologyField.StepDailySlowEcology(cell, seed, 30L + d, in montaneSite, in springGreenupMet, ref audit, skipDailyLightningRoll: true);

        // Verify partial spring phenology occurs on a deciduous/semi-evergreen guild with positive conductance.
        bool hasPartialSpringGuild = false;
        foreach (PlantGuild g in new[] { PlantGuild.QuakingAspen, PlantGuild.DryShrub, PlantGuild.RiparianShrub, PlantGuild.MeadowGrass })
        {
            double phen = cell.GuildPhenology[(int)g].ToDisplayDouble();
            if (phen > 0.1 && phen < 0.9 && cell.GuildLaiActive[(int)g] > LeafAreaIndex.Zero)
                hasPartialSpringGuild = true;
        }
        Assert.True(hasPartialSpringGuild, "Expected at least one deciduous/semi-evergreen guild in partial spring green-up (0.1 < phen < 0.9).");

        // Verify direct linear phenology scaling in CreateVegetationCoupling (phen = 0.5 yields 0.5x conductance of phen = 1.0, not 0.25x).
        Fraction testSatFrac = Fraction.Of(0.70);
        EcohydrologySubCellState pureAspenHalf = cell.DeepClone();
        pureAspenHalf.Trees = new[]
        {
            new EcoTree
            {
                StableId = 8001UL,
                XMeters = Meter.Zero,
                ZMeters = Meter.Zero,
                DbhMeters = Meter.Create(0.24),
                HeightMeters = Meter.Create(14.0),
                CrownRadiusMeters = Meter.Create(2.4),
                LeafAreaM2 = AreaM2.SquareMeters(60.0),
                WoodyBiomassKg = MassKg.Kg(180.0),
                AgeYears = WorldYears.Years(40.0),
                Guild = PlantGuild.QuakingAspen,
            },
        };
        pureAspenHalf.Shrubs = Array.Empty<EcoShrubPatch>();
        pureAspenHalf.GrassLiveBiomassKgPerM2 = BiomassKgPerM2.Zero;
        pureAspenHalf.GrassCuredBiomassKgPerM2 = BiomassKgPerM2.Zero;
        for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
            pureAspenHalf.GuildPhenology[g] = Fraction.Zero;
        pureAspenHalf.GuildPhenology[(int)PlantGuild.QuakingAspen] = Fraction.Of(0.5);
        EcohydrologyField.RecomputeAggregates(pureAspenHalf);

        EcohydrologySubCellState pureAspenFull = pureAspenHalf.DeepClone();
        pureAspenFull.GuildPhenology[(int)PlantGuild.QuakingAspen] = Fraction.One;
        EcohydrologyField.RecomputeAggregates(pureAspenFull);

        double condHalfMps = EcohydrologyField.CreateVegetationCoupling(pureAspenHalf, externalSoilSaturationFrac: testSatFrac)
            .CanopyConductanceMps.Mps().ToDisplayDouble();
        double condFullMps = EcohydrologyField.CreateVegetationCoupling(pureAspenFull, externalSoilSaturationFrac: testSatFrac)
            .CanopyConductanceMps.Mps().ToDisplayDouble();
        Assert.True(condFullMps > 0.0, "Expected positive active aspen canopy conductance at full phenology.");
        // Phenology scales GuildLai once via WinterBranchRatio + (1 - WinterBranchRatio) * phen,
        // and Beer-Lambert active LAI is (1 - exp(-k * LAI)) / k (no double phenology multiplication).
        ref readonly EcoGuildSpec pureAspenSpec = ref EcoGuildCatalog.Specs[(int)PlantGuild.QuakingAspen];
        double k = pureAspenSpec.ExtinctionK.ToDisplayDouble();
        double winterRatio = pureAspenSpec.WinterBranchRatio.ToDisplayDouble();
        double fullLai = 60.0 / WorldGrid.L3AreaM2.SquareMeters().ToDisplayDouble();
        double halfLai = fullLai * (winterRatio + (1.0 - winterRatio) * 0.5);
        double expectedRatio = (1.0 - Math.Exp(-k * halfLai)) / (1.0 - Math.Exp(-k * fullLai));
        Assert.Equal(expectedRatio, condHalfMps / condFullMps, precision: 6);

        // Verify DryShrub retains semi-evergreen winter LAI in deep winter (DOY 15, phenology = 0).
        using var winterField = new EcohydrologyField(seed, (_, _) => montaneSite);
        EcohydrologySubCellState winterCell = winterField.GetOrSpinUpCell(0, 0);
        EcoMetTick winterMet = CreateDailyMet(
            dayOfYear: 15,
            airTempC: -12.0,
            dailyMinTempC: -18.0,
            solarOpenWPerM2: 120.0,
            relativeHumidityFrac: 0.65,
            vpdKpa: 0.15,
            siteElevationMeters: montaneSite.ElevationMeters,
            openWindSpeedMps: 3.0,
            snowSweDepthMeters: 0.01);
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
            horizonSkyOpenFrac: Fraction.Of(0.95),
            regolithDepthMeters: Meter.Create(0.55), // shallow rocky soil -> lower root anchorage
            equilSoilSaturationFrac: Fraction.Of(0.60),
            meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(5.0)),
            gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(22.0)),
            prevailingWindYawRad: AngleRad.Zero);

        using var calmForest = new EcohydrologyField(seed, (_, _) => forestSite);
        using var galeForest = new EcohydrologyField(seed, (_, _) => forestSite);
        EcohydrologySubCellState calmCell = calmForest.GetOrSpinUpCell(0, 0);
        EcohydrologySubCellState galeCell = galeForest.GetOrSpinUpCell(0, 0);

        int initialLiveTrees = galeCell.Trees!.Count(t => !t.IsDead);
        int initialWindthrowLogs = galeCell.FallenLogs!.Count(l => l.Source == EcoFallenLogSource.Windthrow);
        Assert.True(initialLiveTrees >= 10, $"Expected forested cell with >= 10 live trees, got {initialLiveTrees}.");

        EcoMetTick calmDay = CreateDailyMet(
            dayOfYear: 40,
            airTempC: -4.0,
            dailyMinTempC: -9.0,
            solarOpenWPerM2: 160.0,
            relativeHumidityFrac: 0.50,
            vpdKpa: 0.25,
            siteElevationMeters: forestSite.ElevationMeters,
            openWindSpeedMps: 3.0);
        EcoMetTick chinookGale = CreateDailyMet(
            dayOfYear: 40,
            airTempC: 4.0,
            dailyMinTempC: -1.0,
            solarOpenWPerM2: 180.0,
            relativeHumidityFrac: 0.18,
            vpdKpa: 0.75,
            siteElevationMeters: forestSite.ElevationMeters,
            openWindSpeedMps: 42.0); // extreme downslope Chinook windstorm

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

        // 3. ResetLoadedCellsToWaterYearBaseline restores mutated/stepped cells bit-identically to a fresh Oct-1 spin-up.
        using var freshBaselineField = new EcohydrologyField(seed, (_, _) => forestSite);
        EcohydrologySubCellState freshOct1Cell = freshBaselineField.GetOrSpinUpCell(0, 0);

        Assert.False(galeCell.BitExactEquals(freshOct1Cell),
            "Mutated post-windstorm cell should differ from Oct-1 baseline prior to reset.");
        galeForest.ResetLoadedCellsToWaterYearBaseline();
        EcohydrologySubCellState restoredCell = galeForest.GetOrSpinUpCell(0, 0);
        Assert.True(restoredCell.BitExactEquals(freshOct1Cell),
            "ResetLoadedCellsToWaterYearBaseline must restore loaded cells bit-identically to their Oct-1 spin-up baseline.");
    }

    [Fact]
    public void DynamicStationPressureKpa_PropagatesThroughEcoMetTickAndWatershedSynopticInstant()
    {
        Meter c1Elev = Meter.Create(3022.0);
        Meter probeElev = Meter.Create(3400.0);

        var clear = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: c1Elev,
            startDayOfYear: Fraction.Of(195.0),
            startHourOfDay: HourOfDay.Hours(14.0))
        {
            Override = RockiesWeatherOverride.ClearWarm,
        };
        var blizzard = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: c1Elev,
            startDayOfYear: Fraction.Of(20.0),
            startHourOfDay: HourOfDay.Hours(14.0))
        {
            Override = RockiesWeatherOverride.AlpineBlizzard,
        };

        RockiesWeatherSample clearSample = clear.SampleAt(Meter.Zero, Meter.Zero, c1Elev, WorldTimeSeconds.Zero);
        RockiesWeatherSample blizSample = blizzard.SampleAt(Meter.Zero, Meter.Zero, c1Elev, WorldTimeSeconds.Zero);
        PressureKpa staticC1 = EcoClimatePhysics.BarometricPressure(c1Elev);

        Assert.NotEqual(clearSample.StationPressureKpa, blizSample.StationPressureKpa);
        Assert.NotEqual(staticC1, blizSample.StationPressureKpa);

        EcoMetTick clearTick = EcoMetTick.FromWeatherSample(
            in clearSample, dayOfYear: 195, dailyMinTempC: TempC.C(4.0),
            elevationAslMeters: c1Elev, durationSeconds: WorldSeconds.Seconds(86400.0));
        EcoMetTick blizTick = EcoMetTick.FromWeatherSample(
            in blizSample, dayOfYear: 20, dailyMinTempC: TempC.C(-18.0),
            elevationAslMeters: c1Elev, durationSeconds: WorldSeconds.Seconds(86400.0));

        Assert.Equal(clearSample.StationPressureKpa.Kpa().ToDisplayDouble(), clearTick.BarometricPressureKpa.Kpa().ToDisplayDouble(), 8);
        Assert.Equal(blizSample.StationPressureKpa.Kpa().ToDisplayDouble(), blizTick.BarometricPressureKpa.Kpa().ToDisplayDouble(), 8);
        Assert.NotEqual(clearTick.BarometricPressureKpa, blizTick.BarometricPressureKpa);

        // Pass matching 14:00 startTotalDays (DOY - 1 + 14/24) so midday solar forcing stays aligned.
        WatershedSynopticInstant clearInst = WatershedSynopticInstant.BuildFromRockiesModel(
            clear, Fraction.Of(194.0 + 14.0 / 24.0), WorldTimeSeconds.Zero);
        WatershedSynopticInstant blizInst = WatershedSynopticInstant.BuildFromRockiesModel(
            blizzard, Fraction.Of(19.0 + 14.0 / 24.0), WorldTimeSeconds.Zero);

        WatershedWeatherForcing clearForcing = clearInst.EvaluateAt(probeElev, Fraction.Zero, Fraction.One, Fraction.Zero);
        WatershedWeatherForcing blizForcing = blizInst.EvaluateAt(probeElev, Fraction.Zero, Fraction.One, Fraction.Zero);
        PressureKpa staticProbe = EcoClimatePhysics.BarometricPressure(probeElev);

        Assert.True(clearForcing.SolarIrradianceWPerM2 > IrradianceWPerM2.WPerM2(400.0),
            $"Expected strong midday clear-sky solar irradiance at 14:00, got {clearForcing.SolarIrradianceWPerM2}.");
        Assert.True(clearForcing.SolarIrradianceWPerM2 > blizForcing.SolarIrradianceWPerM2,
            $"Expected clear summer 14:00 solar ({clearForcing.SolarIrradianceWPerM2}) > winter blizzard 14:00 solar ({blizForcing.SolarIrradianceWPerM2}).");

        Assert.True(clearForcing.StationPressureKpa.HasValue);
        Assert.True(blizForcing.StationPressureKpa.HasValue);
        Assert.NotEqual(clearForcing.StationPressureKpa!.Value, blizForcing.StationPressureKpa!.Value);
        Assert.NotEqual(staticProbe, blizForcing.StationPressureKpa!.Value);

        PressureKpa expectedBlizProbe = RockiesWeatherModel.ComputeStationPressureKpa(
            blizSample.SeaLevelPressureKpa, probeElev, blizForcing.AirTempC);
        Assert.Equal(expectedBlizProbe.Kpa().ToDisplayDouble(), blizForcing.StationPressureKpa.Value.Kpa().ToDisplayDouble(), 8);

        EcoSiteCondition probeSite = EcoSiteCondition.FromSlopeDegrees(
            elevationMeters: probeElev,
            slopeDegrees: Fraction.Of(5.0),
            aspectNorthCos: Fraction.Zero,
            horizonSkyOpenFrac: Fraction.Of(0.95),
            regolithDepthMeters: Meter.Create(1.2),
            equilSoilSaturationFrac: Fraction.Of(0.45),
            meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(4.0)),
            gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(16.0)));
        EcoMetTick dailyFromForcing = EcohydrologyField.BuildDailyEcoMetTickFromForcing(in probeSite, in blizForcing, dayOfYear: 20);
        Assert.Equal(blizForcing.StationPressureKpa.Value.Kpa().ToDisplayDouble(), dailyFromForcing.BarometricPressureKpa.Kpa().ToDisplayDouble(), 8);
    }
}
